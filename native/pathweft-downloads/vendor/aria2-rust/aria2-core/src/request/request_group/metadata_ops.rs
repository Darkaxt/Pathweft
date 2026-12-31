//! Metadata provenance accessors for RequestGroup.

use super::{MetadataInfo, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

#[cfg(all(test, feature = "bittorrent"))]
thread_local! {
    /// How often a description was parsed here only for what a group learns from it.
    static PARSED: std::cell::Cell<usize> = const { std::cell::Cell::new(0) };
}

impl RequestGroup {
    /// Mark this group as an in-memory source download.
    ///
    /// This flag is both the pre-download request and the post-download state,
    /// matching C++ `RequestGroup::markInMemoryDownload()`. It is intentionally
    /// independent of whether the bytes are BitTorrent or Metalink data.
    pub fn mark_in_memory_download(&self) {
        self.in_memory_download
            .store(true, std::sync::atomic::Ordering::Release);
    }

    /// Return whether the source download is memory-backed.
    pub fn is_in_memory_download(&self) -> bool {
        self.in_memory_download
            .load(std::sync::atomic::Ordering::Acquire)
    }

    /// Store the completed source bytes for a post-download handler.
    pub fn set_in_memory_data(&self, data: impl Into<std::sync::Arc<Vec<u8>>>) {
        self.mark_in_memory_download();
        *self.in_memory_data.recover_mut() = Some(data.into());
    }

    /// Return the completed in-memory source bytes, shared.
    pub fn in_memory_data(&self) -> Option<std::sync::Arc<Vec<u8>>> {
        self.in_memory_data.recover().clone()
    }

    /// Record the response Content-Type used by post-download criteria.
    pub fn set_content_type(&self, content_type: impl Into<String>) {
        *self.content_type.recover_mut() = Some(content_type.into());
    }

    /// Return the response Content-Type, if one was observed.
    pub fn content_type(&self) -> Option<String> {
        self.content_type.recover().clone()
    }

    /// Pathweft DL-24: whether the description of its torrent is here.
    pub fn knows_torrent(&self) -> bool {
        #[cfg(feature = "bittorrent")]
        return self.bt_metadata_data.recover().is_some();
        #[cfg(not(feature = "bittorrent"))]
        return false;
    }

    #[cfg(feature = "bittorrent")]
    pub fn set_bt_metadata_data(
        &self,
        data: impl Into<crate::session::bt_metadata_store::BtMetadata>,
    ) {
        let data = data.into();
        self.learn_from(data.as_slice());
        self.keep_bt_metadata(data);
    }

    /// For who has parsed `data` already: `torrent` is what is in it.
    #[cfg(feature = "bittorrent")]
    pub fn set_parsed_bt_metadata(
        &self,
        data: impl Into<crate::session::bt_metadata_store::BtMetadata>,
        torrent: &aria2_protocol::bittorrent::torrent::parser::TorrentMeta,
    ) {
        self.learn(torrent);
        self.keep_bt_metadata(data.into());
    }

    #[cfg(feature = "bittorrent")]
    fn keep_bt_metadata(&self, data: crate::session::bt_metadata_store::BtMetadata) {
        *self.bt_metadata_data.recover_mut() = Some(data);
        *self.saved_bt_metadata.recover_mut() = None;
    }

    #[cfg(feature = "bittorrent")]
    pub fn set_saved_bt_metadata(&self, saved: crate::session::bt_metadata_store::SavedBtMetadata) {
        if let crate::session::bt_metadata_store::SavedBtMetadata::Here(data) = &saved {
            self.learn_from(data.as_slice());
        }
        *self.saved_bt_metadata.recover_mut() = Some(saved);
    }

    /// Pathweft (#854, #863, #865): the files of a description may be listed much later, or never. A damaged one says nothing.
    #[cfg(feature = "bittorrent")]
    fn learn_from(&self, description: &[u8]) {
        #[cfg(test)]
        PARSED.with(|parsed| parsed.set(parsed.get() + 1));
        use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
        *self.described_name.recover_mut() = None;
        if let Ok(torrent) = TorrentMeta::parse(description) {
            self.learn(&torrent);
        }
    }

    #[cfg(feature = "bittorrent")]
    fn learn(&self, torrent: &aria2_protocol::bittorrent::torrent::parser::TorrentMeta) {
        use crate::engine::bittorrent::download::command::normalized_announce_list;
        if torrent.is_private() {
            self.note_private();
        }
        self.merge_bt_info_hash_keys(
            &crate::request::request_group_man::info_hash_index::info_hashes_from_meta(torrent),
        );
        self.bt_info_hash_hex
            .recover_mut()
            .get_or_insert_with(|| torrent.info_hash.as_hex().to_ascii_lowercase());
        self.note_web_seeds(&torrent.web_seeds);
        *self.described_trackers.recover_mut() =
            normalized_announce_list(&torrent.announce_list, &torrent.announce);
        *self.described_name.recover_mut() =
            Some(torrent.info.name.clone()).filter(|name| !name.is_empty());
    }

    /// Pathweft (#865): the torrent's own display name learned once from its description, without re-parsing on poll.
    #[cfg(feature = "bittorrent")]
    pub fn described_name(&self) -> Option<String> {
        self.described_name.recover().clone()
    }

    /// Pathweft (#863): the torrent's own trackers by tier: those of its description, else those of the magnet it was added
    /// with. Neither the trackers of the settings nor its other addresses are among them.
    #[cfg(feature = "bittorrent")]
    pub fn own_trackers(&self) -> Vec<Vec<String>> {
        let listed = self.get_download_context().and_then(|context| {
            context
                .get_attribute(crate::download::ContextAttributeType::BitTorrent)
                .and_then(|value| value.downcast_ref::<crate::download::TorrentAttribute>())
                .map(|torrent| torrent.announce_list.clone())
        });
        let described = listed.filter(|tiers| !tiers.is_empty()).unwrap_or_else(|| {
            let described = self.described_trackers.recover();
            described.clone()
        });
        if !described.is_empty() {
            return described;
        }
        self.uris
            .iter()
            .filter_map(|uri| aria2_protocol::bittorrent::magnet::MagnetLink::parse(uri).ok())
            .flat_map(|magnet| magnet.trackers)
            .map(|tracker| vec![tracker])
            .collect()
    }

    /// Session and reference of a description whose file could not be read at the start.
    #[cfg(feature = "bittorrent")]
    pub fn unread_bt_metadata(&self) -> Option<(std::path::PathBuf, String)> {
        use crate::session::bt_metadata_store::SavedBtMetadata;
        match self.saved_bt_metadata.recover().as_ref()? {
            SavedBtMetadata::NotRead {
                sha256,
                session_path,
            } => Some((session_path.clone(), sha256.clone())),
            SavedBtMetadata::Here(_) => None,
        }
    }

    /// What a save keeps of its description.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn bt_metadata_to_save(
        &self,
    ) -> Option<crate::session::bt_metadata_store::SavedBtMetadata> {
        use crate::session::bt_metadata_store::SavedBtMetadata;
        self.bt_metadata_data()
            .map(SavedBtMetadata::Here)
            .or_else(|| self.saved_bt_metadata.recover().clone())
    }

    #[cfg(feature = "bittorrent")]
    pub fn bt_metadata_data(&self) -> Option<crate::session::bt_metadata_store::BtMetadata> {
        self.bt_metadata_data.recover().clone()
    }

    /// Snapshot the durable parts of a BitTorrent dependency for session
    /// serializers. Keeping this behind the RequestGroup seam avoids making
    /// persistence code depend on the dependency's private storage layout.
    #[cfg(feature = "bittorrent")]
    pub fn bt_dependency_descriptor(
        &self,
    ) -> Option<(bool, Vec<String>, Vec<super::BtFileMapping>)> {
        let dependency = self.dependency.recover();
        let dependency = dependency.as_ref()?;
        let dependency = dependency.as_any().downcast_ref::<super::BtDependency>()?;
        Some((
            dependency.uses_memory_source(),
            dependency.fallback_uris().to_vec(),
            dependency.file_mappings().to_vec(),
        ))
    }

    /// Pathweft #733: the choice of a link list's torrent is in the numbers of the torrent.
    #[cfg(feature = "bittorrent")]
    pub fn bt_choice_in_torrent(&self) -> bool {
        let dependency = self.dependency.recover();
        dependency
            .as_ref()
            .and_then(|d| d.as_any().downcast_ref::<super::BtDependency>())
            .is_some_and(super::BtDependency::is_chosen_in_torrent)
    }

    /// Attach metadata provenance to this group.
    pub fn set_metadata_info(&self, info: MetadataInfo) {
        *self.metadata_info.recover_mut() = Some(info);
    }

    /// Return a snapshot of metadata provenance, if present.
    pub fn metadata_info(&self) -> Option<MetadataInfo> {
        self.metadata_info.recover().clone()
    }

    #[cfg(feature = "metalink")]
    pub fn set_metalink_source(&self, data: Vec<u8>, file_index: usize) {
        *self.metalink_data.recover_mut() = Some(data);
        *self.metalink_file_index.recover_mut() = Some(file_index);
    }

    #[cfg(feature = "metalink")]
    pub fn set_metalink_base_uri(&self, base_uri: Option<&str>) {
        *self.metalink_base_uri.recover_mut() = base_uri.map(str::to_owned);
    }

    #[cfg(feature = "metalink")]
    pub fn metalink_source(&self) -> Option<(Vec<u8>, usize)> {
        Some((
            self.metalink_data.recover().clone()?,
            (*self.metalink_file_index.recover())?,
        ))
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn has_metalink_source(&self) -> bool {
        self.metalink_data.recover().is_some() && self.metalink_file_index.recover().is_some()
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn set_parsed_metalink_file(
        &self,
        file: std::sync::Arc<aria2_protocol::metalink::parser::MetalinkFile>,
    ) {
        *self.parsed_metalink_file.recover_mut() = Some(file);
    }

    #[cfg(feature = "metalink")]
    pub(crate) fn take_parsed_metalink_file(
        &self,
    ) -> Option<std::sync::Arc<aria2_protocol::metalink::parser::MetalinkFile>> {
        self.parsed_metalink_file.recover_mut().take()
    }

    #[cfg(feature = "metalink")]
    pub fn metalink_base_uri(&self) -> Option<String> {
        self.metalink_base_uri.recover().clone()
    }
}

#[cfg(test)]
mod tests {
    use super::RequestGroup;
    #[cfg(feature = "bittorrent")]
    use crate::engine::{
        bittorrent::torrent::post_download_handler::BtTorrentPostDownloadHandler,
        post_download_handler::{CompletedDownloadInfo, PostDownloadHandler},
    };
    use crate::request::request_group::{DownloadOptions, GroupId};

    /// #867: who follows a torrent file has parsed it; a group that gets only the bytes parses them itself.
    #[cfg(feature = "bittorrent")]
    #[test]
    fn a_followed_description_is_parsed_once() {
        let parsed = || super::PARSED.with(std::cell::Cell::get);
        let torrent = format!(
            "d8:announce18:http://127.0.0.1/a4:infod6:lengthi5e4:name1:f12:piece lengthi16384e6:pieces20:{}7:privatei1eee",
            "h".repeat(20)
        );
        let info = CompletedDownloadInfo {
            content_type: None,
            file_path: None,
            options: DownloadOptions::default().into(),
            gid: GroupId::new(867),
            in_memory_download: true,
            in_memory_data: Some(torrent.clone().into_bytes().into()),
            base_uri: None,
        };
        let before = parsed();
        let children = BtTorrentPostDownloadHandler::new()
            .create_child_groups(&info)
            .unwrap();
        assert_eq!(parsed(), before);
        let followed = children[0].read().unwrap();
        let raw = RequestGroup::new(GroupId::new(868), Vec::new(), DownloadOptions::default());
        raw.set_bt_metadata_data(torrent.into_bytes());
        assert_eq!(parsed(), before + 1);
        for group in [&*followed, &raw] {
            assert!(group.is_private_torrent());
            assert_eq!(group.own_trackers(), [["http://127.0.0.1/a"]]);
        }
        // What is learned stays.
        let public =
            b"d8:announce18:http://127.0.0.1/a4:infod6:lengthi5e4:name1:f12:piece lengthi16384e6:pieces20:hhhhhhhhhhhhhhhhhhhhee";
        raw.set_bt_metadata_data(public.to_vec());
        assert!(raw.is_private_torrent());
    }

    #[test]
    fn in_memory_source_state_is_explicit_and_retrievable() {
        let group = RequestGroup::new(
            GroupId::new(7),
            vec!["https://example.test/a".into()],
            DownloadOptions::default(),
        );
        assert!(!group.is_in_memory_download());
        assert_eq!(group.in_memory_data(), None);

        group.set_content_type("application/x-bittorrent");
        group.set_in_memory_data(vec![1u8, 2, 3]);

        assert!(group.is_in_memory_download());
        assert_eq!(group.in_memory_data().as_deref(), Some(&vec![1, 2, 3]));
        assert_eq!(
            group.content_type().as_deref(),
            Some("application/x-bittorrent")
        );
    }
}
