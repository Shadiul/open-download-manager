//! The download manager: one task that owns every job, the queue and the scheduler.
//!
//! The app sends [`Command`]s and gets JSON replies; the browser's downloads arrive through
//! [`Manager::browser`]. Changes go out as [`Event`]s. Running downloads report progress through
//! their [`Transfer`], which this task reads twice a second to update speeds, save segment
//! progress and start queued jobs.

use std::collections::BTreeMap;
use std::path::PathBuf;
use std::sync::Arc;
use std::sync::atomic::Ordering;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use chrono::Timelike;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use tokio::sync::{mpsc, oneshot};
use tokio_util::sync::CancellationToken;

use crate::engine::{self, Env, HttpJob, Outcome, Transfer};
use crate::job::{Job, JobKind, JobRecord, JobState, RequestContext};
use crate::limiter::RateLimiter;
use crate::protocol::{DownloadRequest, MediaKind};
use crate::settings::{Settings, WhenDone};
use crate::store::Store;
use crate::torrent::{self, TorrentJob, TorrentMeta, Torrents};
use crate::{naming, video};

const SETTINGS_KEY: &str = "settings";
const TOOLS_CHECKED_KEY: &str = "toolsCheckedAt";
/// How long "Refresh address" waits for the user to click the link again in the browser.
const REFRESH_WINDOW: Duration = Duration::from_secs(10 * 60);

pub struct ManagerConfig {
    /// Used when the download folder setting is empty.
    pub default_download_dir: PathBuf,
    /// Holds yt-dlp and ffmpeg.
    pub tools_dir: PathBuf,
    /// Keeps the `.torrent` files and what is known about their pieces.
    pub torrents_dir: PathBuf,
    /// Torrents talk to this computer only (for tests).
    pub torrents_local: bool,
    /// No sharing while the connection is metered.
    pub metered: bool,
}

/// Something the UI should show.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
pub enum Event {
    JobAdded {
        job: Job,
    },
    JobUpdated {
        job: Job,
    },
    JobRemoved {
        id: u64,
    },
    /// The queue ran empty; the app carries out `when_done`.
    QueueFinished {
        when_done: WhenDone,
    },
    /// Downloads running right now; the app keeps the computer awake while this is above zero.
    Activity {
        active: usize,
    },
    /// The browser handed over a `.torrent` file; the app asks what to do with it (`torrentInfo`).
    TorrentOffered {
        offer: u64,
        url: String,
        name: String,
    },
    Error {
        message: String,
    },
}

pub type EventSink = Arc<dyn Fn(Event) + Send + Sync>;

/// A request from the app. Replies are JSON objects with `ok` and, on failure, `error`.
#[derive(Debug, Clone, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase", rename_all_fields = "camelCase")]
pub enum Command {
    List,
    GetSettings,
    SetSettings {
        settings: Settings,
    },
    Add(AddSpec),
    /// The quality menu for a video page: `{ ok, title, formats }`.
    Probe {
        url: String,
        #[serde(default)]
        cookies: Option<String>,
        #[serde(default)]
        user_agent: Option<String>,
    },
    /// What a torrent holds, from a magnet link, an address, a file, or a browser's offer:
    /// `{ ok, torrent: { infoHash, name, folder, files } }`. A magnet link can take a while.
    TorrentInfo {
        #[serde(default)]
        source: String,
        #[serde(default)]
        offer: Option<u64>,
    },
    /// Starts or stops sharing a finished torrent.
    SetSharing {
        id: u64,
        on: bool,
    },
    StopSharingAll,
    SetMetered {
        metered: bool,
    },
    Pause {
        id: u64,
    },
    /// Also retries a failed download.
    Resume {
        id: u64,
    },
    Remove {
        id: u64,
        #[serde(default)]
        delete_file: bool,
    },
    PauseAll,
    ResumeAll,
    /// Moves a job up (negative) or down the queue.
    Move {
        id: u64,
        delta: i64,
    },
    /// The next download from the browser replaces this job's address.
    RefreshAddress {
        id: u64,
    },
    ClearCompleted,
    /// Fetches a finished or failed download again from the start; a finished file is replaced
    /// only once the new copy is complete.
    Redownload {
        id: u64,
    },
    SetJobSpeedLimit {
        id: u64,
        limit: u64,
    },
    /// Changes the name or folder of a download that has not started.
    Edit {
        id: u64,
        #[serde(default)]
        file_name: Option<String>,
        #[serde(default)]
        save_dir: Option<String>,
    },
    /// The segment map for the progress window: `{ ok, total, segments: [{ start, cursor, end }] }`.
    Details {
        id: u64,
    },
    /// The answer from the new-download window: start now, or keep it for later.
    Confirm {
        id: u64,
        start: bool,
    },
}

/// A new download, from the app's add dialog or the browser.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AddSpec {
    pub url: String,
    pub file_name: Option<String>,
    pub save_dir: Option<String>,
    pub referrer: Option<String>,
    pub cookies: Option<String>,
    pub user_agent: Option<String>,
    pub mime: Option<String>,
    pub size: Option<u64>,
    pub media_kind: Option<MediaKind>,
    pub format_id: Option<String>,
    pub title: Option<String>,
    /// `false` adds the job paused.
    pub start: Option<bool>,
    /// Paused until the user confirms it in the new-download window.
    pub confirm: bool,
    /// A torrent that `torrentInfo` has read, and the files to leave out.
    pub info_hash: Option<String>,
    pub skipped_files: Vec<usize>,
}

impl From<DownloadRequest> for AddSpec {
    fn from(r: DownloadRequest) -> Self {
        let size = r.known_size();
        Self {
            url: r.url,
            file_name: Some(r.filename).filter(|f| !f.is_empty()),
            save_dir: None,
            referrer: r.referrer.filter(|s| !s.is_empty()),
            cookies: r.cookies.filter(|s| !s.is_empty()),
            user_agent: r.user_agent.filter(|s| !s.is_empty()),
            mime: r.mime.filter(|s| !s.is_empty()),
            size,
            media_kind: r.media_kind,
            format_id: r.format_id.filter(|s| !s.is_empty()),
            title: r.page_title.filter(|s| !s.is_empty()),
            start: Some(true),
            confirm: false,
            info_hash: None,
            skipped_files: Vec::new(),
        }
    }
}

enum Msg {
    Command(Box<Command>, oneshot::Sender<Value>),
    Browser(Vec<DownloadRequest>, oneshot::Sender<Result<(), String>>),
    Finished {
        id: u64,
        run_id: u64,
        outcome: Outcome,
    },
    /// Sharing has started or stopped, or could not start.
    Shared {
        id: u64,
        result: Result<bool, String>,
    },
    Shutdown(oneshot::Sender<()>),
}

/// A handle to the manager task. Cheap to clone.
#[derive(Clone)]
pub struct Manager {
    tx: mpsc::UnboundedSender<Msg>,
    tools_dir: PathBuf,
    torrents: Arc<Torrents>,
}

impl Manager {
    /// Loads saved jobs and settings and starts the manager task. Call inside a Tokio runtime.
    pub fn start(store: Store, config: ManagerConfig, sink: EventSink) -> Self {
        let (tx, rx) = mpsc::unbounded_channel();
        let tools_dir = config.tools_dir.clone();
        let store = Arc::new(store);
        let actor = Actor::new(store.clone(), config, sink, tx.clone());
        let torrents = actor.torrents.clone();
        let update_tools = actor.settings.auto_update_tools;
        tokio::spawn(actor.run(rx));
        if update_tools {
            tokio::spawn(update_tools_daily(store, tools_dir.clone()));
        }
        Self { tx, tools_dir, torrents }
    }

    pub async fn command(&self, cmd: Command) -> Value {
        if let Command::Probe { url, cookies, user_agent } = cmd {
            let ctx = RequestContext { cookies, user_agent, ..Default::default() };
            return match self.probe(&url, &ctx).await {
                Ok(p) => json!({ "ok": true, "title": p.title, "formats": p.formats }),
                Err(e) => json!({ "ok": false, "error": e }),
            };
        }
        if let Command::TorrentInfo { source, offer } = cmd {
            return match self.torrents.info(&source, offer).await {
                Ok(torrent) => json!({ "ok": true, "torrent": torrent }),
                Err(e) => json!({ "ok": false, "error": e }),
            };
        }
        let (reply, rx) = oneshot::channel();
        if self.tx.send(Msg::Command(Box::new(cmd), reply)).is_err() {
            return stopped();
        }
        rx.await.unwrap_or_else(|_| stopped())
    }

    /// Parses and runs a JSON command, as the app sends them.
    pub async fn command_json(&self, text: &str) -> Value {
        match serde_json::from_str::<Command>(text) {
            Ok(cmd) => self.command(cmd).await,
            Err(e) => json!({ "ok": false, "error": format!("Bad command: {e}") }),
        }
    }

    /// Downloads handed over by the browser extension.
    pub async fn browser(&self, items: Vec<DownloadRequest>) -> Result<(), String> {
        let (reply, rx) = oneshot::channel();
        self.tx
            .send(Msg::Browser(items, reply))
            .map_err(|_| "Open Download Manager is closing".to_string())?;
        rx.await.unwrap_or_else(|_| Err("Open Download Manager is closing".into()))
    }

    pub async fn probe(&self, url: &str, ctx: &RequestContext) -> Result<video::ProbeResult, String> {
        video::probe(&self.tools_dir, url, ctx).await
    }

    /// Stops every download, saving its progress, within a few seconds.
    pub async fn shutdown(&self) {
        let (reply, rx) = oneshot::channel();
        if self.tx.send(Msg::Shutdown(reply)).is_ok() {
            let _ = rx.await;
        }
        let _ = tokio::time::timeout(Duration::from_secs(3), self.torrents.shutdown()).await;
    }
}

fn stopped() -> Value {
    json!({ "ok": false, "error": "The download engine has stopped" })
}

fn now_ms() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_millis() as i64).unwrap_or(0)
}

fn minute_of_day() -> u32 {
    let now = chrono::Local::now();
    now.hour() * 60 + now.minute()
}

async fn update_tools_daily(store: Arc<Store>, tools_dir: PathBuf) {
    let last: i64 = store.get(TOOLS_CHECKED_KEY).ok().flatten().and_then(|v| v.parse().ok()).unwrap_or(0);
    if now_ms() - last < 24 * 3600 * 1000 {
        return;
    }
    let _ = store.set(TOOLS_CHECKED_KEY, &now_ms().to_string());
    let _ = video::self_update(&tools_dir).await;
}

struct Running {
    run_id: u64,
    cancel: CancellationToken,
    transfer: Arc<Transfer>,
    /// Go back to Queued (not Paused) once stopped: a resume during the stop, the schedule, or exit.
    requeue: bool,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum ShareState {
    Off,
    /// Starting or stopping; `Msg::Shared` follows.
    Changing,
    On,
}

struct Entry {
    rec: JobRecord,
    /// For torrents: what is in it.
    torrent: Option<Arc<TorrentMeta>>,
    share_state: ShareState,
    /// Bytes sent when last looked at, since the torrent last started.
    last_uploaded: u64,
    run: Option<Running>,
    last_bytes: u64,
    last_at: Instant,
    /// Removed while running: delete once it has stopped (`true` also deletes the file).
    removing: Option<bool>,
    /// A new name or folder chosen while running. The download carries on undisturbed; the choice is
    /// applied when the run ends (the finished file, or the partial one, moves).
    pending_edit: Option<(Option<String>, Option<String>)>,
}

impl Entry {
    fn new(rec: JobRecord, torrent: Option<Arc<TorrentMeta>>) -> Self {
        Self {
            rec,
            torrent,
            share_state: ShareState::Off,
            last_uploaded: 0,
            run: None,
            last_bytes: 0,
            last_at: Instant::now(),
            removing: None,
            pending_edit: None,
        }
    }

    /// Adds what was sent since the last look to the total.
    fn count_uploaded(&mut self, now: u64) {
        // The count starts again at zero each time the torrent starts.
        self.rec.job.uploaded += if now < self.last_uploaded { now } else { now - self.last_uploaded };
        self.last_uploaded = now;
    }

    /// Where the torrent is saved: its file, or its folder.
    fn torrent_root(&self) -> PathBuf {
        let job = &self.rec.job;
        job.file_path
            .as_ref()
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from(&job.save_dir).join(&job.file_name))
    }

    fn torrent_job(&self) -> Option<TorrentJob> {
        Some(TorrentJob {
            id: self.rec.job.id,
            meta: (**self.torrent.as_ref()?).clone(),
            root: self.torrent_root(),
            downloaded: self.rec.job.downloaded,
            speed_limit: self.rec.job.speed_limit,
        })
    }
}

struct Actor {
    torrents: Arc<Torrents>,
    metered: bool,
    store: Arc<Store>,
    settings: Settings,
    config: ManagerConfig,
    sink: EventSink,
    env: Env,
    tx: mpsc::UnboundedSender<Msg>,
    jobs: BTreeMap<u64, Entry>,
    next_id: u64,
    next_run: u64,
    awaiting_refresh: Option<(u64, Instant)>,
    had_work: bool,
    last_active: usize,
    ticks: u64,
    shutdown: Option<(oneshot::Sender<()>, Instant)>,
}

impl Actor {
    fn new(
        store: Arc<Store>,
        config: ManagerConfig,
        sink: EventSink,
        tx: mpsc::UnboundedSender<Msg>,
    ) -> Self {
        let settings: Settings = store
            .get(SETTINGS_KEY)
            .ok()
            .flatten()
            .and_then(|s| serde_json::from_str(&s).ok())
            .unwrap_or_default();
        let settings = settings.normalized();
        let env = Env::new(engine::client(), Arc::new(RateLimiter::new(settings.speed_limit)));

        let torrents = Torrents::new(
            config.torrents_dir.clone(),
            env.client.clone(),
            env.global_limit.clone(),
            config.torrents_local,
        );
        let metered = config.metered;

        let mut jobs = BTreeMap::new();
        let loaded = store.load_jobs();
        if let Err(e) = &loaded {
            sink(Event::Error { message: format!("Cannot read the saved downloads: {e}") });
        }
        for mut rec in loaded.unwrap_or_default() {
            // Downloads that were running when the app closed carry on.
            if rec.job.state.is_active() {
                rec.job.state = JobState::Queued;
            }
            rec.job.speed = 0;
            rec.job.connections = 0;
            rec.job.sharing = false;
            rec.job.upload_speed = 0;
            let meta =
                rec.job.info_hash.as_deref().and_then(|h| torrents.load(h, &rec.skipped_files)).map(Arc::new);
            jobs.insert(rec.job.id, Entry::new(rec, meta));
        }
        torrents.clean(&jobs.values().filter_map(|e| e.rec.job.info_hash.clone()).collect());
        // Never reuse an id that is in the database, even if its row failed to load.
        let next_id = store.max_job_id().unwrap_or(0).max(jobs.keys().next_back().copied().unwrap_or(0)) + 1;
        let actor = Self {
            torrents,
            metered,
            store,
            settings,
            config,
            sink,
            env,
            tx,
            jobs,
            next_id,
            next_run: 1,
            awaiting_refresh: None,
            had_work: false,
            last_active: 0,
            ticks: 0,
            shutdown: None,
        };
        actor.torrent_settings();
        actor
    }

    async fn run(mut self, mut rx: mpsc::UnboundedReceiver<Msg>) {
        self.schedule();
        // Four updates a second keep progress windows lively; progress is saved every fourth.
        let mut interval = tokio::time::interval(Duration::from_millis(250));
        interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            tokio::select! {
                msg = rx.recv() => match msg {
                    Some(msg) => self.handle(msg),
                    None => break,
                },
                _ = interval.tick() => self.tick(),
            }
            if self.shutdown_done() {
                break;
            }
        }
    }

    fn handle(&mut self, msg: Msg) {
        match msg {
            Msg::Command(cmd, reply) => {
                let value = self.command(*cmd);
                let _ = reply.send(value);
            }
            Msg::Browser(items, reply) => {
                let _ = reply.send(self.browser(items));
            }
            Msg::Finished { id, run_id, outcome } => self.finished(id, run_id, outcome),
            Msg::Shared { id, result } => self.shared(id, result),
            Msg::Shutdown(reply) => {
                for e in self.jobs.values_mut() {
                    if let Some(run) = &mut e.run {
                        run.requeue = true;
                        run.cancel.cancel();
                    }
                }
                self.shutdown = Some((reply, Instant::now() + Duration::from_secs(4)));
            }
        }
    }

    fn shutdown_done(&mut self) -> bool {
        let Some((_, deadline)) = &self.shutdown else { return false };
        let running = self.jobs.values().any(|e| e.run.is_some());
        if running && Instant::now() < *deadline {
            return false;
        }
        // Save what the stragglers have, then let the app exit.
        for (id, e) in &self.jobs {
            if e.share_state == ShareState::On {
                self.save(*id);
            }
            if let Some(run) = &e.run
                && e.rec.job.kind == JobKind::Http
            {
                let _ = self.store.save_segments(*id, &run.transfer.rows());
            }
        }
        if let Some((reply, _)) = self.shutdown.take() {
            let _ = reply.send(());
        }
        true
    }

    fn emit(&self, event: Event) {
        (self.sink)(event);
    }

    fn emit_job(&self, id: u64) {
        if let Some(e) = self.jobs.get(&id)
            && e.removing.is_none()
        {
            self.emit(Event::JobUpdated { job: e.rec.job.clone() });
        }
    }

    fn save(&self, id: u64) {
        if let Some(e) = self.jobs.get(&id)
            && let Err(err) = self.store.save_job(&e.rec)
        {
            self.emit(Event::Error { message: format!("Cannot save download state: {err}") });
        }
    }

    fn download_dir(&self) -> PathBuf {
        if self.settings.download_dir.trim().is_empty() {
            self.config.default_download_dir.clone()
        } else {
            PathBuf::from(&self.settings.download_dir)
        }
    }

    fn command(&mut self, cmd: Command) -> Value {
        match cmd {
            Command::List => {
                let mut jobs: Vec<&Job> =
                    self.jobs.values().filter(|e| e.removing.is_none()).map(|e| &e.rec.job).collect();
                jobs.sort_by_key(|j| j.position);
                json!({ "ok": true, "jobs": jobs })
            }
            Command::GetSettings => json!({
                "ok": true,
                "settings": self.settings,
                "defaultDownloadDir": self.config.default_download_dir,
                "toolsDir": self.config.tools_dir,
            }),
            Command::SetSettings { settings } => {
                self.settings = settings.normalized();
                self.env.global_limit.set_rate(self.settings.speed_limit);
                self.torrent_settings();
                let text = serde_json::to_string(&self.settings).expect("settings serialize");
                if let Err(e) = self.store.set(SETTINGS_KEY, &text) {
                    return json!({ "ok": false, "error": e.to_string() });
                }
                self.schedule();
                json!({ "ok": true, "settings": self.settings })
            }
            Command::Add(spec) => match self.add(spec, false) {
                Ok(id) => json!({ "ok": true, "id": id }),
                Err(e) => json!({ "ok": false, "error": e }),
            },
            Command::TorrentInfo { .. } => {
                json!({ "ok": false, "error": "torrentInfo is handled outside the queue" })
            }
            Command::SetSharing { id, on } => self.set_sharing(id, on),
            Command::StopSharingAll => {
                let shared: Vec<u64> =
                    self.jobs.iter().filter(|(_, e)| e.rec.job.share).map(|(id, _)| *id).collect();
                for id in shared {
                    self.set_sharing(id, false);
                }
                json!({ "ok": true })
            }
            Command::SetMetered { metered } => {
                self.metered = metered;
                self.torrent_settings();
                self.follow_sharing();
                json!({ "ok": true })
            }
            Command::Probe { .. } => json!({ "ok": false, "error": "probe is handled outside the queue" }),
            Command::Pause { id } => self.pause(id),
            Command::Resume { id } => self.resume(id),
            Command::PauseAll => {
                let ids: Vec<u64> = self.jobs.keys().copied().collect();
                for id in ids {
                    self.pause(id);
                }
                json!({ "ok": true })
            }
            Command::ResumeAll => {
                let ids: Vec<u64> = self
                    .jobs
                    .iter()
                    .filter(|(_, e)| matches!(e.rec.job.state, JobState::Paused | JobState::Failed))
                    .map(|(id, _)| *id)
                    .collect();
                for id in ids {
                    self.resume(id);
                }
                json!({ "ok": true })
            }
            Command::Remove { id, delete_file } => self.remove(id, delete_file),
            Command::Move { id, delta } => self.move_job(id, delta),
            Command::RefreshAddress { id } => {
                if !self.jobs.contains_key(&id) {
                    return json!({ "ok": false, "error": "No such download" });
                }
                self.awaiting_refresh = Some((id, Instant::now()));
                json!({ "ok": true })
            }
            Command::Redownload { id } => self.redownload(id),
            Command::ClearCompleted => {
                let done: Vec<u64> = self
                    .jobs
                    .iter()
                    .filter(|(_, e)| e.rec.job.state == JobState::Completed)
                    .map(|(id, _)| *id)
                    .collect();
                for id in done {
                    if let Some(e) = self.jobs.remove(&id) {
                        self.delete_files(e, false);
                    }
                    let _ = self.store.delete_job(id);
                    self.emit(Event::JobRemoved { id });
                }
                json!({ "ok": true })
            }
            Command::Edit { id, file_name, save_dir } => self.edit(id, file_name, save_dir),
            Command::Details { id } => {
                let Some(e) = self.jobs.get(&id) else {
                    return json!({ "ok": false, "error": "No such download" });
                };
                let segments = match &e.run {
                    Some(run) => run.transfer.rows(),
                    None => self.store.load_segments(id).unwrap_or_default(),
                };
                // An unknown end is u64::MAX; send the known total instead so the map stays drawable.
                let total = e.rec.job.total_size;
                let segments: Vec<Value> = segments
                    .iter()
                    .map(|s| {
                        let end = if s.end == u64::MAX { total.unwrap_or(s.cursor) } else { s.end };
                        json!({ "start": s.start, "cursor": s.cursor.min(end), "end": end })
                    })
                    .collect();
                json!({ "ok": true, "total": total, "segments": segments, "job": e.rec.job })
            }
            Command::Confirm { id, start } => {
                let Some(e) = self.jobs.get_mut(&id) else {
                    return json!({ "ok": false, "error": "No such download" });
                };
                e.rec.job.awaiting_confirmation = false;
                if !start {
                    return self.pause(id);
                }
                // Paused, or failed before the answer came: go (again).
                if matches!(e.rec.job.state, JobState::Paused | JobState::Failed) && e.run.is_none() {
                    return self.resume(id);
                }
                self.save(id);
                self.emit_job(id);
                json!({ "ok": true })
            }
            Command::SetJobSpeedLimit { id, limit } => {
                let Some(e) = self.jobs.get_mut(&id) else {
                    return json!({ "ok": false, "error": "No such download" });
                };
                e.rec.job.speed_limit = limit;
                if let Some(run) = &e.run {
                    run.transfer.job_limit.set_rate(limit);
                }
                // A torrent takes its limit when it starts, so it starts again.
                if e.rec.job.kind == JobKind::Torrent
                    && let Some(run) = &mut e.run
                    && !run.cancel.is_cancelled()
                {
                    run.requeue = true;
                    run.cancel.cancel();
                }
                self.save(id);
                self.emit_job(id);
                json!({ "ok": true })
            }
        }
    }

    fn add(&mut self, spec: AddSpec, from_browser: bool) -> Result<u64, String> {
        if let Some(hash) = spec.info_hash.clone() {
            return self.add_torrent(spec, &hash);
        }
        let url = spec.url.trim().to_string();
        let parsed = reqwest::Url::parse(&url).map_err(|_| format!("Not a valid address: {url}"))?;
        if !matches!(parsed.scheme(), "http" | "https") {
            return Err("Only http and https addresses can be downloaded".into());
        }
        let kind = match spec.media_kind {
            Some(MediaKind::Hls | MediaKind::Dash | MediaKind::Page) => JobKind::Video,
            _ => JobKind::Http,
        };
        let base = spec.save_dir.map(PathBuf::from).unwrap_or_else(|| self.download_dir());
        let (file_name, save_dir) = match kind {
            JobKind::Video => {
                let folder =
                    if spec.format_id.as_deref() == Some(video::MP3_FORMAT) { "Music" } else { "Video" };
                let dir = if self.settings.category_folders { base.join(folder) } else { base };
                (spec.title.as_deref().map(clean_title).unwrap_or_else(|| "Video".into()), dir)
            }
            JobKind::Http | JobKind::Torrent => {
                let name = spec
                    .file_name
                    .as_deref()
                    .map(naming::sanitize)
                    .or_else(|| naming::from_url(&url).map(|n| naming::sanitize(&n)))
                    .unwrap_or_else(|| "download".into());
                (name, base)
            }
        };

        let id = self.next_id;
        self.next_id += 1;
        let position = self.jobs.values().map(|e| e.rec.job.position).max().unwrap_or(0) + 1;
        let job = Job {
            id,
            kind,
            url,
            page_url: spec.referrer.clone(),
            title: spec.title.as_deref().map(clean_title),
            file_name,
            save_dir: save_dir.to_string_lossy().into_owned(),
            total_size: spec.size,
            // A download the user is asked about starts at once all the same: the question only
            // offers a new name or folder, which apply to the running download.
            state: if spec.start.unwrap_or(true) { JobState::Queued } else { JobState::Paused },
            awaiting_confirmation: spec.confirm,
            media_kind: spec.media_kind,
            format_id: spec.format_id,
            from_browser,
            created_at: now_ms(),
            position,
            ..Default::default()
        };
        let request = RequestContext {
            referrer: spec.referrer,
            cookies: spec.cookies,
            user_agent: spec.user_agent,
            mime: spec.mime,
            ..Default::default()
        };
        self.insert(JobRecord { job, request, ..Default::default() }, None)
    }

    /// Puts a new download in the list and starts it if there is room.
    fn insert(&mut self, rec: JobRecord, torrent: Option<TorrentMeta>) -> Result<u64, String> {
        let id = rec.job.id;
        self.store.save_job(&rec).map_err(|e| format!("Cannot save the download: {e}"))?;
        self.emit(Event::JobAdded { job: rec.job.clone() });
        self.jobs.insert(id, Entry::new(rec, torrent.map(Arc::new)));
        self.schedule();
        Ok(id)
    }

    fn add_torrent(&mut self, spec: AddSpec, hash: &str) -> Result<u64, String> {
        if self.jobs.values().any(|e| e.rec.job.info_hash.as_deref() == Some(hash)) {
            return Err("This torrent is already in the list".into());
        }
        let Some(meta) = self.torrents.load(hash, &spec.skipped_files) else {
            return Err("The torrent could not be read. Add it again.".into());
        };
        let count = meta.files.iter().filter(|f| f.selected).count();
        if count == 0 {
            return Err("Choose at least one file".into());
        }
        let name = spec.file_name.as_deref().map(str::trim).filter(|n| !n.is_empty()).map(naming::sanitize);
        let id = self.next_id;
        self.next_id += 1;
        let job = Job {
            id,
            kind: JobKind::Torrent,
            url: spec.url.trim().to_string(),
            page_url: spec.referrer,
            custom_name: name.is_some(),
            file_name: name.unwrap_or_else(|| meta.name.clone()),
            custom_dir: spec.save_dir.is_some(),
            save_dir: spec
                .save_dir
                .map(PathBuf::from)
                .unwrap_or_else(|| self.download_dir())
                .to_string_lossy()
                .into_owned(),
            total_size: Some(meta.size()),
            state: if spec.start.unwrap_or(true) { JobState::Queued } else { JobState::Paused },
            resumable: true,
            created_at: now_ms(),
            position: self.jobs.values().map(|e| e.rec.job.position).max().unwrap_or(0) + 1,
            info_hash: Some(meta.info_hash.clone()),
            file_count: count as u32,
            is_folder: meta.folder,
            ..Default::default()
        };
        let rec = JobRecord { job, skipped_files: spec.skipped_files, ..Default::default() };
        self.insert(rec, Some(meta))
    }

    // ----- sharing -----

    fn torrent_settings(&self) {
        // Downloading has to send something back; on a metered connection, as little as possible.
        let upload = if self.metered { 1 } else { self.settings.upload_limit };
        self.torrents.set_rates(self.settings.speed_limit, upload);
        self.torrents.set_open_port(self.settings.torrent_open_port);
    }

    fn set_sharing(&mut self, id: u64, on: bool) -> Value {
        let Some(e) = self.jobs.get_mut(&id).filter(|e| e.rec.job.kind == JobKind::Torrent) else {
            return json!({ "ok": false, "error": "No such torrent" });
        };
        if on && e.rec.job.state != JobState::Completed {
            return json!({ "ok": false, "error": "The torrent has not finished yet" });
        }
        e.rec.job.share = on;
        e.rec.job.error = None;
        self.save(id);
        self.emit_job(id);
        self.follow_sharing();
        json!({ "ok": true })
    }

    /// Starts and stops sharing until it is as the user, and the connection, want it.
    fn follow_sharing(&mut self) {
        if self.shutdown.is_some() {
            return;
        }
        let mut changed = Vec::new();
        for (id, e) in self.jobs.iter_mut() {
            let id = *id;
            if e.rec.job.kind != JobKind::Torrent || e.run.is_some() || e.rec.job.state != JobState::Completed
            {
                continue;
            }
            let want = e.rec.job.share && !self.metered && e.removing.is_none();
            let (torrents, tx) = (self.torrents.clone(), self.tx.clone());
            match e.share_state {
                ShareState::Off if want => {
                    let Some(job) = e.torrent_job() else {
                        e.rec.job.share = false;
                        e.rec.job.error =
                            Some("The saved torrent file is missing, so it cannot be shared".into());
                        changed.push(id);
                        continue;
                    };
                    e.share_state = ShareState::Changing;
                    e.last_uploaded = 0;
                    tokio::spawn(async move {
                        let result = torrents.share(job).await.map(|()| true);
                        let _ = tx.send(Msg::Shared { id, result });
                    });
                }
                ShareState::On if !want => {
                    e.share_state = ShareState::Changing;
                    e.rec.job.sharing = false;
                    e.rec.job.upload_speed = 0;
                    e.rec.job.connections = 0;
                    changed.push(id);
                    tokio::spawn(async move {
                        torrents.stop(id).await;
                        let _ = tx.send(Msg::Shared { id, result: Ok(false) });
                    });
                }
                _ => {}
            }
        }
        for id in changed {
            self.save(id);
            self.emit_job(id);
        }
    }

    fn shared(&mut self, id: u64, result: Result<bool, String>) {
        let Some(e) = self.jobs.get_mut(&id) else { return };
        match result {
            Ok(on) => {
                e.share_state = if on { ShareState::On } else { ShareState::Off };
                e.rec.job.sharing = on;
            }
            Err(error) => {
                e.share_state = ShareState::Off;
                e.rec.job.sharing = false;
                // Turned off meanwhile: nothing to report.
                if std::mem::take(&mut e.rec.job.share) {
                    e.rec.job.error = Some(error);
                }
            }
        }
        self.save(id);
        self.emit_job(id);
        self.follow_sharing();
    }

    /// Once a second: numbers for the list, and a look whether the files are still there.
    fn tick_sharing(&mut self) {
        self.torrents.tick();
        let look = self.ticks.is_multiple_of(20);
        let save = self.ticks.is_multiple_of(240);
        let mut changed = Vec::new();
        for (id, e) in
            self.jobs.iter_mut().filter(|(_, e)| e.share_state == ShareState::On && e.run.is_none())
        {
            let root = e.torrent_root();
            // A torrent can hold thousands of files; a look at its folder has to do for those.
            let here = !look
                || match &e.torrent {
                    Some(t) if t.files.len() <= 50 => t.is_complete_at(&root),
                    _ => root.exists(),
                };
            let now = self.torrents.sharing(*id);
            if !here || now.is_none() {
                e.rec.job.share = false;
                e.rec.job.error = Some(if here {
                    "Sharing stopped because of a problem with the torrent".into()
                } else {
                    "The file was moved or deleted, so sharing stopped".into()
                });
                changed.push(*id);
                continue;
            }
            let now = now.unwrap_or_default();
            let before = (e.rec.job.uploaded, e.rec.job.upload_speed, e.rec.job.connections);
            e.count_uploaded(now.uploaded);
            e.rec.job.upload_speed = now.upload_speed;
            e.rec.job.connections = now.peers;
            if before != (e.rec.job.uploaded, now.upload_speed, now.peers) {
                changed.push(*id);
            }
        }
        for id in changed {
            if save {
                self.save(id);
            }
            self.emit_job(id);
        }
        self.follow_sharing();
    }

    /// Deletes what a removed download leaves behind, and the finished file when asked.
    fn delete_files(&self, e: Entry, delete_file: bool) {
        let Some(hash) = e.rec.job.info_hash.clone() else {
            delete_files(&e.rec, delete_file);
            return;
        };
        let started = e.rec.request.name_decided;
        let partial = e.rec.job.state != JobState::Completed && !e.rec.had_files;
        let (id, root, meta, torrents) = (e.rec.job.id, e.torrent_root(), e.torrent, self.torrents.clone());
        tokio::spawn(async move {
            torrents.forget(id, &hash).await;
            if started
                && (partial || delete_file)
                && let Some(meta) = meta
            {
                let _ = tokio::task::spawn_blocking(move || meta.delete_at(&root)).await;
            }
        });
    }

    fn browser(&mut self, items: Vec<DownloadRequest>) -> Result<(), String> {
        if items.is_empty() {
            return Err("Nothing to download".into());
        }
        // A link clicked again after "Refresh address" gives the waiting download its new address.
        if let Some((id, at)) = self.awaiting_refresh.take()
            && at.elapsed() < REFRESH_WINDOW
            && items.len() == 1
            && let Some(e) = self.jobs.get_mut(&id)
        {
            let item = &items[0];
            e.rec.job.url = item.url.clone();
            e.rec.job.link_expired = false;
            e.rec.job.error = None;
            e.rec.request.cookies = item.cookies.clone().filter(|s| !s.is_empty());
            e.rec.request.user_agent = item.user_agent.clone().filter(|s| !s.is_empty());
            if let Some(r) = item.referrer.clone().filter(|s| !s.is_empty()) {
                e.rec.request.referrer = Some(r);
            }
            if e.run.is_none() && !matches!(e.rec.job.state, JobState::Completed) {
                e.rec.job.state = JobState::Queued;
            }
            self.save(id);
            self.emit_job(id);
            self.schedule();
            return Ok(());
        }
        // A torrent file is only the start of the download, so the app asks about what it holds.
        if let [item] = items.as_slice()
            && torrent::is_torrent(&item.url, &item.filename, item.mime.as_deref())
        {
            let AddSpec { url, file_name, referrer, cookies, user_agent, .. } = AddSpec::from(item.clone());
            let request = RequestContext { referrer, cookies, user_agent, ..Default::default() };
            let offer = self.torrents.offer(url.clone(), request);
            self.emit(Event::TorrentOffered { offer, url, name: file_name.unwrap_or_default() });
            return Ok(());
        }
        // One download at a time gets the new-download window; "Download all links" does not.
        let confirm = self.settings.confirm_browser_downloads && items.len() == 1;
        let mut first_error = None;
        for item in items {
            let spec = AddSpec { confirm, ..AddSpec::from(item) };
            if let Err(e) = self.add(spec, true) {
                first_error.get_or_insert(e);
            }
        }
        match first_error {
            Some(e) if self.jobs.is_empty() => Err(e),
            _ => Ok(()),
        }
    }

    fn edit(&mut self, id: u64, file_name: Option<String>, save_dir: Option<String>) -> Value {
        let Some(e) = self.jobs.get_mut(&id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        if e.rec.job.state == JobState::Completed {
            // Small files often finish before the new-download window is answered: the finished
            // file moves to the chosen name and folder.
            let result = self.torrents.relocate(id, || {
                move_finished(&mut e.rec, file_name, save_dir)?;
                Ok(e.torrent_root())
            });
            self.save(id);
            self.emit_job(id);
            return match result {
                Ok(()) => json!({ "ok": true }),
                Err(error) => json!({ "ok": false, "error": error }),
            };
        }
        if e.run.is_some() {
            // No stop and restart: the choice waits for the end of the run (see `finished`), and
            // the list shows the new name right away. A later choice adds to an earlier one.
            let clean = |v: Option<String>| v.map(|v| v.trim().to_string()).filter(|v| !v.is_empty());
            let (file_name, save_dir) = (clean(file_name), clean(save_dir));
            let (old_name, old_dir) = e.pending_edit.take().unwrap_or_default();
            if let Some(name) = &file_name {
                e.rec.job.file_name = naming::sanitize(name);
            }
            e.pending_edit = Some((file_name.or(old_name), save_dir.or(old_dir)));
            self.save(id);
            self.emit_job(id);
            return json!({ "ok": true });
        }
        let result = apply_edit(&mut e.rec, file_name, save_dir);
        self.save(id);
        self.emit_job(id);
        match result {
            Ok(()) => json!({ "ok": true }),
            Err(error) => json!({ "ok": false, "error": error }),
        }
    }

    fn redownload(&mut self, id: u64) -> Value {
        let Some(e) = self.jobs.get_mut(&id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        if e.run.is_some() {
            return json!({ "ok": false, "error": "The download is still running" });
        }
        if e.rec.job.kind == JobKind::Torrent {
            // The files are checked where they are, and what is missing or damaged is fetched again.
            if e.share_state != ShareState::Off {
                return json!({ "ok": false, "error": "Stop sharing this torrent first" });
            }
            if let Some(path) = e.rec.job.file_path.take().map(PathBuf::from)
                && let (Some(dir), Some(name)) = (path.parent(), path.file_name())
            {
                e.rec.job.save_dir = dir.to_string_lossy().into_owned();
                e.rec.job.file_name = name.to_string_lossy().into_owned();
            }
            self.torrents.recheck(e.rec.job.info_hash.as_deref().unwrap_or_default());
            e.rec.job.finished_at = None;
            e.rec.job.downloaded = 0;
            e.rec.job.share = false;
            e.rec.had_files = true;
            return self.resume_from_start(id);
        }
        // A partial file from a failed attempt is of no use to a fresh start.
        if e.rec.job.state != JobState::Completed {
            delete_files(&e.rec, false);
        }
        let job = &mut e.rec.job;
        if job.state == JobState::Completed {
            job.replaces = job.file_path.clone();
            // The earlier copy sits at the name; the new one fetches beside it, in the same folder.
            if let Some(dir) = job.file_path.as_deref().and_then(|p| std::path::Path::new(p).parent()) {
                job.save_dir = dir.to_string_lossy().into_owned();
                job.custom_dir = true;
            }
            job.custom_name = true;
        }
        job.file_path = None;
        job.finished_at = None;
        job.downloaded = 0;
        job.error = None;
        job.link_expired = false;
        job.state = JobState::Queued;
        e.rec.request.name_decided = false;
        e.rec.request.etag = None;
        e.rec.request.last_modified = None;
        let _ = self.store.save_segments(id, &[]);
        self.save(id);
        self.emit_job(id);
        self.schedule();
        json!({ "ok": true })
    }

    fn resume_from_start(&mut self, id: u64) -> Value {
        if let Some(e) = self.jobs.get_mut(&id) {
            e.rec.job.state = JobState::Paused;
        }
        self.resume(id)
    }

    fn pause(&mut self, id: u64) -> Value {
        let Some(e) = self.jobs.get_mut(&id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        if e.rec.job.state.is_finished() {
            return json!({ "ok": true });
        }
        if let Some(run) = &mut e.run {
            run.requeue = false;
            run.cancel.cancel();
        }
        e.rec.job.state = JobState::Paused;
        e.rec.job.speed = 0;
        self.save(id);
        self.emit_job(id);
        json!({ "ok": true })
    }

    fn resume(&mut self, id: u64) -> Value {
        let Some(e) = self.jobs.get_mut(&id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        if e.rec.job.state == JobState::Completed {
            return json!({ "ok": true });
        }
        if let Some(run) = &mut e.run {
            if !run.cancel.is_cancelled() {
                return json!({ "ok": true }); // already running
            }
            run.requeue = true;
        }
        e.rec.job.state = JobState::Queued;
        e.rec.job.error = None;
        self.save(id);
        self.emit_job(id);
        self.schedule();
        json!({ "ok": true })
    }

    fn remove(&mut self, id: u64, delete_file: bool) -> Value {
        let Some(e) = self.jobs.get_mut(&id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        if let Some(run) = &e.run {
            run.cancel.cancel();
            e.removing = Some(delete_file);
            self.emit(Event::JobRemoved { id });
            return json!({ "ok": true });
        }
        if let Some(e) = self.jobs.remove(&id) {
            self.delete_files(e, delete_file);
        }
        let _ = self.store.delete_job(id);
        self.emit(Event::JobRemoved { id });
        self.schedule();
        json!({ "ok": true })
    }

    fn move_job(&mut self, id: u64, delta: i64) -> Value {
        let mut order: Vec<u64> =
            self.jobs.iter().filter(|(_, e)| e.removing.is_none()).map(|(id, _)| *id).collect();
        order.sort_by_key(|id| self.jobs[id].rec.job.position);
        let Some(from) = order.iter().position(|x| *x == id) else {
            return json!({ "ok": false, "error": "No such download" });
        };
        let to = (from as i64 + delta).clamp(0, order.len() as i64 - 1) as usize;
        let moved = order.remove(from);
        order.insert(to, moved);
        for (i, job_id) in order.iter().enumerate() {
            let e = self.jobs.get_mut(job_id).expect("listed job exists");
            if e.rec.job.position != i as i64 + 1 {
                e.rec.job.position = i as i64 + 1;
                self.save(*job_id);
                self.emit_job(*job_id);
            }
        }
        json!({ "ok": true })
    }

    /// Starts queued jobs while there are free slots and the schedule allows it.
    fn schedule(&mut self) {
        if self.shutdown.is_none() && self.settings.schedule.is_open(minute_of_day()) {
            let running = self.jobs.values().filter(|e| e.run.is_some()).count();
            let free = self.settings.max_parallel.saturating_sub(running);
            let mut queued: Vec<(i64, u64)> = self
                .jobs
                .values()
                .filter(|e| e.rec.job.state == JobState::Queued && e.run.is_none() && e.removing.is_none())
                .map(|e| (e.rec.job.position, e.rec.job.id))
                .collect();
            queued.sort();
            for (_, id) in queued.into_iter().take(free) {
                self.start(id);
            }
        }
        let active = self.jobs.values().filter(|e| e.run.is_some()).count();
        if active != self.last_active {
            self.last_active = active;
            self.emit(Event::Activity { active });
        }
    }

    fn start(&mut self, id: u64) {
        let segments = self.store.load_segments(id).unwrap_or_default();
        let tools_dir = self.config.tools_dir.clone();
        let connections = self.settings.connections;
        let category_folders = self.settings.category_folders;
        let env = self.env.clone();
        let tx = self.tx.clone();
        let run_id = self.next_run;
        self.next_run += 1;

        let Some(e) = self.jobs.get_mut(&id) else { return };
        if let Some(meta) = e.torrent.clone()
            && !e.rec.request.name_decided
        {
            let job = &mut e.rec.job;
            let mut dir = PathBuf::from(&job.save_dir);
            if category_folders && !job.custom_dir {
                dir = dir.join(naming::category(meta.main_file()));
            }
            let root = torrent::place(&meta, &dir, &job.file_name);
            e.rec.had_files = meta.is_complete_at(&root);
            job.file_name = root.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
            job.save_dir = dir.to_string_lossy().into_owned();
            e.rec.request.name_decided = true;
        }
        let torrent_job = e.torrent_job();
        e.last_uploaded = 0;
        let job = &mut e.rec.job;
        job.state = JobState::Connecting;
        job.error = None;
        job.link_expired = false;
        job.connections = 0;
        job.speed = 0;

        let transfer = Transfer::with_segments(&segments);
        transfer.job_limit.set_rate(job.speed_limit);
        let cancel = CancellationToken::new();
        match job.kind {
            JobKind::Http => {
                let http = HttpJob {
                    url: job.url.clone(),
                    request: e.rec.request.clone(),
                    file_name: job.file_name.clone(),
                    save_dir: PathBuf::from(&job.save_dir),
                    category_folders: category_folders && !e.rec.request.name_decided && !job.custom_dir,
                    fixed_name: job.custom_name,
                    total: job.total_size,
                    resumable: job.resumable,
                    segments,
                    connections,
                };
                let (t, c) = (transfer.clone(), cancel.clone());
                tokio::spawn(async move {
                    let outcome = engine::run(http, env, t, c).await;
                    let _ = tx.send(Msg::Finished { id, run_id, outcome });
                });
            }
            JobKind::Torrent => {
                let (t, c, torrents) = (transfer.clone(), cancel.clone(), self.torrents.clone());
                tokio::spawn(async move {
                    let outcome = match torrent_job {
                        Some(job) => torrents.run(job, t, c).await,
                        None => Outcome::Failed {
                            error: "The saved torrent file is missing. Add the torrent again.".into(),
                            link_expired: false,
                        },
                    };
                    let _ = tx.send(Msg::Finished { id, run_id, outcome });
                });
            }
            JobKind::Video => {
                let v = video::VideoJob {
                    url: job.url.clone(),
                    request: e.rec.request.clone(),
                    media_kind: job.media_kind,
                    format_id: job.format_id.clone(),
                    save_dir: PathBuf::from(&job.save_dir),
                    tools_dir,
                    speed_limit: job.speed_limit.max(self.settings.speed_limit),
                    file_name: job.custom_name.then(|| job.file_name.clone()),
                };
                let (t, c) = (transfer.clone(), cancel.clone());
                tokio::spawn(async move {
                    let outcome = video::run(v, t, c).await;
                    let _ = tx.send(Msg::Finished { id, run_id, outcome });
                });
            }
        }
        e.last_bytes = e.rec.job.downloaded;
        e.last_at = Instant::now();
        e.run = Some(Running { run_id, cancel, transfer, requeue: false });
        self.had_work = true;
        self.save(id);
        self.emit_job(id);
    }

    fn tick(&mut self) {
        self.ticks += 1;
        let persist = self.ticks.is_multiple_of(4);
        let now = Instant::now();

        // Outside the schedule window running downloads go back to the queue.
        if !self.settings.schedule.is_open(minute_of_day()) {
            for e in self.jobs.values_mut() {
                if let Some(run) = &mut e.run
                    && !run.cancel.is_cancelled()
                {
                    run.requeue = true;
                    run.cancel.cancel();
                    e.rec.job.state = JobState::Queued;
                }
            }
        }

        let mut updated = Vec::new();
        for (id, e) in self.jobs.iter_mut() {
            let Some(run) = &e.run else { continue };
            let t = &run.transfer;
            let job = &mut e.rec.job;
            if let Some(s) = t.settled() {
                // A name chosen while running stays on show until it is applied.
                if e.pending_edit.is_none() {
                    job.file_name = s.file_name;
                    job.save_dir = s.save_dir.to_string_lossy().into_owned();
                }
                job.total_size = s.total;
                job.resumable = s.resumable;
                e.rec.request = s.request;
            }
            let downloaded = t.downloaded();
            let uploaded = t.uploaded.load(Ordering::Relaxed);
            if job.kind == JobKind::Video {
                // yt-dlp knows one stream at a time; keep the menu's size until it says more.
                let total = t.external_total.load(Ordering::Relaxed);
                if total > job.total_size.unwrap_or(0) {
                    job.total_size = Some(total);
                }
            }
            let dt = now.duration_since(e.last_at).as_secs_f64();
            if dt >= 0.2 {
                let instant = downloaded.saturating_sub(e.last_bytes) as f64 / dt;
                job.speed = if job.speed == 0 {
                    instant as u64
                } else {
                    (0.75 * job.speed as f64 + 0.25 * instant) as u64
                };
                e.last_bytes = downloaded;
                e.last_at = now;
            }
            if job.kind == JobKind::Torrent {
                // Pieces are counted when complete, which would make the speed jump.
                job.speed = t.rate.load(Ordering::Relaxed);
                job.upload_speed = t.upload_rate.load(Ordering::Relaxed);
            }
            job.downloaded = downloaded;
            job.connections = t.active.load(Ordering::Relaxed);
            if !run.cancel.is_cancelled() {
                if t.finishing.load(Ordering::Relaxed) {
                    job.state = JobState::Finishing;
                } else if job.connections > 0 {
                    job.state = JobState::Downloading;
                } else if job.state == JobState::Downloading {
                    job.state = JobState::WaitingToRetry;
                }
            }
            if persist && job.kind == JobKind::Http {
                let _ = self.store.save_segments(*id, &t.rows());
            }
            e.count_uploaded(uploaded);
            updated.push(*id);
        }
        for id in updated {
            if persist {
                self.save(id);
            }
            self.emit_job(id);
        }
        if persist {
            self.tick_sharing();
        }
        self.schedule();
    }

    fn finished(&mut self, id: u64, run_id: u64, outcome: Outcome) {
        let Some(e) = self.jobs.get_mut(&id) else { return };
        if e.run.as_ref().map(|r| r.run_id) != Some(run_id) {
            return;
        }
        let run = e.run.take().expect("checked above");
        if let Some(s) = run.transfer.settled() {
            e.rec.job.file_name = s.file_name;
            e.rec.job.save_dir = s.save_dir.to_string_lossy().into_owned();
            e.rec.job.total_size = s.total;
            e.rec.job.resumable = s.resumable;
            e.rec.request = s.request;
        }
        e.rec.job.downloaded = run.transfer.downloaded();
        e.rec.job.speed = 0;
        e.rec.job.connections = 0;
        e.rec.job.upload_speed = 0;
        e.count_uploaded(run.transfer.uploaded.load(Ordering::Relaxed));

        if let Some(delete_file) = e.removing {
            let e = self.jobs.remove(&id).expect("present");
            self.delete_files(e, delete_file);
            let _ = self.store.delete_job(id);
            self.schedule();
            self.check_queue_finished();
            return;
        }

        let rows = run.transfer.rows();
        match outcome {
            Outcome::Completed { path } => {
                let size = match &e.torrent {
                    Some(torrent) => Some(torrent.size()),
                    None => std::fs::metadata(&path).map(|m| m.len()).ok(),
                };
                let job = &mut e.rec.job;
                job.state = JobState::Completed;
                job.file_name =
                    path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
                if let Some(dir) = path.parent() {
                    job.save_dir = dir.to_string_lossy().into_owned();
                }
                job.file_path = Some(path.to_string_lossy().into_owned());
                job.finished_at = Some(now_ms());
                if let Some(old) = job.replaces.take().map(PathBuf::from)
                    && old != path
                {
                    // Replace the earlier copy, keeping its name; if that fails, both stay.
                    if (std::fs::remove_file(&old).is_ok() || !old.exists())
                        && std::fs::rename(&path, &old).is_ok()
                    {
                        job.file_path = Some(old.to_string_lossy().into_owned());
                        if let Some(name) = old.file_name() {
                            job.file_name = name.to_string_lossy().into_owned();
                        }
                    }
                }
                if let Some(size) = size {
                    job.downloaded = size;
                    job.total_size = Some(size);
                }
                let _ = self.store.save_segments(id, &[]);
                if let Some((file_name, save_dir)) = e.pending_edit.take()
                    && let Err(error) = self.torrents.relocate(id, || {
                        move_finished(&mut e.rec, file_name, save_dir)?;
                        Ok(e.torrent_root())
                    })
                {
                    // The file is complete where it is; say why it did not move.
                    e.rec.job.error = Some(error);
                }
                if e.rec.job.kind == JobKind::Torrent {
                    // It is still connected; `follow_sharing` lets go of it when it should not be.
                    e.share_state = ShareState::On;
                    e.rec.job.share = self.settings.share_torrents;
                    e.rec.job.sharing = e.rec.job.share && !self.metered;
                }
            }
            Outcome::Cancelled => {
                e.rec.job.state = if run.requeue { JobState::Queued } else { JobState::Paused };
                if e.rec.job.kind == JobKind::Http {
                    let _ = self.store.save_segments(id, &rows);
                }
                if let Some((file_name, save_dir)) = e.pending_edit.take()
                    && let Err(error) = apply_edit(&mut e.rec, file_name, save_dir)
                {
                    e.rec.job.state = JobState::Failed;
                    e.rec.job.error = Some(error);
                }
            }
            Outcome::Failed { error, link_expired } => {
                if let Some((file_name, save_dir)) = e.pending_edit.take() {
                    let _ = apply_edit(&mut e.rec, file_name, save_dir);
                }
                e.rec.job.state = JobState::Failed;
                e.rec.job.error = Some(error);
                e.rec.job.link_expired = link_expired;
                if e.rec.job.kind == JobKind::Http {
                    let _ = self.store.save_segments(id, &rows);
                }
            }
        }
        self.save(id);
        self.emit_job(id);
        self.follow_sharing();
        self.schedule();
        self.check_queue_finished();
    }

    fn check_queue_finished(&mut self) {
        if self.shutdown.is_some() || !self.had_work {
            return;
        }
        let busy = self.jobs.values().any(|e| e.run.is_some() || e.rec.job.state == JobState::Queued);
        if !busy {
            self.had_work = false;
            if self.settings.when_done != WhenDone::Nothing {
                self.emit(Event::QueueFinished { when_done: self.settings.when_done });
            }
        }
    }
}

/// A browser tab title without the unread count YouTube and others put in front ("(309) ") or
/// the site name at the end (" - YouTube").
fn clean_title(title: &str) -> String {
    let mut t = title.trim();
    if let Some(rest) = t.strip_prefix('(')
        && let Some((count, after)) = rest.split_once(") ")
        && !count.is_empty()
        && count.chars().all(|c| c.is_ascii_digit() || c == '+')
    {
        t = after;
    }
    for site in [" - YouTube", " | YouTube", " - Vimeo", " on Vimeo", " | TikTok", " - Twitch"] {
        if let Some(rest) = t.strip_suffix(site) {
            t = rest;
        }
    }
    t.trim().to_string()
}

/// Gives a download a new name or folder. When it has started, its `.part` file moves along, so it
/// goes on from where it was.
fn apply_edit(
    rec: &mut JobRecord,
    file_name: Option<String>,
    save_dir: Option<String>,
) -> Result<(), String> {
    let job = &mut rec.job;
    let name = file_name.as_deref().map(str::trim).filter(|n| !n.is_empty()).map(naming::sanitize);
    let dir = save_dir.as_deref().map(str::trim).filter(|d| !d.is_empty()).map(String::from);
    if name.is_none() && dir.is_none() {
        return Ok(());
    }
    let new_name = name.clone().unwrap_or_else(|| job.file_name.clone());
    let new_dir = dir.clone().unwrap_or_else(|| job.save_dir.clone());
    if rec.request.name_decided && job.kind == JobKind::Http {
        let from = engine::part_file(std::path::Path::new(&job.save_dir), &job.file_name);
        let to_dir = PathBuf::from(&new_dir);
        if to_dir.join(&new_name) == std::path::Path::new(&job.save_dir).join(&job.file_name) {
            return Ok(());
        }
        std::fs::create_dir_all(&to_dir).map_err(|e| format!("Cannot create folder {new_dir}: {e}"))?;
        let final_path = naming::unique_path(&to_dir, &new_name);
        let to = naming::part_path(&final_path);
        if from != to && from.exists() {
            move_file(&from, &to)
                .map_err(|e| format!("Cannot move the download to {}: {e}", to.display()))?;
        }
        job.file_name = final_path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or(new_name);
    } else if rec.request.name_decided && job.kind == JobKind::Torrent {
        let from = PathBuf::from(&job.save_dir).join(&job.file_name);
        let to_dir = PathBuf::from(&new_dir);
        if to_dir.join(&new_name) == from {
            return Ok(());
        }
        std::fs::create_dir_all(&to_dir).map_err(|e| format!("Cannot create folder {new_dir}: {e}"))?;
        let to = naming::unique_path(&to_dir, &new_name);
        if from.exists() {
            move_file(&from, &to)
                .map_err(|e| format!("Cannot move the download to {}: {e}", to.display()))?;
        }
        job.file_name = to.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or(new_name);
    } else {
        job.file_name = new_name;
    }
    job.save_dir = new_dir;
    job.custom_name |= name.is_some();
    job.custom_dir |= dir.is_some();
    Ok(())
}

/// Gives a finished download a new name or folder, moving its file.
fn move_finished(
    rec: &mut JobRecord,
    file_name: Option<String>,
    save_dir: Option<String>,
) -> Result<(), String> {
    let job = &mut rec.job;
    let name = file_name.as_deref().map(str::trim).filter(|n| !n.is_empty()).map(naming::sanitize);
    let dir = save_dir.as_deref().map(str::trim).filter(|d| !d.is_empty()).map(String::from);
    if name.is_none() && dir.is_none() {
        return Ok(());
    }
    let Some(from) = job.file_path.clone().map(PathBuf::from) else {
        return Err("The finished file is not known".into());
    };
    let new_name = name.unwrap_or_else(|| job.file_name.clone());
    let new_dir = PathBuf::from(dir.unwrap_or_else(|| job.save_dir.clone()));
    if new_dir.join(&new_name) == from {
        return Ok(());
    }
    std::fs::create_dir_all(&new_dir)
        .map_err(|e| format!("Cannot create folder {}: {e}", new_dir.display()))?;
    let to = naming::unique_path(&new_dir, &new_name);
    move_file(&from, &to).map_err(|e| format!("Cannot move the file to {}: {e}", to.display()))?;
    job.file_name = to.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or(new_name);
    job.save_dir = new_dir.to_string_lossy().into_owned();
    job.file_path = Some(to.to_string_lossy().into_owned());
    job.custom_name = true;
    job.custom_dir = true;
    Ok(())
}

/// Renames, or copies and deletes when the folder is on another drive.
fn move_file(from: &std::path::Path, to: &std::path::Path) -> std::io::Result<()> {
    let Err(e) = std::fs::rename(from, to) else { return Ok(()) };
    if !from.is_dir() {
        std::fs::copy(from, to)?;
        return std::fs::remove_file(from);
    }
    // A folder that something still uses must stay whole; copying is for another drive only.
    if e.kind() != std::io::ErrorKind::CrossesDevices {
        return Err(e);
    }
    copy_folder(from, to)?;
    std::fs::remove_dir_all(from)
}

fn copy_folder(from: &std::path::Path, to: &std::path::Path) -> std::io::Result<()> {
    std::fs::create_dir_all(to)?;
    for entry in std::fs::read_dir(from)? {
        let entry = entry?;
        let target = to.join(entry.file_name());
        if entry.file_type()?.is_dir() {
            copy_folder(&entry.path(), &target)?;
        } else {
            std::fs::copy(entry.path(), target)?;
        }
    }
    Ok(())
}

/// Removes the `.part` file, and the finished file when asked.
fn delete_files(rec: &JobRecord, delete_file: bool) {
    let job = &rec.job;
    if rec.request.name_decided {
        let _ = std::fs::remove_file(engine::part_file(std::path::Path::new(&job.save_dir), &job.file_name));
    }
    if delete_file && let Some(path) = &job.file_path {
        let _ = std::fs::remove_file(path);
    }
}

#[cfg(test)]
mod tests {
    use super::clean_title;

    #[test]
    fn tab_titles_lose_counts_and_site_names() {
        assert_eq!(clean_title("(309) Welcome to the Studio - YouTube"), "Welcome to the Studio");
        assert_eq!(clean_title("(99+) Clip | TikTok"), "Clip");
        assert_eq!(clean_title("(Live) Concert"), "(Live) Concert");
        assert_eq!(clean_title("Plain title"), "Plain title");
    }
}
