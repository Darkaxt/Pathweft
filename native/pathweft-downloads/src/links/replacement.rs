//! A stopped engine row has one replacement owner until the queue is durable.

use super::programs::without_files;
use super::mirrors::{folder_and_name, site_name};
use super::retry::size_again;
use super::torrent_add::{hash_in, same_place};
use super::torrent_files::{PLACES, SELECT, TorrentFile, Want, as_lines, by_file, chosen, list, listed};
use super::engine::{NOT_THE_FILE, done};
use super::{Handed, Job, Links, Moving, Source, Store, now, path_key, plain_error};
use crate::modules::preserved_download_options;
use crate::resolver::text::signed_in;
use crate::rpc_client::{CallError, RpcClient};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Arc, OnceLock, Weak};

#[derive(Clone, Copy)]
pub(super) enum Next {
    Refresh,
    RestartFromZero,
    Restart,
    Mirror(usize),
    /// The same address after so many seconds; the row's note says why (DL-46).
    Later(u64),
    /// A successful engine result that is a page instead of the promised file.
    BadPage(Option<usize>),
}

/// The engine's word for the file a download has claimed (DL-38). It goes on with that file, whatever other name it was given.
pub(super) const OUTPUT: &str = "pathweft-output";
/// The exact size a file was found with (DL-38), for the engine where the site tells it none.
pub(super) const SIZE: &str = "pathweft-size";

/// While a page may still have the file's name, nothing is written over it and nothing goes on with it.
const ANOTHER_NAME: [(&str, &str); 3] = [("continue", "false"), ("allow-overwrite", "false"), ("auto-file-renaming", "true")];

/// The one owner of every download that is added again, for the parts of the service beside it.
static LINKS: OnceLock<Weak<Links>> = OnceLock::new();

/// Byparr's or a site sign-in's new try in place of a failed row. Refused while something else replaces the row.
pub(crate) async fn add_instead(rpc: &RpcClient, gid: &str, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
    let Some(links) = LINKS.get().and_then(Weak::upgrade) else { return rpc.add_uri(uris, options).await };
    links.replace_if_failed(gid, uris, options).await
}

/// How long a list read before a change may still be on its way.
pub(super) const RECENT: u64 = 60;
/// An add whose answer was lost may still arrive so long after.
pub(super) const LATE: u64 = 30;

/// An id for the engine. Its own start with the clock, far above these, so the two never meet.
pub(super) fn engine_id() -> String {
    const FROM: u64 = 1 << 40;
    format!("{:016x}", FROM + rand::random::<u64>() % ((1 << 50) - FROM))
}

/// The engine's words for an id it does not have; any other refusal says nothing about the row.
pub(super) fn not_there(refusal: &str) -> bool {
    refusal.contains("is not found") || refusal.contains("No such download")
}

/// A failed row as its next try needs it. Nothing in it is a password.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub(super) struct Row {
    dir: PathBuf,
    /// Empty while no answer has given it.
    name: String,
    #[serde(serialize_with = "super::in_memory::written")]
    options: Map<String, Value>,
    size: u64,
    /// The address of a plain link; what came from a site or another list has its source there.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    url: Option<String>,
}

/// What the owner wants of a download that joins another one, and how the programs get theirs when that is not known yet.
type Joins = (Vec<Want>, Option<Later>);

impl Row {
    /// The options of a new start, into the file it had: the engine may have chosen another name than was asked for (#502). Something whole under its name, with no word of what it is, is neither gone on with nor written over.
    fn anew(&self) -> Map<String, Value> {
        let mut options = self.options.clone();
        options.insert("dir".into(), json!(self.dir));
        if !self.name.is_empty() {
            options.insert("out".into(), json!(self.name));
        }
        let file = self.dir.join(&self.name);
        if !self.name.is_empty() && file.exists() && !file.with_file_name(format!("{}.aria2", self.name)).exists() {
            options.remove(OUTPUT);
            options.extend(ANOTHER_NAME.map(|(k, v)| (k.to_string(), json!(v))));
        }
        options
    }
}

/// How the programs get their files of a torrent that failed before its description came and joins another download.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct Later {
    pub(super) dir: PathBuf,
    /// None for all.
    pub(super) files: Vec<usize>,
    /// The id that the add was given: another one is the download it joined.
    #[serde(default)]
    pub(super) own: String,
}

pub(super) struct Replacement<'a> {
    links: &'a Links,
    gid: &'a str,
}

impl Drop for Replacement<'_> {
    fn drop(&mut self) {
        self.links.again.lock().unwrap_or_else(|e| e.into_inner()).remove(self.gid);
    }
}

impl Links {
    pub(super) fn reserve_replacement<'a>(&'a self, gid: &'a str) -> Option<Replacement<'a>> {
        if !self.again.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string()) {
            return None;
        }
        let mine = Replacement { links: self, gid };
        let s = self.store();
        // One that is still a job is its hand-over's alone (#484), and both rows of an open move are the move's (#495).
        (!s.replaced.contains(gid) && !s.in_moves().any(|g| g == gid) && !s.adding().any(|g| g == gid)).then_some(mine)
    }

    /// Which of these rows go on under another id: those of a move that is open or not cleared up, and those the engine does not have any
    /// more, as it keeps a failed one until its move is closed (#501).
    pub async fn moved_on(&self, gids: Vec<String>) -> std::collections::HashSet<String> {
        let mut on = std::collections::HashSet::new();
        for gid in gids {
            let listed = { let s = self.store(); s.moving.contains_key(&gid) || s.replaced.contains(&gid) };
            if listed || matches!(self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await, Err(CallError::Rejected(e)) if not_there(&e)) {
                on.insert(gid);
            }
        }
        on
    }

    /// From now on `add_instead` goes through this list.
    pub fn serve_modules(self: &Arc<Self>) {
        let _ = LINKS.set(Arc::downgrade(self));
    }

    /// The one way the list gets on the disk.
    pub(super) fn write(&self, s: &mut Store) -> Result<(), String> {
        s.split_headers();
        let Store { jobs, stages, .. } = &mut *s;
        stages.retain(|id, _| jobs.iter().any(|job| job.id == *id));
        crate::modules::write_json_atomic(&self.dir.join("links.json"), &*s)?;
        s.torbox_recovery_dirty = false;
        Ok(())
    }

    /// Module replacement under one reservation: revalidates the old row is still failed before adding (#413).
    pub(super) async fn replace_if_failed(&self, gid: &str, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        let Some(_reservation) = self.reserve_replacement(gid) else {
            return Err(CallError::Rejected("This download is being added again already".into()));
        };
        let Some(d) = self.rpc.tell_status(gid).await.ok().filter(|d| d["status"] == "error") else {
            return Err(CallError::Rejected("This download goes on already".into()));
        };
        let mut options = options.clone();
        self.believe(gid, &d, &mut options);
        // The sign-in is the one kept for the site, not the link's own: started again the link meets the same 401 and gets it again (#501).
        let own: Map<String, Value> = options.iter().filter(|(k, _)| !matches!(k.as_str(), "http-user" | "ftp-user")).map(|(k, v)| (k.clone(), v.clone())).collect();
        self.move_with(gid, &self.files_now(gid, &d).await, self.row_of(gid, &d, uris, &own), uris, &options, (Vec::new(), None)).await
    }

    /// Adds a failed row again under an id that is written down first. The caller holds its reservation. `d`: the row as the engine told it.
    pub(super) async fn move_in_engine(&self, gid: &str, d: &Value, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        let mut options = options.clone();
        let row = self.row_of(gid, d, uris, &options);
        let files = self.files_now(gid, d).await;
        self.programs.follow_names(gid, &files);
        let joins = self.keep_places(gid, d, &mut options).await.map_err(CallError::Rejected)?;
        let bare: Vec<String> = if joins.1.is_some() { uris.iter().map(|u| without_files(u)).collect() } else { uris.to_vec() };
        self.move_with(gid, &files, row, &bare, &options, joins).await
    }

    /// The torrent will join another download of it (TORR-12), perhaps in another folder: its files stay where they were to be. Tells
    /// which it wants, and where. What it has hidden is not asked for again.
    async fn keep_places(&self, gid: &str, d: &Value, options: &mut Map<String, Value>) -> Result<Joins, String> {
        let Some(there) = self.held(&hash_in(d)).await?.filter(|there| there["gid"] != gid) else { return Ok(Default::default()) };
        let mut places = by_file(options.get(PLACES).and_then(Value::as_str).unwrap_or(""));
        let had = self.wanted_by(gid, &there, options, &places).await?;
        for w in &had {
            if let Some(place) = &w.place {
                places.entry(w.index).or_insert_with(|| place.to_string_lossy().into_owned());
            }
        }
        if !had.is_empty() && d["bittorrent"]["info"].is_object() {
            options.insert(SELECT.into(), json!(list(had.iter().map(|w| w.index))));
        }
        options.insert(PLACES.into(), json!(as_lines(&places)));
        if d["bittorrent"]["info"].is_object() || !self.programs.has_download(gid) {
            return Ok((had, None));
        }
        let text = |name: &str| options.get(name).and_then(Value::as_str).unwrap_or("");
        let later = Later { dir: text("dir").into(), files: listed(text(SELECT)).into_iter().collect(), own: String::new() };
        // Only what is the owner's goes with the add.
        let named = there["bittorrent"]["info"].is_object();
        let his = if named { (!had.is_empty()).then(|| had.iter().map(|w| w.index).collect()) } else { self.asked_for(gid) };
        match his {
            Some(files) if !files.is_empty() => drop(options.insert(SELECT.into(), json!(list(files)))),
            Some(_) => drop(options.remove(SELECT)),
            None => {
                options.remove(SELECT);
                options.remove(PLACES);
                options.insert("pause-metadata".into(), json!("true"));
            }
        }
        Ok((had, Some(later)))
    }

    /// The chosen files of a torrent. A row that was read without naming its keys does not have them.
    async fn files_now(&self, gid: &str, d: &Value) -> Vec<TorrentFile> {
        if !d["infoHash"].is_string() {
            return Vec::new();
        }
        self.rpc.tell_status_of(gid, &["status", "bittorrent", "pathweftFiles"]).await.map(|d| chosen(&d)).unwrap_or_default()
    }

    async fn move_with(&self, gid: &str, files: &[TorrentFile], row: Option<Row>, uris: &[String], options: &Map<String, Value>, (had, later): Joins) -> Result<String, CallError> {
        let to = engine_id();
        let mut options = super::in_memory::whole(options.clone());
        options.insert("gid".into(), json!(to));
        // The engine hands over what the old one carries beside its options: a torrent's description and web seeds (#824), the
        // parts to remove at the end (#885).
        options.insert("pathweft-reuse-metadata".into(), json!(gid));
        // Before the add: the new row can tell its files at once.
        self.finished.hand_over(gid, &to, files);
        {
            let mut s = self.store();
            s.moving.insert(gid.into(), Moving { to: to.clone(), since: now(), row });
            if !had.is_empty() {
                s.joins.insert(gid.into(), had);
            }
            if let Some(later) = later {
                s.later.insert(gid.into(), Later { own: to.clone(), ..later });
            }
            if let Err(e) = self.write(&mut s) {
                s.moving.remove(gid);
                s.joins.remove(gid);
                s.later.remove(gid);
                return Err(CallError::Rejected(e));
            }
        }
        self.share_owned();
        let mut to = to;
        match self.rpc.add_uri(uris, &options).await {
            // A torrent joined the download that has it (TORR-12).
            Ok(there) if there != to => {
                to = there;
                let mut s = self.store();
                if let Some(m) = s.moving.get_mut(gid) {
                    m.to.clone_from(&to);
                }
                if let Err(e) = self.write(&mut s) {
                    tracing::warn!("{e}");
                }
            }
            Ok(_) => {}
            Err(CallError::Rejected(e)) => {
                self.not_moved(gid);
                return Err(CallError::Rejected(e));
            }
            // It may have arrived, or still arrive: `settle_moving` finds out.
            Err(e) => if self.rpc.call_checked("aria2.tellStatus", vec![json!(to)]).await.is_err() { return Err(e) },
        }
        self.finish_move(gid, &to).await;
        Ok(to)
    }

    /// Made of what the caller has at hand, so nothing can fail (#494). None only for a torrent, and for a plain link with a sign-in,
    /// which is not written down.
    fn row_of(&self, gid: &str, d: &Value, uris: &[String], options: &Map<String, Value>) -> Option<Row> {
        if d.get("infoHash").is_some() {
            return None;
        }
        let set = |k: &str| options.get(k).and_then(Value::as_str).filter(|v| !v.is_empty());
        // What came from a site has its page in the list; its direct address may let anybody in.
        let url = if self.store().downloads.contains_key(gid) {
            None
        } else {
            Some(uris.first().filter(|u| set("http-user").is_none() && set("ftp-user").is_none() && !signed_in(u))?.clone())
        };
        let (dir, name) = folder_and_name(d).unwrap_or_else(|| (d["dir"].as_str().or(set("dir")).unwrap_or("").into(), String::new()));
        let own = preserved_download_options(&options.clone().into_iter().collect(), &BTreeMap::new());
        Some(Row { dir, name, options: super::in_memory::split(super::in_memory::whole(own)), size: size_again(d, options), url })
    }

    /// The same for a plain link of the engine's own: it is added once more under the id the open move has for it, so Byparr and the site
    /// sign-ins go on looking after it (#501). False when it is another kind, or the engine refuses it: then it is shown as a waiting one.
    async fn added_again(&self, gid: &str, m: &Moving) -> bool {
        let Some((row, url)) = m.row.as_ref().and_then(|r| Some((r, r.url.clone()?))) else { return false };
        {
            let mut s = self.store();
            if s.downloads.contains_key(gid) {
                return false;
            }
            // An add whose answer is lost has its time to arrive before the next one.
            let Some(open) = s.moving.get_mut(gid) else { return true };
            open.since = now();
        }
        let mut options = super::in_memory::whole(row.anew());
        options.insert("gid".into(), json!(m.to));
        !matches!(self.rpc.add_uri(&[url], &options).await, Err(CallError::Rejected(_)))
    }

    /// Neither row of a move is left, and nothing says that it finished: its download is a waiting one again (#494). False only when it is
    /// not known how to start it; one that could not be written down stays open for the next round, and wakes nobody (#498).
    fn starts_over(&self, gid: &str, m: &Moving) -> bool {
        let Some(row) = &m.row else { return false };
        {
            let mut s = self.store();
            let plain = || Some(Handed::plain(Source::Direct { url: row.url.clone()?, referer: None, cookie: None }, if row.name.is_empty() { String::new() } else { path_key(&row.dir, &row.name) }, (row.size, None)));
            let Some(h) = s.downloads.get(gid).cloned().or_else(plain) else { return false };
            let options = row.anew();
            let id = super::new_id();
            let change = |s: &mut Store| {
                s.moving.remove(gid);
                s.joins.remove(gid);
                s.later.remove(gid);
                s.downloads.remove(gid);
                let mut job = job_for(id.clone(), h, 0, &row.dir, &row.name, options, Next::Restart);
                if row.name.is_empty() {
                    (job.name, job.unnamed) = ("download".into(), true);
                }
                s.jobs.push(job);
                Ok(())
            };
            if self.change_id(&mut s, gid, &id, change).is_err() {
                return true;
            }
            s.note_moved(&m.to, &id);
        }
        self.share_owned();
        self.wake_all();
        true
    }

    /// Leaves the move open, for the next round, when a step of it could not be saved.
    async fn finish_move(&self, gid: &str, to: &str) {
        // The engine's own list first: after a crash in between the new row is found by its id. What has ended is not in that list, so its
        // finish is noted before each save, and looked for once more after the last (#492).
        let (mut noted, mut saved) = (false, false);
        loop {
            let d = match self.rpc.call_checked("aria2.tellStatus", vec![json!(to)]).await {
                Ok(d) => d,
                Err(CallError::Rejected(e)) if not_there(&e) => Value::Null,
                Err(_) => return,
            };
            let complete = d["status"] == "complete";
            if complete && self.store().page_in_move(to, done(&d)) {
                return self.page_moved(to, &d).await;
            }
            if !noted && complete {
                if !self.keep_finish(&d) {
                    return;
                }
                noted = true;
            } else if saved {
                break;
            }
            if let Err(e) = self.rpc.save_session().await {
                tracing::warn!("Could not save session before committing move of {gid}: {e}");
                return;
            }
            saved = true;
        }
        let Some((had, there)) = self.met(gid, to).await else { return };
        let apart: Vec<(usize, PathBuf)> = had.iter().filter_map(|w| Some((w.index, w.place.clone()?))).filter(|(n, place)| there.iter().any(|f| f.index == *n && !same_place(&f.place, place))).collect();
        let later = self.store().later.get(gid).cloned();
        match &later {
            Some(l) => self.programs.choose_later(gid, to, l, l.own != to),
            None => self.programs.want_copies(gid, &apart, had.len() == 1),
        }
        let change = |s: &mut Store| {
            if !had.is_empty() {
                s.torrent_joins(gid, to, &had, &there);
            }
            if s.commit_move(gid, to) { Ok(()) } else { Err("It is moved already".into()) }
        };
        if self.change_id(&mut self.store(), gid, to, change).is_err() {
            return;
        }
        if self.store().torrent(to).is_some_and(|t| !t.requests.is_empty()) {
            self.torrents.unplaced.lock().unwrap_or_else(|e| e.into_inner()).push(to.into());
        }
        self.torrents.copies.notify_one();
        self.share_owned();
        self.drop_result(gid).await;
    }

    /// What the torrent `gid` wanted, and the files of the download it joined. None while that one does not have them all: the add may
    /// still arrive, and when it does not, the old row can be tried again.
    async fn met(&self, gid: &str, to: &str) -> Option<(Vec<Want>, Vec<TorrentFile>)> {
        let (had, since) = {
            let s = self.store();
            (s.joins.get(gid).cloned().unwrap_or_default(), s.moving.get(gid).map_or(0, |m| m.since))
        };
        if had.is_empty() {
            return Some(Default::default());
        }
        let there = self.files_in(to, &had).await?;
        if had.iter().all(|w| there.iter().any(|f| f.index == w.index)) {
            return Some((had, there));
        }
        if now().saturating_sub(since) > LATE {
            self.not_moved(gid);
        }
        None
    }

    /// The new row brought a page: its next address takes over from both rows in one step, as neither is in the engine's saved list as one
    /// that still has to run (#494). What cannot be read or saved now is tried again with the next round.
    async fn page_moved(&self, to: &str, d: &Value) {
        let (Some((dir, name)), Ok(options)) = (folder_and_name(d), self.kept_options(to, d).await) else { return };
        let next = |h: &mut Handed| {
            h.mirrors.ended(format!("{}: {NOT_THE_FILE}", site_name(&h.source)));
            Next::BadPage(h.mirrors.next(now()))
        };
        if let Err(e) = self.replace_row(to, 0, &dir, &name, options, Some(d), next).await {
            tracing::warn!("{e}");
        }
    }

    fn not_moved(&self, gid: &str) {
        {
            let mut s = self.store();
            s.moving.remove(gid);
            s.joins.remove(gid);
            s.later.remove(gid);
            if let Some(h) = s.downloads.get_mut(gid) {
                h.renewing = false;
            }
        }
        self.share_owned();
        let _ = self.save();
    }

    /// Whether another row that has not ended has the torrent of this one: the move goes there then.
    async fn joined_instead(&self, gid: &str, m: &Moving) -> bool {
        // Only a torrent joins another row. A magnet that never knew its files did so when that one has those it asked for (#984).
        if m.row.is_some() && !self.store().joins.contains_key(gid) {
            return false;
        }
        let Ok(d) = self.rpc.tell_status_of(gid, &["infoHash", "pathweftFiles"]).await else { return false };
        let Ok(Some(there)) = self.held(&hash_in(&d)).await else { return false };
        let Some(to) = there["gid"].as_str().filter(|to| *to != gid) else { return false };
        if let Some(m) = self.store().moving.get_mut(gid) {
            m.to = to.into();
        }
        true
    }

    /// Adds whose answer was lost, also in the last run: the engine knows by the chosen id whether they arrived.
    async fn settle_moving(&self) {
        let open: Vec<(String, Moving)> = self.store().moving.iter().map(|(g, m)| (g.clone(), m.clone())).collect();
        for (gid, m) in open {
            if self.again.lock().unwrap_or_else(|e| e.into_inner()).contains(&gid) {
                continue;
            }
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(m.to)]).await {
                Ok(_) => self.finish_move(&gid, &m.to).await,
                // It arrived when it has finished since: the engine forgot that at its start (#492). A history not read says neither.
                Err(CallError::Rejected(e)) if not_there(&e) => match self.finished.has(&m.to) {
                    Ok(true) => self.finish_move(&gid, &m.to).await,
                    // Its answer was lost, and it joined the download that has the torrent.
                    Ok(false) if self.joined_instead(&gid, &m).await => {}
                    Ok(false) if now().saturating_sub(m.since) > LATE => match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await {
                        Ok(_) => self.not_moved(&gid),
                        Err(CallError::Rejected(e)) if not_there(&e) => if !self.added_again(&gid, &m).await && !self.starts_over(&gid, &m) { self.not_moved(&gid) },
                        Err(_) => {}
                    },
                    _ => {}
                },
                Err(_) => {}
            }
        }
    }

    /// Asks the engine for the parts of the row `gid` that a waiting job goes on for, and writes them down with the job (#885): with
    /// the row the engine forgets them. False while that is not certain.
    async fn keep_stages(&self, gid: &str) -> bool {
        let of_row = |s: &Store| s.stages.iter().find(|(_, kept)| kept.from.as_deref() == Some(gid)).map(|(id, _)| id.clone());
        if of_row(&self.store()).is_none() {
            return true;
        }
        let parts = match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(["pathweftStages"])]).await {
            Ok(d) => d["pathweftStages"].as_array().into_iter().flatten().filter_map(|part| part.as_str().map(str::to_string)).collect(),
            Err(CallError::Rejected(e)) if not_there(&e) => Vec::new(),
            Err(_) => return false,
        };
        let mut s = self.store();
        let Some(id) = of_row(&s) else { return true };
        let before = s.stages.clone();
        if parts.is_empty() {
            s.stages.remove(&id);
        } else {
            s.stages.insert(id, Stages { from: None, parts });
        }
        let kept = self.write(&mut s);
        if let Err(e) = &kept {
            tracing::warn!("{e}");
            s.stages = before;
        }
        kept.is_ok()
    }

    /// Gives the parts that a waiting job owns to the row it becomes. False while they are not known.
    pub(super) async fn give_stages(&self, job: &str, options: &mut Map<String, Value>) -> bool {
        let from = self.store().stages.get(job).and_then(|kept| kept.from.clone());
        if let Some(gid) = from
            && !self.keep_stages(&gid).await
        {
            return false;
        }
        if let Some(kept) = self.store().stages.get(job) {
            options.insert("pathweft-stages".into(), json!(kept.parts));
        }
        true
    }

    /// Takes the engine's row of a replaced download away. Until that is certain and the session
    /// no longer has it, the row counts for nothing: it is not shown, not tried again and no finished download.
    pub(super) async fn drop_result(&self, gid: &str) {
        if !self.keep_stages(gid).await {
            return;
        }
        let gone = self.rpc.remove_download_result(gid).await.is_ok()
            || matches!(self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await, Err(CallError::Rejected(e)) if not_there(&e));
        if !gone {
            return;
        }
        if let Err(e) = self.rpc.save_session().await {
            tracing::warn!("Could not save session after removing replaced {gid}: {e}");
            return;
        }
        if self.store().replaced.remove(gid) {
            self.share_owned();
            let _ = self.save();
        }
    }

    /// The rows that could not be taken away when they were replaced.
    pub(super) async fn drop_replaced(&self) {
        self.settle_moving().await;
        let left: Vec<String> = self.store().replaced.iter().cloned().collect();
        for gid in left {
            // One that is being replaced this moment is taken away there.
            if !self.again.lock().unwrap_or_else(|e| e.into_inner()).contains(&gid) {
                self.drop_result(&gid).await;
            }
        }
    }

    /// Queue the replacement before removing the old engine result. `next` sees the row as it is at that moment: a mirror may have
    /// come to it since the caller looked.
    pub(super) async fn back_to_waiting(&self, gid: &str, had: u64, dir: &Path, name: &str, options: Map<String, Value>, next: impl FnOnce(&mut Handed) -> Next + Send) -> Result<String, String> {
        self.replace_row(gid, had, dir, name, options, None, next).await
    }

    /// `page` is the engine's row when it brought a page in the file's place. A row that is still being moved to `gid` goes with it.
    #[allow(clippy::too_many_arguments)]
    pub(super) async fn replace_row(&self, gid: &str, had: u64, dir: &Path, name: &str, options: Map<String, Value>, page: Option<&Value>, next: impl FnOnce(&mut Handed) -> Next + Send) -> Result<String, String> {
        let page = page.map(|d| (d, options.clone()));
        let id = super::new_id();
        let mut failed = false;
        let from;
        {
            let mut s = self.store();
            from = s.moving.iter().find(|(_, m)| m.to == gid).map(|(old, _)| old.clone());
            let make = |mut h: Handed| {
                let next = next(&mut h);
                failed = matches!(next, Next::BadPage(None));
                job_for(id.clone(), h, had, dir, name, options, next)
            };
            let change = |s: &mut Store| {
                if let Some(from) = &from {
                    s.commit_move(from, gid);
                }
                s.replace_handed(gid, make)?;
                s.stages.insert(id.clone(), Stages { from: Some(gid.to_string()), parts: Vec::new() });
                Ok(())
            };
            self.change_id(&mut s, from.as_deref().unwrap_or(gid), &id, change)?;
            s.note_moved(gid, &id);
            if let Some((d, before)) = &page {
                self.clear_page(&mut s, &id, &dir.join(name), d, before);
            }
        }
        if failed {
            self.signal_failure();
        }
        self.share_owned();
        self.drop_result(gid).await;
        if let Some(from) = &from {
            self.drop_result(from).await;
        }
        self.wake_all();
        Ok(id)
    }

    /// Only now that the next address is written down the page goes, and with it the reason for another name (#487). The caller holds the
    /// list, so the job does not start before that. `before`: the options as they were.
    pub(super) fn clear_page(&self, s: &mut Store, id: &str, file: &Path, d: &Value, before: &Map<String, Value>) {
        if !super::bad_output::remove_page(file, super::bad_output::written(d).as_ref()) {
            return;
        }
        if let Some(j) = s.jobs.iter_mut().find(|j| j.id == id) {
            for (key, _) in ANOTHER_NAME {
                match before.get(key) {
                    Some(v) => j.options.insert(key.into(), v.clone()),
                    None => j.options.remove(key),
                };
            }
        }
        // Not written down, the next one gets another name after a restart: nothing is lost.
        if let Err(e) = self.write(s) {
            tracing::warn!("{e}");
        }
    }

    /// A name no download of the list and no file in the folder has.
    pub(super) async fn free_name(&self, dir: &Path, name: &str) -> Result<String, String> {
        let mut taken: HashSet<String> = self.everything().await?.iter().filter_map(folder_and_name).map(|(d, n)| path_key(&d, &n)).collect();
        taken.extend(self.store().jobs.iter().map(|j| path_key(&j.dir, &j.name)));
        taken.insert(path_key(dir, name));
        loop {
            let other = super::unique(&mut taken, dir, name);
            if !dir.join(&other).exists() {
                return Ok(other);
            }
        }
    }

    /// DL-26: adds a failed download once more, or puts it back among the waiting ones.
    pub(super) async fn add_again(&self, gid: &str) -> Result<String, String> {
        let status = self.rpc.tell_status(gid).await?;
        if status["status"] != "error" {
            return Err("Only a failed download can be tried again".into());
        }
        let mut o = self.kept_options(gid, &status).await?;

        // A download that came from a resolver or TorBox asks its source for a fresh link even
        // when its one automatic DL-16 try was already used.
        if self.store().downloads.contains_key(gid) {
            let (dir, mut name) = folder_and_name(&status).ok_or("The download's file path is unknown")?;
            // HOST-17: a whole file that is not the one its key belongs to would only be checked again. It stays, and a new one is fetched
            // beside it.
            let encrypted = self.store().downloads.get(gid).is_some_and(|h| super::keys::of(&h.source).is_some());
            if status["errorCode"] == "32" && encrypted {
                if dir.join(&name).exists() {
                    name = self.free_name(&dir, &name).await?;
                }
                return self.back_to_waiting(gid, 0, &dir, &name, o, |_| Next::Restart).await;
            }
            return self.back_to_waiting(gid, done(&status), &dir, &name, o, |_| Next::Restart).await;
        }

        let uris: Vec<String> = if let Some(magnet) = super::shared::magnet_of(&status) {
            self.without_gone(gid, &status, &mut o);
            // Preserve file selection from status if not already in options.
            if !o.contains_key("select-file") {
                if let Some(files) = status["files"].as_array() {
                    let selected: Vec<String> = files
                        .iter()
                        .filter(|f| f["selected"] == "true")
                        .filter_map(|f| f["index"].as_str().map(str::to_string))
                        .collect();
                    if !selected.is_empty() && selected.len() < files.len() {
                        o.insert("select-file".into(), json!(selected.join(",")));
                    }
                }
            }
            vec![magnet]
        } else {
            let list: Vec<String> = status["files"][0]["uris"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(|u| u["uri"].as_str().map(|uri| super::shared::address_of(&status, uri)))
                .collect();
            if list.is_empty() {
                return Err("This download has no address to try again".into());
            }
            list
        };

        self.move_in_engine(gid, &status, &uris, &o).await.map_err(|e| match e {
            CallError::Rejected(m) => plain_error(&m),
            CallError::Uncertain(_) => "The engine's answer was lost; it goes on by itself if the add arrived".into(),
        })
    }
}

/// The parts of a link list that go when the file of a waiting job has ended well.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct Stages {
    /// The row of the engine that still has to be asked for them.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    from: Option<String>,
    #[serde(default)]
    parts: Vec<String>,
}

pub(super) fn job_for(id: String, mut h: Handed, had: u64, dir: &Path, name: &str, mut options: Map<String, Value>, next: Next) -> Job {
    if matches!(next, Next::RestartFromZero) {
        h.restart_416_used = true;
    } else if matches!(next, Next::Restart | Next::Mirror(_) | Next::BadPage(Some(_))) {
        h.restart_416_used = false;
    }
    if matches!(next, Next::Restart) {
        (h.busy, h.silent) = (0, 0);
    }
    let mirror = match next {
        Next::Restart if h.mirrors.several() => {
            h.mirrors.restart();
            Some(0)
        }
        Next::Mirror(to) => Some(to),
        Next::BadPage(to) => {
            options.remove(OUTPUT);
            for (key, value) in ANOTHER_NAME {
                options.insert(key.into(), json!(value));
            }
            to
        }
        _ => None,
    };
    let (why, direct, nameless) = (h.note.clone(), matches!(h.source, super::Source::Direct { .. }), h.key.is_empty() && had == 0);
    let reason = matches!(next, Next::BadPage(None)).then(|| h.mirrors.words());
    let mut job = Job::replacement(id, h, had, dir, name, options, mirror);
    if let Next::Later(seconds) = next {
        (job.after, job.note, job.unnamed) = (now() + seconds, why, direct && nameless);
    }
    if let Some(reason) = reason {
        job.fail(reason);
    }
    job
}

impl Store {
    pub(super) fn replace_handed(&mut self, gid: &str, make: impl FnOnce(Handed) -> Job) -> Result<(), String> {
        let old = self.downloads.remove(gid).ok_or("This download is no longer waiting for a replacement")?;
        self.jobs.push(make(old));
        self.replaced.insert(gid.to_string());
        Ok(())
    }

    /// Both ids of every open move.
    pub(super) fn in_moves(&self) -> impl Iterator<Item = &String> {
        self.moving.iter().flat_map(|(old, m)| [old, &m.to])
    }

    /// The id under which this list has a row of the engine: the old one while its move is open.
    pub(super) fn owner(&self, gid: &str) -> String {
        self.moving.iter().find(|(_, m)| m.to == gid).map_or(gid, |(old, _)| old).to_string()
    }

    /// Whether what came under the new id of an open move is a page in the file's place: the move still has the file's size under the old id.
    pub(super) fn page_in_move(&self, to: &str, size: u64) -> bool {
        self.moving.iter().filter(|(_, m)| m.to == to).any(|(old, _)| self.downloads.get(old).is_some_and(|h| h.not_the_file(size)))
    }

    pub(super) fn note_moved(&mut self, old: &str, new: &str) {
        let at = now();
        self.moved.retain(|_, (_, since)| at.saturating_sub(*since) < RECENT);
        for (to, since) in self.moved.values_mut().filter(|(to, _)| to == old) {
            (*to, *since) = (new.to_string(), at);
        }
        self.moved.insert(old.to_string(), (new.to_string(), at));
    }

    /// Recent committed moves plus all open `moving` intents, filtered by age even when no round pruned `moved` (#471).
    pub(super) fn recent_moved(&self, at: u64) -> Map<String, Value> {
        self.moved.iter()
            .filter(|(_, (_, since))| at.saturating_sub(*since) < RECENT)
            .map(|(old, (new, _))| (old.clone(), json!(new)))
            .chain(self.moving.iter().map(|(old, m)| (old.clone(), json!(m.to))))
            .collect()
    }

    /// The row as it is now goes on under its new id, with every mirror that came to it meanwhile.
    fn commit_move(&mut self, old: &str, new: &str) -> bool {
        if self.moving.remove(old).is_none() {
            return false;
        }
        self.joins.remove(old);
        self.later.remove(old);
        self.replaced.insert(old.to_string());
        if let Some(mut h) = self.downloads.remove(old) {
            (h.at, h.renewing) = (now(), false);
            if h.note.is_empty() || h.note.starts_with("No fresh link") {
                h.note = "Fresh link".into();
            } else if !h.note.ends_with("resh link") {
                h.note.push_str(", fresh link");
            }
            self.downloads.insert(new.to_string(), h);
        }
        self.torrent_goes_on(old, new);
        self.note_moved(old, new);
        true
    }
}

#[cfg(test)]
pub(super) mod tests;
