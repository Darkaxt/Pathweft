//! What goes through TorBox: a job is sent, watched while TorBox fetches it, and becomes one job per file (DL-14, DL-24).

use super::*;

impl Links {
    pub(super) async fn send_to_torbox(&self) {
        let open = |j: &&Job| !matches!(j.work, Work::File { .. }) && matches!(j.step, Step::Waiting | Step::Sending) && !j.paused && j.after <= now();
        for _ in 0..5 {
            let Some(job) = self.store().jobs.iter().find(open).cloned() else { return };
            let Some(account) = self.torbox() else {
                self.edit(&job.id, |j| { j.after = now() + 10; j.note = "Waiting: TorBox is off or has no key".into(); });
                continue;
            };
            match self.send_one(&account, &job).await {
                Ok(c) => {
                    self.edit(&job.id, |j| {
                        j.step = Step::Fetching;
                        j.remote = c.0;
                        j.hash = c.1;
                        j.since = now();
                        j.note = "Through TorBox".into();
                    });
                }
                Err(e) => self.not_sent(&job, e).await,
            }
            let _ = self.save();
        }
    }

    /// Sends it, unless the account already has it: from an earlier try, or because the user added it himself.
    async fn send_one(&self, t: &TorBox, job: &Job) -> Result<(Option<u64>, String), TorBoxError> {
        let (section, hash) = match &job.work {
            Work::Magnet { link } => (Section::Torrents, aria2_protocol::bittorrent::magnet::MagnetLink::parse(link).map(|m| m.info_hash_hex().to_ascii_lowercase()).unwrap_or_default()),
            Work::Torrent { path } => (Section::Torrents, std::fs::read(path).ok().and_then(|b| aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&b).ok()).map(|m| hex::encode(m.network_info_hash())).unwrap_or_default()),
            _ => (Section::Webdl, String::new()),
        };
        let link = if let Work::Link { link, .. } = &job.work { Some(link.as_str()) } else { None };
        let there = t.list(section).await?.into_iter().find(|e| e.error.is_none() && (!hash.is_empty() && e.hash == hash || link.is_some() && e.source.as_deref() == link));
        if let Some(e) = there {
            return Ok((Some(e.id), e.hash));
        }
        if job.step == Step::Sending && !hash.is_empty() && t.queued(section).await?.contains(&hash) {
            return Ok((None, hash));
        }
        self.edit(&job.id, |j| j.step = Step::Sending);
        let _ = self.save();
        let c = match &job.work {
            Work::Magnet { link } => t.add_magnet(link).await?,
            Work::Torrent { path } => {
                let bytes = std::fs::read(path).map_err(|_| TorBoxError { unreachable: false, retry: None, message: "The kept torrent file is gone".into() })?;
                t.add_torrent_file(&bytes).await?
            }
            Work::Link { link, .. } => t.add_link(link, job.password.as_deref()).await?,
            Work::File { .. } => return Err(TorBoxError { unreachable: false, retry: None, message: "Nothing to send".into() }),
        };
        Ok((c.id, if c.hash.is_empty() { hash } else { c.hash }))
    }

    async fn not_sent(&self, job: &Job, e: TorBoxError) {
        if let Some(wait) = e.retry {
            self.edit(&job.id, |j| { j.step = Step::Waiting; j.after = now() + wait; j.note = format!("{} (next try in {})", e.message, minutes(wait)); });
            return;
        }
        if !e.unreachable {
            self.edit(&job.id, |j| j.fail(e.message));
            return;
        }
        if job.tries < 1 {
            self.edit(&job.id, |j| { j.tries += 1; j.after = now() + 3; j.note = e.message; });
            return;
        }
        // Without TorBox the add goes the ordinary way (DL-14).
        let o = options(&job.dir, job.plain);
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
                    None => j.fail(e.message),
                });
                return;
            }
            Work::File { .. } => return,
        };
        match added {
            Ok(_) => {
                if let Work::Torrent { path } = &job.work { let _ = std::fs::remove_file(path); }
                self.store().jobs.retain(|j| j.id != job.id);
                let _ = self.rpc.save_session().await;
            }
            Err(CallError::Rejected(e)) => self.edit(&job.id, |j| j.fail(plain_error(&e))),
            Err(CallError::Uncertain(_)) => self.edit(&job.id, |j| j.fail("The engine's answer was lost; look at the list before trying again")),
        }
    }

    /// Progress of what TorBox is fetching; what is ready becomes one job per file.
    pub(super) async fn ask_torbox(&self) {
        for section in [Section::Torrents, Section::Webdl] {
            let jobs: Vec<Job> = self.store().jobs.iter().filter(|j| j.step == Step::Fetching && !j.paused && j.after <= now() && matches!(j.work, Work::Link { .. }) == (section == Section::Webdl)).cloned().collect();
            if jobs.is_empty() {
                continue;
            }
            let Some(t) = self.torbox() else {
                for j in &jobs { self.edit(&j.id, |j| j.note = "Waiting: TorBox is off or has no key".into()); }
                continue;
            };
            let list = match t.list(section).await {
                Ok(l) => l,
                Err(e) => {
                    // Kept: TorBox goes on fetching. A refused key is not asked with again every 5 seconds.
                    let wait = e.retry.unwrap_or(if e.unreachable { 15 } else { 60 });
                    for j in &jobs { self.edit(&j.id, |j| { j.note = e.message.clone(); j.after = now() + wait; }); }
                    continue;
                }
            };
            let queued = if jobs.iter().any(|j| find(&list, j).is_none()) { t.queued(section).await.unwrap_or_default() } else { HashSet::new() };
            for job in jobs {
                let Some(e) = find(&list, &job) else {
                    self.edit(&job.id, |j| {
                        if !j.hash.is_empty() && queued.contains(&j.hash) {
                            j.since = now();
                            j.note = "Waiting for a free place in TorBox".into();
                        } else if now().saturating_sub(j.since) > 90 {
                            j.remote = None;
                            j.fail("TorBox no longer has this download");
                        }
                    });
                    continue;
                };
                if let Some(error) = &e.error {
                    self.edit(&job.id, |j| { j.remote = None; j.fail(format!("TorBox: {error}")); });
                } else if e.ready && !e.files.is_empty() {
                    self.split(&job, section, e);
                } else {
                    self.edit(&job.id, |j| {
                        j.remote = Some(e.id);
                        j.since = now();
                        j.progress = e.progress;
                        j.speed = e.speed;
                        if e.size > 0 { j.size = e.size; }
                        if !e.name.is_empty() { j.name = text::safe_name(&e.name); }
                        j.note = format!("Through TorBox, {}", if e.state.is_empty() { "fetching" } else { &e.state });
                    });
                }
            }
            let _ = self.save();
        }
    }

    fn split(&self, job: &Job, section: Section, e: &Entry) {
        let chosen: Vec<&crate::torbox::File> = if job.selected_paths.is_empty() {
            e.files.iter().collect()
        } else {
            let matched = match_torbox_files(&e.files, &job.selected_paths, &e.name);
            if matched.len() != job.selected_paths.len() {
                self.edit(&job.id, |j| j.fail("A chosen file was not found in TorBox"));
                return;
            }
            matched
        };
        let mut s = self.store();
        let mut taken: HashSet<String> = s.jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
        let files: Vec<Job> = chosen.into_iter().map(|f| {
            let mut dir = job.dir.clone();
            if e.files.len() > 1 {
                dir.extend(f.folder.iter().map(|p| text::safe_name(p)));
            }
            let name = unique(&mut taken, &dir, &text::safe_name(&f.name));
            Job {
                id: new_id(), work: Work::File { source: Source::TorBox { section, id: e.id, file: f.id } }, name, size: f.size, size_precision: None, dir, unnamed: false, plain: job.plain, step: Step::Waiting, gid: String::new(), failure_episode: String::new(),
                note: if f.infected { "Through TorBox; TorBox says this file is infected. Resume downloads it anyway".into() } else { "Through TorBox".into() },
                paused: f.infected, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, since: now(), progress: 0.0, speed: 0, selected_paths: Vec::new(), options: job.options.clone(), start: job.start.clone(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors: Mirrors::default(), turned: false, password: None,
            }
        }).collect();
        if let Some(at) = s.jobs.iter().position(|j| j.id == job.id) {
            s.jobs.splice(at..=at, files);
        }
        drop(s);
        if let Work::Torrent { path } = &job.work {
            let _ = std::fs::remove_file(path);
        }
    }
}

fn find<'a>(list: &'a [Entry], job: &Job) -> Option<&'a Entry> {
    list.iter().find(|e| job.remote == Some(e.id)).or_else(|| list.iter().find(|e| !job.hash.is_empty() && e.hash == job.hash))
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
