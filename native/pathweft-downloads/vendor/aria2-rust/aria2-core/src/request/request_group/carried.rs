//! Pathweft: what a download carries over a stop, a save and a restart beside its options.

use std::collections::HashMap;
use std::path::{Path, PathBuf};

use base64::Engine;

use super::RequestGroup;
use crate::util::rwlock_ext::RwLockRecover;

const STAGES_KEY: &str = "aria2-rust-metalink-stages";
#[cfg(feature = "bittorrent")]
const WEB_SEEDS_KEY: &str = "aria2-rust-web-seeds";

fn encoded(list: &[String]) -> Option<String> {
    let json = serde_json::to_vec(list).ok()?;
    Some(base64::engine::general_purpose::STANDARD.encode(json))
}

fn decoded(options: &HashMap<String, String>, key: &str) -> Vec<String> {
    options
        .get(key)
        .and_then(|value| base64::engine::general_purpose::STANDARD.decode(value).ok())
        .and_then(|json| serde_json::from_slice(&json).ok())
        .unwrap_or_default()
}

impl RequestGroup {
    /// #885: a file of a link list is fetched into this part. Restored, it is an ordinary download that begins anew, and only
    /// this list tells it what to remove at its end.
    #[cfg(feature = "metalink")]
    pub(crate) fn note_metalink_stage(&self, part: &Path) {
        let mut stages = self.metalink_stages.recover_mut();
        if !stages.iter().any(|stage| stage == part) {
            stages.push(part.to_path_buf());
        }
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn forget_metalink_stage(&self, part: &Path) {
        self.metalink_stages.recover_mut().retain(|stage| stage != part);
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn metalink_stages(&self) -> Vec<PathBuf> {
        self.metalink_stages.recover().clone()
    }

    /// #824, #864: keeps these web seeds of its torrent as they were given, without the path of a file.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn note_web_seeds(&self, seeds: &[String]) {
        let mut known = self.web_seeds.recover_mut();
        for seed in seeds {
            let web = seed.split_once("://").is_some_and(|(scheme, _)| {
                scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https")
            });
            if web && !known.contains(seed) {
                known.push(seed.clone());
            }
        }
    }

    /// The web seeds of its torrent: those of the description, those it was added with and those of its magnet. Its
    /// trackers are not among them.
    #[cfg(feature = "bittorrent")]
    pub fn web_seeds(&self) -> Vec<String> {
        let mut seeds = self.web_seeds.recover().clone();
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

    /// Puts it into the options that a session keeps.
    pub(crate) fn save_carried(&self, options: &mut HashMap<String, String>) {
        let mut put = |key: &str, list: Vec<String>| {
            if !list.is_empty()
                && let Some(value) = encoded(&list)
            {
                options.insert(key.to_string(), value);
            }
        };
        let stages = self.metalink_stages.recover();
        put(
            STAGES_KEY,
            stages.iter().filter_map(|part| part.to_str().map(str::to_string)).collect(),
        );
        #[cfg(feature = "bittorrent")]
        put(
            WEB_SEEDS_KEY,
            self.web_seeds()
                .iter()
                .map(|seed| crate::session::session_entry::strip_uri_userinfo(seed))
                .collect(),
        );
    }

    /// Takes it from the options of a session.
    pub fn restore_carried(&self, options: &HashMap<String, String>) {
        *self.metalink_stages.recover_mut() =
            decoded(options, STAGES_KEY).into_iter().map(PathBuf::from).collect();
        #[cfg(feature = "bittorrent")]
        self.note_web_seeds(&decoded(options, WEB_SEEDS_KEY));
    }
}
