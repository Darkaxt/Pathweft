//! Pathweft #971: the places on the disk that the files of a torrent have taken. A file at any other place is somebody else's, until
//! it is settled what becomes of it.

use std::collections::{BTreeSet, HashMap};
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};

use super::{DownloadResult, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

const PLACES: &str = "pathweft-file-places";

/// What is kept of a place. Only whether two are the same is ever asked, and a torrent can have many thousand files.
fn key_of(path: &Path) -> u64 {
    let text = path.to_string_lossy().replace('/', "\\").to_lowercase();
    text.bytes().fold(0xcbf2_9ce4_8422_2325, |hash, byte| {
        (hash ^ u64::from(byte)).wrapping_mul(0x0100_0000_01b3)
    })
}

/// How long after a save a download can have written to a file before the next save tells of it.
const SAVE_INTERVAL: u64 = 60_000_000_000;

fn since_1970(time: SystemTime) -> u64 {
    time.duration_since(UNIX_EPOCH).map_or(0, |since| since.as_nanos() as u64)
}

/// Which file it was, and what it looked like, when its download last had it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Seen {
    /// Volume and number. A new file of the same name gets the creation time of the old one from Windows, but not its number.
    id: Option<(u32, u32, u32)>,
    length: u64,
    written: u64,
    made: u64,
}

impl Seen {
    fn of(path: &Path) -> Option<Self> {
        let mut look = std::fs::OpenOptions::new();
        look.read(true);
        // Only its attributes: to open it for reading would wait for a program that holds it.
        #[cfg(windows)]
        std::os::windows::fs::OpenOptionsExt::access_mode(&mut look, 0x80);
        let open = look.open(path).ok()?;
        let file = open.metadata().ok().filter(|file| file.is_file())?;
        #[cfg(all(windows, feature = "bittorrent"))]
        let id = crate::filesystem::sparse_file::FileState::of(&open).ok().map(|state| state.id());
        #[cfg(not(all(windows, feature = "bittorrent")))]
        let id = None;
        Some(Self {
            id: id.filter(|(_, high, low)| (*high, *low) != (0, 0)),
            length: file.len(),
            written: file.modified().map_or(0, since_1970),
            made: file.created().map_or(0, since_1970),
        })
    }

    fn is_same_file(&self, other: &Self) -> bool {
        match (self.id, other.id) {
            (Some(one), Some(two)) => one == two,
            _ => self.made == other.made,
        }
    }

    /// Nobody has touched it since.
    fn is_unchanged(&self, now: &Self) -> bool {
        self.is_same_file(now) && (self.length, self.written) == (now.length, now.written)
    }
}

fn no(value: &bool) -> bool {
    !value
}

/// The place that a file of a torrent has taken.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct OwnPlace {
    at: u64,
    /// The whole file lay there already: this download did not write it.
    #[serde(default, skip_serializing_if = "no")]
    found: bool,
    /// Where it was to go, when another file there gave it this name.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    asked: Option<String>,
    /// The running download writes to it. Another process never takes that over.
    #[serde(skip)]
    held: bool,
    /// An earlier version wrote it and kept no evidence: once, its content tells.
    #[serde(default, skip_serializing_if = "no")]
    old: bool,
    /// The file as the download last had it.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    seen: Option<Seen>,
    /// When the list was saved while the download still wrote. None: `seen` is from the end of its writing.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    saved: Option<u64>,
}

impl OwnPlace {
    fn is_at(&self, path: &Path) -> bool {
        self.at == key_of(path)
    }

    /// By evidence of the file itself.
    fn is_ours(&self, path: &Path) -> bool {
        if !self.is_at(path) {
            return false;
        }
        if self.held {
            return self.is_not_replaced(path);
        }
        let (Some(seen), Some(now)) = (&self.seen, Seen::of(path)) else { return false };
        seen.is_unchanged(&now)
            || self.saved.is_some_and(|saved| {
                seen.id.is_some() && seen.id == now.id && now.written <= saved.saturating_add(SAVE_INTERVAL)
            })
    }

    /// A held file whose number is known still has it.
    fn is_not_replaced(&self, path: &Path) -> bool {
        match (&self.seen, Seen::of(path)) {
            (Some(seen), Some(now)) => seen.is_same_file(&now),
            _ => true,
        }
    }

    /// Takes down how the held file looks.
    fn look(&mut self, path: &Path) {
        if self.is_not_replaced(path) {
            self.seen = Seen::of(path);
        }
    }
}

/// Whether what lies at a place is the file of this download.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Ownership {
    Own,
    /// An earlier version wrote it: only its content tells.
    Unproven,
    Foreign,
}

/// The place these lines give the file `number`, from 1.
fn place_in(lines: &str, number: usize) -> Option<String> {
    let places = crate::config::parse_file_places(lines).ok()?;
    places.into_iter().find_map(|(index, path)| (index == number).then_some(path))
}

/// The lines with this place of the file `number`.
fn with_place(lines: &str, number: usize, place: &str) -> String {
    let of_it = |line: &str| {
        line.split_once('=').and_then(|(n, _)| n.trim().parse::<usize>().ok()) == Some(number)
    };
    let others = lines.lines().filter(|line| !line.trim().is_empty() && !of_it(line));
    others.map(str::to_string).chain([format!("{number}={place}")]).collect::<Vec<_>>().join("\n")
}

impl RequestGroup {
    pub(crate) fn knows_own_places(&self) -> bool {
        self.carried.recover().own_places.is_some()
    }

    /// `there`: the files at the places of a download that an earlier version began. That one kept no list of them. `proven`: its
    /// state speaks for this very file.
    pub(crate) fn know_own_places(&self, there: impl Iterator<Item = (usize, PathBuf)>, proven: bool) {
        let place = |path: PathBuf| OwnPlace { at: key_of(&path), old: !proven, held: proven, ..OwnPlace::default() };
        let places = there.map(|(index, path)| (index, place(path))).collect();
        self.carried.recover_mut().own_places.get_or_insert(places);
    }

    fn of_place<T>(&self, index: usize, ask: impl FnOnce(&OwnPlace) -> T) -> Option<T> {
        self.carried.recover().own_places.as_ref()?.get(&index).map(ask)
    }

    /// The file has taken this place. Whether it still lies there is another question.
    pub(crate) fn has_place(&self, index: usize, path: &Path) -> bool {
        self.of_place(index, |place| place.is_at(path)).unwrap_or(false)
    }

    pub(crate) fn is_own_place(&self, index: usize, path: &Path) -> bool {
        self.ownership(index, path) == Ownership::Own
    }

    /// Before the download takes the file into its hands, or deletes it.
    pub(crate) fn ownership(&self, index: usize, path: &Path) -> Ownership {
        let look = |place: &OwnPlace| match place {
            _ if !place.is_at(path) => Ownership::Foreign,
            _ if place.held || place.is_ours(path) => Ownership::Own,
            _ if place.old => Ownership::Unproven,
            _ => Ownership::Foreign,
        };
        self.of_place(index, look).unwrap_or(Ownership::Foreign)
    }

    /// The whole file lay there before this download.
    pub(crate) fn was_found(&self, index: usize) -> bool {
        self.of_place(index, |place| place.found).unwrap_or(false)
    }

    /// The download writes to it from now on.
    pub(crate) fn hold_place(&self, index: usize) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index)) {
            (place.held, place.old, place.saved) = (true, false, None);
        }
    }

    /// The program ended without a word, and the file was written to after the list had been saved.
    pub(crate) fn was_cut_off(&self, index: usize, path: &Path) -> bool {
        let differs = |place: &OwnPlace| {
            place.saved.is_some() && !matches!((&place.seen, Seen::of(path)), (Some(seen), Some(now)) if seen.is_unchanged(&now))
        };
        self.of_place(index, differs).unwrap_or(false)
    }

    /// The path of each file that is held.
    fn held_paths(&self) -> Vec<(usize, PathBuf)> {
        let Some(context) = self.get_download_context() else { return Vec::new() };
        let carried = self.carried.recover();
        let held = carried.own_places.iter().flatten().filter(|(_, place)| place.held);
        let path = |(index, place): (&usize, &OwnPlace)| {
            let told = context.get_file_entries().get(*index).map(|file| PathBuf::from(file.effective_path()));
            let from = carried.unplaced.get(index).and_then(|file| file.from.clone());
            told.into_iter().chain(from).find(|path| place.is_at(path)).map(|path| (*index, path))
        };
        held.filter_map(path).collect()
    }

    /// Before the list is saved while the download writes.
    pub(super) fn look_at_held_places(&self) {
        let saved = since_1970(SystemTime::now());
        for (index, path) in self.held_paths() {
            // The disk can take long: nobody waits for the list meanwhile.
            let Some(mut place) = self.of_place(index, OwnPlace::clone) else { continue };
            place.look(&path);
            if let Some(now) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index))
                && now.held
                && now.at == place.at
            {
                (now.seen, now.saved) = (place.seen, Some(saved));
            }
        }
    }

    /// The last command has ended, also when it had no time to say so.
    pub(super) fn release_places(&self) {
        for (index, path) in self.held_paths() {
            self.rest_place(index, &path);
        }
        for place in self.carried.recover_mut().own_places.iter_mut().flat_map(|all| all.values_mut()) {
            place.held = false;
        }
    }

    /// What lies at `path` has turned out to be another file.
    pub(crate) fn lose_place(&self, index: usize, path: &Path) {
        if let Some(places) = &mut self.carried.recover_mut().own_places
            && places.get(&index).is_some_and(|place| place.is_at(path))
        {
            places.remove(&index);
        }
    }

    /// Nothing writes to the file at `path` any more.
    pub(crate) fn rest_place(&self, index: usize, path: &Path) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index))
            && place.held
            && place.is_at(path)
        {
            place.look(path);
            (place.held, place.saved) = (false, None);
        }
    }

    /// These files are not chosen any more.
    pub(super) fn leave_files(&self, files: impl Iterator<Item = usize>) {
        files.for_each(|index| self.forget_told(index));
    }

    /// The files, from 1, that this download wrote and that nobody has replaced or changed since. It looks at the disk.
    pub fn claimed_files(&self) -> Vec<usize> {
        let Some(context) = self.get_download_context().filter(|_| self.is_torrent()) else { return Vec::new() };
        let files = context.get_file_entries().iter().enumerate();
        let ours = files.filter(|(index, file)| {
            let path = file.effective_path();
            self.of_place(*index, |place| !place.found && place.is_ours(Path::new(&path))).unwrap_or(false)
        });
        ours.map(|(index, _)| index + 1).collect()
    }

    /// See `asked_path` of a result.
    pub fn asked_path(&self, index: usize, path: &str) -> Option<String> {
        self.of_place(index, |place| place.asked.clone().filter(|_| place.is_at(Path::new(path))))?
    }

    /// Somebody asks for another place.
    pub(super) fn forget_asked_path(&self, index: usize) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index)) {
            place.asked = None;
        }
    }

    /// #985: takes this file down as told. False when it was already.
    pub(crate) fn note_told(&self, index: usize) -> bool {
        self.carried.recover_mut().told.get_or_insert_default().insert(index)
    }

    pub(crate) fn forget_told(&self, index: usize) {
        if let Some(told) = &mut self.carried.recover_mut().told {
            told.remove(&index);
        }
    }

    /// `whole`: the files that are whole before the first start here. An earlier version kept no list of those it told.
    pub(crate) fn know_told_files(&self, whole: impl FnOnce() -> BTreeSet<usize>) {
        if self.carried.recover().told.is_none() {
            let whole = whole();
            self.carried.recover_mut().told = Some(whole);
        }
    }

    /// `whole`: the files that are whole as the torrent starts. Gives those that nobody was told of.
    pub(crate) fn untold_files(&self, whole: BTreeSet<usize>) -> BTreeSet<usize> {
        let mut carried = self.carried.recover_mut();
        let told = carried.told.get_or_insert_default();
        let new = whole.difference(told).copied().collect();
        *told = whole;
        new
    }

    /// The file is written at `real` from now on. `asked`: where it was to go; when that has changed since, the next look at the
    /// places follows. `own`: nobody else has anything there. `found`: the whole file was there.
    pub(crate) fn file_is_at(&mut self, index: usize, asked: &Path, real: &Path, own: bool, found: bool) {
        {
            let mut carried = self.carried.recover_mut();
            carried.refused.remove(&index);
            if own {
                let places = carried.own_places.get_or_insert_default();
                let before = places.get(&index).cloned().unwrap_or_default();
                // The name that was asked for first counts, when that file has gone too.
                let first = before.asked.clone().filter(|_| before.is_at(asked));
                let asked = first.or_else(|| (asked != real).then(|| asked.to_string_lossy().into_owned()));
                let found = found || before.is_at(real) && before.found;
                places.insert(index, OwnPlace { at: key_of(real), found, asked, held: true, ..OwnPlace::default() });
            }
        }
        if asked == real {
            return;
        }
        let place = real.to_string_lossy().into_owned();
        let of_asked = |lines: &str| {
            place_in(lines, index + 1).is_some_and(|path| Path::new(&path) == asked)
        };
        if let Ok(mut pending) = self.pending_options.write()
            && let Some(lines) = pending.get(PLACES).and_then(|value| value.as_str())
            && of_asked(lines)
        {
            let lines = with_place(lines, index + 1, &place);
            pending.insert(PLACES.into(), lines.into());
        }
        let still = self.get_download_context().is_some_and(|context| {
            let file = context.get_file_entries().get(index);
            file.filter(|file| Path::new(&file.effective_path()) == asked)
                .map(|file| file.set_path_live(place.clone()))
                .is_some()
        });
        if !still {
            return;
        }
        if index == 0 {
            self.set_resolved_output_path(place.clone());
        }
        let lines = self.options.pathweft_file_places.as_deref().unwrap_or_default();
        let lines = with_place(lines, index + 1, &place);
        if let Some(snapshot) = &mut self.option_snapshot {
            snapshot.insert(PLACES.into(), lines.clone().into());
        }
        std::sync::Arc::make_mut(&mut self.options).pathweft_file_places = Some(lines);
    }

    /// Another file is at the place of this one and stays. The error lasts until the place is looked at again.
    pub(crate) fn refuse_file(&self, index: usize, error: String) {
        let mut errors = self.bt_file_errors.recover_mut();
        let mut carried = self.carried.recover_mut();
        carried.refused.insert(index);
        carried.unplaced.entry(index).or_default();
        errors.insert(index, error);
    }

    /// Its place is its own.
    pub(crate) fn allow_file(&self, index: usize) {
        self.carried.recover_mut().refused.remove(&index);
    }

    pub(crate) fn refused_files(&self) -> BTreeSet<usize> {
        self.carried.recover().refused.clone()
    }

    /// Before all places are looked at anew.
    pub(crate) fn forget_refused(&self) {
        self.carried.recover_mut().refused.clear();
        self.clear_bt_file_errors();
    }

    /// Whether this file, from 0, has taken its place. A word for lists: what may be deleted is told by `claimed_files`.
    pub fn is_file_claimed(&self, index: usize) -> bool {
        if !self.is_torrent() {
            return true;
        }
        if !self.knows_own_places() {
            return self.has_pieces() && !self.unplaced_files().contains_key(&index);
        }
        self.get_download_context().is_some_and(|context| {
            let file = context.get_file_entries().get(index);
            file.is_some_and(|file| self.has_place(index, Path::new(&file.effective_path())))
        })
    }

    /// #974: the chosen files, from 0, that the changes give another place which the command that runs cannot bring them to, each with
    /// the place it has: the writer of a torrent with one file cannot be moved, and one that only shares looks at no places. Such a
    /// change waits for a start of its own, and until then the known place is told.
    pub(crate) fn files_that_need_a_start(
        &self,
        changes: &HashMap<String, serde_json::Value>,
    ) -> Vec<(usize, String)> {
        let places = changes
            .get(PLACES)
            .and_then(|value| value.as_str())
            .and_then(|lines| crate::config::parse_file_places(lines).ok());
        let (Some(places), Some(context)) = (places, self.get_download_context()) else {
            return Vec::new();
        };
        let written = self.is_being_written();
        if !written && self.num_commands() == 0 || written && !self.has_one_file(&context) {
            return Vec::new();
        }
        let files = context.get_file_entries();
        let moved = places.into_iter().filter_map(|(number, new)| {
            let index = number.checked_sub(1)?;
            let file = files.get(index).filter(|file| file.is_requested())?;
            let old = file.effective_path();
            (Path::new(&old) != Path::new(&new)).then_some((index, old))
        });
        moved.collect()
    }

    /// Pieces can still arrive at the old places until the command has ended.
    pub(crate) fn files_move_at_start(&self, moved: Vec<(usize, String)>) {
        let mut carried = self.carried.recover_mut();
        for (index, old) in moved {
            carried.unplaced.entry(index).or_default().from.get_or_insert(old.into());
        }
    }

    #[cfg(feature = "bittorrent")]
    fn has_one_file(&self, context: &crate::download::DownloadContext) -> bool {
        use crate::download::{BtFileMode, ContextAttributeType, TorrentAttribute};
        context
            .get_attribute(ContextAttributeType::BitTorrent)
            .and_then(|value| value.downcast_ref::<TorrentAttribute>())
            .is_some_and(|torrent| matches!(torrent.mode, BtFileMode::Single))
    }

    #[cfg(not(feature = "bittorrent"))]
    fn has_one_file(&self, _context: &crate::download::DownloadContext) -> bool {
        false
    }
}

impl DownloadResult {
    /// See `RequestGroup::is_file_claimed`.
    pub fn is_file_claimed(&self, file: &super::download_result::FileEntry) -> bool {
        if self.info_hash.is_empty() {
            return true;
        }
        let Some(index) = file.index.checked_sub(1) else { return false };
        match &self.carried().own_places {
            Some(places) => places.get(&index).is_some_and(|place| place.is_at(Path::new(&file.path))),
            None => file.completed_length > 0 && !self.carried().unplaced.contains_key(&index),
        }
    }

    /// See `RequestGroup::claimed_files`.
    pub fn claimed_files(&self) -> Vec<usize> {
        let Some(places) = &self.carried().own_places else { return Vec::new() };
        let ours = self.files.iter().filter(|file| {
            let place = file.index.checked_sub(1).and_then(|index| places.get(&index));
            place.is_some_and(|place| !place.held && !place.found && place.is_ours(Path::new(&file.path)))
        });
        ours.map(|file| file.index).collect()
    }

    /// #971: the place that was asked for, while the file has another name because of a file that was there. `index` from 1.
    pub fn asked_path(&self, index: usize, path: &str) -> Option<String> {
        let place = self.carried().own_places.as_ref()?.get(&index.checked_sub(1)?)?;
        place.asked.clone().filter(|_| place.is_at(Path::new(path)))
    }

    /// The files that a download in its place needs not tell again. An earlier version kept no list of them.
    pub(super) fn told_files(&self) -> BTreeSet<usize> {
        let whole = self.files.iter().filter(|file| self.is_file_delivered(file));
        whole.filter_map(|file| file.index.checked_sub(1)).collect()
    }

    /// The places of a download that goes on after this one. Until then anything can come to lie there.
    pub(super) fn places_left(&self) -> Option<std::collections::BTreeMap<usize, OwnPlace>> {
        let mut places = self.carried().own_places.clone().or_else(|| self.written_places())?;
        places.values_mut().for_each(|place| place.held = false);
        Some(places)
    }

    /// The files an earlier version has written at their places.
    fn written_places(&self) -> Option<std::collections::BTreeMap<usize, OwnPlace>> {
        let written = self.files.iter().filter(|file| file.selected && self.is_file_claimed(file));
        let place = |path: &str| OwnPlace { at: key_of(Path::new(path)), old: true, ..OwnPlace::default() };
        let places: std::collections::BTreeMap<usize, OwnPlace> =
            written.filter_map(|file| Some((file.index.checked_sub(1)?, place(&file.path)))).collect();
        (!places.is_empty()).then_some(places)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_place_is_known_by_any_spelling_and_replaced_in_its_line() {
        assert_eq!(key_of(Path::new("D:/A/b.bin")), key_of(Path::new("d:\\a\\B.bin")));
        assert_ne!(key_of(Path::new("D:/A/b.bin")), key_of(Path::new("D:/A/b.1.bin")));
        assert_eq!(with_place("1=D:/a\n12=D:/c", 1, "D:/a.1"), "12=D:/c\n1=D:/a.1");
        assert_eq!(with_place("", 2, "D:/b"), "2=D:/b");
    }
}
