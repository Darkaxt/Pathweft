use std::collections::HashMap;
use std::sync::Arc;

use aria2_core::engine::engine_command::EngineCommand;
use aria2_core::request::request_group::{DownloadOptions, GroupId};
use aria2_core::request::request_group_man::RequestGroupMan;
use aria2_core::util::rwlock_ext::RwLockRecover;
use aria2_rpc::{BackendError, BackendEvent, BackendResponse, BackendResult, PositionMode};

use super::CoreRpcBackend;

#[cfg(all(test, feature = "bittorrent"))]
#[path = "creation_tests.rs"]
mod tests;

#[cfg(feature = "bittorrent")]
fn percent_decode(input: &str) -> String {
    let bytes = input.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%'
            && i + 2 < bytes.len()
            && let Ok(hex) = std::str::from_utf8(&bytes[i + 1..i + 3])
            && let Ok(val) = u8::from_str_radix(hex, 16)
        {
            out.push(val);
            i += 3;
            continue;
        }
        out.push(if bytes[i] == b'+' { b' ' } else { bytes[i] });
        i += 1;
    }
    String::from_utf8(out).unwrap_or_else(|_| input.to_string())
}

impl CoreRpcBackend {
    pub(super) fn add_group(
        &self,
        gid: GroupId,
        uris: Vec<String>,
        options: DownloadOptions,
        option_snapshot: HashMap<String, serde_json::Value>,
        torrent_data: Option<Vec<u8>>,
        additional_web_seeds: &[String],
    ) -> Result<String, BackendError> {
        // Complete before it is in a list: from then on anybody can start it, and only one whose files are known waits for a choice.
        let group = RequestGroupMan::new_group(gid, uris, options)
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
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
        self.group_man
            .add_prepared_group(Arc::clone(&group))
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
        self.send(EngineCommand::AddDownload { group })?;
        Ok(gid.to_hex_string())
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
        uris: Vec<String>,
        mut options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
    ) -> Result<BackendResult, BackendError> {
        // Pathweft #824: when resuming a failed torrent, reuse its retained
        // metadata inside the engine so web seeds and file layout are kept;
        // fall back to the magnet URI only when no metadata is available.
        let reuse_from = options
            .remove("pathweft-reuse-metadata")
            .and_then(|v| v.as_str().map(str::to_string));
        let chosen = self.chosen_gid(options.remove("gid"))?;
        let (download_options, snapshot) = self.merged_task_options(options).await?;
        let gid = chosen.unwrap_or_else(|| self.group_man.next_available_gid());
        #[cfg(feature = "bittorrent")]
        let (reused_meta, extra_web_seeds) = reuse_from
            .as_deref()
            .and_then(|old_gid| self.group_man.find_stopped_result(old_gid))
            .and_then(|result| {
                let bytes = result.bt_metadata_bytes()?.to_vec();
                let mut seeds: Vec<String> = result
                    .files
                    .iter()
                    .flat_map(|f| f.uris.iter())
                    .map(|u| u.uri.clone())
                    .filter(|u| u.starts_with("http://") || u.starts_with("https://"))
                    .collect();
                for uri in &uris {
                    if let Some(query) = uri.strip_prefix("magnet:?").or_else(|| {
                        uri.starts_with("magnet:")
                            .then(|| uri.split_once('?').map(|(_, q)| q))
                            .flatten()
                    }) {
                        for pair in query.split('&') {
                            if let Some(raw) = pair.strip_prefix("ws=") {
                                let ws = percent_decode(raw);
                                if (ws.starts_with("http://") || ws.starts_with("https://"))
                                    && !seeds.contains(&ws)
                                {
                                    seeds.push(ws);
                                }
                            }
                        }
                    }
                }
                Some((bytes, seeds))
            })
            .map_or((None, Vec::new()), |(m, s)| (Some(m), s));
        #[cfg(not(feature = "bittorrent"))]
        let (reused_meta, extra_web_seeds): (Option<Vec<u8>>, Vec<String>) = (None, Vec::new());
        let gid_hex = self.add_group(
            gid,
            uris,
            download_options,
            snapshot,
            reused_meta,
            &extra_web_seeds,
        )?;
        if let Some(position) = position {
            self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
        }
        Ok(BackendResult::with_events(
            BackendResponse::Gid(gid_hex.clone()),
            vec![BackendEvent::DownloadStart(gid_hex)],
        ))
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
    ) -> Result<BackendResult, BackendError> {
        #[cfg(not(feature = "bittorrent"))]
        {
            let _ = (data, additional_uris, options, position);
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
            let gid_hex = self.add_group(
                gid,
                uris,
                download_options,
                snapshot,
                Some(data),
                &additional_uris,
            )?;
            if let Some(position) = position {
                self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
            }
            Ok(BackendResult::with_events(
                BackendResponse::Gid(gid_hex.clone()),
                vec![BackendEvent::DownloadStart(gid_hex)],
            ))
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
