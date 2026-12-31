//! Pathweft #971: the places on the disk that the files of a torrent have taken. A file at any other place is somebody else's, until
//! it is settled what becomes of it.

use std::collections::{BTreeSet, HashMap};
use std::path::{Path, PathBuf};
use std::sync::Arc;

use serde::{Deserialize, Serialize};

use super::{DownloadResult, RequestGroup};
use crate::filesystem::own_files::{Mark, OwnFiles, key_of};
use crate::util::rwlock_ext::RwLockRecover;

const PLACES: &str = "pathweft-file-places";

fn no(value: &bool) -> bool {
    !value
}

/// A file that the download wrote and that is still as its writer left it.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ClaimedFile {
    /// From 1.
    pub index: usize,
    pub path: String,
    /// Volume and number of the file.
    pub id: String,
    /// Windows time.
    pub written: String,
    pub changed: String,
}

/// The place that a file of a torrent has taken. Alone it is a reservation: what the download wrote is told by `OwnFiles`.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct OwnPlace {
    at: u64,
    /// The whole file lay there already: this download did not write it.
    #[serde(default, skip_serializing_if = "no")]
    found: bool,
    /// That file, so that it is not read again at every start.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    adopted: Option<Mark>,
    /// Where it was to go, when another file there gave it this name.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    asked: Option<String>,
    /// The download that runs has settled that its file goes there.
    #[serde(skip)]
    settled: bool,
}

impl OwnPlace {
    fn new(path: &Path) -> Self {
        Self { at: key_of(path), ..Self::default() }
    }

    fn is_at(&self, path: &Path) -> bool {
        self.at == key_of(path)
    }

    /// The download wrote what lies there.
    fn is_written(&self, own: &OwnFiles, path: &Path) -> bool {
        self.written(own, path).is_some()
    }

    fn written(&self, own: &OwnFiles, path: &Path) -> Option<Mark> {
        if self.is_at(path) && !self.found { own.own_mark(path) } else { None }
    }

    /// `index` from 0. The mark is that of the file at this very path, so a new place in between gives no mixed answer.
    fn claimed(&self, index: usize, own: &OwnFiles, path: String) -> Option<ClaimedFile> {
        let [volume, high, low, written, changed] = self.written(own, Path::new(&path))?.numbers();
        Some(ClaimedFile {
            index: index + 1,
            path,
            id: format!("{volume}-{high}-{low}"),
            written: (written as i64).to_string(),
            changed: (changed as i64).to_string(),
        })
    }

    fn is_adopted(&self, path: &Path) -> bool {
        self.is_at(path) && self.found && self.adopted.is_some() && self.adopted == Mark::at(path)
    }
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

    pub(crate) fn own_files(&self) -> Arc<OwnFiles> {
        Arc::clone(&self.carried.recover().own_files)
    }

    /// The places of files that a run before this one had, and that the list does not know.
    pub(crate) fn recall_places(&self, there: Vec<(usize, PathBuf)>) {
        let mut carried = self.carried.recover_mut();
        let places = carried.own_places.get_or_insert_default();
        for (index, path) in there {
            places.entry(index).or_insert_with(|| OwnPlace::new(&path));
        }
    }

    fn of_place<T>(&self, index: usize, ask: impl FnOnce(&OwnPlace) -> T) -> Option<T> {
        // The disk can take long: nobody waits for the list meanwhile.
        let place = self.carried.recover().own_places.as_ref()?.get(&index).cloned();
        place.as_ref().map(ask)
    }

    /// The file has taken this place. Whether it still lies there is another question.
    pub(crate) fn has_place(&self, index: usize, path: &Path) -> bool {
        self.of_place(index, |place| place.is_at(path)).unwrap_or(false)
    }

    /// What lies at the place is the file of this download: as its writer left it, or as it was found whole. Any doubt says no.
    pub(crate) fn is_own_place(&self, index: usize, path: &Path) -> bool {
        let own = self.own_files();
        self.of_place(index, |place| place.is_written(&own, path) || place.is_adopted(path)).unwrap_or(false)
    }

    /// The file goes to this place, also while nothing is there yet.
    pub(crate) fn is_settled_at(&self, index: usize, path: &Path) -> bool {
        self.of_place(index, |place| place.is_at(path) && place.settled).unwrap_or(false)
    }

    /// The whole file lay there before this download.
    pub(crate) fn was_found(&self, index: usize) -> bool {
        self.of_place(index, |place| place.found).unwrap_or(false)
    }

    pub(crate) fn settle_place(&self, index: usize) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index)) {
            place.settled = true;
        }
    }

    /// A writer found another file at the place of this one: the running torrent settles it again.
    pub(crate) fn place_is_taken(&self, index: usize) {
        self.carried.recover_mut().unplaced.entry(index).or_default();
        self.notify_bt_selection_changed();
    }

    /// What lies at `path` has turned out to be another file.
    pub(crate) fn lose_place(&self, index: usize, path: &Path) {
        if let Some(places) = &mut self.carried.recover_mut().own_places
            && places.get(&index).is_some_and(|place| place.is_at(path))
        {
            places.remove(&index);
        }
    }

    /// These files are not chosen any more.
    pub(super) fn leave_files(&self, files: impl Iterator<Item = usize>) {
        files.for_each(|index| self.forget_told(index));
    }

    /// The files that this download wrote and that nobody has replaced or changed since. It looks at the disk. What was
    /// only reserved or was there whole is never among them.
    pub fn claimed_files(&self) -> Vec<ClaimedFile> {
        let Some(context) = self.get_download_context().filter(|_| self.is_torrent()) else { return Vec::new() };
        let files = context.get_file_entries().iter().enumerate();
        let own = self.own_files();
        files.filter_map(|(index, file)| self.of_place(index, |place| place.claimed(index, &own, file.effective_path()))?).collect()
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
            let adopted = if own && found { Mark::at(real) } else { None };
            let mut carried = self.carried.recover_mut();
            carried.refused.remove(&index);
            if own {
                let places = carried.own_places.get_or_insert_default();
                let before = places.get(&index).cloned().unwrap_or_default();
                // The name that was asked for first counts, when that file has gone too.
                let first = before.asked.clone().filter(|_| before.is_at(asked));
                let asked = first.or_else(|| (asked != real).then(|| asked.to_string_lossy().into_owned()));
                places.insert(index, OwnPlace { found, adopted, asked, settled: true, ..OwnPlace::new(real) });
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
    pub fn claimed_files(&self) -> Vec<ClaimedFile> {
        let Some(places) = &self.carried().own_places else { return Vec::new() };
        let ours = self.files.iter().filter_map(|file| {
            let index = file.index.checked_sub(1)?;
            places.get(&index)?.claimed(index, &self.carried().own_files, file.path.clone())
        });
        ours.collect()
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
        places.values_mut().for_each(|place| place.settled = false);
        Some(places)
    }

    /// The files an earlier version has written at their places.
    fn written_places(&self) -> Option<std::collections::BTreeMap<usize, OwnPlace>> {
        let written = self.files.iter().filter(|file| file.selected && self.is_file_claimed(file));
        let places: std::collections::BTreeMap<usize, OwnPlace> =
            written.filter_map(|file| Some((file.index.checked_sub(1)?, OwnPlace::new(Path::new(&file.path))))).collect();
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
