//! Torrents: reading what a torrent holds, downloading it, and sharing it afterwards.
//!
//! librqbit does the protocol. This module decides when its session runs (from the first torrent
//! that needs it until a while after the last), where files go (see [`Files`]), and keeps which
//! pieces are here between runs. The manager treats a torrent's download like any other run;
//! sharing is not a run, so it holds no slot and never keeps "when done" or the computer waiting.

use std::collections::{HashMap, HashSet};
use std::fs::File;
use std::io;
use std::net::{Ipv4Addr, Ipv6Addr};
use std::path::{Component, Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use librqbit::api::TorrentIdOrHash;
use librqbit::limits::LimitsConfig;
use librqbit::storage::filesystem::FilesystemStorageFactory;
use librqbit::storage::{BoxStorageFactory, StorageFactory, StorageFactoryExt, TorrentStorage};
use librqbit::{
    AddTorrent, AddTorrentOptions, AddTorrentResponse, Api, DhtSessionConfig, ListenerOptions,
    ManagedTorrent, ManagedTorrentShared, ManagedTorrentState, Session, SessionOptions,
    SessionPersistenceConfig, TorrentMetadata,
};
use serde::{Deserialize, Serialize};
use std::num::NonZeroU32;
use tokio_util::sync::CancellationToken;

use crate::engine::{Outcome, Transfer};
use crate::job::RequestContext;
use crate::limiter::RateLimiter;
use crate::{fileio, lock, naming};

/// Extension of the app's own copy of a `.torrent` file; the library deletes its copy, `.torrent`.
const KEPT: &str = "source";
/// How long a magnet link may look for someone who has the file list.
const MAGNET_WAIT: Duration = Duration::from_secs(120);
/// A `.torrent` file larger than this is something else.
const MAX_TORRENT_FILE: usize = 32 * 1024 * 1024;
/// The library passes data on in pieces of this size, which a speed limit must let through.
const MIN_RATE: u64 = 16 * 1024;
/// The session closes its ports this long after the last torrent stopped.
const IDLE_CLOSE: Duration = Duration::from_secs(60);
/// A file that has not been read for this long is closed, so its folder can be moved or renamed.
const CLOSE_FILE_AFTER: Duration = Duration::from_secs(3);

/// One file inside a torrent.
#[derive(Debug, Clone, PartialEq, Eq, Default, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", default)]
pub struct TorrentFile {
    /// Its place in the torrent, which counts padding too.
    pub index: usize,
    /// Path inside the torrent's folder, made safe for Windows.
    pub path: String,
    pub size: u64,
    pub selected: bool,
}

/// What a torrent holds, stored with its download.
#[derive(Debug, Clone, PartialEq, Eq, Default, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", default)]
pub struct TorrentMeta {
    pub info_hash: String,
    /// The file's name, or the folder's when there are several files.
    pub name: String,
    /// Several files in a folder, rather than one file.
    pub folder: bool,
    pub files: Vec<TorrentFile>,
}

impl TorrentMeta {
    /// Reads a `.torrent` file.
    pub fn parse(bytes: &[u8]) -> Result<Self, String> {
        let torrent = librqbit::torrent_from_bytes(bytes).map_err(|_| {
            "This is not a torrent file, or it uses a format that is not supported".to_string()
        })?;
        let info_hash = torrent.info_hash.as_string();
        let info = torrent.info.data.validate().map_err(|e| format!("This torrent cannot be used: {e}"))?;
        let mut used = HashSet::new();
        let mut files = Vec::new();
        let mut count = 0;
        for (index, f) in info.iter_file_details().enumerate() {
            count += 1;
            if f.attrs().padding {
                continue;
            }
            let path = safe_path(&f.filename.to_vec(), &mut used);
            files.push(TorrentFile { index, path, size: f.len, selected: true });
        }
        if files.is_empty() {
            return Err("This torrent has no files".into());
        }
        let folder = count > 1;
        let name = info.name().map(|n| naming::sanitize(&n)).filter(|n| !n.is_empty());
        let name = name.unwrap_or_else(|| if folder { "Torrent".into() } else { files[0].path.clone() });
        Ok(Self { info_hash, name, folder, files })
    }

    /// Bytes in the chosen files.
    pub fn size(&self) -> u64 {
        self.files.iter().filter(|f| f.selected).map(|f| f.size).sum()
    }

    /// The largest chosen file, which decides the category folder.
    pub fn main_file(&self) -> &str {
        if !self.folder {
            return &self.name;
        }
        self.files.iter().filter(|f| f.selected).max_by_key(|f| f.size).map_or("", |f| &f.path)
    }

    fn chosen(&self) -> Vec<usize> {
        self.files.iter().filter(|f| f.selected).map(|f| f.index).collect()
    }

    /// The chosen files on disk, given where the torrent was saved.
    fn paths<'a>(&'a self, root: &'a Path) -> impl Iterator<Item = (PathBuf, u64)> + 'a {
        self.files
            .iter()
            .filter(|f| f.selected)
            .map(move |f| (if self.folder { root.join(&f.path) } else { root.to_path_buf() }, f.size))
    }

    /// Whether the chosen files are all where they were saved, at their full size.
    pub fn is_complete_at(&self, root: &Path) -> bool {
        self.paths(root)
            .all(|(path, size)| std::fs::metadata(path).is_ok_and(|m| m.is_file() && m.len() == size))
    }

    /// Deletes this torrent's own files, then the folders that leaves empty; anything else that
    /// was put in the folder stays.
    pub fn delete_at(&self, root: &Path) {
        for (path, _) in self.paths(root) {
            let _ = std::fs::remove_file(&path);
            if !self.folder {
                continue;
            }
            for dir in path.ancestors().skip(1).take_while(|d| d.starts_with(root)) {
                if std::fs::remove_dir(dir).is_err() {
                    break;
                }
            }
        }
    }
}

/// A path from a torrent as a relative Windows path: no reserved names or characters, and no two
/// files that differ only in case.
fn safe_path(parts: &[String], used: &mut HashSet<String>) -> String {
    let mut path = PathBuf::new();
    for part in parts {
        let part = naming::sanitize(part);
        // `sanitize` leaves plain names; make sure of it, as this comes from a stranger.
        if matches!(Path::new(&part).components().next(), Some(Component::Normal(_))) {
            path.push(part);
        }
    }
    if path.as_os_str().is_empty() {
        path.push("file");
    }
    let wanted = path.to_string_lossy().into_owned();
    let mut result = wanted.clone();
    let mut n = 1;
    while !used.insert(result.to_lowercase()) {
        let name = path.file_name().unwrap_or_default().to_string_lossy();
        let name = match naming::split_ext(&name) {
            (stem, Some(ext)) => format!("{stem} ({n}).{ext}"),
            (stem, None) => format!("{stem} ({n})"),
        };
        result = path.with_file_name(name).to_string_lossy().into_owned();
        n += 1;
    }
    result
}

/// Where a new torrent is saved: under its name, or a numbered one when that is taken. Files that
/// are already there in full are used instead, so a torrent removed from the list can be shared again.
pub fn place(meta: &TorrentMeta, dir: &Path, name: &str) -> PathBuf {
    let first = dir.join(name);
    if meta.is_complete_at(&first) {
        return first;
    }
    if !meta.folder {
        return naming::unique_path(dir, name);
    }
    // Not `unique_path`: a folder has no extension, whatever dots are in its name.
    std::iter::once(first)
        .chain((1..).map(|n| dir.join(format!("{name} ({n})"))))
        .find(|p| !p.exists())
        .expect("some number is free")
}

/// Whether a browser download or a pasted address is a `.torrent` file.
pub fn is_torrent(url: &str, file_name: &str, mime: Option<&str>) -> bool {
    let ends = |s: &str| s.to_ascii_lowercase().ends_with(".torrent");
    ends(file_name)
        || mime.is_some_and(|m| m.to_ascii_lowercase().starts_with("application/x-bittorrent"))
        || reqwest::Url::parse(url).is_ok_and(|u| ends(u.path()))
}

/// What the manager needs to start or resume a torrent.
pub struct TorrentJob {
    pub id: u64,
    pub meta: TorrentMeta,
    /// The file, or the folder, it is saved as.
    pub root: PathBuf,
    /// Bytes already here, shown until the check of the files is done.
    pub downloaded: u64,
    /// Bytes per second; 0 means no limit.
    pub speed_limit: u64,
}

/// What the list shows for a torrent that is being shared.
#[derive(Debug, Clone, Copy, Default)]
pub struct Sharing {
    /// Bytes sent since sharing (or the download before it) started.
    pub uploaded: u64,
    pub upload_speed: u64,
    pub peers: u32,
}

struct Live {
    hash: librqbit::dht::Id20,
    handle: Arc<ManagedTorrent>,
    files: Arc<Files>,
}

struct Open {
    session: Arc<Session>,
    /// Asks the router to open the port, while the setting is on.
    port: Option<CancellationToken>,
}

#[derive(Clone, Copy)]
struct Rates {
    download: u64,
    upload: u64,
    open_port: bool,
}

pub struct Torrents {
    dir: PathBuf,
    client: reqwest::Client,
    limit: Arc<RateLimiter>,
    local: bool,
    /// Held while torrents are added and removed, so the session is not closed under them.
    session: tokio::sync::Mutex<Option<Open>>,
    live: Mutex<HashMap<u64, Live>>,
    rates: Mutex<Rates>,
    idle_since: Mutex<Option<Instant>>,
    /// `.torrent` downloads from the browser that wait for the app to ask about them.
    offers: Mutex<HashMap<u64, (String, RequestContext)>>,
    next_offer: AtomicU64,
}

impl Torrents {
    /// `dir` keeps the `.torrent` files and which pieces of each are here.
    pub fn new(dir: PathBuf, client: reqwest::Client, limit: Arc<RateLimiter>, local: bool) -> Arc<Self> {
        Arc::new(Self {
            dir,
            client,
            limit,
            local,
            session: tokio::sync::Mutex::new(None),
            live: Mutex::default(),
            rates: Mutex::new(Rates { download: 0, upload: 0, open_port: false }),
            idle_since: Mutex::new(None),
            offers: Mutex::default(),
            next_offer: AtomicU64::new(1),
        })
    }

    // ----- what a torrent holds -----

    /// Keeps a browser's `.torrent` download until the app asks what is in it.
    pub fn offer(&self, url: String, request: RequestContext) -> u64 {
        let id = self.next_offer.fetch_add(1, Ordering::Relaxed);
        lock(&self.offers).insert(id, (url, request));
        id
    }

    /// Reads a torrent from a browser's offer, a magnet link, an address, or a file on this computer.
    pub async fn info(self: &Arc<Self>, source: &str, offer: Option<u64>) -> Result<TorrentMeta, String> {
        let offered = offer.and_then(|id| lock(&self.offers).get(&id).cloned());
        let (source, request) = offered.unwrap_or_else(|| (source.trim().to_string(), Default::default()));
        let lower = source.to_ascii_lowercase();
        let bytes = if lower.starts_with("magnet:") {
            self.magnet(&source).await?
        } else if lower.starts_with("http://") || lower.starts_with("https://") {
            self.fetch(&source, &request).await?
        } else {
            let size = std::fs::metadata(&source).map_err(|e| format!("Cannot open {source}: {e}"))?.len();
            if size > MAX_TORRENT_FILE as u64 {
                return Err("This is not a torrent file".into());
            }
            std::fs::read(&source).map_err(|e| format!("Cannot open {source}: {e}"))?
        };
        let meta = TorrentMeta::parse(&bytes)?;
        std::fs::create_dir_all(&self.dir)
            .and_then(|()| std::fs::write(self.file(&meta.info_hash, KEPT), &bytes))
            .map_err(|e| format!("Cannot save the torrent: {e}"))?;
        if let Some(id) = offer {
            lock(&self.offers).remove(&id);
        }
        Ok(meta)
    }

    async fn fetch(&self, url: &str, request: &RequestContext) -> Result<Vec<u8>, String> {
        use futures_util::StreamExt;
        use reqwest::header;
        let mut req = self.client.get(url);
        for (name, value) in [
            (header::USER_AGENT, &request.user_agent),
            (header::REFERER, &request.referrer),
            (header::COOKIE, &request.cookies),
        ] {
            if let Some(value) = value.as_deref().filter(|v| !v.is_empty()) {
                req = req.header(name, value);
            }
        }
        let failed = |e: reqwest::Error| format!("Cannot get the torrent file: {}", e.without_url());
        let response = req.send().await.and_then(|r| r.error_for_status()).map_err(failed)?;
        let mut stream = response.bytes_stream();
        let mut bytes = Vec::new();
        while let Some(chunk) = stream.next().await {
            bytes.extend_from_slice(&chunk.map_err(failed)?);
            if bytes.len() > MAX_TORRENT_FILE {
                return Err("This is not a torrent file".into());
            }
        }
        Ok(bytes)
    }

    async fn magnet(&self, link: &str) -> Result<Vec<u8>, String> {
        let magnet =
            librqbit::Magnet::parse(link).map_err(|_| "This magnet link is not complete".to_string())?;
        let Some(hash) = magnet.as_id20() else {
            return Err("This magnet link uses a newer torrent format that is not supported yet".into());
        };
        // Asked about before: no need to look for it again.
        if let Ok(bytes) = std::fs::read(self.file(&hash.as_string(), KEPT))
            && TorrentMeta::parse(&bytes).is_ok()
        {
            return Ok(bytes);
        }
        let session = self.open().await?;
        let options = AddTorrentOptions { list_only: true, ..Default::default() };
        let found =
            tokio::time::timeout(MAGNET_WAIT, session.add_torrent(AddTorrent::from_url(link), Some(options)));
        match found.await {
            Ok(Ok(AddTorrentResponse::ListOnly(list))) => Ok(list.torrent_bytes.to_vec()),
            Ok(Ok(_)) => Err("This torrent is already in the list".into()),
            Ok(Err(e)) => Err(format!("Cannot get the file list: {e:#}")),
            Err(_) => Err("Nobody who has this torrent answered. Try again later.".into()),
        }
    }

    // ----- the session -----

    pub fn set_rates(&self, download: u64, upload: u64) {
        let mut rates = lock(&self.rates);
        (rates.download, rates.upload) = (download, upload);
        drop(rates);
        if let Ok(open) = self.session.try_lock()
            && let Some(open) = &*open
        {
            self.apply_rates(&open.session);
        }
    }

    fn apply_rates(&self, session: &Session) {
        let rates = *lock(&self.rates);
        if session.ratelimits.get_download_bps() != rate(rates.download) {
            session.ratelimits.set_download_bps(rate(rates.download));
        }
        if session.ratelimits.get_upload_bps() != rate(rates.upload) {
            session.ratelimits.set_upload_bps(rate(rates.upload));
        }
    }

    /// Whether the router is asked to open the port, from the setting.
    pub fn set_open_port(&self, on: bool) {
        lock(&self.rates).open_port = on;
    }

    /// The running session, started if there is none.
    async fn open(&self) -> Result<Arc<Session>, String> {
        let mut open = self.session.lock().await;
        *lock(&self.idle_since) = None;
        if let Some(open) = &*open {
            return Ok(open.session.clone());
        }
        std::fs::create_dir_all(&self.dir)
            .map_err(|e| format!("Cannot create {}: {e}", self.dir.display()))?;
        // The library would start every torrent in its own list again. The manager's list decides.
        let _ = std::fs::remove_file(self.dir.join("session.json"));
        let rates = *lock(&self.rates);
        let options = SessionOptions {
            dht: (!self.local).then(|| DhtSessionConfig {
                persistence: Some(librqbit::dht::DhtPersistenceConfig {
                    config_filename: Some(self.dir.join("dht.json")),
                    ..Default::default()
                }),
                ..Default::default()
            }),
            fastresume: true,
            persistence: Some(SessionPersistenceConfig::Json { folder: Some(self.dir.clone()) }),
            listen: Some(ListenerOptions {
                listen_addr: if self.local {
                    (Ipv4Addr::LOCALHOST, 0).into()
                } else {
                    (Ipv6Addr::UNSPECIFIED, 0).into()
                },
                ..Default::default()
            }),
            ratelimits: LimitsConfig { download_bps: rate(rates.download), upload_bps: rate(rates.upload) },
            // Says to the whole local network what is being downloaded, for little gain.
            disable_local_service_discovery: true,
            client_name_and_version: Some(
                concat!("Open Download Manager ", env!("CARGO_PKG_VERSION")).into(),
            ),
            ..Default::default()
        };
        let session = Session::new_with_opts(self.dir.clone(), options)
            .await
            .map_err(|e| format!("Cannot start torrents: {e:#}"))?;
        *open = Some(Open { session: session.clone(), port: None });
        Ok(session)
    }

    /// Called about once a second: closes files nobody reads, the session once nothing needs it,
    /// and follows the settings.
    pub fn tick(self: &Arc<Self>) {
        let idle = {
            let live = lock(&self.live);
            for l in live.values() {
                l.files.close_unused();
            }
            live.is_empty()
        };
        // Busy starting or stopping something: next time.
        let Ok(mut open) = self.session.try_lock() else { return };
        let Some(running) = open.as_mut() else { return };
        self.apply_rates(&running.session);
        let rates = *lock(&self.rates);
        match (&running.port, rates.open_port) {
            (None, true) => running.port = open_port(&running.session),
            (Some(port), false) => {
                port.cancel();
                running.port = None;
            }
            _ => {}
        }
        let mut idle_since = lock(&self.idle_since);
        if !idle {
            *idle_since = None;
        } else if idle_since.get_or_insert_with(Instant::now).elapsed() > IDLE_CLOSE.max(MAGNET_WAIT) {
            *idle_since = None;
            if let Some(open) = open.take() {
                open.close();
            }
        }
    }

    /// Stops everything, keeping which pieces are here.
    pub async fn shutdown(&self) {
        let ids: Vec<u64> = lock(&self.live).keys().copied().collect();
        for id in ids {
            self.stop(id).await;
        }
        if let Some(open) = self.session.lock().await.take() {
            open.close();
        }
    }

    // ----- one torrent -----

    fn file(&self, hash: &str, ext: &str) -> PathBuf {
        self.dir.join(format!("{hash}.{ext}"))
    }

    /// Adds the torrent to the session. The caller starts it.
    async fn add(
        &self,
        job: &TorrentJob,
        read_only: bool,
    ) -> Result<(Arc<Session>, Arc<ManagedTorrent>), String> {
        let hash = &job.meta.info_hash;
        let bytes = std::fs::read(self.file(hash, KEPT))
            .map_err(|_| "The saved torrent file is missing. Add the torrent again.".to_string())?;
        // The library throws its own note of the pieces away when a torrent leaves its session.
        let _ = std::fs::rename(self.file(hash, "have"), self.file(hash, "bitv"));
        let session = self.open().await?;
        let files = Arc::new(Files::new(
            &job.meta,
            job.root.clone(),
            self.dir.join(format!("{hash}.parts")),
            read_only,
        ));
        let mut tries = 0;
        let handle = loop {
            let options = AddTorrentOptions {
                paused: true,
                overwrite: true,
                only_files: Some(job.meta.chosen()),
                output_folder: Some(job.root.to_string_lossy().into_owned()),
                storage_factory: Some(Storage(files.clone()).boxed()),
                ratelimits: LimitsConfig { download_bps: rate(job.speed_limit), upload_bps: None },
                ..Default::default()
            };
            let added = session
                .add_torrent(AddTorrent::from_bytes(bytes.clone()), Some(options))
                .await
                .map_err(|e| format!("Cannot start this torrent: {e:#}"))?;
            match added {
                AddTorrentResponse::Added(_, handle) => break handle,
                // Left by a start that was cancelled halfway; the manager never runs one twice.
                AddTorrentResponse::AlreadyManaged(id, _) if tries == 0 => {
                    tries = 1;
                    let _ = session.delete(TorrentIdOrHash::Id(id), false).await;
                }
                _ => return Err("This torrent is already running".into()),
            }
        };
        let live = Live { hash: handle.info_hash(), handle: handle.clone(), files };
        lock(&self.live).insert(job.id, live);
        Ok((session, handle))
    }

    /// Takes the torrent out of the session and keeps which pieces are here.
    pub async fn stop(&self, id: u64) {
        let Some(live) = lock(&self.live).remove(&id) else { return };
        let session = self.session.lock().await.as_ref().map(|o| o.session.clone());
        if let Some(session) = session {
            let hash = TorrentIdOrHash::Hash(live.hash);
            let _ = session.pause(&live.handle).await;
            let have = Api::new(session.clone(), None).api_dump_haves(hash).ok();
            let _ = session.delete(hash, false).await;
            if let Some((have, _)) = have {
                let _ = std::fs::write(self.file(&live.hash.as_string(), "have"), have.as_raw_slice());
            }
        }
        live.files.close();
    }

    /// A torrent read before, without the files the user left out.
    pub fn load(&self, hash: &str, skipped: &[usize]) -> Option<TorrentMeta> {
        // The hash comes from outside and becomes a file name.
        if hash.len() != 40 || !hash.bytes().all(|b| b.is_ascii_hexdigit()) {
            return None;
        }
        let mut meta = TorrentMeta::parse(&std::fs::read(self.file(hash, KEPT)).ok()?).ok()?;
        for f in &mut meta.files {
            f.selected = !skipped.contains(&f.index);
        }
        Some(meta)
    }

    /// Forgets which pieces are here, so the next start checks the files themselves.
    pub fn recheck(&self, hash: &str) {
        let _ = std::fs::remove_file(self.file(hash, "have"));
        let _ = std::fs::remove_file(self.file(hash, "bitv"));
    }

    /// Stops the torrent and removes everything kept about it.
    pub async fn forget(&self, id: u64, hash: &str) {
        self.stop(id).await;
        self.recheck(hash);
        let _ = std::fs::remove_file(self.file(hash, KEPT));
        let _ = std::fs::remove_dir_all(self.file(hash, "parts"));
    }

    /// Removes what is kept about torrents that are no longer in the list.
    pub fn clean(&self, known: &HashSet<String>) {
        for entry in std::fs::read_dir(&self.dir).into_iter().flatten().flatten() {
            let path = entry.path();
            let stem = path.file_stem().unwrap_or_default().to_string_lossy().into_owned();
            if stem.len() != 40 || known.contains(&stem) {
                continue;
            }
            let _ = if path.is_dir() { std::fs::remove_dir_all(&path) } else { std::fs::remove_file(&path) };
        }
    }

    /// Downloads a torrent. It stays in the session when it completes, until [`Self::stop`].
    pub async fn run(
        self: Arc<Self>,
        job: TorrentJob,
        transfer: Arc<Transfer>,
        cancel: CancellationToken,
    ) -> Outcome {
        let total = job.meta.size();
        transfer.external_total.store(total, Ordering::Relaxed);
        transfer.external_downloaded.store(job.downloaded.min(total), Ordering::Relaxed);
        let result = tokio::select! {
            biased;
            () = cancel.cancelled() => Ok(false),
            result = self.download(&job, &transfer, total) => result.map(|()| true),
        };
        transfer.active.store(0, Ordering::Relaxed);
        match result {
            Ok(true) => Outcome::Completed { path: job.root },
            Ok(false) => {
                self.stop(job.id).await;
                Outcome::Cancelled
            }
            Err(error) => {
                self.stop(job.id).await;
                Outcome::Failed { error, link_expired: false }
            }
        }
    }

    async fn download(&self, job: &TorrentJob, transfer: &Transfer, total: u64) -> Result<(), String> {
        if let Some(dir) = if job.meta.folder { Some(job.root.as_path()) } else { job.root.parent() } {
            std::fs::create_dir_all(dir)
                .map_err(|e| format!("Cannot create folder {}: {e}", dir.display()))?;
        }
        let (session, handle) = self.add(job, false).await?;
        ready(&handle).await?;
        session.unpause(&handle).await.map_err(|e| format!("Cannot start this torrent: {e:#}"))?;
        let mut fetched = 0;
        loop {
            let stats = handle.stats();
            if let Some(error) = problem(&handle) {
                return Err(error);
            }
            let here = if stats.finished { total } else { stats.progress_bytes.min(total) };
            transfer.external_downloaded.store(here, Ordering::Relaxed);
            if let Some(live) = &stats.live {
                transfer.active.store(live.snapshot.peer_stats.live, Ordering::Relaxed);
                transfer.rate.store(live.download_speed.as_bytes(), Ordering::Relaxed);
                transfer.uploaded.store(live.snapshot.uploaded_bytes, Ordering::Relaxed);
                transfer.upload_rate.store(live.upload_speed.as_bytes(), Ordering::Relaxed);
                // The library holds torrents to the limit by itself; this makes the other
                // downloads leave room, so that together they stay under it.
                self.limit.charge(live.snapshot.fetched_bytes.saturating_sub(fetched));
                fetched = live.snapshot.fetched_bytes;
            }
            if stats.finished {
                // Nothing writes to the files any more: programs that ask for them alone get them.
                if let Some(live) = lock(&self.live).get(&job.id) {
                    live.files.finish();
                }
                return Ok(());
            }
            tokio::time::sleep(Duration::from_millis(250)).await;
        }
    }

    /// Shares a finished torrent. It never writes: when the files are gone or changed, it fails.
    pub async fn share(&self, job: TorrentJob) -> Result<(), String> {
        let gone = || Err("The file was moved, changed or deleted, so sharing stopped".to_string());
        if !job.meta.is_complete_at(&job.root) {
            return gone();
        }
        for attempt in 0..2 {
            let (session, handle) = self.add(&job, true).await?;
            let result = ready(&handle).await;
            if result.is_ok() && handle.stats().finished {
                return session
                    .unpause(&handle)
                    .await
                    .map_err(|e| format!("Cannot share this torrent: {e:#}"));
            }
            self.stop(job.id).await;
            // The note of the pieces can be behind after a crash: look at the files themselves.
            self.recheck(&job.meta.info_hash);
            if attempt == 1 {
                result?;
            }
        }
        gone()
    }

    /// Numbers for a torrent that is being shared, or `None` when it is not (any more).
    pub fn sharing(&self, id: u64) -> Option<Sharing> {
        let handle = lock(&self.live).get(&id)?.handle.clone();
        let stats = handle.stats().live?;
        Some(Sharing {
            uploaded: stats.snapshot.uploaded_bytes,
            upload_speed: stats.upload_speed.as_bytes(),
            peers: stats.snapshot.peer_stats.live,
        })
    }

    /// Moves a torrent's files with `change`, which returns their new place. Reads wait meanwhile.
    pub fn relocate(&self, id: u64, change: impl FnOnce() -> Result<PathBuf, String>) -> Result<(), String> {
        let files = lock(&self.live).get(&id).map(|l| l.files.clone());
        let Some(files) = files else { return change().map(|_| ()) };
        files.moving.store(true, Ordering::SeqCst);
        files.close();
        let result = change();
        if let Ok(root) = &result {
            *lock(&files.root) = root.clone();
        }
        files.moving.store(false, Ordering::SeqCst);
        result.map(|_| ())
    }
}

impl Open {
    fn close(self) {
        if let Some(port) = self.port {
            port.cancel();
        }
        self.session.cancellation_token().cancel();
    }
}

/// Asks the router to forward the session's port until cancelled. The request lapses by itself a
/// minute after the last time it is repeated.
fn open_port(session: &Session) -> Option<CancellationToken> {
    let port = session.announce_port()?;
    let forwarder = librqbit_upnp::UpnpPortForwarder::new(vec![port], None, None).ok()?;
    let stop = CancellationToken::new();
    let (stopped, closed) = (stop.clone(), session.cancellation_token().clone());
    tokio::spawn(async move {
        tokio::select! {
            () = stopped.cancelled() => {}
            () = closed.cancelled() => {}
            _ = forwarder.run_forever() => {}
        }
    });
    Some(stop)
}

/// Waits until the files on disk have been checked.
async fn ready(handle: &ManagedTorrent) -> Result<(), String> {
    match handle.wait_until_initialized().await {
        Ok(()) => Ok(()),
        Err(e) => Err(problem(handle).unwrap_or_else(|| format!("{e}"))),
    }
}

fn problem(handle: &ManagedTorrent) -> Option<String> {
    handle.with_state(|s| match s {
        ManagedTorrentState::Error(e) => Some(match e.root_cause().downcast_ref::<io::Error>() {
            Some(io) if io.kind() == io::ErrorKind::StorageFull => {
                "There is not enough space on the disk".into()
            }
            Some(io) => format!("Cannot write the files: {io}"),
            None => format!("{e:#}"),
        }),
        _ => None,
    })
}

/// A speed limit the way the library takes it.
fn rate(bytes_per_second: u64) -> Option<NonZeroU32> {
    match bytes_per_second {
        0 => None,
        n => NonZeroU32::new(u32::try_from(n.max(MIN_RATE)).unwrap_or(u32::MAX)),
    }
}

// ----- the files on disk -----

struct Entry {
    path: String,
    size: u64,
    wanted: bool,
    file: Mutex<Option<(Arc<File>, bool, Instant)>>,
}

/// A torrent's files. The library's own storage keeps every file open for writing, and creates the
/// ones the user did not choose; this one
/// - puts the bits of other files that come with a shared piece in the app's data folder,
/// - closes files that are not in use, so the user can move, rename and open them,
/// - only reads once the torrent is complete, so a missing file is never downloaded again,
/// - can follow the files when the app moves them.
struct Files {
    root: Mutex<PathBuf>,
    folder: bool,
    parts: PathBuf,
    /// By place in the torrent; `None` for padding.
    entries: Vec<Option<Entry>>,
    read_only: AtomicBool,
    moving: AtomicBool,
}

impl Files {
    fn new(meta: &TorrentMeta, root: PathBuf, parts: PathBuf, read_only: bool) -> Self {
        let count = meta.files.last().map_or(0, |f| f.index + 1);
        let mut entries: Vec<Option<Entry>> = (0..count).map(|_| None).collect();
        for f in &meta.files {
            entries[f.index] = Some(Entry {
                path: f.path.clone(),
                size: f.size,
                wanted: f.selected,
                file: Mutex::new(None),
            });
        }
        Self {
            root: Mutex::new(root),
            folder: meta.folder,
            parts,
            entries,
            read_only: AtomicBool::new(read_only),
            moving: AtomicBool::new(false),
        }
    }

    fn entry(&self, index: usize) -> io::Result<&Entry> {
        self.entries.get(index).and_then(|e| e.as_ref()).ok_or_else(|| io::ErrorKind::NotFound.into())
    }

    fn path(&self, index: usize, entry: &Entry) -> PathBuf {
        if !entry.wanted {
            return self.parts.join(index.to_string());
        }
        let root = lock(&self.root);
        if self.folder { root.join(&entry.path) } else { root.clone() }
    }

    fn open(&self, index: usize, write: bool) -> io::Result<Arc<File>> {
        if self.moving.load(Ordering::SeqCst) {
            return Err(io::ErrorKind::WouldBlock.into());
        }
        let entry = self.entry(index)?;
        // The bits of other files are the app's own, so those may be written at any time.
        if write && entry.wanted && self.read_only.load(Ordering::SeqCst) {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        let mut slot = lock(&entry.file);
        if let Some((file, writable, used)) = slot.as_mut()
            && (*writable || !write)
        {
            *used = Instant::now();
            return Ok(file.clone());
        }
        let path = self.path(index, entry);
        let file = if write {
            if let Some(dir) = path.parent() {
                std::fs::create_dir_all(dir)?;
            }
            let file = File::options().read(true).write(true).create(true).truncate(false).open(&path)?;
            fileio::mark_sparse(&file);
            file
        } else {
            File::open(&path)?
        };
        let file = Arc::new(file);
        *slot = Some((file.clone(), write, Instant::now()));
        Ok(file)
    }

    fn close(&self) {
        for entry in self.entries.iter().flatten() {
            *lock(&entry.file) = None;
        }
    }

    fn close_unused(&self) {
        for entry in self.entries.iter().flatten() {
            let mut slot = lock(&entry.file);
            if slot.as_ref().is_some_and(|(_, _, used)| used.elapsed() > CLOSE_FILE_AFTER) {
                *slot = None;
            }
        }
    }

    /// The torrent is complete: from now on its files are only read.
    fn finish(&self) {
        self.read_only.store(true, Ordering::SeqCst);
        self.close();
    }
}

struct Storage(Arc<Files>);

impl StorageFactory for Storage {
    type Storage = Storage;

    fn create(&self, _: &ManagedTorrentShared, _: &TorrentMetadata) -> anyhow::Result<Storage> {
        Ok(Storage(self.0.clone()))
    }

    /// The library keeps its note of the pieces only for storages it knows to be files on disk.
    fn is_type_id(&self, type_id: std::any::TypeId) -> bool {
        type_id == std::any::TypeId::of::<FilesystemStorageFactory>()
    }

    fn clone_box(&self) -> BoxStorageFactory {
        Storage(self.0.clone()).boxed()
    }
}

impl TorrentStorage for Storage {
    fn init(&mut self, _: &ManagedTorrentShared, _: &TorrentMetadata) -> anyhow::Result<()> {
        Ok(())
    }

    fn pread_exact(&self, file_id: usize, offset: u64, buf: &mut [u8]) -> anyhow::Result<()> {
        Ok(fileio::read_exact_at(&*self.0.open(file_id, false)?, buf, offset)?)
    }

    fn pwrite_all(&self, file_id: usize, offset: u64, buf: &[u8]) -> anyhow::Result<()> {
        Ok(fileio::write_all_at(&*self.0.open(file_id, true)?, buf, offset)?)
    }

    fn remove_file(&self, _: usize, _: &Path) -> anyhow::Result<()> {
        Ok(()) // the manager deletes files
    }

    fn remove_directory_if_empty(&self, _: &Path) -> anyhow::Result<()> {
        Ok(())
    }

    fn ensure_file_length(&self, file_id: usize, length: u64) -> anyhow::Result<()> {
        let entry = self.0.entry(file_id)?;
        if self.0.read_only.load(Ordering::SeqCst) {
            anyhow::ensure!(
                std::fs::metadata(self.0.path(file_id, entry))?.len() == entry.size,
                "wrong size"
            );
            return Ok(());
        }
        Ok(self.0.open(file_id, true)?.set_len(length)?)
    }

    fn take(&self) -> anyhow::Result<Box<dyn TorrentStorage>> {
        Ok(Box::new(Storage(self.0.clone())))
    }
}
