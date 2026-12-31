//! Pathweft: what a download carries over a stop, a save and a restart beside its options.

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::path::{Path, PathBuf};
use std::sync::Arc;

use base64::Engine;
use serde::{Serialize, de::DeserializeOwned};

use super::RequestGroup;
use super::one_torrent::Unplaced;
use super::own_places::OwnPlace;
use crate::filesystem::own_files::OwnFiles;
use crate::request::request_group_man::InfoHashKey;
use crate::session::session_entry::strip_uri_userinfo;
use crate::util::rwlock_ext::RwLockRecover;

const STAGES_KEY: &str = "aria2-rust-metalink-stages";
const WEB_SEEDS_KEY: &str = "aria2-rust-web-seeds";
const CHANGED_FILES_KEY: &str = "aria2-rust-changed-uris";
const TOLD_SEEDS_KEY: &str = "aria2-rust-told-web-seeds";
const UNPLACED_KEY: &str = "aria2-rust-unplaced-files";
const OWN_PLACES_KEY: &str = "aria2-rust-own-places";
const OWN_FILES_KEY: &str = "aria2-rust-own-files";
const TOLD_FILES_KEY: &str = "aria2-rust-told-files";
const CHECK_KEY: &str = "aria2-rust-check-files";

/// It goes from a download to its result, to the session, and to the download that replaces it. No caller can set it and no
/// answer shows it, but for the parts (`told_stages`).
#[derive(Debug, Clone, Default)]
pub(super) struct Carried {
    /// The parts that files of its link list were fetched into and that may still be there.
    stages: Vec<PathBuf>,
    /// The web seeds of its torrent. See `RequestGroup::web_seeds`.
    web_seeds: Vec<String>,
    /// The web addresses of each file of a torrent whose addresses were changed, by its place from 0. The web seeds stay as
    /// they were given, as another file may still use one.
    changed_files: BTreeMap<usize, Vec<String>>,
    /// The web seeds to tell while there is such a change and the files are not known.
    told_seeds: Vec<String>,
    /// See `RequestGroup::list_name`. The session has it as the output name.
    list_name: Option<String>,
    /// #935: its files that are not at their places, by index from 0.
    pub(super) unplaced: BTreeMap<usize, Unplaced>,
    /// #971: the place each file has taken on the disk, by index from 0. None when an earlier version began it.
    pub(super) own_places: Option<BTreeMap<usize, OwnPlace>>,
    /// #971: what the writers left of each file they wrote. The result and a download in its place share it.
    pub(super) own_files: Arc<OwnFiles>,
    /// #985: the files that were told to be complete, by index from 0. None when an earlier version began it.
    pub(super) told: Option<BTreeSet<usize>>,
    /// The files whose place is another file's. The next start looks again.
    pub(super) refused: BTreeSet<usize>,
    /// See `RequestGroup::check_files_at_start`.
    pub(super) check_files: bool,
    /// The hashes of its torrent. The session has them otherwise.
    pub(super) hashes: Vec<InfoHashKey>,
}

#[cfg(feature = "bittorrent")]
fn is_web(uri: &str) -> bool {
    uri.split_once("://").is_some_and(|(scheme, _)| {
        scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https")
    })
}

fn put(options: &mut HashMap<String, String>, key: &str, value: &impl Serialize) {
    if let Ok(json) = serde_json::to_vec(value) {
        let text = base64::engine::general_purpose::STANDARD.encode(json);
        options.insert(key.to_string(), text);
    }
}

fn read<T: DeserializeOwned + Default>(options: &HashMap<String, String>, key: &str) -> T {
    options
        .get(key)
        .and_then(|value| base64::engine::general_purpose::STANDARD.decode(value).ok())
        .and_then(|json| serde_json::from_slice(&json).ok())
        .unwrap_or_default()
}

impl Carried {
    pub(super) fn told_stages(&self) -> Vec<String> {
        self.stages.iter().filter_map(|part| part.to_str()).map(str::to_string).collect()
    }

    /// #915: tells the name of the list as `out`, so that whoever adds the download anew with these settings keeps it.
    pub(super) fn tell_list_name(&self, options: &mut HashMap<String, serde_json::Value>) {
        let given = |value: &serde_json::Value| value.as_str().is_some_and(|name| !name.is_empty());
        if let Some(name) = &self.list_name
            && !options.get("out").is_some_and(given)
        {
            options.insert("out".to_string(), name.as_str().into());
        }
    }

    #[cfg(feature = "bittorrent")]
    pub(super) fn web_seeds(&self) -> &[String] {
        &self.web_seeds
    }

    #[cfg(feature = "bittorrent")]
    pub(super) fn told_web_seeds(&self) -> &[String] {
        if self.changed_files.is_empty() { &self.web_seeds } else { &self.told_seeds }
    }

    /// Puts it into the options that a session keeps, without sign-ins.
    fn save(&self, options: &mut HashMap<String, String>) {
        let clean = |list: &[String]| -> Vec<String> {
            list.iter().map(|uri| strip_uri_userinfo(uri)).collect()
        };
        let stages: Vec<&str> = self.stages.iter().filter_map(|part| part.to_str()).collect();
        if !stages.is_empty() {
            put(options, STAGES_KEY, &stages);
        }
        if !self.web_seeds.is_empty() {
            put(options, WEB_SEEDS_KEY, &clean(&self.web_seeds));
        }
        if !self.changed_files.is_empty() {
            let files: BTreeMap<_, _> =
                self.changed_files.iter().map(|(file, uris)| (*file, clean(uris))).collect();
            put(options, CHANGED_FILES_KEY, &files);
            put(options, TOLD_SEEDS_KEY, &clean(&self.told_seeds));
        }
        if !self.unplaced.is_empty() {
            put(options, UNPLACED_KEY, &self.unplaced);
        }
        if let Some(places) = &self.own_places {
            put(options, OWN_PLACES_KEY, places);
        }
        let marks = self.own_files.marks();
        if !marks.is_empty() {
            put(options, OWN_FILES_KEY, &marks);
        }
        if let Some(told) = &self.told {
            put(options, TOLD_FILES_KEY, told);
        }
        if self.check_files {
            put(options, CHECK_KEY, &true);
        }
    }
}

impl RequestGroup {
    /// #885: a file of a link list is fetched into this part. Restored, it is an ordinary download that begins anew, and only
    /// this list tells it what to remove at its end.
    #[cfg(feature = "metalink")]
    pub(crate) fn note_metalink_stage(&self, part: &Path) {
        let stages = &mut self.carried.recover_mut().stages;
        if !stages.iter().any(|stage| stage == part) {
            stages.push(part.to_path_buf());
        }
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn forget_metalink_stage(&self, part: &Path) {
        self.carried.recover_mut().stages.retain(|stage| stage != part);
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn metalink_stages(&self) -> Vec<PathBuf> {
        self.carried.recover().stages.clone()
    }

    /// #885: the parts by which the service keeps them while the download waits outside the engine.
    pub fn told_stages(&self) -> Vec<String> {
        self.carried.recover().told_stages()
    }

    /// Takes them back. Only what has the name of such a part counts: it is deleted at the end.
    pub fn take_stages(&self, told: &[String]) {
        let stages = &mut self.carried.recover_mut().stages;
        for part in told.iter().map(PathBuf::from) {
            let is_part = part.file_name().and_then(|name| name.to_str()).is_some_and(|name| {
                name.starts_with('.') && name.contains(".metalink-") && name.ends_with(".part")
            });
            if is_part && part.is_absolute() && !stages.contains(&part) {
                stages.push(part);
            }
        }
    }

    #[cfg(feature = "bittorrent")]
    pub(super) fn has_changed_uris(&self, at: usize) -> bool {
        self.carried.recover().changed_files.contains_key(&at)
    }

    /// #824, #864: keeps these web seeds of its torrent as they were given, without the path of a file.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn note_web_seeds(&self, seeds: &[String]) {
        let known = &mut self.carried.recover_mut().web_seeds;
        for seed in seeds {
            if is_web(seed) && !known.contains(seed) {
                known.push(seed.clone());
            }
        }
    }

    /// The web seeds of its torrent: those of the description, those it was added with and those of its magnet. Its
    /// trackers are not among them.
    #[cfg(feature = "bittorrent")]
    pub fn web_seeds(&self) -> Vec<String> {
        let mut seeds = self.carried.recover().web_seeds.clone();
        // Only an old session has no seeds but a magnet behind other addresses; that one was made for the session.
        let magnets = if seeds.is_empty() { self.uris.len() } else { 1 };
        for uri in self.uris.iter().take(magnets) {
            let Ok(magnet) = aria2_protocol::bittorrent::magnet::MagnetLink::parse(uri) else {
                continue;
            };
            for seed in magnet.ws {
                if !seeds.contains(&seed) {
                    seeds.push(seed);
                }
            }
        }
        seeds
    }

    /// Those of `web_seeds` that a file still uses. A new source of a torrent with one file is one of them; in one with
    /// several files it belongs to its file alone.
    #[cfg(feature = "bittorrent")]
    pub fn told_web_seeds(&self) -> Vec<String> {
        use crate::download::{BtFileMode, ContextAttributeType, TorrentAttribute};
        use crate::engine::bittorrent::download::command::file_web_seed_urls;

        let seeds = self.web_seeds();
        if self.carried.recover().changed_files.is_empty() {
            return seeds;
        }
        let Some(context) = self.get_download_context() else {
            return self.carried.recover().told_seeds.clone();
        };
        let Some(torrent) = context
            .get_attribute(ContextAttributeType::BitTorrent)
            .and_then(|value| value.downcast_ref::<TorrentAttribute>())
        else {
            return seeds;
        };
        let single = matches!(torrent.mode, BtFileMode::Single);
        let (mut told, mut other) = (vec![false; seeds.len()], Vec::new());
        for file in context.get_file_entries() {
            let path: Vec<String> = file.original_name().split('/').map(str::to_string).collect();
            let own = file_web_seed_urls(&seeds, &torrent.name, &path, single);
            for uri in file.uris() {
                if let Some(at) = own.iter().position(|url| *url == uri) {
                    told[at] = true;
                } else if single && is_web(&uri) {
                    other.push(uri);
                }
            }
        }
        let used = seeds.into_iter().zip(told).filter(|(_, told)| *told).map(|(seed, _)| seed);
        used.chain(other).collect()
    }

    /// #824: keeps the addresses that a file of its torrent has now, after a change.
    #[cfg(feature = "bittorrent")]
    pub(super) fn note_changed_file(&self, at: usize, file: &crate::download::file_entry::FileEntry) {
        let mut uris = file.uris();
        uris.retain(|uri| is_web(uri));
        self.carried.recover_mut().changed_files.insert(at, uris);
    }

    /// Gives the changed files of a torrent the addresses they had, in place of those its web seeds give them.
    #[cfg(feature = "bittorrent")]
    pub(super) fn apply_changed_files(&self, context: &crate::download::DownloadContext) {
        let carried = self.carried.recover();
        for (at, uris) in &carried.changed_files {
            let Some(file) = context.get_file_entries().get(*at) else { continue };
            let mut now = file.uris();
            now.retain(|uri| is_web(uri));
            if now != *uris {
                file.change_uris_shared(&now, uris, None);
            }
        }
    }

    /// #915: the name a link list gives this file. The output name of a magnet is only what its address calls it.
    pub(super) fn list_name(&self) -> Option<String> {
        let magnet = self.uris.first().and_then(|uri| uri.split_once(':')).is_some_and(|(scheme, _)| {
            scheme.eq_ignore_ascii_case("magnet") || scheme.eq_ignore_ascii_case("bt")
        });
        self.output_name().filter(|_| !magnet && !self.is_torrent())
    }

    /// What the result of this download, the session and a download in its place take over.
    pub(super) fn carried(&self) -> Carried {
        let mut carried = self.carried.recover().clone();
        carried.list_name = self.list_name();
        for (index, error) in self.bt_file_errors.recover().iter() {
            carried.unplaced.entry(*index).or_default().error = Some(error.clone());
        }
        carried.hashes = if self.is_torrent() { self.bt_info_hash_keys() } else { Vec::new() };
        #[cfg(feature = "bittorrent")]
        {
            carried.web_seeds = self.web_seeds();
            if !carried.changed_files.is_empty() {
                carried.told_seeds = self.told_web_seeds();
            }
        }
        carried
    }

    /// Goes on in the place of the download that ended so. A name of its own goes before that of the list.
    pub fn take_over(&self, ended: &super::DownloadResult) {
        if let Some(name) = &ended.carried().list_name
            && self.options.out.as_ref().is_none_or(String::is_empty)
        {
            self.set_output_name(name.as_str());
        }
        let mut carried = ended.carried().clone();
        carried.refused.clear();
        carried.own_places = ended.places_left();
        carried.told = carried.told.or_else(|| (!ended.info_hash.is_empty()).then(|| ended.told_files()));
        for file in carried.unplaced.values_mut() {
            file.error = None;
        }
        *self.carried.recover_mut() = carried;
    }

    pub(crate) fn save_carried(&self, options: &mut HashMap<String, String>) {
        self.carried().save(options);
    }

    /// Takes it from the options of a session.
    pub fn restore_carried(&self, options: &HashMap<String, String>) {
        let mut carried = self.carried.recover_mut();
        carried.stages = read(options, STAGES_KEY);
        carried.changed_files = read(options, CHANGED_FILES_KEY);
        carried.told_seeds = read(options, TOLD_SEEDS_KEY);
        carried.unplaced = read(options, UNPLACED_KEY);
        carried.own_places = read(options, OWN_PLACES_KEY);
        carried.own_files = Arc::new(OwnFiles::with_marks(read(options, OWN_FILES_KEY)));
        carried.told = read(options, TOLD_FILES_KEY);
        carried.check_files = read(options, CHECK_KEY);
        let errors = carried.unplaced.iter_mut().filter_map(|(at, file)| Some((*at, file.error.take()?)));
        self.bt_file_errors.recover_mut().extend(errors);
        drop(carried);
        #[cfg(feature = "bittorrent")]
        self.note_web_seeds(&read::<Vec<String>>(options, WEB_SEEDS_KEY));
    }
}
