//! What happens when a file of a torrent is complete (TORR-07, TORR-09): it is noted as finished, and copied where else it was asked for. The
//! engine runs in this process and tells it at once; after a start, or when its events were too many, the states are read once.

use super::torrent_files::{FileId, Kept, TorrentFile, chosen};
use super::{Links, Store, key_of, now};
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
/// A copy has a name of its own with this ending until it is whole.
const UNFINISHED: &str = ".pathweft-copy";

/// Another place for a file that the engine writes only once.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Copy {
    pub index: usize,
    /// The place that was asked for.
    pub path: PathBuf,
    /// Where it lies: under a name beside that one when another file has it.
    #[serde(default, skip_serializing_if = "is_none")]
    pub at: PathBuf,
    /// The file it is written into, so that one of an interrupted run is known as ours.
    #[serde(default, skip_serializing_if = "is_none")]
    pub unfinished: PathBuf,
    /// The owner himself asked for this place.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub own: bool,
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

/// Why the files of a torrent are looked at.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum Look {
    /// The first time after a start, or when events were missed.
    Start,
    /// The engine told that this one is complete.
    File(usize),
    /// Again and again: an event can be lost.
    Round,
}

fn is_none(p: &Path) -> bool {
    p.as_os_str().is_empty()
}

/// A further place of a file, for the programs.
#[derive(Debug, Clone, PartialEq, Eq)]
#[allow(dead_code)] // read by the programs
pub(super) struct Placed {
    pub asked: PathBuf,
    /// Where it lies, once it is there.
    pub path: Option<PathBuf>,
    pub done: bool,
    pub error: Option<String>,
}

impl Copy {
    pub(super) fn new(index: usize, path: PathBuf, file: &TorrentFile, own: bool) -> Self {
        Self { index, path, own, from: file.place.clone(), ready: file.state == "complete", ..Default::default() }
    }

    pub(super) fn place(&self) -> &Path {
        if is_none(&self.at) { &self.path } else { &self.at }
    }

    pub(super) fn is(&self, index: usize, asked: &Path) -> bool {
        self.index == index && key_of(&self.path.to_string_lossy()) == key_of(&asked.to_string_lossy())
    }

    fn open(&self) -> bool {
        self.ready && !self.made && self.error.is_empty()
    }
}

impl Kept {
    /// These files are complete. True when that is news for a copy.
    pub(super) fn complete(&mut self, files: &[&TorrentFile]) -> bool {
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
        let copies = tokio::spawn(Arc::clone(&self).copy_loop(shutdown.clone()));
        let follow = async {
            self.read_all_files().await;
            loop {
                match events.recv().await {
                    Ok(DownloadNotification::FileComplete { gid, file_index }) => self.file_complete(&gid, file_index + 1).await,
                    Ok(DownloadNotification::MetadataResolved(e)) => {
                        if let [one] = e.download_gids[..] {
                            self.torrent_moved(&e.metadata_gid.to_hex_string(), &one.to_hex_string());
                            self.place_files(&one.to_hex_string()).await;
                        }
                    }
                    Ok(_) => {}
                    Err(RecvError::Lagged(_)) => self.read_all_files().await,
                    Err(RecvError::Closed) => break,
                }
            }
        };
        // Whatever it waits for: the engine may be gone by now.
        tokio::select! {
            _ = follow => {}
            _ = async { while !*shutdown.borrow_and_update() { if shutdown.changed().await.is_err() { break } } } => {}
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
        if s.torrent(old).is_none() {
            return;
        }
        s.torrent_goes_on(old, new);
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
    }

    async fn file_complete(&self, gid: &str, index: usize) {
        const KEYS: &[&str] = &["gid", "status", "infoHash", "bittorrent", "pathweftFiles"];
        for _ in 0..5 {
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(KEYS)]).await {
                Ok(d) => return self.files_complete(&d, Look::File(index)),
                // It is no download of this list, or gone already.
                Err(CallError::Rejected(_)) => return,
                Err(CallError::Uncertain(_)) => tokio::time::sleep(std::time::Duration::from_secs(1)).await,
            }
        }
        self.read_all_files().await;
    }

    /// Takes the complete files of a torrent over, or only the one that was told.
    pub(super) fn files_complete(&self, d: &Value, look: Look) {
        let gid = d["gid"].as_str().unwrap_or("");
        let files = chosen(d);
        let files: Vec<&TorrentFile> = files.iter().filter(|f| f.state == "complete" && !matches!(look, Look::File(n) if n != f.index)).collect();
        if look == Look::Round {
            self.finished.see_only(gid, &files);
        }
        if files.is_empty() {
            return;
        }
        if d["pathweftFiles"]["count"].as_u64().is_some_and(|n| n > 1) {
            let set = d["bittorrent"]["info"]["name"].as_str().unwrap_or("");
            for f in files.iter().filter(|f| look != Look::Round || !self.finished.has_seen(gid, f)) {
                let id = FileId { gid: gid.into(), index: f.index }.to_string();
                self.finished.note_file(id, f, now(), set, look);
            }
            self.finished.flush();
        }
        let hash = d["infoHash"].as_str().unwrap_or("");
        let waits = self.store().torrent(gid).is_some_and(|t| t.copies.iter().any(|c| !c.ready));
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
                Err(_) => tokio::time::sleep(std::time::Duration::from_secs(1)).await,
            }
        };
        self.settle_kept(|s| s.arrived(&rows));
        rows.iter().filter(|d| d["infoHash"].is_string()).for_each(|d| self.files_complete(d, Look::Start));
        let open: Vec<String> = self.store().torrents.iter().filter(|t| !t.requests.is_empty()).map(|t| t.gid.clone()).collect();
        for gid in open {
            self.place_files(&gid).await;
        }
        self.torrents.copies.notify_one();
    }

    /// A copy that failed is tried again at each start.
    fn retry_copies(&self) {
        let mut s = self.store();
        s.torrents.iter_mut().flat_map(|t| &mut t.copies).for_each(|c| c.error.clear());
    }

    async fn copy_loop(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        loop {
            let unplaced = std::mem::take(&mut *self.torrents.unplaced.lock().unwrap_or_else(|e| e.into_inner()));
            for gid in unplaced {
                self.place_files(&gid).await;
            }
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
            let folder = copy.path.parent().unwrap_or(&copy.path);
            let unfinished = folder.join(format!(".{}{UNFINISHED}", hex::encode(rand::random::<[u8; 8]>())));
            // Written down first: one that a stop leaves behind is known as ours at the next start.
            let kept = self.keep_torrent(&gid, &hash, |t| {
                if let Some(c) = t.copies.iter_mut().find(|c| c.is(copy.index, &copy.path)) {
                    c.unfinished.clone_from(&unfinished);
                }
            });
            if kept.is_err() {
                return; // it is looked at again with the next file or start
            }
            let (links, one, of) = (Arc::clone(self), copy.clone(), gid.clone());
            let done = tokio::task::spawn_blocking(move || links.make_copy(&of, &one, &unfinished)).await.unwrap_or_else(|e| Err(e.to_string()));
            let Err(error) = done else { continue };
            if self.torrents.stop.load(SeqCst) {
                return; // made at the next start
            }
            let gid = self.store().id_now(&gid);
            let kept = self.keep_torrent(&gid, &hash, |t| {
                if let Some(c) = t.copies.iter_mut().find(|c| c.is(copy.index, &copy.path)) {
                    c.error = error;
                }
            });
            if kept.is_err() {
                return;
            }
        }
    }

    /// Written beside its place under a name nobody has, then given its own: what has that name is whole.
    pub(super) fn make_copy(&self, gid: &str, copy: &Copy, unfinished: &Path) -> Result<(), String> {
        let failed = |e: std::io::Error| format!("The copy to {} failed: {e}", copy.path.display());
        if !is_none(&copy.unfinished) {
            let _ = std::fs::remove_file(&copy.unfinished);
        }
        std::fs::create_dir_all(copy.path.parent().ok_or("The place for the copy is no file")?).map_err(failed)?;
        if same(&copy.from, &copy.path) {
            return self.publish(gid, copy, || Ok(copy.path.clone())).map_err(failed);
        }
        let mut target = std::fs::File::options().write(true).create_new(true).open(unfinished).map_err(failed)?;
        let written = write_copy(&copy.from, &mut target, &|| self.torrents.stop.load(SeqCst));
        drop(target);
        let named = written.and_then(|()| self.publish(gid, copy, || name_new(unfinished, &copy.path)));
        // Gone already when it has its name; still there when it failed or nobody wants it any more.
        let _ = std::fs::remove_file(unfinished);
        named.map_err(failed)
    }

    /// Under the lock of the list: a place that is withdrawn is either gone from it by now, or withdrawn after its copy was made.
    fn publish(&self, gid: &str, copy: &Copy, name: impl FnOnce() -> std::io::Result<PathBuf>) -> std::io::Result<()> {
        let mut s = self.store();
        let now = s.id_now(gid);
        let Some(c) = s.torrents.iter_mut().filter(|t| t.gid == gid || t.gid == now).flat_map(|t| &mut t.copies).find(|c| c.is(copy.index, &copy.path)) else { return Ok(()) };
        c.at = name()?;
        c.made = true;
        c.unfinished = PathBuf::new();
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
        Ok(())
    }

    /// The further places of a file, beside the one where the engine has it.
    #[allow(dead_code)] // read by the programs
    pub(super) fn copies_of(&self, gid: &str, index: usize) -> Vec<Placed> {
        let s = self.store();
        let gid = s.id_now(gid);
        let copies = s.torrent(&gid).into_iter().flat_map(|t| &t.copies).filter(|c| c.index == index);
        copies.map(|c| Placed { asked: c.path.clone(), path: c.made.then(|| c.place().into()), done: c.made, error: Some(c.error.clone()).filter(|e| !e.is_empty()) }).collect()
    }

    /// No program wants the copy at this place any more. One that the owner asked for himself stays, and so does what lies there already.
    #[allow(dead_code)] // called by the programs
    pub(super) fn withdraw_place(&self, gid: &str, index: usize, asked: &Path) -> Result<(), String> {
        let gid = self.store().id_now(gid);
        self.keep_torrent(&gid, "", |t| t.copies.retain(|c| c.own || !c.is(index, asked))).map(|_| ())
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
        s.arrived(&all);
        s.torrents.retain(|t| {
            all.iter().any(|d| d["gid"] == t.gid.as_str()) || moving.contains(&t.gid) || t.copies.iter().any(Copy::open)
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

fn write_copy(from: &Path, target: &mut std::fs::File, stop: &dyn Fn() -> bool) -> std::io::Result<()> {
    let mut source = std::fs::File::open(from)?;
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
}

/// Gives the file the name `to`, or `name (2)` when another one has it. Never over another file, also not over one that came this moment.
fn name_new(file: &Path, to: &Path) -> std::io::Result<PathBuf> {
    let (Some(folder), Some(name)) = (to.parent(), to.file_name().and_then(|n| n.to_str())) else { return Err(std::io::ErrorKind::InvalidInput.into()) };
    let (stem, ext) = name.rsplit_once('.').filter(|(s, _)| !s.is_empty()).map_or((name, String::new()), |(s, e)| (s, format!(".{e}")));
    let mut n = 1;
    loop {
        let at = if n == 1 { to.to_path_buf() } else { folder.join(format!("{stem} ({n}){ext}")) };
        match rename_new(file, &at) {
            Ok(()) => return Ok(at),
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => n += 1,
            Err(e) => return Err(e),
        }
    }
}

/// `std::fs::rename` would write over a file that has the name.
fn rename_new(from: &Path, to: &Path) -> std::io::Result<()> {
    use std::os::windows::ffi::OsStrExt;
    let wide = |p: &Path| std::path::absolute(p).map(|p| p.as_os_str().encode_wide().chain([0]).collect::<Vec<u16>>());
    let (from, to) = (wide(from)?, wide(to)?);
    // SAFETY: both end with a zero and live until the call returns.
    if unsafe { windows_sys::Win32::Storage::FileSystem::MoveFileExW(from.as_ptr(), to.as_ptr(), 0) } == 0 {
        return Err(std::io::Error::last_os_error());
    }
    Ok(())
}

impl Store {
    /// Adds whose answer was lost arrived all the same. With several downloads of that torrent nobody can say which one it was.
    fn arrived(&mut self, all: &[Value]) {
        let open: Vec<String> = self.torrents.iter().filter(|t| t.gid.is_empty()).map(|t| t.hash.clone()).collect();
        for hash in open {
            let mut rows = all.iter().filter(|d| d["infoHash"].as_str().is_some_and(|h| h.eq_ignore_ascii_case(&hash)));
            if let (Some(gid), None) = (rows.next().and_then(|d| d["gid"].as_str()), rows.next()) {
                self.adopt(gid, &hash);
            }
        }
    }

    /// The id that a download has now.
    pub(super) fn id_now(&self, gid: &str) -> String {
        self.moved.get(gid).map_or_else(|| gid.to_string(), |(to, _)| to.clone())
    }
}
