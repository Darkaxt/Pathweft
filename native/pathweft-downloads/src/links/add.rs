//! The links the user or a program chose, on their way into the list: plain ones go to the engine at once, the rest become jobs
//! (DL-13, DL-14), and several addresses of one file become one download (DL-35, DL-38).

use super::engine::merge_plan_options;
use super::mirrors::{Mirror, Mirrors};
use super::replacement::SIZE;
use super::{Asked, Job, Links, Source, Step, Work, new_id, now, options, path_key, plain_error};
use crate::resolver::{Found, Kind, State, text};
use crate::rpc_client::CallError;
use base64::Engine;
use serde_json::{Map, Value, json};
use std::collections::HashSet;
use std::path::{Path, PathBuf};

/// What to do with the links the user chose.
#[derive(Debug, Clone, Default)]
pub struct Plan {
    pub dir: Option<PathBuf>,
    /// Each package into a folder of its name.
    pub subfolders: bool,
    pub torbox: bool,
    pub plain: bool,
    /// Per-download engine options validated with scope "download" (DL-26).
    pub options: Map<String, Value>,
    /// Selected 1-based file indices per link id (DL-24).
    pub files: std::collections::HashMap<usize, Vec<usize>>,
    /// "now", "next" or "paused" (DL-25, DL-26).
    pub start: String,
    /// Of a program: a magnet waits for the choice of its files as soon as they are known.
    pub choose: bool,
    pub by_program: bool,
    /// The settings its folders were checked with; the present ones when there are none.
    pub settings: Option<crate::settings::Settings>,
    /// Per link number, what a submission wants of the job it becomes in TorBox.
    pub asked: std::collections::HashMap<usize, Asked>,
}

#[derive(Debug, Default)]
pub struct Added {
    pub gids: Vec<String>,
    pub jobs: Vec<String>,
    /// Link number and the id it got.
    pub ids: Vec<(usize, String)>,
    /// Link number, message, and whether it may have been added all the same.
    pub errors: Vec<(usize, String, bool)>,
    /// Of a program: the links whose file was in the list already, added by the owner.
    pub joined: Vec<usize>,
    /// What the torrents among them joined.
    pub torrents: Vec<super::Joined>,
    /// Known account trouble for a host in this add, without making any extra request (#718).
    pub account_trouble: Option<String>,
}

/// One file to add: its links' numbers, the first of them, and the others as mirrors.
struct One {
    numbers: Vec<usize>,
    found: Found,
    dir: PathBuf,
    others: Vec<Mirror>,
}

/// How many files these links are: mirrors of one count once.
pub fn separate(links: &[(usize, Option<Found>)]) -> usize {
    let mut met = text::SameFiles::default();
    let file = |f: &Found| f.file_name().map(|n| format!("{}\\{n}", f.folder.join("\\").to_lowercase()));
    links.iter().filter(|(n, f)| f.as_ref().and_then(|f| met.meet(file(f)?, f.size, f.size_precision, *n)).is_none()).count()
}

impl Links {
    /// Where a link's file goes. An empty folder takes the download folder with its folders by type (DL-28).
    pub(super) fn place(&self, plan: &Plan, settings: &crate::settings::Settings, f: &Found) -> PathBuf {
        let known = f.name.as_deref().map(text::safe_name);
        let mut dir = plan.dir.clone().unwrap_or_else(|| {
            crate::folders::resolve_dir(Path::new(&settings.dir), &settings.folders, known.as_deref(), matches!(f.kind, Kind::Magnet | Kind::Torrent(_)))
        });
        if let Some(p) = f.package.as_deref().filter(|_| plan.subfolders) {
            dir.push(text::safe_name(p));
        }
        dir.extend(f.folder.iter().map(|p| text::safe_name(p)));
        dir
    }

    /// DL-35: links that give the same file into the same folder are one download.
    fn files_of(&self, links: Vec<(usize, Option<Found>)>, plan: &Plan, out: &mut Added) -> Vec<One> {
        let settings = plan.settings.clone().unwrap_or_else(|| self.settings());
        let mut met = text::SameFiles::default();
        let mut files: Vec<One> = Vec::new();
        for (number, found) in links {
            let Some(mut f) = found else {
                out.errors.push((number, "This link is no longer in the list".into(), false));
                continue;
            };
            // A share whose files are not known, or a remark about one: there is nothing to download behind it.
            if f.no_file && matches!(f.kind, Kind::Host(_)) {
                out.errors.push((number, f.detail.unwrap_or_else(|| "There is no file behind this link".into()), false));
                continue;
            }
            // A sign-in typed into a link is written nowhere: a plain link goes to the engine alone, of the others the address is enough.
            if matches!(f.kind, Kind::Host(_) | Kind::TorBoxOnly) {
                f.url = text::without_sign_in(&f.url);
            }
            f.referer = f.referer.map(|r| text::without_sign_in(&r));
            let dir = self.place(plan, &settings, &f);
            let first = f.file_name().and_then(|n| met.meet(path_key(&dir, &n), f.size, f.size_precision, files.len()));
            if let Some(one) = first.and_then(|i| files.get_mut(i)) {
                one.numbers.push(number);
                one.others.extend(Mirror::of(&f));
                if one.found.size_precision.is_some() && f.size_precision.is_none() { (one.found.size, one.found.size_precision) = (f.size, None); }
                continue;
            }
            files.push(One { numbers: vec![number], found: f, dir, others: Vec::new() });
        }
        files
    }

    pub async fn add(&self, links: Vec<(usize, Option<Found>)>, plan: Plan) -> Added {
        let mut out = Added::default();
        let files = self.files_of(links, &plan, &mut out);
        if files.iter().any(|o| matches!(o.found.kind, Kind::Host(h) if h == super::limits::MEGA)) {
            out.account_trouble = self.signed_in(super::limits::MEGA).and_then(|s| s.account.trouble());
        }
        let mut taken: HashSet<String> = self.store().jobs.iter().map(|j| path_key(&j.dir, &j.name)).collect();
        let mut jobs = Vec::new();
        let single_link = files.len() == 1;
        let custom_out = plan.options.get("out").and_then(Value::as_str).filter(|_| single_link).map(text::safe_name).filter(|s| !s.is_empty());
        let there = if files.iter().any(|o| o.found.file_name().is_some()) { self.everything().await.unwrap_or_default() } else { Vec::new() };
        let mut next_pos: i64 = 0;
        for One { numbers, found: f, dir, others } in files {
            let index = numbers[0];
            let known = f.name.as_deref().map(text::safe_name);
            let through_torbox = plan.torbox && f.torbox || f.kind == Kind::TorBoxOnly;
            // DL-38: a file that is in the list already gets these addresses.
            let mirror = Mirror::of(&f).filter(|_| !through_torbox);
            // Of a page 0 says nothing, of a site that tells sizes exactly it is an empty file.
            let size = f.size.filter(|size| *size > 0 || mirror.as_ref().is_some_and(Mirror::tells_size)).map(|size| (size, f.size_precision));
            // Under a chosen name too: two downloads that write one file would damage it.
            if let (Some(first), Some(name)) = (&mirror, f.file_name().map(|own| custom_out.clone().unwrap_or(own))) {
                let all = std::iter::once(first.clone()).chain(others.iter().cloned()).collect();
                if let Some(id) = self.join(&there, &path_key(&dir, &name), size, all, None).await {
                    if !plan.by_program {
                        self.programs.share(&id);
                    } else if !self.programs.knows(&id) {
                        out.joined.extend(&numbers);
                    }
                    out.ids.extend(numbers.iter().map(|n| (*n, id.clone())));
                    if id.starts_with("job-") { out.jobs.push(id) } else { out.gids.push(id) }
                    continue;
                }
            }
            // To choose a name, an attachment without a byte has a size too. As a mirror it stays one of an unknown size: a site may only not say.
            let measured = size.or_else(|| f.size.filter(|_| matches!(f.kind, Kind::Direct)).map(|size| (size, f.size_precision)));
            let exact = measured.filter(|size| size.1.is_none()).map(|size| size.0.to_string());
            let mut name = |wanted: &str| self.store().own_name(&there, &mut taken, &dir, wanted, measured);
            let selected_files = plan.files.get(&index).cloned().unwrap_or_default();
            let selected_paths: Vec<String> = selected_files
                .iter()
                .filter_map(|idx| f.files.iter().find(|lf| lf.index == *idx).map(|lf| lf.path.clone()))
                .collect();
            let mut mirrors = Mirrors::default();
            if let Some(first) = mirror.filter(|_| !others.is_empty()) {
                mirrors.add(first, others);
            }
            let work = match (&f.kind, through_torbox) {
                // A choice beside the link wins over the one in it, and its files can still be unknown (TORR-14).
                (Kind::Magnet, true) if !selected_files.is_empty() => Work::Magnet { link: super::programs::with_files(&f.url, &selected_files) },
                (Kind::Magnet, true) => Work::Magnet { link: f.url.clone() },
                (Kind::Torrent(bytes), true) => {
                    let path = self.data_dir().join(format!("torbox-{}.torrent", hex::encode(rand::random::<[u8; 6]>())));
                    if let Err(e) = std::fs::write(&path, bytes) {
                        out.errors.push((index, format!("The torrent file could not be kept: {e}"), false));
                        continue;
                    }
                    Work::Torrent { path }
                }
                (Kind::Host(_) | Kind::TorBoxOnly, true) => Work::Link { link: f.url.clone(), key: f.key.clone() },
                (Kind::Host(host), false) => Work::File { source: Source::Host { host: host.to_string(), page: f.url.clone(), key: f.key.clone() } },
                (Kind::Direct, false) if mirrors.several() => Work::File { source: Source::Direct { url: f.url.clone(), referer: f.referer.clone(), cookie: f.cookie.clone() } },
                _ => {
                    let mut o = options(&dir, plan.plain);
                    if plan.start == "paused" {
                        o.insert("pause".into(), json!("true"));
                    }
                    if !selected_files.is_empty() {
                        let sel = selected_files.iter().map(usize::to_string).collect::<Vec<_>>().join(",");
                        o.insert("select-file".into(), json!(sel));
                    }
                    let mut resolver_headers = Vec::new();
                    if matches!(f.kind, Kind::Direct) {
                        if let Some(exact) = &exact {
                            o.insert(SIZE.into(), json!(exact));
                        }
                        if let Some(n) = custom_out.as_deref().or(known.as_deref().filter(|_| f.state == State::Online)) {
                            o.insert("out".into(), json!(name(n)));
                        }
                        resolver_headers.extend(f.referer.as_ref().map(|r| format!("Referer: {r}")));
                        resolver_headers.extend(f.cookie.as_ref().map(|c| format!("Cookie: {c}")));
                    }
                    // The name is settled above; a torrent's or list's own is the engine's matter.
                    merge_plan_options(&mut o, &plan.options, resolver_headers, single_link && !matches!(f.kind, Kind::Direct));
                    let mut joined = false;
                    let added = match &f.kind {
                        Kind::Torrent(_) | Kind::Magnet => self.add_torrent(&f, o, &selected_files, &plan).await.map(|a| {
                            joined = a.joined;
                            // STAND-IN for s288-add (#941), to be dropped at the merge: add_torrent does this itself there.
                            self.store().adopt(&a.gid, &crate::resolver::magnet_hash(&f).unwrap_or_default());
                            self.note_joined(a, &numbers, &plan, &mut out)
                        }),
                        Kind::Metalink(b) => self.rpc.add_file(true, base64::engine::general_purpose::STANDARD.encode(b), &o).await,
                        _ => self.rpc.add_uri(&[f.url.clone()], &o).await,
                    };
                    match added {
                        Ok(gid) => {
                            if plan.start == "next" && !joined {
                                let _ = self.rpc.change_position(&gid, next_pos, "POS_SET").await;
                                next_pos += 1;
                            }
                            out.ids.extend(numbers.iter().map(|n| (*n, gid.clone())));
                            out.gids.push(gid);
                        }
                        Err(CallError::Rejected(e)) => out.errors.push((index, plain_error(&e), false)),
                        Err(CallError::Uncertain(_)) => out.errors.push((index, "The engine's answer was lost; look at the list before adding it again".into(), true)),
                    }
                    continue;
                }
            };
            // A share that could not be listed gave only its address, not a file's name.
            let unnamed = custom_out.is_none() && (known.is_none() || f.state != State::Online);
            let shown = custom_out.clone().or(known).unwrap_or_else(|| "download".into());
            let shown = if matches!(work, Work::File { .. }) { name(&shown) } else { shown };
            let mut job_opts: Map<String, Value> = plan
                .options
                .iter()
                .filter(|(k, _)| !k.ends_with("-passwd") && *k != "out")
                .map(|(k, v)| (k.clone(), v.clone()))
                .collect();
            // Any other size is the job's own.
            if exact.as_deref() == Some("0") {
                job_opts.insert(SIZE.into(), json!("0"));
            }
            // The check was told when to ask again: so long this one waits too. A transfer limit becomes a durable hold (#716).
            let (after, note) = match (&work, f.again_at, f.limit_until) {
                (Work::File { source }, Some(at), Some(until)) => {
                    self.limit_until(source, "", until);
                    (at, f.detail.clone().unwrap_or_default())
                }
                (Work::File { source: Source::Host { .. } }, Some(at), None) => (at, f.detail.clone().unwrap_or_default()),
                _ => (0, String::new()),
            };
            let asked = plan.asked.get(&index).filter(|_| !matches!(work, Work::File { .. })).cloned();
            let id = new_id();
            out.ids.extend(numbers.iter().map(|n| (*n, id.clone())));
            jobs.push(Job { id, work, name: shown, size: f.size.unwrap_or(0), size_precision: f.size_precision, dir, unnamed, plain: plan.plain, step: Step::Waiting, gid: String::new(), failure_episode: String::new(), note, paused: plan.start == "paused", cached: f.cached, remote: None, hash: String::new(), after, tries: 0, since: now(), progress: 0.0, speed: 0, selected_paths, options: job_opts, start: plan.start.clone(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors, turned: false, asked, damage: Default::default(), account_user: String::new(), password: f.password.clone() });
        }
        if !jobs.is_empty() {
            // What TorBox has already comes first (DL-14).
            jobs.sort_by_key(|j| !j.cached);
            out.jobs.extend(jobs.iter().map(|j| j.id.clone()));
            self.store().jobs.extend(jobs);
            let _ = self.save();
            self.wake_all();
        }
        if !out.gids.is_empty() {
            let _ = self.rpc.save_session().await;
        }
        out
    }
}
