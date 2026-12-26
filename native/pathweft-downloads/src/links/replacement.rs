//! A stopped engine row has one replacement owner until the queue is durable.

use super::mirrors::{folder_and_name, site_name};
use super::engine::{NOT_THE_FILE, done};
use super::{Handed, Job, Links, Moving, Source, Store, now, path_key, plain_error};
use crate::modules::preserved_download_options;
use crate::resolver::text::signed_in;
use crate::rpc_client::{CallError, RpcClient};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::BTreeMap;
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
            options.extend(ANOTHER_NAME.map(|(k, v)| (k.to_string(), json!(v))));
        }
        options
    }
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
        crate::modules::write_json_atomic(&self.dir.join("links.json"), &*s)
    }

    /// Module replacement under one reservation: revalidates the old row is still failed before adding (#413).
    pub(super) async fn replace_if_failed(&self, gid: &str, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        let Some(_reservation) = self.reserve_replacement(gid) else {
            return Err(CallError::Rejected("This download is being added again already".into()));
        };
        let Some(d) = self.rpc.tell_status(gid).await.ok().filter(|d| d["status"] == "error") else {
            return Err(CallError::Rejected("This download goes on already".into()));
        };
        // The sign-in is the one kept for the site, not the link's own: started again the link meets the same 401 and gets it again (#501).
        let own: Map<String, Value> = options.iter().filter(|(k, _)| !matches!(k.as_str(), "http-user" | "ftp-user")).map(|(k, v)| (k.clone(), v.clone())).collect();
        self.move_with(gid, self.row_of(gid, &d, uris, &own), uris, options).await
    }

    /// Adds a failed row again under an id that is written down first. The caller holds its reservation. `d`: the row as the engine told it.
    pub(super) async fn move_in_engine(&self, gid: &str, d: &Value, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        self.move_with(gid, self.row_of(gid, d, uris, options), uris, options).await
    }

    async fn move_with(&self, gid: &str, row: Option<Row>, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        let to = engine_id();
        let mut options = super::in_memory::whole(options.clone());
        options.insert("gid".into(), json!(to));
        {
            let mut s = self.store();
            s.moving.insert(gid.into(), Moving { to: to.clone(), since: now(), row });
            if let Err(e) = self.write(&mut s) {
                s.moving.remove(gid);
                return Err(CallError::Rejected(e));
            }
        }
        self.share_owned();
        match self.rpc.add_uri(uris, &options).await {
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
        let size = d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0);
        Some(Row { dir, name, options: super::in_memory::split(super::in_memory::whole(own)), size, url })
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
        let change = |s: &mut Store| if s.commit_move(gid, to) { Ok(()) } else { Err("It is moved already".into()) };
        if self.change_id(&mut self.store(), gid, to, change).is_err() {
            return;
        }
        self.share_owned();
        self.drop_result(gid).await;
    }

    /// The new row brought a page: its next address takes over from both rows in one step, as neither is in the engine's saved list as one
    /// that still has to run (#494). What cannot be read or saved now is tried again with the next round.
    async fn page_moved(&self, to: &str, d: &Value) {
        let (Some((dir, name)), Ok(options)) = (folder_and_name(d), self.kept_options(to).await) else { return };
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
            if let Some(h) = s.downloads.get_mut(gid) {
                h.renewing = false;
            }
        }
        self.share_owned();
        let _ = self.save();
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

    /// Takes the engine's row of a replaced download away. Until that is certain and the session
    /// no longer has it, the row counts for nothing: it is not shown, not tried again and no finished download.
    pub(super) async fn drop_result(&self, gid: &str) {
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
                s.replace_handed(gid, make)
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

    /// DL-26: adds a failed download once more, or puts it back among the waiting ones.
    pub(super) async fn add_again(&self, gid: &str) -> Result<String, String> {
        let status = self.rpc.tell_status(gid).await?;
        if status["status"] != "error" {
            return Err("Only a failed download can be tried again".into());
        }
        let mut o = self.kept_options(gid).await?;

        // A download that came from a resolver or TorBox asks its source for a fresh link even
        // when its one automatic DL-16 try was already used.
        if self.store().downloads.contains_key(gid) {
            let (dir, name) = folder_and_name(&status).ok_or("The download's file path is unknown")?;
            return self.back_to_waiting(gid, done(&status), &dir, &name, o, |_| Next::Restart).await;
        }

        let uris: Vec<String> = if let Some(info_hash) = status.get("infoHash").and_then(Value::as_str).filter(|s| !s.is_empty()) {
            let mut magnet = format!("magnet:?xt=urn:btih:{info_hash}");
            if let Some(name) = status["bittorrent"]["info"]["name"].as_str().filter(|s| !s.is_empty()) {
                let encoded = url::form_urlencoded::byte_serialize(name.as_bytes()).collect::<String>();
                magnet.push_str(&format!("&dn={encoded}"));
            }
            if let Some(tiers) = status["bittorrent"]["announceList"].as_array() {
                for tier in tiers {
                    for tr in tier.as_array().into_iter().flatten().filter_map(Value::as_str) {
                        if !tr.is_empty() {
                            let encoded = url::form_urlencoded::byte_serialize(tr.as_bytes()).collect::<String>();
                            magnet.push_str(&format!("&tr={encoded}"));
                        }
                    }
                }
            }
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
                .filter_map(|u| u["uri"].as_str().map(str::to_string))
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
        self.note_moved(old, new);
        true
    }
}

#[cfg(test)]
pub(super) mod tests {
    use super::*;

    fn store() -> Store {
        serde_json::from_value(json!({ "downloads": { "old": { "source": { "kind": "direct", "url": "https://a.example/f" }, "note": "a.example" } } })).unwrap()
    }

    #[test]
    fn a_replaced_row_stays_marked_until_the_engine_let_go_of_it() {
        let mut s = store();
        let make = |h: Handed| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::new(), Next::Restart);
        s.replace_handed("old", make).unwrap();
        assert!(s.replaced.contains("old") && !s.downloads.contains_key("old") && s.jobs.len() == 1);
        // Also over a restart: Resume all must not start it a second time.
        let s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
        assert!(s.replaced.contains("old"));
    }

    #[test]
    fn a_row_moves_with_what_came_to_it_meanwhile() {
        let mut s = store();
        s.moving.insert("old".into(), Moving { to: "new".into(), since: 5, row: None });
        // What was written down before the add is there after a crash.
        let mut s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
        assert_eq!((s.moving["old"].to.as_str(), s.moving["old"].since), ("new", 5));
        s.downloads.get_mut("old").unwrap().size = 7;
        assert!(s.commit_move("old", "new") && !s.commit_move("old", "new"));
        assert_eq!((s.downloads["new"].size, s.downloads["new"].note.as_str()), (7, "a.example, fresh link"));
        assert!(!s.downloads.contains_key("old") && s.replaced.contains("old") && s.moving.is_empty());
        assert_eq!(s.moved["old"].0, "new");
        // An older list is led to the newest id.
        s.note_moved("new", "newer");
        assert_eq!((s.moved["old"].0.as_str(), s.moved["new"].0.as_str()), ("newer", "newer"));
    }

    #[test]
    fn chosen_ids_are_the_engines_kind_and_below_its_own() {
        let id = engine_id();
        assert!(id.len() == 16 && u64::from_str_radix(&id, 16).is_ok_and(|n| (1 << 40..1 << 50).contains(&n)) && id != engine_id());
        assert!((1u64 << 50) < now() << 20);
        assert!(not_there("RPC aria2.tellStatus error: GID 00ab is not found") && !not_there("Internal error"));
    }

    #[test]
    fn recent_moved_drops_old_entries_but_keeps_open_moving_intents() {
        let mut s = Store::default();
        s.moved.insert("old".into(), ("gone".into(), 100));
        s.moved.insert("fresh".into(), ("cur".into(), 150));
        s.moving.insert("inflight".into(), Moving { to: "next".into(), since: 1, row: None });
        let m = s.recent_moved(100 + RECENT);
        assert!(!m.contains_key("old"));
        assert_eq!(m.get("fresh").and_then(Value::as_str), Some("cur"));
        assert_eq!(m.get("inflight").and_then(Value::as_str), Some("next"));
    }

    pub(in crate::links) async fn mock_rpc(handler: impl Fn(&str, &Value) -> Value + Send + Sync + 'static) -> RpcClient {
        use tokio::io::{AsyncReadExt, AsyncWriteExt};
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let handler = Arc::new(handler);
        tokio::spawn(async move {
            while let Ok((mut stream, _)) = listener.accept().await {
                let handler = Arc::clone(&handler);
                tokio::spawn(async move {
                    let mut buf = vec![0u8; 8192];
                    let Ok(n) = stream.read(&mut buf).await else { return };
                    let req = String::from_utf8_lossy(&buf[..n]);
                    let body = req.split_once("\r\n\r\n").map(|(_, b)| b).unwrap_or("");
                    let v: Value = serde_json::from_str(body).unwrap_or_default();
                    let method = v["method"].as_str().unwrap_or("");
                    let reply = handler(method, &v["params"]);
                    let payload = serde_json::to_string(&reply).unwrap();
                    let resp = format!(
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                        payload.len(),
                        payload
                    );
                    let _ = stream.write_all(resp.as_bytes()).await;
                });
            }
        });
        let _ = rustls::crypto::ring::default_provider().install_default();
        RpcClient::new(port, "s").unwrap()
    }

    pub(in crate::links) fn test_links(rpc: RpcClient) -> (Arc<Links>, std::path::PathBuf) {
        let dir = std::env::temp_dir().join(format!("pathweft-repl-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let clients = Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap()));
        let settings = Arc::new(std::sync::RwLock::new(crate::settings::Settings::default()));
        (Links::new(rpc, clients, settings, Default::default(), &dir, Default::default()).unwrap(), dir)
    }

    #[tokio::test]
    async fn a_late_module_after_a_finished_move_adds_nothing() {
        let added = Arc::new(std::sync::atomic::AtomicUsize::new(0));
        let added_c = Arc::clone(&added);
        let rpc = mock_rpc(move |method, _| {
            if method == "aria2.addUri" {
                added_c.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            }
            json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID old is not found" } })
        }).await;
        let (links, dir) = test_links(rpc);
        let res = links.replace_if_failed("old", &["https://a.example/f".into()], &Map::new()).await;
        assert!(matches!(res, Err(CallError::Rejected(_))));
        assert_eq!(added.load(std::sync::atomic::Ordering::SeqCst), 0);
        assert!(links.again.lock().unwrap().is_empty());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_move_whose_download_finished_before_a_stop_is_closed_and_not_undone() {
        let rpc = mock_rpc(|method, _| match method {
            "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID is not found" } }),
            "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
        }).await;
        let (links, dir) = test_links(rpc);
        assert!(links.keep_finish(&json!({ "gid": "new", "status": "complete", "totalLength": "5", "files": [{ "path": "D:/Out/f" }] })));
        let sub = links.programs.with_file("old");
        *links.store() = Store { moving: BTreeMap::from([("old".into(), Moving { to: "new".into(), since: 1, row: None })]), ..store() };
        links.settle_moving().await;
        let s = links.store();
        assert!(s.moving.is_empty() && s.downloads.contains_key("new") && !s.downloads.contains_key("old"));
        drop(s);
        assert_eq!(links.program_status(&sub).await.map(|v| v["submission"]["state"].clone()), Ok(json!("complete")));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_page_that_came_before_the_move_was_closed_goes_on_with_the_next_mirror() {
        let rpc = mock_rpc(|method, _| match method {
            "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": "new", "status": "complete", "completedLength": "5", "totalLength": "5", "files": [{ "path": "D:/nowhere/f" }] } }),
            // Taken away only later: what is saved must be enough without that.
            "aria2.removeDownloadResult" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "Busy" } }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} }),
        }).await;
        let (links, dir) = test_links(rpc);
        links.programs.with_file("old");
        *links.store() = serde_json::from_value(json!({ "moving": { "old": { "to": "new", "since": 1 } }, "downloads": { "old": {
            "source": { "kind": "direct", "url": "https://a.example/f" }, "size": 100, "refreshed": true,
            "mirrors": { "at": 0, "list": [{ "source": { "kind": "direct", "url": "https://a.example/f" } }, { "source": { "kind": "direct", "url": "https://b.example/f" } }] }
        } } })).unwrap();
        links.finish_move("old", "new").await;
        let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
        assert!(saved.moving.is_empty() && saved.downloads.is_empty() && saved.replaced.contains("old") && saved.replaced.contains("new"));
        let j = &saved.jobs[0];
        assert!(j.step == super::super::Step::Waiting && matches!(&j.work, super::super::Work::File { source: super::super::Source::Direct { url, .. } } if url == "https://b.example/f"));
        assert_eq!((links.programs.file_id(), links.finished.has("new")), (j.id.clone(), Ok(false)));
        assert!(["old", "new"].iter().all(|g| links.store().moved[*g].0 == j.id));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn an_open_move_owns_both_rows_and_starts_over_when_neither_is_left() {
        use std::sync::atomic::{AtomicU8, Ordering::SeqCst};
        // 0: the add works and the engine's list cannot be saved; 1: neither row is there any more, as after a stop.
        let phase = Arc::new(AtomicU8::new(0));
        let now_in = Arc::clone(&phase);
        let row = |gid: &str, status: &str| json!({ "gid": gid, "status": status, "completedLength": "7", "totalLength": "100", "files": [{ "path": "D:/nowhere/f", "uris": [{ "uri": "https://a.example/f" }] }] });
        let told = row;
        let rpc = mock_rpc(move |method, params| {
            let refused = |m: &str| json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": m } });
            match method {
                "aria2.tellStatus" if now_in.load(SeqCst) == 1 => refused("GID is not found"),
                "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": told(params[1].as_str().unwrap(), if params[1] == "old" { "error" } else { "active" }) }),
                "aria2.saveSession" if now_in.load(SeqCst) == 0 => refused("disk full"),
                "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
                _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} }),
            }
        }).await;
        let (links, dir) = test_links(rpc);
        links.programs.with_file("old");
        let to = links.move_in_engine("old", &row("old", "error"), &["https://a.example/f".into()], &Map::new()).await.unwrap();
        assert!(links.reserve_replacement("old").is_none() && links.reserve_replacement(&to).is_none(), "no second move of either");
        assert!(links.owned.read().unwrap().contains(&to));
        // Another submission's address for the same file, given while the new row runs.
        let more = ["https://a.example/f", "https://b.example/f"].map(|u| super::super::mirrors::Mirror::new(Source::Direct { url: u.into(), referer: None, cookie: None }, None));
        let key = path_key(Path::new("D:/nowhere"), "f");
        assert_eq!(links.join(&[row(&to, "active")], &key, (100, None), more.into(), None).await.as_deref(), Some("old"));
        // Hours later the old row is gone from the engine's lists: it still owns the new one (#499).
        links.store().downloads.get_mut("old").unwrap().at = 1;
        links.forget_gone().await;
        assert!(links.store().downloads.contains_key("old"));
        phase.store(1, SeqCst);
        links.store().moving.get_mut("old").unwrap().since = 1;
        // While that cannot be written down it stays open, and no round is started for it (#498).
        super::super::hand_over_tests::list_cannot_be_written(&dir, true);
        links.wake.notify_one();
        links.wake.notified().await;
        links.settle_moving().await;
        assert!(links.store().moving.contains_key("old") && links.store().jobs.is_empty());
        assert!(tokio::time::timeout(std::time::Duration::from_millis(50), links.wake.notified()).await.is_err());
        super::super::hand_over_tests::list_cannot_be_written(&dir, false);
        links.settle_moving().await;
        let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
        assert!(saved.moving.is_empty() && saved.downloads.is_empty() && saved.jobs.len() == 1);
        assert!(saved.jobs[0].mirrors.several() && saved.jobs[0].name == "f" && saved.jobs[0].step == super::super::Step::Waiting);
        assert_eq!(links.programs.file_id(), saved.jobs[0].id);
        assert_eq!(links.store().moved[&to].0, saved.jobs[0].id);
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// #494, #497: the record needs no further answer of the engine, and holds nothing that lets somebody in.
    #[tokio::test]
    async fn what_it_takes_to_start_again_is_always_there_and_holds_no_secret() {
        let adds = Arc::new(std::sync::Mutex::new(Vec::new()));
        let seen = Arc::clone(&adds);
        let rpc = mock_rpc(move |method, params| {
            if method == "aria2.addUri" {
                seen.lock().unwrap().push(params[2].clone());
            }
            // Whatever else is asked is not answered.
            json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 99, "message": "The answer was lost" } })
        }).await;
        let (links, dir) = test_links(rpc);
        let d = json!({ "gid": "x", "status": "error", "dir": "D:/nowhere", "totalLength": "9", "files": [{ "path": "" }] });
        let o = Map::from_iter([("header".to_string(), json!("X-Mine: 1\nCookie: s=secret-1\nAuthorization: Basic secret-2")), ("http-passwd".to_string(), json!("secret-3"))]);
        links.store().downloads.insert("old".into(), Handed::plain(Source::Host { host: "a".into(), page: "https://a.example/page".into() }, String::new(), (9, None)));
        let uris = ["https://cdn.example/f?token=secret-4".to_string()];
        assert!(links.move_in_engine("old", &d, &uris, &o).await.is_err());
        assert!(links.move_in_engine("own", &d, &["https://a.example/f".into()], &o).await.is_err());
        assert!(adds.lock().unwrap().iter().all(|a| super::super::engine::lines(Some(a["header"].clone())).len() == 3 && a.get(super::super::in_memory::KEPT).is_none()));
        let text = std::fs::read_to_string(dir.join("links.json")).unwrap();
        let saved: Store = serde_json::from_str(&text).unwrap();
        assert!(["old", "own"].iter().all(|g| saved.moving[*g].row.is_some()) && !text.contains("secret") && text.contains("X-Mine"));
        // Without a name it is one again whose answer gives it; what was not written is there until the next start.
        let open = links.store().moving.clone();
        assert!(open.iter().all(|(g, m)| links.starts_over(g, m)));
        let text = std::fs::read_to_string(dir.join("links.json")).unwrap();
        assert!(!text.contains("secret") && links.store().jobs.len() == 2);
        assert!(links.store().jobs.iter().all(|j| j.unnamed && super::super::in_memory::whole(j.options.clone())["header"].as_array().unwrap().len() == 3));
        // A torrent, and a plain link with a sign-in, have none.
        assert!(links.row_of("t", &json!({ "infoHash": "00" }), &uris, &o).is_none());
        assert!(links.row_of("t", &d, &["https://me:pw@a.example/f".into()], &o).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// #501: the sign-in kept for a site is not the link's own, so the download is not lost with it, and nothing of it is written down.
    #[tokio::test]
    async fn a_link_signed_in_for_a_site_is_added_again_when_neither_row_is_left() {
        use std::sync::atomic::{AtomicU8, Ordering::SeqCst};
        // 0: the add works and the engine's list cannot be saved; 1: after a stop neither row is there; 2: the second add is.
        let phase = Arc::new(AtomicU8::new(0));
        let now_in = Arc::clone(&phase);
        let adds = Arc::new(std::sync::Mutex::new(Vec::new()));
        let seen = Arc::clone(&adds);
        let rpc = mock_rpc(move |method, params| {
            let refused = |m: &str| json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": m } });
            let status = if params[1] == "old" { "error" } else { "active" };
            match (method, now_in.load(SeqCst)) {
                ("aria2.addUri", _) => {
                    seen.lock().unwrap().push(params[2].clone());
                    json!({ "jsonrpc": "2.0", "id": "pathweft", "result": params[2]["gid"] })
                }
                ("aria2.tellStatus", 1) => refused("GID is not found"),
                ("aria2.tellStatus", _) => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": params[1], "status": status, "files": [{ "path": "D:/nowhere/f" }] } }),
                ("aria2.saveSession", 0) => refused("disk full"),
                _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
            }
        }).await;
        let (links, dir) = test_links(rpc);
        let o = Map::from_iter([("http-user", "me-secret"), ("http-passwd", "pw-secret"), ("split", "3"), ("out", "asked-for")].map(|(k, v)| (k.to_string(), json!(v))));
        let to = links.replace_if_failed("old", &["https://a.example/f".into()], &o).await.unwrap();
        assert!(!std::fs::read_to_string(dir.join("links.json")).unwrap().contains("secret"));
        phase.store(1, SeqCst);
        links.store().moving.get_mut("old").unwrap().since = 1;
        links.settle_moving().await;
        links.settle_moving().await;
        phase.store(2, SeqCst);
        links.settle_moving().await;
        let adds = adds.lock().unwrap();
        assert!(adds.len() == 2 && adds[0]["http-user"] == "me-secret" && adds[1].get("http-user").is_none() && adds[1]["split"] == "3" && adds[0]["out"] == "asked-for" && adds[1]["out"] == "f" && adds[1]["dir"] == "D:/nowhere" && adds[1]["gid"] == json!(to));
        let s = links.store();
        assert!(s.moving.is_empty() && s.jobs.is_empty() && s.downloads.is_empty());
        drop(s);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_row_goes_on_under_another_id_when_its_move_is_open_or_the_engine_let_go_of_it() {
        let rpc = mock_rpc(|_, params| match params[1].as_str() {
            Some("closed") => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID closed is not found" } }),
            Some("unread") => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 99, "message": "The answer was lost" } }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "status": "error" } }),
        }).await;
        let (links, dir) = test_links(rpc);
        links.store().moving.insert("open".into(), Moving { to: "new".into(), since: 1, row: None });
        let on = links.moved_on(["open", "closed", "unread", "there"].map(String::from).into()).await;
        assert_eq!(on, ["open", "closed"].map(String::from).into());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_list_of_an_earlier_version_loses_the_cookie_with_its_next_save() {
        let mut s = store();
        s.replace_handed("old", |h| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::from_iter([("header".to_string(), json!("Cookie: a=1"))]), Next::Restart)).unwrap();
        s.split_headers();
        s.split_headers();
        assert!(!serde_json::to_string(&s).unwrap().contains("Cookie") && super::super::in_memory::whole(s.jobs[0].options.clone())["header"] == json!(["Cookie: a=1"]));
    }

    #[tokio::test]
    async fn a_failed_save_keeps_the_intent_and_the_marker() {
        let rpc = mock_rpc(|method, _| match method {
            "aria2.removeDownloadResult" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
            "aria2.saveSession" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "disk full" } }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": "new", "status": "complete", "completedLength": "5", "totalLength": "5", "files": [{ "path": "D:/Out/f" }] } }),
        }).await;
        let (links, dir) = test_links(rpc);
        links.store().moving.insert("old".into(), Moving { to: "new".into(), since: 1, row: None });
        links.finish_move("old", "new").await;
        assert!(links.store().moving.contains_key("old") && !links.store().replaced.contains("old"));
        assert_eq!(links.finished.has("new"), Ok(true), "a finish the engine's list will not tell of any more");
        links.store().replaced.insert("old2".into());
        links.drop_result("old2").await;
        assert!(links.store().replaced.contains("old2"));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
