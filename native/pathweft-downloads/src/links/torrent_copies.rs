//! What happens when a file of a torrent is complete (TORR-07, TORR-09): it is noted as finished, and copied where else it was asked for. The
//! engine runs in this process and tells it at once; after a start, or when its events were too many, the states are read once.

use super::torrent_files::{FileId, Kept, TorrentFile, chosen};
use super::{Links, now};
use crate::rpc_client::CallError;
use aria2_core::engine::bittorrent::torrent::part_file::PartFile;
use aria2_core::engine::download_event_hooks::{DownloadEventHooks, DownloadEventStream, DownloadNotification};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::HashSet;
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::Ordering::SeqCst;
use tokio::sync::broadcast::error::RecvError;
use tokio::sync::watch;

/// The engine's part files, in the service's own folder: what a piece brings of files nobody chose.
pub const PARTS: &str = "parts";
/// A copy has this ending until it is whole.
const UNFINISHED: &str = ".pathweft-copy";

/// Another place for a file that the engine writes only once.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Copy {
    pub index: usize,
    pub path: PathBuf,
    /// Where the engine has it: the copy is made also when the download is off the list by then.
    #[serde(default)]
    pub from: PathBuf,
    /// The file is complete and checked.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub ready: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub made: bool,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub error: String,
}

impl Copy {
    pub(super) fn new(index: usize, path: PathBuf, file: &TorrentFile) -> Self {
        Self { index, path, from: file.place.clone(), ready: file.state == "complete", ..Default::default() }
    }

    fn open(&self) -> bool {
        self.ready && !self.made && self.error.is_empty()
    }
}

impl Kept {
    /// These files are complete. True when that is news for a copy.
    fn complete(&mut self, files: &[&TorrentFile]) -> bool {
        let mut news = false;
        for c in self.copies.iter_mut().filter(|c| !c.ready) {
            if let Some(f) = files.iter().find(|f| f.index == c.index) {
                (c.ready, news) = (true, true);
                c.from.clone_from(&f.place);
            }
        }
        news
    }
}

impl Links {
    pub(super) async fn torrent_loop(self: Arc<Self>, mut events: DownloadEventStream, mut shutdown: watch::Receiver<bool>) {
        self.retry_copies();
        self.read_all_files().await;
        let copies = tokio::spawn(Arc::clone(&self).copy_loop(shutdown.clone()));
        loop {
            tokio::select! {
                stop = shutdown.changed() => if stop.is_err() || *shutdown.borrow() { break },
                event = events.recv() => match event {
                    Ok(DownloadNotification::FileComplete { gid, file_index }) => self.file_complete(&gid, file_index + 1).await,
                    Ok(DownloadNotification::MetadataResolved(e)) => {
                        if let [one] = e.download_gids[..] {
                            self.torrent_moved(&e.metadata_gid.to_hex_string(), &one.to_hex_string());
                        }
                    }
                    Ok(_) => {}
                    Err(RecvError::Lagged(_)) => self.read_all_files().await,
                    Err(RecvError::Closed) => break,
                },
            }
        }
        self.torrents.stop.store(true, SeqCst);
        let _ = copies.await;
    }

    /// The events of the engine, from before its first download can end.
    pub(super) fn engine_events() -> DownloadEventStream {
        DownloadEventHooks::shared().subscribe()
    }

    fn torrent_moved(&self, old: &str, new: &str) {
        if old == new {
            return;
        }
        let mut s = self.store();
        let Some(t) = s.torrents.iter_mut().find(|t| t.gid == old) else { return };
        t.gid = new.into();
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
    }

    async fn file_complete(&self, gid: &str, index: usize) {
        const KEYS: &[&str] = &["gid", "status", "infoHash", "bittorrent", "pathweftFiles"];
        for _ in 0..5 {
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(KEYS)]).await {
                Ok(d) => return self.files_complete(&d, Some(index)),
                // It is no download of this list, or gone already.
                Err(CallError::Rejected(_)) => return,
                Err(CallError::Uncertain(_)) => tokio::time::sleep(std::time::Duration::from_secs(1)).await,
            }
        }
        self.read_all_files().await;
    }

    /// Takes the complete files of a torrent over, or only this one.
    fn files_complete(&self, d: &Value, only: Option<usize>) {
        let gid = d["gid"].as_str().unwrap_or("");
        let files = chosen(d);
        let files: Vec<&TorrentFile> = files.iter().filter(|f| f.state == "complete" && only.is_none_or(|n| n == f.index)).collect();
        if files.is_empty() {
            return;
        }
        if d["pathweftFiles"]["count"].as_u64().is_some_and(|n| n > 1) {
            let set = d["bittorrent"]["info"]["name"].as_str().unwrap_or("");
            for f in &files {
                let id = FileId { gid: gid.into(), index: f.index }.to_string();
                self.finished.note_file(id, &f.place, f.length, now(), only.is_none().then_some(set));
            }
            self.finished.flush();
        }
        let hash = d["infoHash"].as_str().unwrap_or("");
        let waits = self.store().torrent(gid, hash).is_some_and(|t| t.copies.iter().any(|c| !c.ready));
        if waits {
            let mut news = false;
            // Not written it is ready all the same: the next start reads the state again.
            let _ = self.keep_torrent(gid, hash, |t| news = t.complete(&files));
            if news {
                self.torrents.copies.notify_one();
            }
        }
    }

    /// The states of all files, once: what became complete while nobody listened.
    pub(super) async fn read_all_files(&self) {
        let rows = loop {
            match self.everything().await {
                Ok(rows) => break rows,
                Err(_) if self.torrents.stop.load(SeqCst) => return,
                Err(_) => tokio::time::sleep(std::time::Duration::from_secs(1)).await,
            }
        };
        rows.iter().filter(|d| d["infoHash"].is_string()).for_each(|d| self.files_complete(d, None));
        self.torrents.copies.notify_one();
    }

    /// A copy that failed is tried again at each start.
    fn retry_copies(&self) {
        let mut s = self.store();
        s.torrents.iter_mut().flat_map(|t| &mut t.copies).for_each(|c| c.error.clear());
    }

    async fn copy_loop(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        loop {
            self.make_copies().await;
            tokio::select! {
                stop = shutdown.changed() => if stop.is_err() || *shutdown.borrow() { return },
                _ = self.torrents.copies.notified() => {}
            }
        }
    }

    pub(super) async fn make_copies(self: &Arc<Self>) {
        loop {
            let next = self.store().torrents.iter().find_map(|t| t.copies.iter().find(|c| c.open()).map(|c| (t.gid.clone(), t.hash.clone(), c.clone())));
            let Some((gid, hash, copy)) = next else { return };
            let (links, one) = (Arc::clone(self), copy.clone());
            let done = tokio::task::spawn_blocking(move || copy_file(&one.from, &one.path, &|| links.torrents.stop.load(SeqCst))).await.unwrap_or_else(|e| Err(e.to_string()));
            if self.torrents.stop.load(SeqCst) && done.is_err() {
                return; // made at the next start
            }
            let kept = self.keep_torrent(&gid, &hash, |t| {
                if let Some(c) = t.copies.iter_mut().find(|c| c.index == copy.index && c.path == copy.path) {
                    match &done {
                        Ok(at) => (c.made, c.path) = (true, at.clone()),
                        Err(e) => c.error.clone_from(e),
                    }
                }
            });
            if kept.is_err() {
                return; // it is looked at again with the next file or start
            }
        }
    }

    /// What is kept of torrents that are off the list goes, but not a copy that is still to be made.
    pub(super) async fn forget_torrents(&self) {
        let _turn = self.torrents.turn.lock().await;
        if self.store().torrents.is_empty() {
            return;
        }
        let Ok(all) = self.everything().await else { return };
        let mut s = self.store();
        let before = s.torrents.clone();
        let moving: HashSet<String> = s.in_moves().cloned().collect();
        s.torrents.retain_mut(|t| {
            let row = all.iter().find(|d| !t.hash.is_empty() && d["infoHash"].as_str().is_some_and(|h| h.eq_ignore_ascii_case(&t.hash)) || d["gid"] == t.gid.as_str());
            // An add whose answer was lost arrived all the same.
            if let Some(gid) = row.and_then(|d| d["gid"].as_str()).filter(|_| t.gid.is_empty()) {
                t.gid = gid.into();
            }
            row.is_some() || moving.contains(&t.gid) || t.copies.iter().any(Copy::open)
        });
        if s.torrents != before && let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            s.torrents = before;
        }
    }

    /// The part files of torrents that are off the list, of a failed one for example. Listed first: one that is made meanwhile is not among them.
    pub(super) async fn drop_parts(&self) {
        let Ok(files) = std::fs::read_dir(self.dir.join(PARTS)) else { return };
        let parts: Vec<PathBuf> = files.flatten().map(|f| f.path()).filter(|p| p.extension().is_some_and(|e| e == "part")).collect();
        if parts.is_empty() {
            return;
        }
        let Ok(all) = self.everything().await else { return };
        let hashes: HashSet<String> = all.iter().filter_map(|d| d["infoHash"].as_str()).map(str::to_ascii_lowercase).collect();
        for p in parts {
            if p.file_stem().and_then(|n| n.to_str()).is_some_and(|h| !hashes.contains(&h.to_ascii_lowercase())) {
                // One that the engine has open stays.
                let _ = PartFile::remove_if_unused(&p, None);
            }
        }
    }
}

fn same(a: &Path, b: &Path) -> bool {
    let size = |p: &Path| std::fs::metadata(p).ok().filter(|m| m.is_file()).map(|m| m.len());
    if size(a).is_none() || size(a) != size(b) {
        return false;
    }
    let (Ok(mut a), Ok(mut b)) = (std::fs::File::open(a), std::fs::File::open(b)) else { return false };
    let (mut x, mut y) = (vec![0; 1 << 20], vec![0; 1 << 20]);
    loop {
        let Ok(n) = a.read(&mut x) else { return false };
        if n == 0 {
            return true;
        }
        if b.read_exact(&mut y[..n]).is_err() || x[..n] != y[..n] {
            return false;
        }
    }
}

/// `name`, or `name (2)` when another file has it.
fn free(folder: &Path, name: &str) -> PathBuf {
    let (stem, ext) = name.rsplit_once('.').filter(|(s, _)| !s.is_empty()).map_or((name, String::new()), |(s, e)| (s, format!(".{e}")));
    let named = |n: u32| folder.join(if n == 1 { name.to_string() } else { format!("{stem} ({n}){ext}") });
    (1..).map(named).find(|p| !p.exists()).unwrap_or_else(|| folder.join(name))
}

/// Beside its place under another name, then under its own: what has the name is whole. Gives the path it has; another file is never written over.
pub(super) fn copy_file(from: &Path, to: &Path, stop: &dyn Fn() -> bool) -> Result<PathBuf, String> {
    let failed = |e: std::io::Error| format!("The copy to {} failed: {e}", to.display());
    let (Some(folder), Some(name)) = (to.parent(), to.file_name().and_then(|n| n.to_str())) else { return Err("The place for the copy is no file".into()) };
    std::fs::create_dir_all(folder).map_err(failed)?;
    let unfinished = folder.join(format!("{name}{UNFINISHED}"));
    if same(from, to) {
        let _ = std::fs::remove_file(&unfinished);
        return Ok(to.into());
    }
    let written = (|| {
        let (mut source, mut target) = (std::fs::File::open(from)?, std::fs::File::create(&unfinished)?);
        let mut part = vec![0; 1 << 20];
        loop {
            if stop() {
                return Err(std::io::Error::other("the service stops"));
            }
            let n = source.read(&mut part)?;
            if n == 0 {
                return target.sync_all();
            }
            target.write_all(&part[..n])?;
        }
    })();
    let named = written.and_then(|()| {
        let at = free(folder, name);
        std::fs::rename(&unfinished, &at).map(|()| at)
    });
    named.map_err(|e| {
        let _ = std::fs::remove_file(&unfinished);
        failed(e)
    })
}
