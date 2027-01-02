//! Submissions of links that were looked at before (docs/DOWNLOADS-PARITY.md, Contract 2 to 4): each link by its source, of a torrent or a
//! link list the files that were chosen, and only on the routes the submission may take.

use super::joined::{named_by, with_files};
use super::lists::{Hand, Part, check_list};
use super::*;
use crate::links::Asked;
use crate::links::torbox::is_padding;
use crate::resolver::text::SameFiles;

/// What a submission may do beside downloading from the links' own sites (Contract 4).
#[derive(Debug, Clone, Copy, Default)]
pub struct Routes {
    /// Torrents of its own, which send too.
    pub upload: bool,
    /// The owner's TorBox account.
    pub torbox: bool,
}

impl Routes {
    fn through_torbox(self, f: &Found) -> bool {
        self.torbox && f.torbox
    }
}

/// Only say what would be refused and where the files would go, or add them: into the folders and routes that were told, if any were.
#[derive(Debug, Clone)]
pub enum Go {
    Look,
    Add(Option<Vec<PathBuf>>, Option<Vec<String>>),
}

/// A link that was taken, with the numbers of its files when it is a torrent or a link list.
#[derive(Debug, Clone)]
pub struct Take {
    pub source: String,
    pub found: Found,
    pub files: Vec<usize>,
}

/// One file inside a download, as the engine tells it.
#[derive(Debug, Clone, Default)]
pub(super) struct Inside {
    pub(super) index: usize,
    pub(super) path: String,
    /// The place that was asked for, when the engine gave it another name (#980).
    pub(super) asked: String,
    pub(super) size: u64,
    pub(super) done: u64,
    pub(super) chosen: bool,
    pub(super) paused: bool,
    pub(super) priority: String,
    pub(super) error: String,
    /// Not all of it stands at its own path, or a write there failed, whatever its count of bytes says.
    pub(super) undelivered: bool,
    /// The owner chose it himself.
    pub(super) own: bool,
}

/// What a download has of one file of a submission.
#[derive(Debug, Default)]
pub(super) struct Own {
    pub(super) name: String,
    pub(super) path: String,
    pub(super) size: u64,
    pub(super) done: u64,
}

pub(super) fn inside(d: &Value) -> Vec<Inside> {
    let number = |v: &Value| v.as_str().and_then(|s| s.parse().ok()).unwrap_or(0);
    if let Some(files) = d["files"].as_array() {
        return files.iter().map(|f| Inside {
            index: number(&f["index"]) as usize,
            path: f["path"].as_str().unwrap_or("").replace('/', "\\"),
            size: number(&f["length"]),
            done: number(&f["completedLength"]),
            chosen: f["selected"] == "true",
            ..Default::default()
        }).collect();
    }
    if let Some(selected) = d["pathweftFiles"]["selected"].as_array() {
        return selected.iter().map(|f| Inside {
            index: number(&f["index"]) as usize,
            path: f["path"].as_str().unwrap_or("").replace('/', "\\"),
            size: number(&f["length"]),
            done: number(&f["completedLength"]),
            chosen: true,
            asked: f["askedPath"].as_str().unwrap_or("").replace('/', "\\"),
            paused: f["paused"] == true || f["paused"] == "true",
            priority: f["priority"].as_str().unwrap_or("normal").into(),
            error: f["error"].as_str().unwrap_or("").into(),
            undelivered: f["delivered"] == false,
            ..Default::default()
        }).collect();
    }
    let first = &d["pathweftFiles"]["first"];
    if first.is_object() {
        return vec![Inside {
            index: number(&first["index"]) as usize,
            path: first["path"].as_str().unwrap_or("").replace('/', "\\"),
            size: number(&first["length"]),
            done: number(&first["completedLength"]),
            chosen: true,
            ..Default::default()
        }];
    }
    Vec::new()
}

impl Inside {
    /// The file that was asked for at this place.
    pub(super) fn lies_at(&self, place: &str) -> bool {
        self.path.eq_ignore_ascii_case(place) || !self.asked.is_empty() && self.asked.eq_ignore_ascii_case(place)
    }
}

impl Item {
    /// This file among those of the download. A torrent in a link list does not tell its own before its description is there.
    pub(super) fn own<'a>(&self, has: &'a Seen) -> Option<&'a Inside> {
        if let Some(n) = index_of(&self.id) {
            return has.files.iter().find(|f| f.index == n);
        }
        let at_place = || has.files.iter().find(|f| f.path.eq_ignore_ascii_case(&self.place)).or_else(|| has.files.iter().find(|f| f.lies_at(&self.place)));
        match has.holds {
            0 if self.place.is_empty() => has.files.iter().find(|f| f.index == self.file),
            1 => at_place().or(has.files.first().filter(|_| has.files.len() == 1)),
            _ => at_place(),
        }
    }

    /// What the download says about this file, and whether all of it is there while the download may still be busy with others.
    pub(super) fn seen_as(&self, has: &Seen) -> (Own, bool) {
        // A torrent of one file that joined another download is known by its number there.
        if self.file == 0 && index_of(&self.id).is_none() {
            return (Own { name: has.name.clone(), path: has.path.clone(), size: has.size, done: has.done }, false);
        }
        if self.alone {
            let path = if self.elsewhere(&has.path, &has.asked) { self.copy_path(has) } else { has.path.clone() };
            return (Own { name: String::new(), path, size: has.size, done: has.done }, false);
        }
        match self.own(has) {
            Some(f) => {
                let copied = self.elsewhere(&f.path, &f.asked);
                let path = if copied { self.copy_path(has) } else { f.path.clone() };
                // An empty file is there once it is on the disk. One that was asked for at another place is there when its copy is: a file that
                // lies there is not ours by its size.
                let done = f.done >= f.size && !f.undelivered && (f.size > 0 || index_of(&self.id).is_some() && Path::new(&path).is_file());
                let placed = !copied || self.copy(has).is_some_and(|p| p.done);
                (Own { name: String::new(), path, size: f.size, done: f.done }, done && placed)
            }
            None => {
                let path = if self.elsewhere(&has.path, &has.asked) && self.copy(has).is_some() {
                    self.copy_path(has)
                } else if !self.path.is_empty() {
                    self.path.clone()
                } else if has.file_count > 1 && !has.dir.is_empty() && !has.torrent_name.is_empty() && !self.name.is_empty() {
                    format!(
                        "{}\\{}\\{}",
                        has.dir.trim_end_matches('\\'),
                        has.torrent_name.trim_matches('\\'),
                        self.name.replace('/', "\\").trim_start_matches('\\')
                    )
                } else {
                    String::new()
                };
                (Own { path, done: if has.live.state == "complete" { self.size } else { self.done }, ..Default::default() }, false)
            }
        }
    }
}

/// Why this link is not taken, if so.
fn refusal(t: &Take, plain: bool, routes: Routes, engine: &HashMap<String, String>) -> Option<(&'static str, String)> {
    let f = &t.found;
    let name = || shown_name(f);
    if let Some(message) = gone(f) {
        return Some(("links_gone", message));
    }
    match &f.kind {
        Kind::Torrent(_) | Kind::Metalink(_) if f.files.is_empty() => Some(("not_added", f.detail.clone().unwrap_or_else(|| format!("{} has no files that can be read.", name())))),
        Kind::Torrent(_) | Kind::Metalink(_) if t.files.is_empty() => Some(("nothing_chosen", format!("Choose at least one file of {}.", name()))),
        Kind::Torrent(_) | Kind::Magnet if !routes.upload && !routes.through_torbox(f) => Some(("needs_upload", format!("{} is a torrent, and this program may not upload.", name()))),
        Kind::TorBoxOnly if !routes.torbox => Some(("needs_torbox", format!("{} comes only through TorBox, and this program may not use it.", name()))),
        Kind::TorBoxOnly if !f.torbox => Some(("not_supported", format!("{} comes only through TorBox, and TorBox is off or does not cover file hosts.", name()))),
        Kind::Torrent(_) => t.files.iter().find(|n| f.files.iter().all(|lf| lf.index != **n)).map(|n| ("not_in_list", format!("{} has no file {n}.", name()))),
        Kind::Metalink(bytes) => check_list(bytes, engine, routes.upload, &f.files, &t.files).err(),
        // The server opens these before; one that is still a link would start unseen.
        Kind::Direct if !plain && crate::resolver::opened::starts_more(f) => Some(("not_added", format!("{} could not be opened.", name()))),
        _ if !t.files.is_empty() => Some(("not_in_list", format!("{} has no files to choose from.", name()))),
        _ => None,
    }
}

pub fn shown_name(f: &Found) -> String {
    f.name.clone().unwrap_or_else(|| crate::mega::link::shown(&crate::resolver::text::without_sign_in(&f.url)).into_owned())
}

/// Why there is nothing to take behind a link that was looked at. One that did not say may still be there.
pub fn gone(f: &Found) -> Option<String> {
    let gone = f.state == crate::resolver::State::Offline || f.no_file && matches!(f.kind, Kind::Host(_));
    gone.then(|| f.detail.clone().unwrap_or_else(|| format!("There is no file behind {}.", shown_name(f))))
}

/// Whether a list of file numbers as the engine writes it ("1,3-5") has this one.
pub(super) fn has_number(list: &str, n: usize) -> bool {
    list.split(',').any(|p| match p.trim().split_once('-') {
        Some((from, to)) => from.parse().unwrap_or(1) <= n && n <= to.parse().unwrap_or(usize::MAX),
        None => p.trim().parse() == Ok(n),
    })
}

impl Links {
    /// PROG-15: adds the chosen links and files. All is checked before anything is written down or added; a look ends there.
    pub async fn submission_add(self: Arc<Self>, o: Order, mut takes: Vec<Take>, mut plan: Plan, routes: Routes, go: Go) -> Result<Value, String> {
        let _one = self.programs.one.lock().await;
        let known = self.program_find_selected(&o, plan.torrent_select.as_ref()).await?;
        if let Some(k) = known.as_object().filter(|k| !k.is_empty()) {
            let mut k = k.clone();
            k.insert("repeated".into(), json!(true));
            return Ok(Value::Object(k));
        }
        if takes.is_empty() {
            return Ok(refused("nothing_chosen", "Choose at least one link."));
        }
        if let Some(select) = &plan.torrent_select {
            let [t] = takes.as_mut_slice() else { return Ok(refused("bad_selection", "An exact selection needs one torrent.")) };
            if !select.valid() || plan.choose || !t.files.is_empty() || plan.options.contains_key("select-file") {
                return Ok(refused("bad_selection", "An exact selection cannot be mixed with another file choice."));
            }
            match &t.found.kind {
                Kind::Magnet => {
                    if url::Url::parse(&t.found.url).is_ok_and(|u| u.query_pairs().any(|(k, _)| k == "so")) {
                        return Ok(refused("bad_selection", "An exact selection cannot be mixed with magnet so=."));
                    }
                }
                Kind::Torrent(_) => match select.find(t.found.files.iter().filter(|f| !is_padding(&f.path)).map(|f| (f.index, &f.path, f.size))) {
                    Ok(n) => t.files.push(n),
                    Err(why) => return Ok(refused("bad_selection", why)),
                },
                _ => return Ok(refused("bad_selection", "An exact selection needs one torrent.")),
            }
        }
        // #862: settle kind and TorBox eligibility from current settings and site list without refetching sources.
        let scope = if routes.torbox { self.scope(true).await } else { crate::resolver::TorBoxScope::default() };
        for t in &mut takes {
            crate::links::torbox::settle_torbox(&mut t.found, &scope);
            // The files of a magnet go with it on every way: its list is not known yet.
            if t.found.kind == Kind::Magnet && !t.files.is_empty() {
                t.found.url = with_files(&t.found.url, &std::mem::take(&mut t.files));
            }
        }
        // The numbers that were given are checked before any of them is left out.
        let foreign = |t: &Take| t.files.iter().copied().find(|n| t.found.files.iter().all(|f| f.index != *n)).filter(|_| !t.found.files.is_empty());
        if let Some((t, n)) = takes.iter().find_map(|t| Some((t, foreign(t)?))) {
            return Ok(refused("not_in_list", &format!("{} has no file {n}.", shown_name(&t.found))));
        }
        // Without a choice all files are taken and wait for one, if that was asked for.
        let choose = std::mem::take(&mut plan.choose);
        let held: Vec<bool> = takes.iter_mut().map(|t| {
            let waits = choose && t.files.is_empty() && (t.found.kind == Kind::Magnet && named_by(&t.found).is_empty() || !t.found.files.is_empty());
            if waits {
                t.files = t.found.files.iter().map(|f| f.index).collect();
            }
            // TorBox has no files that only fill a torrent up.
            if routes.through_torbox(&t.found) {
                let useful: Vec<usize> = t.files.iter().copied().filter(|n| t.found.files.iter().any(|f| f.index == *n && !is_padding(&f.path))).collect();
                if !useful.is_empty() {
                    t.files = useful;
                }
            }
            waits
        }).collect();
        let through_sources: Vec<String> = takes.iter().filter(|t| routes.through_torbox(&t.found)).map(|t| t.source.clone()).collect();
        // #873: for reviewed adds, compare the reviewed TorBox route before route-dependent refusals (e.g. needs_upload)
        // so a changed coverage triggers a fresh preview instead of stopping without a new review.
        if let Go::Add(_, Some(told_tb)) = &go
            && told_tb != &through_sources
        {
            return Ok(refused("route_changed", "The TorBox route for these files has changed meanwhile; nothing was added."));
        }
        let engine = if takes.iter().any(|t| matches!(t.found.kind, Kind::Metalink(_))) { self.global_options().await? } else { HashMap::new() };
        if let Some((why, message)) = takes.iter().find_map(|t| refusal(t, plan.plain, routes, &engine)) {
            return Ok(refused(why, &message));
        }
        let settings = self.settings();
        let mut folders: Vec<PathBuf> = Vec::new();
        for t in &takes {
            let dir = self.place(&plan, &settings, &t.found);
            if !folders.contains(&dir) {
                folders.push(dir);
            }
        }
        // Contract 5 / #862: folders or TorBox routes may have changed since the review was shown.
        match go {
            Go::Look => return Ok(json!({ "folders": folders, "torbox": through_sources })),
            Go::Add(Some(told), _) if told != folders => return Ok(refused("folder_changed", "The folders for these files have changed meanwhile; nothing was added.")),
            Go::Add(_, Some(told_tb)) if told_tb != through_sources => return Ok(refused("route_changed", "The TorBox route for these files has changed meanwhile; nothing was added.")),
            Go::Add(_, _) => {}
        }
        plan.settings = Some(settings.clone());
        let (mut items, mut parts, mut same) = (Vec::new(), Vec::new(), SameFiles::default());
        let mut numbers = Vec::new();
        for (part, t) in takes.iter().enumerate() {
            let magnet = t.found.kind == Kind::Magnet;
            let list = matches!(t.found.kind, Kind::Torrent(_) | Kind::Metalink(_));
            let given = (list || magnet) && !routes.through_torbox(&t.found);
            let exact = plan.torrent_select.clone();
            let auto = exact.is_some() && (magnet || given);
            parts.push(Part { source: t.source.clone(), hand: if given { Hand::Asked } else { Hand::Done }, paused: plan.start == "paused", names: magnet || auto, choose: held[part] || auto, later: auto, exact_upload: exact.is_some() && routes.upload, torrent_select: exact, held: given && held[part] && matches!(t.found.kind, Kind::Metalink(_)), first: plan.start == "next", here: true, wanted: named_by(&t.found), ..Default::default() });
            let dir = self.place(&plan, &settings, &t.found);
            // Another address of a file that is taken too is no file of its own; alone it is the file.
            let first = t.found.file_name().and_then(|n| same.meet(format!("{}\\{n}", dir.to_string_lossy().to_lowercase()), t.found.size, t.found.size_precision, part));
            numbers.push(if first.is_some() { usize::MAX } else { items.len() });
            if first.is_some() {
                continue;
            }
            let mut one = Item::of(&t.found);
            one.part = part;
            // CHO-5: the files of a torrent stay with the engine until some are chosen.
            if !list || given && (held[part] || auto) && matches!(t.found.kind, Kind::Torrent(_)) {
                items.push(one);
                continue;
            }
            for f in t.files.iter().filter_map(|n| t.found.files.iter().find(|f| f.index == *n)) {
                let place = if matches!(t.found.kind, Kind::Metalink(_)) { dir.join(&f.path).to_string_lossy().replace('/', "\\") } else { String::new() };
                items.push(Item { name: f.path.clone(), size: f.size, file: f.index, place, ..one.clone() });
            }
        }
        let id = self.programs.book().begin_with(o, items, parts);
        if let Err(e) = self.programs.save() {
            let mut b = self.programs.book();
            b.submissions.retain(|s| s.id != id);
            b.adding = None;
            return Ok(refused("not_added", &format!("Pathweft could not write its files: {e}")));
        }
        let mut plain = Vec::new();
        // Files of one link that share its number.
        let mut rows: HashMap<usize, usize> = HashMap::new();
        (plan.torbox, plan.by_program) = (routes.torbox, true);
        for (part, t) in takes.into_iter().enumerate() {
            let through = routes.through_torbox(&t.found);
            if !through && matches!(t.found.kind, Kind::Torrent(_) | Kind::Metalink(_) | Kind::Magnet) {
                let dir = self.place(&plan, &settings, &t.found);
                let choose = held[part] || plan.torrent_select.is_some();
                let chosen: &[usize] = if choose && matches!(t.found.kind, Kind::Torrent(_)) { &[] } else { &t.files };
                self.give_list(&id, part, &t.found, chosen, &dir, &Plan { choose, ..plan.clone() }, routes.upload).await;
                continue;
            }
            let number = numbers[part];
            if through {
                rows.insert(number, t.files.len().max(1));
                plan.asked.insert(number, Asked { mark: super::lists::mark(&id, part), upload: routes.upload, choose: held[part], torrent_select: plan.torrent_select.clone() });
                plan.files.insert(number, t.files);
            }
            plain.push((number, Some(t.found)));
        }
        let added = if plain.is_empty() { Default::default() } else { self.add(plain, plan).await };
        let each = |n: usize| (0..rows.get(&n).copied().unwrap_or(1)).map(move |k| n.saturating_add(k));
        let ids: Vec<_> = added.ids.iter().flat_map(|(n, id)| each(*n).map(move |n| (n, id.clone()))).collect();
        let errors: Vec<_> = added.errors.iter().flat_map(|(n, e, u)| each(*n).map(move |n| (n, e.clone(), *u))).collect();
        self.programs.book().joined(&id, &added.joined);
        self.program_added(&id, &ids, &errors);
        let mut out = self.after_change(&id).await?;
        if let Some(trouble) = added.account_trouble {
            out["account_trouble"] = json!(trouble);
        }
        Ok(out)
    }

    /// Takes one file out. A download that has more of the submission's files goes on without it.
    pub(super) async fn cancel_file(&self, id: &str, at: usize, i: &Item, stays: bool) -> Result<(), String> {
        if let Some(n) = index_of(&i.id) {
            return self.let_go_numbers(id, gid_of(&i.id), &[n], false).await.map(|_| ());
        }
        if !stays {
            return self.cancel_one(&i.id).await;
        }
        let d = self.rpc.tell_status(&i.id).await?;
        let row = from_engine(&d);
        let Some(own) = i.own(&row).map(|f| f.index) else { return Err("Its files are not known yet; try again when the download has begun".into()) };
        // A choice that waits for the download's next start counts too.
        let set = self.selected(&i.id).await.map_err(|e| super::super::plain_error(&e.to_string()))?;
        let left: Vec<usize> = row.files.iter().filter(|f| f.index != own && if set.is_empty() { f.chosen } else { has_number(&set, f.index) }).map(|f| f.index).collect();
        if left.is_empty() {
            return Err("It is the last file of its download".into());
        }
        let choice = self.programs.book().choice(&i.id, &d, &left, Some(id)).without(id, at);
        self.choose(choice).await
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn torrent(state: &'static str, holds: usize, files: &[(&str, u64, u64)]) -> Seen {
        let files = files.iter().enumerate().map(|(n, (path, size, done))| Inside { index: n + 1, path: path.to_string(), size: *size, done: *done, chosen: true, ..Default::default() }).collect();
        Seen { live: Live { state, ..Default::default() }, path: r"D:\Out\t".into(), size: 30, done: 14, holds, files, ..Default::default() }
    }

    fn taken(items: Vec<Item>) -> Book {
        let mut b = Book::default();
        let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
        let id = b.begin_with(o, items, vec![Part::default()]);
        b.added(&id, &[(0, "g".into()), (1, "g".into())], &[]);
        b
    }

    fn item(file: usize, name: &str, place: &str) -> Item {
        Item { file, name: name.into(), size: 10, place: place.into(), ..Item::of(&Found::default()) }
    }

    #[test]
    fn two_files_of_one_torrent_stand_on_their_own() {
        let mut b = taken(vec![item(1, "a.bin", ""), item(3, "sub/c.bin", "")]);
        // Each by the id of its own.
        let asked = b.open_ids(None, true);
        let has = torrent("downloading", 0, &[(r"D:\Out\t\a.bin", 10, 10), (r"D:\Out\t\b.bin", 10, 0), (r"D:\Out\t\sub\c.bin", 10, 4)]);
        b.look(&asked, &HashMap::from([("g".to_string(), has)]), Instant::now());
        let i = &b.submissions[0].items;
        assert_eq!((i[0].state, i[0].path.as_str(), i[0].done), (State::Complete, r"D:\Out\t\a.bin", 10));
        assert_eq!((i[1].state, i[1].path.as_str(), i[1].done, i[1].name.as_str()), (State::Open, r"D:\Out\t\sub\c.bin", 4, "sub/c.bin"));
        assert_eq!(b.view(&b.submissions[0], &HashMap::new())["state"], "waiting");
        // The torrent gives up: what is whole stays whole.
        let has = Seen { error: "Gone".into(), ..torrent("failed", 0, &[("a", 10, 10), ("b", 10, 0), ("c", 10, 4)]) };
        b.look(&asked, &HashMap::from([("g".to_string(), has)]), Instant::now());
        let i = &b.submissions[0].items;
        assert_eq!((i[0].state, i[1].state, i[1].error.as_str()), (State::Complete, State::Failed, "Gone"));
    }

    #[test]
    fn numbers_are_read_as_the_engine_writes_them() {
        assert!(has_number("1,3-5", 4) && !has_number("1,3-5", 2) && has_number("3-", 9) && !has_number("", 1));
    }

    #[test]
    fn a_torrent_in_a_list_is_told_by_the_place_of_its_files() {
        let mut b = taken(vec![item(2, "one.bin", r"D:\Out\one.bin"), item(3, "two.bin", r"D:\Out\two.bin")]);
        let asked = HashSet::from(["g".to_string()]);
        // Before the description is there only the first name is known.
        b.look(&asked, &HashMap::from([("g".to_string(), torrent("waiting", 2, &[(r"D:\Out\one.bin", 0, 0)]))]), Instant::now());
        assert_eq!((b.submissions[0].items[1].path.as_str(), b.submissions[0].items[1].size), ("", 10));
        // The torrent has them the other way round.
        b.look(&asked, &HashMap::from([("g".to_string(), torrent("downloading", 2, &[(r"D:\Out\two.bin", 10, 10), (r"D:\Out\one.bin", 10, 1)]))]), Instant::now());
        let i = &b.submissions[0].items;
        assert_eq!((i[0].state, i[0].done, i[1].state), (State::Open, 1, State::Complete));
    }
}
