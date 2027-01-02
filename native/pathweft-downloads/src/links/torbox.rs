//! What goes through TorBox: a job is sent, watched while TorBox fetches it, and becomes one job per file (DL-14, DL-24).

use super::engine::merge_plan_options;
use super::programs::Stands;
use super::*;

pub(super) mod packed;
mod recovery;
mod same;
pub(super) use recovery::Recovery;
#[cfg(test)]
mod polling_tests;
pub(super) use same::{Kept, hash_of};

/// The number of a file that is a download of its own, where the copies of files are kept (torrent_copies.rs).
pub(super) const ALONE: usize = 1;
const KEPT_GONE: &str = "The kept torrent file is gone";
// About 90 seconds of consecutive observations at the normal five-second poll interval.
const MISSING_POLLS: u8 = 19;
// The poll loop normally samples every five seconds. Allow one missed sample,
// but don't replay an old rate indefinitely while a request is stuck.
const RATE_FRESH: u64 = 10;

#[derive(Debug, Clone, Copy)]
pub(super) enum RemoteSample {
    Fetching { at: u64, speed: u64 },
    Waiting,
}

impl Job {
    pub(super) fn again_in(&self, at: u64) -> u64 {
        if self.paused || !matches!(self.step, Step::Waiting | Step::Sending | Step::Fetching) {
            return 0;
        }
        self.after.saturating_sub(at)
    }

    pub(super) fn torbox_phase(&self) -> Option<&'static str> {
        if let Some(phase) = self.recovery_phase() { return Some(phase); }
        if self.paused { return None; }
        // Keep the action and provider reason at zero until it is actually
        // handled. A deadline expiring isn't an engine state transition.
        let delayed = self.after != 0;
        match (&self.work, self.step) {
            (Work::File { source: Source::TorBox { .. } }, Step::Waiting) if delayed => Some("retry"),
            (Work::File { .. }, _) => None,
            (_, Step::Waiting) if delayed => Some("retry"),
            (_, Step::Sending | Step::Fetching) if delayed => Some("recheck"),
            (_, Step::Fetching) => match self.remote_sample {
                Some(RemoteSample::Fetching { .. }) => Some("remote_fetching"),
                _ => Some("remote_wait"),
            },
            _ => None,
        }
    }

    pub(super) fn provider_note(&self) -> &str {
        // Older stores include a baked relative deadline. Keep the saved provider
        // reason but leave time formatting to the client of the live deadline.
        let note = self.note.strip_suffix(". Resume downloads it anyway").unwrap_or(&self.note);
        let marker = match self.torbox_phase() {
            Some("retry") => " (next try in ",
            Some("recheck") => " (next check in ",
            _ => return note,
        };
        if let Some((reason, tail)) = note.rsplit_once(marker)
            && let Some(duration) = tail.strip_suffix(')')
            && let Some((amount, unit)) = duration.split_once(' ')
            && matches!(unit, "s" | "min") && amount.parse::<u64>().is_ok()
        {
            return reason;
        }
        &self.note
    }

    pub(super) fn remote_speed(&self, at: u64) -> u64 {
        match self.remote_sample {
            Some(RemoteSample::Fetching { at: sampled, speed })
                if self.torbox_phase() == Some("remote_fetching") && at.saturating_sub(sampled) < RATE_FRESH => speed,
            _ => 0,
        }
    }

    fn observe_remote(&mut self, e: &Entry, at: u64) {
        if let Some(progress) = e.progress {
            self.progress = progress;
            if e.size > 0 { self.size = e.size; }
        } else if self.progress == 0.0 && e.size > 0 {
            // No prior byte count can be distorted by this size-only observation.
            self.size = e.size;
        }
        self.remote_sample = Some(if e.state.eq_ignore_ascii_case("queued") || e.state.eq_ignore_ascii_case("waiting") {
            RemoteSample::Waiting
        } else {
            RemoteSample::Fetching { at, speed: e.speed }
        });
        if !e.name.is_empty() { self.name = text::safe_name(&e.name); }
        self.note = if e.state.is_empty() { "Through TorBox".into() } else { format!("Through TorBox, {}", e.state) };
    }
}

impl Links {
    pub(super) async fn send_to_torbox(&self) {
        self.join_same();
        let open = |j: &&Job| !j.torbox_on_hold() && !matches!(j.work, Work::File { .. }) && matches!(j.step, Step::Waiting | Step::Sending) && !j.paused && j.after <= now()
            && j.asked.as_ref().is_none_or(|a| self.torrent_intent_agrees(a, &j.id));
        for _ in 0..5 {
            let Some(job) = self.store().jobs.iter().find(open).cloned() else { return };
            if let Some(a) = &job.asked {
                match self.stands(a, &job.id) {
                    Stands::Own => {}
                    Stands::Wait => return,
                    Stands::Gone => {
                        self.drop_job(&job);
                        let _ = self.save();
                        continue;
                    }
                    Stands::Here => {
                        self.start_here(&job, a).await;
                        // Still there: the engine could not be asked, or has not shown it yet.
                        self.edit(&job.id, |j| j.after = now() + 3);
                        continue;
                    }
                }
            }
            let Some(account) = self.torbox() else {
                self.edit(&job.id, |j| { j.after = now() + 10; j.note = "Waiting: TorBox is off or has no key".into(); });
                continue;
            };
            match self.send_one(&account, &job).await {
                // No confirmed create or adoption: paused, removed, or waiting to reconcile.
                Ok(None) => {}
                Ok(Some(c)) => {
                    self.edit(&job.id, |j| {
                        j.step = Step::Fetching;
                        j.remote = c.0;
                        j.hash = c.1;
                        j.missing_polls = 0;
                        j.after = 0;
                        j.remote_sample = None;
                        j.note = "Through TorBox".into();
                    });
                }
                Err(e) => self.not_sent(&job, e).await,
            }
            let _ = self.save();
        }
    }

    /// Sends it, unless the account already has it: from an earlier try, or because the user added it himself.
    async fn send_one(&self, t: &TorBox, job: &Job) -> Result<Option<(Option<u64>, String)>, TorBoxError> {
        let section = if matches!(job.work, Work::Magnet { .. } | Work::Torrent { .. }) { Section::Torrents } else { Section::Webdl };
        let saved_hash = job.hash.trim();
        let hash = if saved_hash.is_empty() { hash_of(&job.work) } else { saved_hash.to_ascii_lowercase() };
        match find_before_send(t, section, job, &hash).await {
            Ok(Some(found)) => return Ok(Some(found)),
            Ok(None) => {}
            Err(e) if job.step == Step::Sending => {
                // The failed request was a lookup, not a refusal of the earlier create.
                self.edit(&job.id, |j| {
                    if j.step == Step::Sending && !j.paused {
                        check_later(j, &e);
                    }
                });
                return Ok(None);
            }
            Err(e) => return Err(e),
        }
        {
            let mut s = self.store();
            let Some(live) = s.jobs.iter_mut().find(|j| j.id == job.id && !j.torbox_on_hold() && !j.paused && matches!(j.step, Step::Waiting | Step::Sending)) else { return Ok(None) };
            if live.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &live.id)) { return Ok(None) }
            live.step = Step::Sending;
            live.hash.clone_from(&hash);
        }
        let _ = self.save();
        let reply = match &job.work {
            Work::Magnet { link } => t.add_magnet(link).await,
            Work::Torrent { path } => {
                let bytes = std::fs::read(path).map_err(|_| TorBoxError { unreachable: false, retry: None, message: KEPT_GONE.into() })?;
                t.add_torrent_file(&bytes).await
            }
            Work::Link { link, .. } => t.add_link(link, job.password.as_deref()).await,
            Work::File { .. } => return Err(TorBoxError { unreachable: false, retry: None, message: "Nothing to send".into() }),
        };
        let c = match reply {
            Err(e) if e.unreachable && e.retry.is_some() => {
                // The POST may have landed. Reconcile after the server's delay, not as a fresh add.
                self.edit(&job.id, |j| {
                    if j.step == Step::Sending {
                        check_later(j, &e);
                    }
                });
                return Ok(None);
            }
            other => other?,
        };
        Ok(Some((c.id, if c.hash.is_empty() { hash } else { c.hash })))
    }

    pub(super) async fn not_sent(&self, job: &Job, e: TorBoxError) {
        // It may have been paused, changed or taken away while TorBox was asked.
        let Some(live) = self.store().jobs.iter().find(|j| j.id == job.id).cloned() else { return };
        if live.paused || live.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &live.id)) {
            return;
        }
        let job = &Job { tries: job.tries, ..live };
        if let Some(wait) = e.retry {
            self.edit(&job.id, |j| { j.step = Step::Waiting; j.after = now() + wait; j.note = e.message; });
            return;
        }
        if !e.unreachable {
            self.refused_by_torbox(job, &e.message).await;
            return;
        }
        if job.tries < 1 {
            self.edit(&job.id, |j| { j.tries += 1; j.after = now() + 3; j.note = e.message; });
            return;
        }
        if let Some(a) = job.asked.as_ref().filter(|_| !matches!(job.work, Work::Link { .. })) {
            if a.upload {
                self.start_here(job, a).await;
            }
            // Also when it may not start here: TorBox is asked again.
            self.edit(&job.id, |j| if j.step != Step::Failed { j.after = now() + if a.upload { 3 } else { 60 }; j.note = format!("Waiting for TorBox: {}", e.message); });
            return;
        }
        self.without_torbox(job, e.message).await;
    }

    /// Without TorBox the add goes the ordinary way (DL-14), with what was set and chosen for it. `message`: why, for a link that has no other way.
    async fn without_torbox(&self, job: &Job, message: String) {
        let mut o = options(&job.dir, job.plain);
        merge_plan_options(&mut o, &job.options, Vec::new(), false);
        if let Work::Torrent { path } = &job.work {
            match std::fs::read(path).ok().map(|b| chosen_numbers(job, &b)) {
                Some(Some(n)) if !n.is_empty() => { o.insert("select-file".into(), json!(n.iter().map(usize::to_string).collect::<Vec<_>>().join(","))); }
                Some(None) => {
                    self.edit(&job.id, |j| j.fail("A chosen file is not in the torrent"));
                    return;
                }
                _ => {}
            }
        }
        let added = match &job.work {
            Work::Magnet { link } => self.rpc.add_uri(&[link.clone()], &o).await,
            Work::Torrent { path } => match std::fs::read(path) {
                Ok(b) => self.rpc.add_file(false, base64::engine::general_purpose::STANDARD.encode(b), &o).await,
                Err(_) => Err(CallError::Rejected("the kept torrent file is gone".into())),
            },
            Work::Link { link, key } => {
                let own = Url::parse(link).ok().and_then(|u| host_for(&u));
                self.edit(&job.id, |j| match own {
                    Some(h) => { j.work = Work::File { source: Source::Host { host: h.id().into(), page: link.clone(), key: key.clone() } }; j.step = Step::Waiting; j.tries = 0; j.after = 0; j.note.clear(); }
                    None => j.fail(message),
                });
                return;
            }
            Work::File { .. } => return,
        };
        match added {
            Ok(gid) => {
                if job.start == "next" {
                    let _ = self.rpc.change_position(&gid, 0, "POS_SET").await;
                }
                if self.drop_job(job) {
                    let _ = self.engine_does("aria2.pause", &gid).await;
                }
                let _ = self.rpc.save_session().await;
            }
            Err(CallError::Rejected(e)) => self.edit(&job.id, |j| j.fail(plain_error(&e))),
            Err(CallError::Uncertain(_)) => self.edit(&job.id, |j| j.fail("The engine's answer was lost; look at the list before trying again")),
        }
    }

    /// TBX-6: TorBox refused a program's job; fall back to local engine or own host when allowed, never looping back to TorBox.
    /// Whoever waited for the same torrent has the same answer.
    pub(super) async fn refused_by_torbox(&self, job: &Job, message: &str) {
        // That one has no torrent file says nothing about the others.
        let others = if message == KEPT_GONE { Vec::new() } else { self.store().refused_with(&job.id) };
        self.refused_one(job, message).await;
        for other in &others {
            self.refused_one(other, message).await;
        }
    }

    async fn refused_one(&self, job: &Job, message: &str) {
        if job.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &job.id)) { return }
        let note = if message.starts_with("TorBox:") { message.to_string() } else { format!("TorBox: {message}") };
        if job.asked.is_none() && !self.programs.knows(&job.id) {
            self.edit(&job.id, |j| { j.remote = None; j.fail(message.to_string()); });
            return;
        }
        match &job.work {
            Work::Magnet { .. } | Work::Torrent { .. } if job.asked.as_ref().is_some_and(|a| a.upload) => {
                tracing::info!("TorBox refused program torrent ({}): {}", job.id, aria2_core::session::session_entry::text_for_log(message));
                self.start_here(job, job.asked.as_ref().unwrap()).await;
                self.edit(&job.id, |j| if j.step != Step::Failed { j.step = Step::Waiting; j.remote = None; j.after = now() + 3; j.note = note; });
            }
            Work::Link { link, key } => {
                let own = Url::parse(link).ok().and_then(|u| host_for(&u));
                self.edit(&job.id, |j| {
                    j.remote = None;
                    match own {
                        Some(h) => { j.work = Work::File { source: Source::Host { host: h.id().into(), page: link.clone(), key: key.clone() } }; j.step = Step::Waiting; j.tries = 0; j.after = 0; j.note = note; }
                        None => j.fail(message.to_string()),
                    }
                });
            }
            _ => self.edit(&job.id, |j| { j.remote = None; j.fail(message.to_string()); }),
        }
    }

    /// Progress of what TorBox is fetching; what is ready becomes one job per file.
    pub(super) async fn ask_torbox(&self) {
        self.join_same();
        if self.store().torbox_recovery_dirty { let _ = self.save(); }
        for section in [Section::Torrents, Section::Webdl] {
            let (recovery, jobs): (Vec<Job>, Vec<Job>) = self.store().jobs.iter().filter(|j| {
                !matches!(j.work, Work::File { .. }) && matches!(j.work, Work::Link { .. }) == (section == Section::Webdl)
                    && (j.may_check_recovery(now()) || !j.torbox_on_hold() && j.step == Step::Fetching && !j.paused && j.after <= now())
                    && j.asked.as_ref().is_none_or(|a| self.torrent_intent_agrees(a, &j.id))
            }).cloned().partition(Job::torbox_on_hold);
            if jobs.is_empty() && recovery.is_empty() {
                continue;
            }
            let Some(t) = self.torbox() else {
                for j in &jobs { self.edit(&j.id, |j| { j.missing_polls = 0; j.remote_sample = Some(RemoteSample::Waiting); j.note = "Waiting: TorBox is off or has no key".into(); }); }
                if !jobs.is_empty() { let _ = self.save(); }
                continue;
            };
            let list = match t.list(section).await {
                Ok(l) => l,
                Err(e) => {
                    for j in &jobs { self.edit(&j.id, |j| poll_later(j, &e)); }
                    self.cool_recovery(&recovery, &e);
                    if !jobs.is_empty() { let _ = self.save(); }
                    continue;
                }
            };
            let ordinary = !jobs.is_empty();
            let mut retired = false;
            let mut missing = Vec::new();
            // Process visible items first, even if the queue is slow or unavailable.
            for job in jobs {
                let Some(e) = find(&list.rows, &job).or_else(|| {
                    if list.well_formed && job.remote.is_none() && job.hash.trim().is_empty() {
                        unique_web_source(&list.rows, &job).ok().flatten()
                    } else {
                        None
                    }
                }) else {
                    missing.push(job);
                    continue;
                };
                self.edit(&job.id, |j| {
                    if j.step == Step::Fetching {
                        j.missing_polls = 0;
                        j.remote = Some(e.id);
                        if !e.hash.is_empty() { j.hash.clone_from(&e.hash); }
                    }
                });
                if let Some(error) = &e.error {
                    self.refused_by_torbox(&job, error).await;
                } else if e.ready && !e.files.is_empty() {
                    self.edit(&job.id, |j| j.remote_sample = Some(RemoteSample::Waiting));
                    self.split(&job, section, e).await;
                } else {
                    self.edit(&job.id, |j| {
                        if j.step == Step::Fetching && !j.paused {
                            j.after = 0;
                            j.observe_remote(e, now());
                            if e.ready {
                                j.after = now() + 5;
                                j.remote_sample = Some(RemoteSample::Waiting);
                                j.note = "TorBox has not supplied a complete file list; rechecking".into();
                            }
                        }
                    });
                }
            }
            let queued = if !missing.is_empty() || recovery.iter().any(|j| j.recovery_needs_queue(&list)) {
                Some(t.queued(section).await)
            } else { None };
            if let Some(queued) = &queued {
                for job in &missing {
                    self.edit(&job.id, |j| {
                        if j.step != Step::Fetching || j.paused {
                            return;
                        }
                        let hash = j.hash.trim().to_ascii_lowercase();
                        j.remote_sample = Some(RemoteSample::Waiting);
                        j.after = 0;
                        match &queued {
                            Ok(queue) if queue.rows.contains(&hash) => {
                                j.missing_polls = 0;
                                j.note = "Waiting for a free place in TorBox".into();
                            }
                            Ok(queue) if list.complete && queue.complete && (!hash.is_empty() || (j.remote.is_some() && queue.rows.is_empty())) => {
                                j.missing_polls += 1;
                                // Count polls, not wall time: a suspension or slow response is not evidence.
                                if j.missing_polls >= MISSING_POLLS {
                                    j.retire_torbox();
                                    retired = true;
                                } else {
                                    j.note = "Checking whether TorBox still has this download".into();
                                }
                            }
                            Ok(_) => poll_later(j, &crate::torbox::incomplete_list()),
                            Err(e) => poll_later(j, e),
                        }
                    });
                }
            }
            if let Some(Err(e)) = &queued {
                self.cool_recovery(recovery.iter().filter(|j| j.recovery_needs_queue(&list)), e);
            }
            if !recovery.is_empty() {
                self.reconcile_saved_torbox(section, &recovery, &list, queued.as_ref());
            }
            if retired { self.store().torbox_recovery_dirty = true; }
            if ordinary || self.store().torbox_recovery_dirty { let _ = self.save(); }
        }
    }

    /// What is ready becomes one job per file, for everybody who waited for it. Whose files are not in it has them fetched here (#1016).
    pub(super) async fn split(&self, job: &Job, section: Section, e: &Entry) {
        if job.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &job.id)) { return }
        let own = if section == Section::Torrents { self.own_files(job, e) } else { None };
        for job in self.ready_jobs(job, e) {
            if job.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &job.id)) { continue }
            let exact = job.asked.as_ref().and_then(|a| self.torrent_select(a)).is_some();
            let packed = if exact {
                matches!(e.files.as_slice(), [f] if f.name.to_ascii_lowercase().ends_with(".zip"))
                    && (own.is_none() || e.is_pack(own.as_deref()))
            } else {
                packed::lacks_files(&job, e, own.as_deref())
            };
            if section == Section::Torrents && packed {
                self.take_pack(&job, e).await;
            } else if section == Section::Torrents && exact && own.is_none() && common_torbox_root(e) {
                // The provider does not say whether this shared prefix is its wrapper
                // or an actual member directory. Never strip it on the caller's behalf.
                let why = "TorBox cannot verify the torrent-relative path without the torrent description";
                self.refused_one(&job, why).await;
            } else {
                self.split_one(&job, section, e, own.as_deref());
            }
        }
    }

    fn split_one(&self, job: &Job, section: Section, e: &Entry, own: Option<&[String]>) {
        let mut s = self.store();
        // It may have been paused or its files chosen while TorBox was asked. A paused one becomes its files once it goes on.
        let Some(job) = s.jobs.iter().find(|j| j.id == job.id && !j.paused).cloned() else { return };
        if job.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &job.id)) { return }
        let named = if let Work::Magnet { link } = &job.work { aria2_protocol::bittorrent::magnet::files_in_link(link) } else { None };
        let exact = job.asked.as_ref().and_then(|a| self.torrent_select(a));
        let mut rooted = exact.is_some() && common_torbox_root(e);
        if rooted && let Some(own) = own {
            let raw: HashSet<_> = e.files.iter().map(torbox_path).collect();
            let stripped: HashSet<_> = raw.iter().filter_map(|path| path.split_once('/').map(|(_, rest)| rest)).collect();
            let raw_complete = own.iter().all(|path| raw.contains(path));
            let stripped_complete = own.iter().all(|path| stripped.contains(path.as_str()));
            if raw_complete == stripped_complete {
                drop(s);
                self.edit(&job.id, |j| j.fail("TorBox did not identify one unambiguous torrent root"));
                return;
            }
            rooted = stripped_complete;
        }
        let exact_path = |f: &crate::torbox::File| exact_torbox_path(rooted, f);
        let mut chosen: Vec<&crate::torbox::File> = if let Some(select) = &exact {
            match select.find(e.files.iter().filter(|f| !is_padding(&torbox_path(f))).map(|f| (f, exact_path(f), f.size))) {
                Ok(f) => vec![f],
                Err(why) => {
                    drop(s);
                    self.edit(&job.id, |j| j.fail(why));
                    return;
                }
            }
        } else if job.selected_paths.is_empty() {
            match named.map(|named| files_by_number(&e.files, &named)) {
                None => e.files.iter().collect(),
                Some(Some(files)) => files,
                Some(None) => {
                    drop(s);
                    self.edit(&job.id, |j| j.fail("TorBox does not number the files of this torrent as the link does, so the ones it names cannot be told"));
                    return;
                }
            }
        } else {
            let matched = match_torbox_files(&e.files, &job.selected_paths, &e.name);
            if matched.len() != job.selected_paths.len() {
                drop(s);
                self.edit(&job.id, |j| j.fail("A chosen file was not found in TorBox"));
                return;
            }
            matched
        };
        if job.asked.is_some() && job.selected_paths.is_empty() && !chosen.iter().all(|f| is_padding(&torbox_path(f))) {
            chosen.retain(|f| !is_padding(&torbox_path(f)));
        }
        let waits = job.asked.as_ref().is_some_and(|a| a.choose);
        let mut taken: HashSet<String> = s.jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
        // The id of each file, a new job's or that of the one that fetches the same file already, and where it is copied to from there.
        let (mut ids, mut shared, mut moved) = (Vec::new(), Vec::new(), Vec::new());
        let mut places: Vec<Option<PathBuf>> = Vec::new();
        let by_program = job.asked.is_some() || self.programs.knows(&job.id);
        // What waits for a choice is nobody's yet.
        let unchosen = self.programs.torbox_waits();
        let files: Vec<Job> = chosen.iter().filter_map(|f| {
            let mut dir = job.dir.clone();
            if e.files.len() > 1 {
                dir.extend(f.folder.iter().map(|p| text::safe_name(p)));
            }
            let own = text::safe_name(&f.name);
            // A file that is off the disk by now is fetched again.
            let on_disk = |id: &str| !matches!(self.finished.file(id), Ok(Some((path, ..))) if !Path::new(&path).exists());
            if let Some((id, place)) = s.fetching(section, e.id, f.id, &path_key(&dir, &own), &on_disk) {
                let elsewhere = place != path_key(&dir, &own);
                if elsewhere && !waits && unchosen.contains_key(&id) {
                    // Held for the choice of another request only: it is fetched to where it is wanted now, and copied for that one.
                    moved.push((id.clone(), dir.clone(), unique(&mut taken, &dir, &own)));
                    places.push(None);
                } else {
                    places.push(elsewhere.then(|| dir.join(&own)));
                }
                shared.push((id.clone(), f.infected));
                ids.push(id);
                return None;
            }
            places.push(None);
            let name = unique(&mut taken, &dir, &text::safe_name(&f.name));
            let new = Job {
                id: new_id(), work: Work::File { source: Source::TorBox { section, id: e.id, file: f.id } }, name, size: f.size, size_precision: None, dir, unnamed: false, plain: job.plain, step: Step::Waiting, gid: String::new(), failure_episode: String::new(),
                note: if f.infected { "Through TorBox; TorBox says this file is infected".into() } else { "Through TorBox".into() },
                paused: f.infected || waits, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, torbox_recovery: None, missing_polls: 0, progress: 0.0, remote_sample: None, selected_paths: Vec::new(), options: job.options.clone(), start: job.start.clone(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors: Mirrors::default(), turned: false, asked: None, damage: Default::default(), account_user: String::new(), password: None,
            };
            ids.push(new.id.clone());
            Some(new)
        }).collect();
        // The owner has those that no submission has, and all that he asks for himself.
        let his: Vec<String> = shared.iter().map(|(id, _)| id.clone()).filter(|id| !by_program || !self.programs.knows(id)).collect();
        let parted = by_program.then(|| Parted {
            from: job.id.clone(),
            mark: job.asked.as_ref().map(|a| a.mark.clone()),
            choose: waits,
            files: chosen.iter().zip(&ids).zip(&places).enumerate().map(|(n, ((f, id), at))| PartedFile { id: id.clone(), wanted: job.selected_paths.get(n).cloned().unwrap_or_default(), shown: if exact.is_some() { exact_path(f) } else { without_root(&torbox_path(f), &e.name) }, size: f.size, at: at.as_ref().map(|p| p.to_string_lossy().into_owned()).unwrap_or_default() }).collect(),
        });
        let change = |s: &mut Store| {
            if let Some(at) = s.jobs.iter().position(|j| j.id == job.id) {
                s.jobs.splice(at..=at, files);
            }
            // Whoever paused it, and whether or not it failed for them: this one wants it.
            for j in s.jobs.iter_mut().filter(|j| !waits && shared.iter().any(|(id, infected)| *id == j.id && !infected)) {
                j.paused = false;
                if j.step == Step::Failed {
                    j.anew();
                }
            }
            for (id, dir, name) in &moved {
                s.jobs.iter_mut().filter(|j| j.id == *id).for_each(|j| (j.dir, j.name) = (dir.clone(), name.clone()));
            }
            // What is still to be chosen is copied when it was.
            for (of, place) in ids.iter().zip(&places).filter(|_| !waits) {
                if let Some(place) = place {
                    s.through.copy(same::ToCopy { of: of.clone(), place: place.clone(), own: !by_program });
                }
            }
            if section == Section::Torrents {
                Self::note_set(s, e, &chosen);
            }
        };
        for (id, ..) in &moved {
            if let Some(j) = s.jobs.iter().find(|j| j.id == *id) {
                self.programs.place_apart(id, &j.dir.join(&j.name));
            }
        }
        match parted {
            // It is still one job then, and the next round tries again.
            Some(p) => if self.part_job(&mut s, p, change).is_err() { return },
            None => change(&mut s),
        }
        drop(s);
        his.iter().for_each(|id| self.programs.share(id));
        self.hand_copies();
        if let Work::Torrent { path } = &job.work {
            let _ = std::fs::remove_file(path);
        }
    }
}

/// #862: one rule that settles both `f.kind` and `f.torbox` under the current settings and site list,
/// shared by the resolver and every submission path (full and plain).
pub(crate) fn settle_torbox(f: &mut crate::resolver::Found, scope: &crate::resolver::TorBoxScope) {
    use crate::resolver::{Kind, State};
    if f.state == State::Offline {
        f.torbox = false;
        return;
    }
    match &f.kind {
        Kind::Magnet | Kind::Torrent(_) => f.torbox = scope.torrents,
        Kind::Host(_) => {
            let unread_folder = f.no_file && f.detail.as_deref().is_some_and(|d| d.ends_with("files of this folder could not be read"));
            f.torbox = !unread_folder && Url::parse(&f.url).is_ok_and(|u| scope.has(&u) || (f.state == State::Unknown && scope.has_stream(&u)));
        }
        Kind::TorBoxOnly => f.torbox = Url::parse(&f.url).is_ok_and(|u| scope.has(&u) || scope.has_stream(&u)),
        Kind::Direct => {
            let url = Url::parse(&f.url).ok().filter(|u| matches!(u.scheme(), "http" | "https"));
            let promote = url.as_ref().is_some_and(|u| {
                host_for(u).is_none()
                    && (scope.has(u) || (f.explicit && f.state == State::Unknown && f.detail.as_deref() != Some("Sign-in saved") && scope.has_stream(u)))
            });
            if promote {
                f.kind = Kind::TorBoxOnly;
                f.torbox = true;
                f.no_file = false;
                f.detail = None;
                if f.name.is_none() {
                    f.name = crate::resolver::text::name_of(&f.url);
                }
            } else {
                f.torbox = false;
            }
        }
        Kind::Metalink(_) => f.torbox = false,
    }
}

async fn find_before_send(t: &TorBox, section: Section, job: &Job, hash: &str) -> Result<Option<(Option<u64>, String)>, TorBoxError> {
    let list = t.list(section).await?;
    let mut there = list.rows.iter().find(|e| e.error.is_none() && (job.remote == Some(e.id) || !hash.is_empty() && e.hash == hash));
    if there.is_none() && list.well_formed {
        there = unique_web_source(&list.rows, job).map_err(|()| TorBoxError {
            unreachable: false, retry: Some(15), message: "TorBox has multiple downloads for this link".into(),
        })?;
    }
    if let Some(e) = there {
        return Ok(Some((Some(e.id), if e.hash.is_empty() { hash.into() } else { e.hash.clone() })));
    }
    if job.step == Step::Sending {
        let queue = t.queued(section).await?;
        if queue.rows.contains(hash) {
            return Ok(Some((job.remote, hash.into())));
        }
        if !queue.complete {
            return Err(crate::torbox::incomplete_list());
        }
        // Web creates only tell us their hash in the reply. Without it, a queued row
        // cannot be ruled out as ours; look for the original URL in the main list again.
        if hash.is_empty() && (!queue.rows.is_empty() || list.rows.iter().any(|e| e.source.as_deref().is_none_or(|s| s.trim().is_empty()))) {
            return Err(TorBoxError { unreachable: true, retry: None, message: "Waiting to identify the earlier TorBox request".into() });
        }
    }
    if !list.well_formed || (job.step == Step::Sending && !list.complete) {
        return Err(crate::torbox::incomplete_list());
    }
    Ok(None)
}

fn check_later(job: &mut Job, error: &TorBoxError) {
    let wait = error.retry.unwrap_or(if error.unreachable { 15 } else { 60 });
    job.missing_polls = 0;
    job.after = now() + wait;
    job.remote_sample = Some(RemoteSample::Waiting);
    job.note.clone_from(&error.message);
}

fn poll_later(job: &mut Job, error: &TorBoxError) {
    if job.step == Step::Fetching && !job.paused {
        check_later(job, error);
    }
}

fn find<'a>(list: &'a [Entry], job: &Job) -> Option<&'a Entry> {
    let hash = job.hash.trim();
    list.iter().find(|e| job.remote == Some(e.id)).or_else(|| list.iter().find(|e| !hash.is_empty() && e.hash.eq_ignore_ascii_case(hash)))
}

fn unique_web_source<'a>(list: &'a [Entry], job: &Job) -> Result<Option<&'a Entry>, ()> {
    let Work::Link { link, .. } = &job.work else { return Ok(None) };
    // A URL is not a remote identity: an older failed attempt at that URL is not this job.
    let mut matches = list.iter().filter(|e| e.error.is_none() && e.source.as_deref() == Some(link.as_str()));
    let first = matches.next();
    if matches.next().is_some() { Err(()) } else { Ok(first) }
}

impl Store {
    /// The job or download that fetches this file of TorBox, and where to; rather one that does it to this place.
    fn fetching(&self, section: Section, item: u64, file: u64, place: &str, on_disk: &dyn Fn(&str) -> bool) -> Option<(String, String)> {
        let same = |source: &Source| matches!(source, Source::TorBox { section: s, id, file: f } if (*s, *id, *f) == (section, item, file));
        let jobs = self.jobs.iter().filter(|j| matches!(&j.work, Work::File { source } if same(source))).map(|j| (j.id.clone(), path_key(&j.dir, &j.name)));
        let downloads = self.downloads.iter().filter(|(gid, h)| same(&h.source) && !h.key.is_empty() && on_disk(gid)).map(|(gid, h)| (gid.clone(), h.key.clone()));
        let all: Vec<_> = jobs.chain(downloads).collect();
        all.iter().find(|(_, at)| at == place).or(all.first()).cloned()
    }
}

/// The files that a link names by their numbers in the torrent, from 1. TorBox counts them from 0; None when it has them in another way, as then a
/// number would be another file.
fn files_by_number<'a>(files: &'a [crate::torbox::File], named: &[usize]) -> Option<Vec<&'a crate::torbox::File>> {
    let ids: HashSet<u64> = files.iter().map(|f| f.id).collect();
    if ids.len() != files.len() || !(0..files.len() as u64).all(|n| ids.contains(&n)) {
        return None;
    }
    let found: Vec<_> = named.iter().filter_map(|n| files.iter().find(|f| f.id + 1 == *n as u64)).collect();
    (found.len() == named.len()).then_some(found)
}

fn torbox_path(f: &crate::torbox::File) -> String {
    f.folder.iter().chain([&f.name]).cloned().collect::<Vec<_>>().join("/")
}

/// TorBox gives a torrent's folder with its files.
fn without_root(path: &str, root: &str) -> String {
    match path.split_once('/') {
        Some((first, rest)) if first.eq_ignore_ascii_case(root) => rest.into(),
        _ => path.into(),
    }
}

/// Files that only fill a torrent's pieces up and are of no use to anybody.
pub(super) fn is_padding(path: &str) -> bool {
    let path = path.replace('\\', "/");
    path.split('/').any(|p| p == ".pad") || path.rsplit('/').next().is_some_and(|n| n.starts_with("_____padding_file"))
}

fn common_torbox_root(e: &Entry) -> bool {
    !e.name.is_empty() && !e.files.is_empty() && e.files.iter().all(|f| f.folder.first() == Some(&e.name))
}

/// TorBox wraps a rooted listing consistently. A mixed listing is already
/// relative, so a real subdirectory named like the torrent is left intact.
fn exact_torbox_path(rooted: bool, file: &crate::torbox::File) -> String {
    let raw = torbox_path(file);
    if !rooted { return raw }
    raw.split_once('/').map_or_else(|| raw.clone(), |(_, relative)| relative.to_owned())
}

/// The numbers of a job's chosen files inside its torrent, none when all are taken; None when one of them is not there.
pub(super) fn chosen_numbers(job: &Job, bytes: &[u8]) -> Option<Vec<usize>> {
    let files = crate::resolver::opened::files_inside(bytes);
    job.selected_paths.iter().map(|p| files.iter().find(|f| norm_rel_path(&f.path) == norm_rel_path(p)).map(|f| f.index)).collect()
}

fn norm_rel_path(p: &str) -> String {
    p.replace('\\', "/").trim_matches('/').to_ascii_lowercase()
}

/// Match chosen torrent file paths against TorBox's file list (DL-24).
/// TorBox paths may include the torrent's root folder name as a prefix.
fn match_torbox_files<'a>(
    files: &'a [crate::torbox::File],
    wanted: &[String],
    root_name: &str,
) -> Vec<&'a crate::torbox::File> {
    let root_prefix = {
        let r = norm_rel_path(root_name);
        if r.is_empty() { None } else { Some(format!("{r}/")) }
    };
    let mut out = Vec::new();
    for want in wanted {
        let w = norm_rel_path(want);
        if let Some(found) = files.iter().find(|f| {
            let full = if f.folder.is_empty() {
                norm_rel_path(&f.name)
            } else {
                norm_rel_path(&format!("{}/{}", f.folder.join("/"), f.name))
            };
            if full == w {
                return true;
            }
            if let Some(prefix) = &root_prefix {
                if full.strip_prefix(prefix) == Some(w.as_str()) {
                    return true;
                }
            }
            false
        }) {
            out.push(found);
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::super::replacement::tests::{mock_rpc, test_links};
    use super::*;
    use crate::resolver::web::{Req, Resp, Web};
    use crate::resolver::{Found, Kind};

    /// The account's list is empty, and the owner pauses while it is asked for.
    struct PausedMeanwhile(Arc<Links>, std::sync::atomic::AtomicUsize);

    #[async_trait::async_trait]
    impl Web for PausedMeanwhile {
        async fn send(&self, _req: Req) -> Result<Resp, String> {
            if self.1.fetch_add(1, std::sync::atomic::Ordering::SeqCst) == 0 {
                self.0.pause(None, true)?;
            }
            Ok(Resp { status: 200, body: br#"{"success":true,"data":[]}"#.to_vec(), ..Default::default() })
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { String::new() }
    }

    #[tokio::test]
    async fn a_job_that_is_paused_during_the_look_is_not_sent() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let mut f = Found::default();
        (f.kind, f.url) = (Kind::TorBoxOnly, "https://share.example/f".into());
        l.add(vec![(0, Some(f))], Plan { dir: Some(dir.clone()), torbox: true, start: "now".into(), ..Default::default() }).await;
        let job = l.store().jobs[0].clone();
        let web = Arc::new(PausedMeanwhile(Arc::clone(&l), Default::default()));
        let account = TorBox::new(Arc::clone(&web) as Arc<dyn Web>, "key".into());
        assert!(l.send_one(&account, &job).await.is_ok_and(|sent| sent.is_none()));
        // Only the look: nothing was added, and it waits to be resumed.
        assert_eq!(web.1.load(std::sync::atomic::Ordering::SeqCst), 1);
        assert!(matches!(l.store().jobs.as_slice(), [j] if j.paused && j.step == Step::Waiting));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn plain_program_add_takes_torbox_only_when_allowed() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        l.enable_test_torbox("both", &["share.example"]);
        let mut f = Found::default();
        (f.kind, f.url, f.torbox) = (Kind::TorBoxOnly, "https://share.example/file.bin".into(), true);
        let o1 = super::super::programs::Order { program: "p1".into(), name: "Example".into(), key: "k1".into(), fingerprint: "fp1".into(), folder: dir.clone() };
        let no = Arc::clone(&l).program_add(o1, vec![Some(f.clone())], false, None).await.unwrap();
        assert_eq!(no["refused"], "not_supported");
        let o2 = super::super::programs::Order { program: "p1".into(), name: "Example".into(), key: "k2".into(), fingerprint: "fp2".into(), folder: dir.clone() };
        let yes = Arc::clone(&l).program_add(o2, vec![Some(f)], true, None).await.unwrap();
        assert!(yes["refused"].is_null());
        assert_eq!(l.store().jobs.len(), 1);
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn two_file_torrent() -> Vec<u8> {
        b"d8:announce15:http://t.test/a4:infod5:filesld6:lengthi10e4:pathl5:a.txteed6:lengthi20e4:pathl5:b.txteee4:name3:box12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec()
    }

    pub(super) fn test_job(id: &str, dir: &std::path::Path, work: Work, asked: Option<Asked>, selected_paths: Vec<String>) -> Job {
        Job {
            id: id.into(), work, name: "box".into(), size: 30, size_precision: None, dir: dir.to_path_buf(), unnamed: false, plain: false, step: Step::Waiting, gid: String::new(), failure_episode: String::new(),
            note: String::new(), paused: false, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, torbox_recovery: None, missing_polls: 0, progress: 0.0, remote_sample: None, selected_paths, options: Default::default(), start: "now".into(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors: Mirrors::default(), turned: false, asked, damage: Default::default(), account_user: String::new(), password: None,
        }
    }

    #[tokio::test]
    async fn refused_torrent_with_upload_starts_here_with_chosen_file() {
        let seen_select = Arc::new(std::sync::Mutex::new(String::new()));
        let cap = Arc::clone(&seen_select);
        let (l, dir) = test_links(mock_rpc(move |m, p| match m {
            "aria2.addTorrent" => {
                *cap.lock().unwrap() = p.as_array().and_then(|a| a.iter().find_map(|v| v["select-file"].as_str())).unwrap_or("").into();
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "gid-local" })
            }
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
        }).await);
        l.enable_test_torbox("both", &[]);
        let bytes = two_file_torrent();
        let files = crate::resolver::opened::files_inside(&bytes);
        let mut f = Found::default();
        (f.kind, f.url, f.torbox, f.files) = (Kind::Torrent(bytes), "https://example.test/box.torrent".into(), true, files);
        let o = super::super::programs::Order { program: "p1".into(), name: "Example".into(), key: "k-ref".into(), fingerprint: "fp-ref".into(), folder: dir.clone() };
        let take = super::super::programs::Take { source: "s1".into(), found: f, files: vec![2] };
        let plan = Plan { dir: Some(dir.clone()), start: "now".into(), by_program: true, torbox: true, ..Default::default() };
        let routes = super::super::programs::Routes { upload: true, torbox: true };
        let added = Arc::clone(&l).submission_add(o, vec![take], plan, routes, super::super::programs::Go::Add(None, None)).await.unwrap();
        assert!(added["refused"].is_null(), "unexpected refusal: {added}");
        let job = l.store().jobs[0].clone();
        l.not_sent(&job, TorBoxError { unreachable: false, retry: None, message: "Too large for plan".into() }).await;
        assert_eq!(seen_select.lock().unwrap().as_str(), "2");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn refused_torrent_without_upload_fails_with_message() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let asked = Asked { mark: "sub-1:0".into(), upload: false, choose: false, torrent_select: None };
        let job = test_job("job-1", &dir, Work::Magnet { link: "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into() }, Some(asked), vec![]);
        l.store().jobs.push(job.clone());
        l.not_sent(&job, TorBoxError { unreachable: false, retry: None, message: "Too large for plan".into() }).await;
        let j = &l.store().jobs[0];
        assert_eq!(j.step, Step::Failed);
        assert_eq!(j.note, "Too large for plan");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn accepted_job_later_reported_failed_by_torbox_falls_back() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let asked = Asked { mark: "sub-1:0".into(), upload: false, choose: false, torrent_select: None };
        let mut job = test_job("job-1", &dir, Work::Link { link: "https://pixeldrain.com/u/abc12345".into(), key: None }, Some(asked), vec![]);
        job.step = Step::Fetching;
        job.remote = Some(42);
        l.store().jobs.push(job.clone());
        l.refused_by_torbox(&job, "TorBox: failed on server").await;
        let j = &l.store().jobs[0];
        assert_eq!(j.step, Step::Waiting);
        assert!(matches!(j.work, Work::File { source: Source::Host { .. } }));
        assert!(j.note.contains("failed on server"));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn refused_host_link_falls_back_to_own_host_and_torbox_only_fails() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let asked = Asked { mark: "sub-1:0".into(), upload: false, choose: false, torrent_select: None };
        let host_job = test_job("job-h", &dir, Work::Link { link: "https://pixeldrain.com/u/abc12345".into(), key: None }, Some(asked.clone()), vec![]);
        let only_job = test_job("job-o", &dir, Work::Link { link: "https://only-torbox.example/f".into(), key: None }, Some(asked), vec![]);
        l.store().jobs.extend([host_job.clone(), only_job.clone()]);
        l.not_sent(&host_job, TorBoxError { unreachable: false, retry: None, message: "Daily limit".into() }).await;
        l.not_sent(&only_job, TorBoxError { unreachable: false, retry: None, message: "Daily limit".into() }).await;
        let s = l.store();
        assert!(matches!(s.jobs[0].work, Work::File { source: Source::Host { .. } }) && s.jobs[0].step == Step::Waiting && s.jobs[0].note.contains("Daily limit"));
        assert!(s.jobs[1].step == Step::Failed && s.jobs[1].note == "Daily limit");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn plain_program_add_host_link_refused_by_torbox_falls_back_to_own_host() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        l.enable_test_torbox("both", &["pixeldrain.com"]);
        let mut f = Found::default();
        (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
        let o = super::super::programs::Order { program: "p1".into(), name: "Example".into(), key: "k-plain-ref".into(), fingerprint: "fp-plain-ref".into(), folder: dir.clone() };
        let added = Arc::clone(&l).program_add(o, vec![Some(f)], true, None).await.unwrap();
        assert!(added["refused"].is_null());
        let job = l.store().jobs[0].clone();
        assert!(job.asked.is_some());
        l.not_sent(&job, TorBoxError { unreachable: false, retry: None, message: "Daily limit".into() }).await;
        let j = &l.store().jobs[0];
        assert!(matches!(j.work, Work::File { source: Source::Host { .. } }) && j.step == Step::Waiting && j.note == "TorBox: Daily limit");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn owner_add_refused_by_torbox_fails_with_message() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let mut f = Found::default();
        (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
        l.add(vec![(0, Some(f))], Plan { dir: Some(dir.clone()), torbox: true, start: "now".into(), ..Default::default() }).await;
        let job = l.store().jobs[0].clone();
        l.not_sent(&job, TorBoxError { unreachable: false, retry: None, message: "Daily limit".into() }).await;
        let j = &l.store().jobs[0];
        assert_eq!(j.step, Step::Failed);
        assert_eq!(j.note, "Daily limit");
        let _ = std::fs::remove_dir_all(&dir);
    }
}
