//! One download per torrent (#733), from the request to the files on the disk: the backend, the engine, and a peer and a
//! tracker on this PC.
use std::collections::BTreeSet;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::Duration;

use aria2_core::config::{ConfigManager, OptionValue};
use aria2_core::engine::download_engine::DownloadEngine;
use aria2_core::engine::download_event_hooks::{DownloadEventHooks, DownloadNotification};
use aria2_core::engine::engine_command::{EngineCommand, EngineCommandSender};
use aria2_core::request::request_group::{DownloadStatus, GroupId, HaltReason};
use aria2_core::session::active_session::ActiveSessionManager;
use aria2_core::util::rwlock_ext::RwLockRecover;
use aria2_rpc::backend::{BackendRequest, RpcBackend};
use aria2_rpc::{BackendResponse, PathweftAddResult};
use serde_json::{Value, json};

use super::CoreRpcBackend;
use crate::app::App;

#[allow(dead_code, unused_imports)]
#[path = "../../../../aria2-core/tests/fixtures/local_swarm.rs"]
mod local_swarm;

#[path = "one_torrent_transfers/again.rs"]
mod again;
#[path = "one_torrent_transfers/disk.rs"]
mod disk;
#[path = "one_torrent_transfers/files.rs"]
mod files;
#[path = "one_torrent_transfers/folders.rs"]
mod folders;
#[path = "one_torrent_transfers/kinds.rs"]
mod kinds;
#[path = "one_torrent_transfers/places.rs"]
mod places;
#[path = "one_torrent_transfers/proof.rs"]
mod proof;
#[path = "one_torrent_transfers/requests.rs"]
mod requests;

use local_swarm::{ALL, BLOCK, Seed, Swarm, swarm_of};

const PIECE: usize = 4 * BLOCK;
/// Name and length. Each file shares its last piece with the next one.
const FOUR: [(&str, usize); 4] = [
    ("one", 2 * PIECE + 1000),
    ("two", 2 * PIECE),
    ("three", 2 * PIECE),
    ("four", 2 * PIECE - 1000),
];

type Files = [(&'static str, usize)];

async fn torrent_of(files: &Files, allow: usize) -> Swarm {
    let list = files
        .iter()
        .map(|(name, length)| format!("d6:lengthi{length}e4:pathl{}:{name}ee", name.len()))
        .collect::<String>();
    let length = files.iter().map(|(_, length)| length).sum();
    let files = format!("5:filesl{list}e4:name3:set");
    swarm_of(&files, length, PIECE, Duration::from_millis(1), allow).await
}

/// What the torrent holds in this file, counted from 1.
fn real<'a>(seed: &'a Seed, files: &Files, number: usize) -> &'a [u8] {
    let start = files[..number - 1].iter().map(|(_, l)| l).sum::<usize>();
    &seed.data[start..start + files[number - 1].1]
}

/// Ids of their own: the events of all downloads of this program go to every listener, and ids begin with the time.
fn take_own_ids(app: &App) {
    static HOSTS: AtomicU64 = AtomicU64::new(1);
    let man = &app.request_man;
    let first = man.next_available_gid().value() + (HOSTS.fetch_add(1, Ordering::SeqCst) << 32);
    let options = aria2_core::request::request_group::DownloadOptions::default();
    man.add_group_with_gid(GroupId::new(first), vec!["bt://ids".into()], options)
        .unwrap();
    man.remove_group(GroupId::new(first)).unwrap();
    man.purge_stopped_results();
}

/// The backend and a running engine with one folder.
struct Host {
    app: App,
    backend: Arc<CoreRpcBackend>,
    commands: EngineCommandSender,
    _stop: tokio::sync::oneshot::Sender<()>,
    task: tokio::task::JoinHandle<()>,
    dir: tempfile::TempDir,
}

impl Host {
    async fn start() -> Self {
        Self::start_in(tempfile::tempdir().unwrap()).await
    }

    /// With the list that another one saved in this folder.
    async fn start_in(dir: tempfile::TempDir) -> Self {
        let app = App::new();
        take_own_ids(&app);
        let session = dir.path().join("session.txt");
        if session.exists() {
            let session = OptionValue::Str(session.to_string_lossy().into_owned());
            let mut config = app.config.write().await;
            config
                .set_global_option("input-file", session)
                .await
                .unwrap();
            drop(config);
            assert_eq!(app.restore_session().await.unwrap(), 1);
        }
        let mut engine = DownloadEngine::new();
        engine.set_request_group_man(Arc::clone(&app.request_man));
        engine.set_keep_alive(true);
        let commands = engine.engine_command_sender();
        let backend = Arc::new(CoreRpcBackend::new(
            Arc::clone(&app.request_man),
            commands.clone(),
            Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
            None,
            "test",
        ));
        let stop = engine.take_shutdown_sender().unwrap();
        let task = tokio::spawn(async move { engine.run().await.unwrap() });
        Self {
            app,
            backend,
            commands,
            _stop: stop,
            task,
            dir,
        }
    }

    async fn stop(self) -> tempfile::TempDir {
        ActiveSessionManager::new(self.dir.path().join("session.txt"))
            .save_session_of(&self.app.request_man)
            .await
            .unwrap();
        let reason = HaltReason::ShutdownSignal;
        self.commands
            .send(EngineCommand::ForceHaltAll { reason })
            .unwrap();
        tokio::time::timeout(Duration::from_secs(10), self.task)
            .await
            .unwrap()
            .unwrap();
        self.dir
    }

    /// As the program ends: the list is saved when nothing runs any more.
    async fn end(self) -> tempfile::TempDir {
        // One that is stopped while its pause is still ending is not saved as paused.
        within("the end of the pauses", || {
            self.app.request_man.all_groups().iter().all(|(_, group)| {
                let group = group.recover();
                group.status() != DownloadStatus::Paused || group.num_commands() == 0
            })
        })
        .await;
        let reason = HaltReason::ShutdownSignal;
        self.commands.send(EngineCommand::ForceHaltAll { reason }).unwrap();
        tokio::time::timeout(Duration::from_secs(10), self.task).await.unwrap().unwrap();
        let session = ActiveSessionManager::new(self.dir.path().join("session.txt"));
        assert_eq!(session.save_session_of(&self.app.request_man).await.unwrap(), 1);
        self.dir
    }

    /// The user's folder.
    fn downloads(&self) -> PathBuf {
        self.dir.path().join("downloads")
    }

    fn file(&self, name: &str) -> PathBuf {
        self.downloads().join("set").join(name)
    }

    fn part_file(&self, swarm: &Swarm) -> PathBuf {
        let name = format!("{}.part", swarm.hash);
        self.dir.path().join("parts").join(name)
    }

    fn options(&self, select: &str) -> Value {
        json!({
            "dir": self.downloads().to_string_lossy(),
            "pathweft-part-dir": self.dir.path().join("parts").to_string_lossy(),
            "select-file": select,
            "seed-time": "0",
            "enable-dht": "false",
            "enable-public-trackers": "false",
            "disable-ipv6": "true",
        })
    }

    async fn call(&self, request: BackendRequest) -> BackendResponse {
        self.backend.execute(request).await.unwrap().response
    }

    async fn add_uri(&self, uri: &str, options: Value) -> PathweftAddResult {
        let request = BackendRequest::PathweftAddUri {
            uris: vec![uri.to_string()],
            options: serde_json::from_value(options).unwrap(),
            position: None,
        };
        added(self.call(request).await)
    }

    async fn add_torrent(&self, data: &[u8], options: Value) -> PathweftAddResult {
        let request = BackendRequest::PathweftAddTorrent {
            data: data.to_vec(),
            additional_uris: Vec::new(),
            options: serde_json::from_value(options).unwrap(),
            position: None,
        };
        added(self.call(request).await)
    }

    async fn change(&self, gid: &str, options: Value) {
        self.call(BackendRequest::ChangeOption {
            gid: gid.to_string(),
            options: serde_json::from_value(options).unwrap(),
        })
        .await;
    }

    /// Checked and wanted bytes of the chosen files, as the service adds them up for a row of the list (#822).
    async fn progress(&self, gid: &str) -> (usize, usize) {
        let request = BackendRequest::TellStatus {
            gid: gid.to_string(),
            keys: vec!["pathweftFiles".to_string()],
        };
        let row = self.call(request).await.into_json_value().unwrap();
        let files = row["pathweftFiles"]["selected"].as_array().unwrap();
        let sum = |key: &str| {
            let numbers = files.iter().map(|file| file[key].as_str().unwrap());
            numbers.map(|n| n.parse::<usize>().unwrap()).sum()
        };
        (sum("completedLength"), sum("length"))
    }

    /// `pathweftFiles` of a row.
    async fn files_of(&self, gid: &str) -> Value {
        let request = BackendRequest::TellStatus {
            gid: gid.to_string(),
            keys: vec!["pathweftFiles".to_string()],
        };
        let row = self.call(request).await.into_json_value().unwrap();
        row["pathweftFiles"].clone()
    }

    /// The live downloads. One that ended without a result yet counts too.
    fn live(&self) -> Vec<GroupId> {
        let groups = self.app.request_man.all_groups();
        groups.into_iter().map(|(gid, _)| gid).collect()
    }

    fn status(&self, gid: &str) -> Option<DownloadStatus> {
        let group = self.app.request_man.group_by_hex(gid)?;
        let status = group.recover().status();
        Some(status)
    }

    /// Wait until nothing runs any more, and that nothing failed.
    async fn all_done(&self) {
        within("the end", || self.live().is_empty()).await;
        for result in self.app.request_man.get_stopped_results(0, 100) {
            let gid = result.gid.to_hex_string();
            assert_eq!(
                result.status,
                DownloadStatus::Complete,
                "{gid}: {}",
                result.message
            );
        }
    }

    /// All files below this folder, without the mark that a program of the engine uses it.
    fn left(&self, below: &str) -> BTreeSet<String> {
        let mut found = BTreeSet::new();
        let mut folders = vec![self.dir.path().join(below)];
        while let Some(folder) = folders.pop() {
            for entry in std::fs::read_dir(&folder).into_iter().flatten() {
                let path = entry.unwrap().path();
                if path.is_dir() {
                    folders.push(path);
                } else if entry_name(&path) != ".aria2.lock" {
                    let path = path.strip_prefix(self.dir.path().join(below)).unwrap();
                    found.insert(path.to_string_lossy().replace('\\', "/"));
                }
            }
        }
        found
    }
}

fn added(response: BackendResponse) -> PathweftAddResult {
    match response {
        BackendResponse::PathweftAdd(result) => result,
        other => panic!("the add answered {other:?}"),
    }
}

async fn within(what: &str, mut done: impl FnMut() -> bool) {
    let waiting = async {
        while !done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
    };
    let limit = tokio::time::timeout(Duration::from_secs(20), waiting);
    assert!(limit.await.is_ok(), "waited in vain for {what}");
}

/// The events from now on. All tests of the program share one channel that keeps only the newest, so they are taken off it at once.
fn events_from_now() -> tokio::sync::mpsc::UnboundedReceiver<DownloadNotification> {
    let mut events = DownloadEventHooks::shared().subscribe();
    let (sender, receiver) = tokio::sync::mpsc::unbounded_channel();
    tokio::spawn(async move {
        while let Ok(event) = events.recv().await {
            if sender.send(event).is_err() {
                break;
            }
        }
    });
    receiver
}

fn sent(seed: &Seed) -> usize {
    seed.sent.lock().unwrap().len()
}

/// The pieces of which the peer sent something.
fn sent_pieces(seed: &Seed) -> BTreeSet<usize> {
    let sent = seed.sent.lock().unwrap();
    sent.iter().map(|(piece, _)| *piece as usize).collect()
}

fn entry_name(path: &Path) -> &str {
    path.file_name().unwrap().to_str().unwrap()
}

fn names(list: &[&str]) -> BTreeSet<String> {
    list.iter().map(|name| name.to_string()).collect()
}

fn read(path: &Path) -> Vec<u8> {
    std::fs::read(path).unwrap_or_else(|error| panic!("{}: {error}", path.display()))
}
