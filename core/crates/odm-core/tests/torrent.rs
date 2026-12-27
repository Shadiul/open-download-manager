//! Torrents through the manager's JSON commands, against another peer and a tracker that both run
//! in the test, on this computer only.

use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, TcpListener};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use librqbit::{
    AddTorrent, AddTorrentOptions, CreateTorrentOptions, ListenerOptions, Session, SessionOptions,
    create_torrent, spawn_utils::BlockingSpawner,
};
use odm_core::api::{Core, CoreConfig};
use serde_json::{Value, json};

struct App {
    core: Option<Core>,
    events: Arc<Mutex<Vec<Value>>>,
    dir: PathBuf,
}

impl App {
    fn start(dir: &Path) -> Self {
        let events = Arc::new(Mutex::new(Vec::new()));
        let sink = events.clone();
        let core = Core::start(
            CoreConfig {
                data_dir: dir.join("data"),
                default_download_dir: dir.join("Downloads"),
                tools_dir: dir.join("tools"),
                listen: false,
                endpoint: None,
                metered: false,
                torrents_local: true,
            },
            Arc::new(move |e: String| sink.lock().unwrap().push(serde_json::from_str(&e).unwrap())),
        )
        .unwrap();
        Self { core: Some(core), events, dir: dir.into() }
    }

    fn call(&self, cmd: Value) -> Value {
        serde_json::from_str(&self.core.as_ref().unwrap().call(&cmd.to_string())).unwrap()
    }

    fn job(&self, id: u64) -> Value {
        let list = self.call(json!({ "type": "list" }));
        list["jobs"].as_array().unwrap().iter().find(|j| j["id"] == id).cloned().unwrap_or(Value::Null)
    }

    fn wait(&self, id: u64, what: &str, check: impl Fn(&Value) -> bool) -> Value {
        for _ in 0..600 {
            let job = self.job(id);
            if check(&job) {
                return job;
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        panic!("timed out waiting for {what}: {}", self.job(id));
    }

    /// Reads a torrent file and adds it without the files in `skip`.
    fn add(&self, torrent: &Path, skip: &[usize]) -> Value {
        let info = self.call(json!({ "type": "torrentInfo", "source": torrent }));
        assert_eq!(info["ok"], true, "{info}");
        self.call(json!({
            "type": "add", "url": torrent, "infoHash": info["torrent"]["infoHash"], "skippedFiles": skip,
            "saveDir": self.dir.join("Downloads"),
        }))
    }

    fn stop(&mut self) {
        self.core.take().unwrap().stop();
    }
}

/// A tracker that answers every question with the same peers.
fn tracker(peers: Arc<Mutex<Vec<SocketAddr>>>) -> String {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    let url = format!("http://{}/announce", listener.local_addr().unwrap());
    std::thread::spawn(move || {
        for mut stream in listener.incoming().flatten() {
            let _ = stream.read(&mut [0; 4096]);
            let mut body = b"d8:intervali1e5:peers".to_vec();
            let list: Vec<u8> = peers
                .lock()
                .unwrap()
                .iter()
                .flat_map(|a| match a.ip() {
                    std::net::IpAddr::V4(ip) => [&ip.octets()[..], &a.port().to_be_bytes()[..]].concat(),
                    _ => vec![],
                })
                .collect();
            body.extend(format!("{}:", list.len()).bytes());
            body.extend(list);
            body.push(b'e');
            let head =
                format!("HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", body.len());
            let _ = stream.write_all(&[head.as_bytes(), &body].concat());
        }
    });
    url
}

struct Peer {
    session: Arc<Session>,
    address: SocketAddr,
}

/// Another person: has the files in `folder`, or fetches them there.
async fn peer(torrent: Vec<u8>, folder: &Path) -> Peer {
    let session = Session::new_with_opts(
        folder.into(),
        SessionOptions {
            dht: None,
            disable_local_service_discovery: true,
            listen: Some(ListenerOptions {
                listen_addr: (Ipv4Addr::LOCALHOST, 0).into(),
                ..Default::default()
            }),
            ..Default::default()
        },
    )
    .await
    .unwrap();
    let options = AddTorrentOptions {
        overwrite: true,
        output_folder: Some(folder.to_string_lossy().into_owned()),
        disable_trackers: true,
        ..Default::default()
    };
    session.add_torrent(AddTorrent::from_bytes(torrent), Some(options)).await.unwrap();
    Peer { address: session.listen_addr().unwrap(), session }
}

fn content(size: usize, seed: u32) -> Vec<u8> {
    let mut x = seed.wrapping_mul(2654435761) | 1;
    (0..size)
        .map(|_| {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            x as u8
        })
        .collect()
}

#[test]
fn download_share_and_restart() {
    let rt = tokio::runtime::Builder::new_multi_thread().enable_all().build().unwrap();
    let _in = rt.enter();
    let dir = tempfile::tempdir().unwrap();
    let source = dir.path().join("source").join("Pack.v1.2");
    std::fs::create_dir_all(source.join("sub")).unwrap();
    // Sizes that make pieces span files, so a skipped file still leaves bits behind.
    let files = [("a.bin", 700_001), ("b.txt", 5_003), ("sub/c.bin", 900_007)];
    for (i, (name, size)) in files.iter().enumerate() {
        std::fs::write(source.join(name), content(*size, i as u32 + 1)).unwrap();
    }
    let peers = Arc::new(Mutex::new(Vec::new()));
    let made = rt
        .block_on(create_torrent(
            &source,
            CreateTorrentOptions {
                trackers: vec![tracker(peers.clone())],
                piece_length: Some(32 * 1024),
                ..Default::default()
            },
            &BlockingSpawner::new(1),
        ))
        .unwrap();
    let bytes = made.as_bytes().unwrap().to_vec();
    let torrent = dir.path().join("pack.torrent");
    std::fs::write(&torrent, &bytes).unwrap();
    let seeder = rt.block_on(peer(bytes.clone(), &source));
    peers.lock().unwrap().push(seeder.address);

    let mut app = App::start(dir.path());
    let info = app.call(json!({ "type": "torrentInfo", "source": torrent }));
    assert_eq!(info["torrent"]["name"], "Pack.v1.2");
    let skipped = info["torrent"]["files"].as_array().unwrap().iter().find(|f| f["path"] == "b.txt").unwrap();
    let skipped = skipped["index"].as_u64().unwrap() as usize;

    // Download, without b.txt.
    let id = app.add(&torrent, &[skipped])["id"].as_u64().unwrap();
    let job = app.wait(id, "completion", |j| j["state"] == "completed" && j["sharing"] == true);
    let root = PathBuf::from(job["filePath"].as_str().unwrap());
    assert_eq!(root, dir.path().join("Downloads").join("Pack.v1.2"));
    assert_eq!(job["totalSize"], 1_600_008);
    assert_eq!(job["downloaded"], 1_600_008);
    assert_eq!(std::fs::read(root.join("a.bin")).unwrap(), std::fs::read(source.join("a.bin")).unwrap());
    assert_eq!(
        std::fs::read(root.join("sub/c.bin")).unwrap(),
        std::fs::read(source.join("sub/c.bin")).unwrap()
    );
    assert!(!root.join("b.txt").exists(), "a file that was not chosen stays out of the folder");
    assert_eq!(app.add(&torrent, &[])["ok"], false, "the same torrent twice");
    assert_eq!(app.events.lock().unwrap().iter().rfind(|e| e["type"] == "activity").unwrap()["active"], 0);

    // Finished files are not held: Windows lets the folder be renamed, and sharing notices.
    std::thread::sleep(Duration::from_secs(5));
    let moved = root.with_file_name("Moved");
    std::fs::rename(&root, &moved).unwrap();
    let job = app.wait(id, "sharing to stop", |j| j["share"] == false && j["sharing"] == false);
    assert!(job["error"].as_str().unwrap().contains("moved or deleted"), "{job}");
    assert!(!root.exists(), "a missing file is not fetched again");
    std::fs::rename(&moved, &root).unwrap();

    // After a restart, sharing goes on. The first seeder is gone, so a new peer gets it from the app.
    assert_eq!(app.call(json!({ "type": "setSharing", "id": id, "on": true }))["ok"], true);
    app.wait(id, "sharing again", |j| j["sharing"] == true);
    app.stop();
    seeder.session.cancellation_token().cancel();
    let fetched = dir.path().join("fetched");
    std::fs::create_dir_all(&fetched).unwrap();
    let leecher = rt.block_on(peer(bytes, &fetched));
    *peers.lock().unwrap() = vec![leecher.address];
    let app = App::start(dir.path());
    app.wait(id, "upload", |j| j["sharing"] == true && j["uploaded"].as_u64().unwrap() >= 1_500_000);
    assert_eq!(std::fs::read(fetched.join("a.bin")).unwrap()[..600_000], content(700_001, 1)[..600_000]);

    // The app can move what it shares, and goes on.
    let elsewhere = dir.path().join("Elsewhere");
    let reply = app.call(json!({ "type": "edit", "id": id, "saveDir": elsewhere }));
    assert_eq!(reply["ok"], true, "{reply}");
    std::thread::sleep(Duration::from_secs(6));
    assert_eq!(app.job(id)["sharing"], true, "{}", app.job(id));

    // Metered pauses sharing; removing deletes only the torrent's own files.
    app.call(json!({ "type": "setMetered", "metered": true }));
    app.wait(id, "pause for metered", |j| j["sharing"] == false && j["share"] == true);
    app.call(json!({ "type": "setMetered", "metered": false }));
    app.wait(id, "sharing after metered", |j| j["sharing"] == true);
    let root = elsewhere.join("Pack.v1.2");
    std::fs::write(root.join("mine.txt"), "keep").unwrap();
    app.call(json!({ "type": "remove", "id": id, "deleteFile": true }));
    for _ in 0..100 {
        if !root.join("sub").exists() && !root.join("a.bin").exists() {
            break;
        }
        std::thread::sleep(Duration::from_millis(50));
    }
    assert!(!root.join("a.bin").exists() && !root.join("sub").exists());
    assert!(root.join("mine.txt").exists(), "other files in the folder stay");
}

#[test]
fn pause_and_restart_keep_the_pieces() {
    let rt = tokio::runtime::Builder::new_multi_thread().enable_all().build().unwrap();
    let _in = rt.enter();
    let dir = tempfile::tempdir().unwrap();
    let source = dir.path().join("source");
    std::fs::create_dir_all(&source).unwrap();
    let data = content(3_000_000, 9);
    std::fs::write(source.join("disk.iso"), &data).unwrap();
    let peers = Arc::new(Mutex::new(Vec::new()));
    let made = rt
        .block_on(create_torrent(
            &source.join("disk.iso"),
            CreateTorrentOptions {
                trackers: vec![tracker(peers.clone())],
                piece_length: Some(32 * 1024),
                ..Default::default()
            },
            &BlockingSpawner::new(1),
        ))
        .unwrap();
    let bytes = made.as_bytes().unwrap().to_vec();
    let torrent = dir.path().join("disk.torrent");
    std::fs::write(&torrent, &bytes).unwrap();
    let seeder = rt.block_on(peer(bytes, &source));
    peers.lock().unwrap().push(seeder.address);

    let mut app = App::start(dir.path());
    let mut settings = app.call(json!({ "type": "getSettings" }))["settings"].clone();
    settings["speedLimit"] = json!(300_000);
    settings["shareTorrents"] = json!(false);
    app.call(json!({ "type": "setSettings", "settings": settings }));
    let id = app.add(&torrent, &[])["id"].as_u64().unwrap();
    app.wait(id, "some pieces", |j| j["downloaded"].as_u64().unwrap() > 600_000);
    app.call(json!({ "type": "pause", "id": id }));
    std::thread::sleep(Duration::from_secs(1));
    let before = app.job(id)["downloaded"].as_u64().unwrap();
    assert!(before < 3_000_000, "the speed limit holds");
    app.stop();

    let app = App::start(dir.path());
    assert_eq!(app.job(id)["state"], "paused");
    settings["speedLimit"] = json!(0);
    app.call(json!({ "type": "setSettings", "settings": settings }));
    app.call(json!({ "type": "resume", "id": id }));
    let job = app.wait(id, "completion", |j| j["state"] == "completed");
    let low = app
        .events
        .lock()
        .unwrap()
        .iter()
        .filter(|e| e["job"]["state"] == "downloading")
        .filter_map(|e| e["job"]["downloaded"].as_u64())
        .min()
        .unwrap_or(before);
    assert!(low >= before, "started again at {low}, had {before}");
    assert_eq!(std::fs::read(job["filePath"].as_str().unwrap()).unwrap(), data);
    let job = app.wait(id, "no sharing", |j| j["sharing"] == false);
    assert_eq!(job["share"], false);
    seeder.session.cancellation_token().cancel();
}
