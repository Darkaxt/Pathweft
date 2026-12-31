use std::collections::HashMap;
use std::sync::Arc;

#[cfg(feature = "bittorrent")]
use aria2_core::engine::download_event_hooks::{DownloadEventHooks, MetadataResolvedEvent};
use aria2_core::engine::engine_command::EngineCommand;
use aria2_core::request::request_group::{DownloadOptions, DownloadResult, GroupId, RequestGroup};
use aria2_core::request::request_group_man::{IncomingTorrentJoin, RequestGroupMan};
use aria2_core::util::rwlock_ext::RwLockRecover;
use aria2_rpc::{
    BackendError, BackendEvent, BackendResponse, BackendResult, PathweftAddResult, PositionMode,
};

use super::CoreRpcBackend;

#[cfg(all(test, feature = "bittorrent"))]
#[path = "creation_tests.rs"]
mod tests;

#[cfg(all(test, feature = "bittorrent"))]
#[path = "one_torrent_transfers.rs"]
mod one_torrent_transfers;

impl CoreRpcBackend {
    pub(super) fn add_group(
        &self,
        gid: GroupId,
        uris: Vec<String>,
        options: DownloadOptions,
        option_snapshot: HashMap<String, serde_json::Value>,
        torrent_data: Option<Vec<u8>>,
        additional_web_seeds: &[String],
        in_place_of: Option<&DownloadResult>,
        stages: &[String],
    ) -> Result<String, BackendError> {
        let group = Self::prepare_group(
            gid,
            uris,
            options,
            option_snapshot,
            torrent_data,
            additional_web_seeds,
            in_place_of,
        )?;
        group.recover().take_stages(stages);
        self.group_man
            .add_prepared_group(Arc::clone(&group))
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
        self.send(EngineCommand::AddDownload { group })?;
        Ok(gid.to_hex_string())
    }

    fn prepare_group(
        gid: GroupId,
        uris: Vec<String>,
        options: DownloadOptions,
        option_snapshot: HashMap<String, serde_json::Value>,
        torrent_data: Option<Vec<u8>>,
        additional_web_seeds: &[String],
        in_place_of: Option<&DownloadResult>,
    ) -> Result<Arc<std::sync::RwLock<RequestGroup>>, BackendError> {
        // Complete before it is in a list: from then on anybody can start it, and only one whose files are known waits for a choice.
        let group = RequestGroupMan::new_group(gid, uris, options)
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
        if let Some(ended) = in_place_of {
            group.recover().take_over(ended);
        }
        #[cfg(feature = "bittorrent")]
        let parsed_meta = if let Some(data) = torrent_data.as_deref() {
            let options = group.recover().options().clone();
            match aria2_core::engine::bittorrent::download::command::prepare_group_metadata(
                Arc::clone(&group),
                data,
                &options,
                options.dir.as_deref(),
                additional_web_seeds,
            ) {
                Ok(meta) => Some(meta),
                Err(error) => {
                    let message = error.to_string();
                    return Err(
                        if matches!(&error, aria2_core::error::Aria2Error::BittorrentParse(_)) {
                            Self::execution(message)
                        } else {
                            Self::invalid(message)
                        },
                    );
                }
            }
        } else {
            None
        };
        {
            let mut group = group.recover_mut();
            group.set_option_snapshot(option_snapshot);
            #[cfg(feature = "bittorrent")]
            if let (Some(data), Some(meta)) = (torrent_data, parsed_meta.as_ref()) {
                group.set_parsed_bt_metadata(data, meta);
            }
        }
        Ok(group)
    }

    /// Pathweft TORR-01, TORR-02: every way in for a torrent. One that is in the list takes the files and sources of the
    /// request, and its id is the answer.
    #[cfg(feature = "bittorrent")]
    fn add_or_join(
        &self,
        group: Arc<std::sync::RwLock<RequestGroup>>,
        incoming: IncomingTorrentJoin,
        position: Option<usize>,
        detailed: bool,
    ) -> Result<BackendResult, BackendError> {
        let outcome = self
            .group_man
            .add_or_join_prepared(Arc::clone(&group), incoming)
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
        let gid = outcome.gid.to_hex_string();
        let mut answer = PathweftAddResult {
            gid: gid.clone(),
            joined: outcome.joined,
            added: outcome.added,
            present: outcome.present,
            replaced: outcome.replaced.map(|gid| gid.to_hex_string()),
        };
        if outcome.started && !outcome.joined {
            answer.added = group
                .recover()
                .get_download_context()
                .filter(|_| detailed)
                .map(|context| {
                    let files = context.get_file_entries().iter().enumerate();
                    files
                        .filter(|(_, file)| file.is_requested())
                        .map(|(index, _)| index + 1)
                        .collect()
                });
            answer.present = answer.added.as_ref().map(|_| Vec::new());
        }
        if outcome.started {
            self.send(EngineCommand::AddDownload { group })?;
            if let Some(old) = outcome.replaced {
                // The service moves what it keeps of the files by this.
                DownloadEventHooks::shared()
                    .notify_metadata_resolved(MetadataResolvedEvent::new(old, vec![outcome.gid]));
            }
            if let Some(position) = position {
                self.change_position(&gid, position as i32, PositionMode::SetFromStart)?;
            }
        }
        let response = if detailed {
            BackendResponse::PathweftAdd(answer)
        } else {
            BackendResponse::Gid(gid.clone())
        };
        Ok(if !outcome.started {
            BackendResult::response(response)
        } else {
            BackendResult::with_events(response, vec![BackendEvent::DownloadStart(gid)])
        })
    }

    /// What a request brings to a download of the same torrent.
    #[cfg(feature = "bittorrent")]
    fn incoming(
        options: &DownloadOptions,
        magnet: Option<aria2_protocol::bittorrent::magnet::MagnetLink>,
        torrent_data: Option<&[u8]>,
        web_seeds: &[String],
    ) -> Result<IncomingTorrentJoin, BackendError> {
        use aria2_core::request::request_group_man::info_hash_index;
        let mut incoming = IncomingTorrentJoin {
            select_file: options.select_file.clone(),
            file_places: options.pathweft_file_places.clone(),
            undecided: options.pause_metadata,
            paused: options.pause,
            torrent_data: torrent_data.map(<[u8]>::to_vec),
            ..Default::default()
        };
        if let Some(magnet) = magnet {
            incoming.info_hashes = info_hash_index::info_hashes_from_magnet(&magnet);
            incoming.trackers = magnet.trackers;
            incoming.web_seeds = magnet.ws;
        }
        if let Some(data) = torrent_data {
            let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(data)
                .map_err(|error| Self::execution(format!("Invalid torrent data: {error}")))?;
            let (trackers, seeds) = info_hash_index::trackers_and_web_seeds_from_meta(&meta);
            for hash in info_hash_index::info_hashes_from_meta(&meta) {
                if !incoming.info_hashes.contains(&hash) {
                    incoming.info_hashes.push(hash);
                }
            }
            incoming.trackers.extend(trackers);
            incoming.web_seeds.extend(seeds);
            incoming.is_private |= meta.is_private();
        }
        incoming.web_seeds.extend_from_slice(web_seeds);
        Ok(incoming)
    }

    /// Pathweft DL-46: the id the caller chose for the new download, as
    /// aria2's `gid` option. One that is in any list already is refused.
    fn chosen_gid(
        &self,
        given: Option<serde_json::Value>,
    ) -> Result<Option<GroupId>, BackendError> {
        let Some(given) = given else {
            return Ok(None);
        };
        let gid = given
            .as_str()
            .filter(|hex| hex.len() == 16 && hex.bytes().all(|b| b.is_ascii_hexdigit()))
            .and_then(GroupId::from_hex_string)
            .filter(|gid| gid.value() != 0)
            .ok_or_else(|| Self::invalid("The option gid takes 16 hexadecimal digits"))?;
        let hex = gid.to_hex_string();
        if self.group_man.find_group(gid).is_some()
            || self.group_man.find_stopped_result(&hex).is_some()
        {
            return Err(Self::execution(format!("GID {hex} is already used")));
        }
        Ok(Some(gid))
    }

    pub(super) async fn add_uri(
        &self,
        mut uris: Vec<String>,
        mut options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
        detailed: bool,
    ) -> Result<BackendResult, BackendError> {
        // Pathweft: the download that this one replaces. What it carried goes on
        // with it (#885). A failed torrent also gives its retained metadata and
        // web seeds; the magnet URI (carrying any web seeds) is the fallback only
        // when no metadata is available (#824).
        let reuse_from = options
            .remove("pathweft-reuse-metadata")
            .and_then(|v| v.as_str().map(str::to_string));
        let chosen = self.chosen_gid(options.remove("gid"))?;
        let stages = Self::given_stages(options.remove("pathweft-stages"))?;
        #[cfg(feature = "bittorrent")]
        if reuse_from.is_none() {
            Self::choose_as_the_link(&uris, &mut options);
        }
        let (download_options, snapshot) = self.merged_task_options(options).await?;
        let gid = chosen.unwrap_or_else(|| self.group_man.next_available_gid());
        let ended = reuse_from
            .as_deref()
            .and_then(|old_gid| self.group_man.find_stopped_result(old_gid));
        #[cfg(feature = "bittorrent")]
        {
            let (reused_meta, extra_web_seeds) = ended
                .as_ref()
                .map(|result| {
                    let bytes = result.bt_metadata_bytes().map(|b| b.to_vec());
                    let seeds = result.web_seeds().to_vec();
                    (bytes, seeds)
                })
                .unwrap_or((None, Vec::new()));
            let magnet_at = uris
                .iter()
                .position(|uri| uri.trim().to_ascii_lowercase().starts_with("magnet:?"));
            if let Some(at) = magnet_at {
                uris[at] = uris[at].trim().to_string();
                if reused_meta.is_none() && !extra_web_seeds.is_empty() {
                    uris[at] = aria2_core::request::request_group::DownloadResult::append_web_seeds_to_magnet(
                        &uris[at],
                        &extra_web_seeds,
                    );
                }
            }
            let magnet = magnet_at.and_then(|at| {
                aria2_protocol::bittorrent::magnet::MagnetLink::parse(&uris[at]).ok()
            });
            if magnet.is_some() || reused_meta.is_some() {
                let mut incoming = Self::incoming(
                    &download_options,
                    magnet,
                    reused_meta.as_deref(),
                    &extra_web_seeds,
                )?;
                incoming.replaces = reuse_from.is_some();
                incoming.keeps_id = chosen.is_some();
                incoming.is_private |= uris
                    .iter()
                    .any(|uri| aria2_protocol::bittorrent::magnet::is_marked_private(uri));
                let group = Self::prepare_group(
                    gid,
                    uris,
                    download_options,
                    snapshot,
                    reused_meta,
                    &extra_web_seeds,
                    ended.as_ref(),
                )?;
                return self.add_or_join(group, incoming, position, detailed);
            }
        }
        let gid_hex = self.add_group(
            gid,
            uris,
            download_options,
            snapshot,
            None,
            &[],
            ended.as_ref(),
            &stages,
        )?;
        if let Some(position) = position {
            self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
        }
        let response = if detailed {
            BackendResponse::PathweftAdd(PathweftAddResult {
                gid: gid_hex.clone(),
                joined: false,
                added: None,
                present: None,
                replaced: None,
            })
        } else {
            BackendResponse::Gid(gid_hex.clone())
        };
        Ok(BackendResult::with_events(
            response,
            vec![BackendEvent::DownloadStart(gid_hex)],
        ))
    }

    /// Pathweft (#885): the parts that `pathweftStages` told of the download that this one goes on for.
    fn given_stages(given: Option<serde_json::Value>) -> Result<Vec<String>, BackendError> {
        given.map_or_else(|| Ok(Vec::new()), serde_json::from_value).map_err(|_| {
            Self::invalid("The option pathweft-stages takes a list of paths")
        })
    }

    /// Pathweft #733: a magnet that names its files (`so=`, BEP 53) starts with these and waits for no choice. One that is given beside the link wins.
    #[cfg(feature = "bittorrent")]
    fn choose_as_the_link(uris: &[String], options: &mut HashMap<String, serde_json::Value>) {
        let given = options.get("select-file").is_some_and(|v| v.as_str() != Some(""));
        let files = uris
            .iter()
            .find_map(|uri| aria2_protocol::bittorrent::magnet::files_in_link(uri));
        if let Some(files) = files.filter(|_| !given) {
            let list: Vec<String> = files
                .chunk_by(|a, b| a + 1 == *b)
                .map(|run| match run {
                    [one] => one.to_string(),
                    _ => format!("{}-{}", run[0], run[run.len() - 1]),
                })
                .collect();
            options.insert("select-file".to_string(), list.join(",").into());
            options.insert("pause-metadata".to_string(), "false".into());
        }
    }

    /// Pathweft DL-24: whether the caller wants this torrent or link list to wait for a choice of files. It speaks of this one
    /// add only, so it is taken out here, as `gid` is; the session keeps the hold itself.
    #[cfg(any(feature = "bittorrent", feature = "metalink"))]
    fn waits_for_choice(
        options: &mut HashMap<String, serde_json::Value>,
    ) -> Result<bool, BackendError> {
        match options.remove("pathweft-choose") {
            None => Ok(false),
            Some(value) => value
                .as_bool()
                .or_else(|| value.as_str().and_then(|text| text.parse().ok()))
                .ok_or_else(|| Self::invalid("The option pathweft-choose takes true or false")),
        }
    }

    /// Pathweft DL-24: the files of a torrent or a link list that is added as a file are known, so `pause-metadata`, which is
    /// for magnets and for links to such files, does not count here. Only the caller can make it wait.
    #[cfg(any(feature = "bittorrent", feature = "metalink"))]
    fn set_choice(
        waits: bool,
        options: &mut DownloadOptions,
        snapshot: &mut HashMap<String, serde_json::Value>,
    ) {
        options.pause_metadata = waits;
        snapshot.insert("pause-metadata".to_string(), waits.to_string().into());
        if waits {
            options.pause = true;
            snapshot.insert("pause".to_string(), "true".into());
        }
    }

    pub(super) async fn add_torrent(
        &self,
        data: Vec<u8>,
        additional_uris: Vec<String>,
        #[allow(unused_mut)] mut options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
        detailed: bool,
    ) -> Result<BackendResult, BackendError> {
        #[cfg(not(feature = "bittorrent"))]
        {
            let _ = (data, additional_uris, options, position, detailed);
            return Err(BackendError::Unsupported(
                "BitTorrent is not enabled".into(),
            ));
        }

        #[cfg(feature = "bittorrent")]
        {
            Self::validate_torrent_data(&data)?;
            let waits = Self::waits_for_choice(&mut options)?;
            let (mut download_options, mut snapshot) = self.merged_task_options(options).await?;
            Self::set_choice(waits, &mut download_options, &mut snapshot);
            let gid = self.group_man.next_available_gid();
            let uris = vec![format!("bt://{}", gid.to_hex_string())];
            let incoming = Self::incoming(&download_options, None, Some(&data), &additional_uris)?;
            let group = Self::prepare_group(
                gid,
                uris,
                download_options,
                snapshot,
                Some(data),
                &additional_uris,
                None,
            )?;
            self.add_or_join(group, incoming, position, detailed)
        }
    }

    pub(super) async fn add_metalink(
        &self,
        data: Vec<u8>,
        #[allow(unused_mut)] mut options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
    ) -> Result<BackendResult, BackendError> {
        #[cfg(not(feature = "metalink"))]
        {
            let _ = (data, options, position);
            Err(BackendError::Unsupported("Metalink is not enabled".into()))
        }

        #[cfg(feature = "metalink")]
        {
            let waits = Self::waits_for_choice(&mut options)?;
            let (mut download_options, mut snapshot) = self.merged_task_options(options).await?;
            Self::set_choice(waits, &mut download_options, &mut snapshot);
            // The name of the list, not of its files. In its place each web file has its own.
            let named = snapshot.remove("out").is_some();
            let converter =
                aria2_core::engine::metalink::to_request_group::MetalinkToRequestGroup::new();
            let mut gids = std::iter::from_fn(|| Some(self.group_man.next_available_gid()));
            let expansion = converter
                .create_groups_from_bytes(&data, &download_options, &mut gids)
                .map_err(|error| Self::invalid(error.to_string()))?;
            let mut response_gids = Vec::new();
            let mut start_gids = Vec::new();
            for group in expansion.resource_groups {
                let gid = group.recover().gid();
                {
                    let mut group = group.recover_mut();
                    let mut own = snapshot.clone();
                    if let Some(name) = group.output_name().filter(|_| named) {
                        own.insert("out".into(), name.into());
                    }
                    group.set_option_snapshot(own);
                }
                let wake_group = Arc::clone(&group);
                self.group_man.add_group_arc(group);
                self.send(EngineCommand::AddDownload { group: wake_group })?;
                let gid = gid.to_hex_string();
                response_gids.push(gid.clone());
                start_gids.push(gid);
            }

            #[cfg(all(feature = "metalink", feature = "bittorrent"))]
            {
                // Pathweft #733: these are the numbers of the list, not of its torrents.
                snapshot.remove("select-file");
                for graph in expansion.torrent_graphs {
                    let metadata_gid = graph.metadata.recover().gid();
                    let payload_gid = graph.payload.recover().gid();
                    graph
                        .metadata
                        .recover_mut()
                        .set_option_snapshot(snapshot.clone());
                    graph
                        .payload
                        .recover_mut()
                        .set_option_snapshot(snapshot.clone());
                    let metadata_group = Arc::clone(&graph.metadata);
                    let payload_group = Arc::clone(&graph.payload);
                    self.group_man
                        .add_metalink_graph(graph)
                        .map_err(|error| Self::execution(error.to_string()))?;
                    // The manager insertion above makes the groups visible to
                    // RPC reads immediately. These idempotent commands wake a
                    // running engine so it promotes the newly inserted queue.
                    self.send(EngineCommand::AddDownload {
                        group: metadata_group,
                    })?;
                    self.send(EngineCommand::AddDownload {
                        group: payload_group,
                    })?;
                    let metadata_gid = metadata_gid.to_hex_string();
                    let payload_gid = payload_gid.to_hex_string();
                    response_gids.extend([metadata_gid.clone(), payload_gid.clone()]);
                    start_gids.extend([metadata_gid, payload_gid]);
                }
            }

            if let Some(position) = position {
                // C++ inserts the complete Metalink result vector at one
                // queue position. Groups are already appended in response
                // order above, so moving them in reverse order to the same
                // position keeps that order intact.
                for gid in response_gids.iter().rev() {
                    self.change_position(gid, position as i32, PositionMode::SetFromStart)?;
                }
            }
            Ok(BackendResult::with_events(
                BackendResponse::Gids(response_gids),
                start_gids
                    .into_iter()
                    .map(BackendEvent::DownloadStart)
                    .collect(),
            ))
        }
    }
}
