//! Pathweft (#941): a torrent that is added again while its ended download is in the list goes on as that one.

use std::collections::{BTreeSet, HashMap};
use std::sync::{Arc, RwLock};

use super::info_hash_index::{IncomingTorrentJoin, info_hash_from_hex, info_hashes_from_magnet, places_of_added};
use super::{InfoHashKey, RequestGroupMan};
use crate::error::{Aria2Error, Result};
use crate::request::request_group::file_selection::{
    format_index_list, merge_select_file, parse_index_list,
};
use crate::request::request_group::{DownloadResult, DownloadStatus, GroupId, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

/// What becomes of a request for a torrent that has ended.
pub(super) enum Again {
    /// Everything it asks for is there.
    Present { gid: GroupId, present: Vec<usize> },
    /// The prepared download goes on with what the ended one had; its result has gone out of the list.
    Continues { was: GroupId, added: Option<Vec<usize>>, present: Option<Vec<usize>> },
}

/// The files of a request beside those of the ended download, counted from 1.
struct Choice {
    /// `None`: all.
    select: Option<String>,
    places: Option<String>,
    added: Option<Vec<usize>>,
    present: Option<Vec<usize>>,
    nothing_to_do: bool,
}

fn is_of(result: &DownloadResult, keys: &[InfoHashKey]) -> bool {
    // The download of a description has the hash too, and names the torrent it became.
    matches!(result.status, DownloadStatus::Complete | DownloadStatus::Error(_))
        && result.followed_by.is_empty()
        && (result.info_hash_keys().iter().any(|key| keys.contains(key))
            || info_hash_from_hex(&result.info_hash).is_some_and(|key| keys.contains(&key))
            || is_magnet_of(result, keys))
}

/// A magnet that failed before its description came is told without a hash; its address has it.
fn is_magnet_of(result: &DownloadResult, keys: &[InfoHashKey]) -> bool {
    let uris = result.files.iter().flat_map(|file| &file.uris);
    uris.filter_map(|uri| aria2_protocol::bittorrent::magnet::MagnetLink::parse(&uri.uri).ok())
        .any(|magnet| info_hashes_from_magnet(&magnet).iter().any(|key| keys.contains(key)))
}

fn choice(ended: &DownloadResult, incoming: &IncomingTorrentJoin) -> Result<Choice> {
    let refused = Aria2Error::InvalidArgument;
    let had_no_choice = ended.own_option("pause-metadata").as_deref() == Some("true");
    // Only a torrent whose description was here has names.
    if !ended.files.iter().any(|file| !file.name.is_empty()) {
        let old = ended.own_option("select-file");
        let new = incoming.select_file.clone();
        let select = match (incoming.undecided, had_no_choice) {
            (true, _) => old,
            (false, true) => new,
            (false, false) => {
                merge_select_file(old.as_deref(), new.as_deref(), None).map_err(refused)?.merged_spec
            }
        };
        let old = ended.own_option("pathweft-file-places");
        let places = incoming.file_places.as_deref().filter(|_| !incoming.undecided);
        let places = places_of_added(old.as_deref(), places, None).or(old);
        return Ok(Choice { select, places, added: None, present: None, nothing_to_do: false });
    }

    let count = ended.files.len();
    let wanted: BTreeSet<usize> = match incoming.select_file.as_deref().map(str::trim) {
        _ if incoming.undecided => BTreeSet::new(),
        None | Some("") => (1..=count).collect(),
        Some(list) => {
            let mut list = parse_index_list(list).map_err(refused)?;
            list.retain(|index| (1..=count).contains(index));
            list
        }
    };
    let (mut kept, mut there, mut known) = (BTreeSet::new(), BTreeSet::new(), Vec::new());
    for file in ended.files.iter().filter(|file| file.selected && !had_no_choice) {
        known.push(format!("{}={}", file.index, file.path));
        if !ended.is_file_delivered(file) {
            kept.insert(file.index);
        } else if std::fs::metadata(&file.path)
            .is_ok_and(|on_disk| on_disk.is_file() && on_disk.len() == file.length)
        {
            kept.insert(file.index);
            there.insert(file.index);
        }
        // One that was finished and is gone from the disk was taken away: only a request brings it back.
    }
    let nothing_to_do = if incoming.undecided { kept == there } else { wanted.is_subset(&there) };
    let added: Vec<usize> = wanted.difference(&there).copied().collect();
    let new: Vec<usize> = wanted.difference(&kept).copied().collect();
    let all: BTreeSet<usize> = kept.union(&wanted).copied().collect();
    known.retain(|line| {
        line.split_once('=').and_then(|(n, _)| n.parse().ok()).is_some_and(|n| all.contains(&n))
    });
    let known = known.join("\n");
    let places = places_of_added(Some(&known), incoming.file_places.as_deref(), Some(&new));
    Ok(Choice {
        select: (all.len() < count).then(|| format_index_list(&all)),
        places: places.or(Some(known)),
        added: Some(added),
        present: Some(wanted.intersection(&there).copied().collect()),
        nothing_to_do,
    })
}

impl RequestGroupMan {
    /// `group` is prepared and in no list. The caller holds the lifecycle guard and has found no live download of the torrent.
    pub(super) fn continue_ended_unlocked(
        &self,
        group: &Arc<RwLock<RequestGroup>>,
        incoming: &IncomingTorrentJoin,
    ) -> Result<Option<Again>> {
        // Its caller has worked out itself what it takes over.
        if incoming.replaces || incoming.info_hashes.is_empty() {
            return Ok(None);
        }
        let ended = self.with_stopped_results(|all| {
            all.iter().rev().find(|result| is_of(result, &incoming.info_hashes)).cloned()
        });
        let Some(ended) = ended else { return Ok(None) };
        let was = ended.gid;
        let choice = choice(&ended, incoming)?;
        if choice.nothing_to_do {
            return Ok(Some(Again::Present { gid: was, present: choice.present.unwrap_or_default() }));
        }

        let undecided = incoming.undecided && ended.own_option("pause-metadata").as_deref() != Some("true");
        group.recover_mut().go_on_from(&ended);
        #[cfg(feature = "bittorrent")]
        if !group.recover().knows_torrent()
            && let Some(data) = ended.bt_metadata_bytes()
        {
            let options = group.recover().options().clone();
            let meta = crate::engine::bittorrent::download::command::prepare_group_metadata(
                Arc::clone(group),
                data,
                &options,
                options.dir.as_deref(),
                &[],
            )?;
            let mut group = group.recover_mut();
            group.set_parsed_bt_metadata(data.to_vec(), &meta);
            group.keep_to_own_trackers();
        }
        let refused = Aria2Error::InvalidArgument;
        let mut group = group.recover_mut();
        let mut changes = HashMap::from([(
            "select-file".to_string(),
            serde_json::Value::from(choice.select.clone().unwrap_or_default()),
        )]);
        if let Some(places) = &choice.places {
            changes.insert("pathweft-file-places".into(), places.clone().into());
        }
        group.apply_runtime_options(changes).map_err(refused)?;
        group.apply_file_places_to_context(choice.places.as_deref()).map_err(refused)?;
        group.apply_select_file_to_context(choice.select.as_deref()).map_err(refused)?;
        if undecided {
            // The files were chosen long ago.
            group.choice_is_made(!incoming.paused)?;
        }
        drop(group);
        self.remove_stopped_result(&was.to_hex_string());
        Ok(Some(Again::Continues { was, added: choice.added, present: choice.present }))
    }
}
