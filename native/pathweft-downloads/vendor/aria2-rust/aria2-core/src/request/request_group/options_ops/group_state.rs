use std::collections::HashMap;
use std::sync::Arc;

use crate::util::rwlock_ext::RwLockRecover;

/// The options that look for peers without the torrent's own trackers.
const NOT_IF_PRIVATE: [&str; 4] = [
    "enable-dht",
    "enable-dht6",
    "enable-peer-exchange",
    "bt-enable-lpd",
];

impl super::super::RequestGroup {
    pub(crate) fn bt_peer_exchange_enabled(&self) -> Arc<std::sync::atomic::AtomicBool> {
        Arc::clone(&self.bt_peer_exchange_enabled)
    }

    // ── Basic Accessors ─────────────────────────────────────────────────

    /// Resolve the effective minimum range split size from the task snapshot,
    /// falling back to the typed execution option when no snapshot exists.
    pub(crate) fn effective_min_split_size(&self) -> u64 {
        self.effective_option_snapshot()
            .and_then(|options| options.get("min-split-size").cloned())
            .and_then(|value| super::super::options::option_value_to_string(&value))
            .and_then(|value| crate::config::OptionValue::parse_size_str_checked(&value).ok())
            .filter(|value| *value > 0)
            .or_else(|| self.options.min_split_size.filter(|value| *value > 0))
            .unwrap_or(crate::constants::DEFAULT_MIN_SPLIT_SIZE)
    }

    /// Return the group ID.
    pub fn gid(&self) -> super::super::GroupId {
        self.gid
    }

    /// Return the initial URI list.
    ///
    /// Note: This returns the *initial* URIs provided when the group was
    /// created. For the current remaining/spent URI state, use
    /// `get_remaining_uris()` / `get_spent_uris()` which delegate to
    /// `FileEntry` via `DownloadContext`.
    pub fn uris(&self) -> &[Box<str>] {
        &self.uris
    }

    /// Replace the initial URI set before a download context is attached.
    ///
    /// Dependency fallbacks use this to remove the synthetic `bt://` dispatch
    /// URI after torrent metadata failed and continue with direct mirrors.
    pub fn replace_uris(&mut self, uris: Vec<String>) {
        self.uris = uris.into_iter().map(String::into_boxed_str).collect();
    }

    /// Set a per-group output filename, used by Metalink entries.
    pub fn set_output_name(&self, name: impl Into<String>) {
        *self.output_name.recover_mut() = Some(name.into());
    }

    /// Return the per-group output filename, if configured.
    pub fn output_name(&self) -> Option<String> {
        self.output_name.recover().clone()
    }

    /// Record the effective path selected for the current download attempt.
    pub fn set_resolved_output_path(&self, path: impl Into<String>) {
        *self.resolved_output_path.recover_mut() = Some(path.into());
    }

    /// Return the path that the download writer currently uses.
    pub fn resolved_output_path(&self) -> Option<String> {
        self.resolved_output_path.recover().clone()
    }

    /// Pathweft DL-38: the file this download has claimed, kept with its options
    /// in the saved session, or that it has none (any more).
    pub fn set_own_output(&mut self, path: Option<&std::path::Path>) {
        let path = path.map(|path| path.to_string_lossy().into_owned());
        if self.options.pathweft_output == path {
            return;
        }
        if let Some(snapshot) = &mut self.option_snapshot {
            match &path {
                Some(path) => snapshot.insert("pathweft-output".into(), path.clone().into()),
                None => snapshot.remove("pathweft-output"),
            };
        }
        Arc::make_mut(&mut self.options).pathweft_output = path;
    }

    /// Return a reference to the download options.
    pub fn options(&self) -> &super::super::DownloadOptions {
        &self.options
    }

    /// Cheap clone of the options `Arc` — O(1) refcount bump instead of
    /// deep-cloning all `Vec<String>` fields.
    pub fn options_arc(&self) -> Arc<super::super::DownloadOptions> {
        Arc::clone(&self.options)
    }

    /// Record the canonical option values that created this task.
    ///
    /// Callers set this while the group is constructed or restored. It is
    /// intentionally separate from runtime overrides so a later global option
    /// change cannot alter the observable task state. Typed fields are
    /// synchronized here; options without a typed field remain in the raw
    /// snapshot for protocol and session consumers.
    pub fn set_option_snapshot(&mut self, options: HashMap<String, serde_json::Value>) {
        let snapshot = crate::config::project_initial_options(options);
        let typed_options = Arc::make_mut(&mut self.options);
        for (key, value) in &snapshot {
            let _ = super::runtime_update::apply_runtime_option_value(typed_options, key, value);
        }
        self.bt_max_peers_limit.store(
            typed_options.bt_max_peers,
            std::sync::atomic::Ordering::Release,
        );
        self.bt_peer_exchange_enabled.store(
            typed_options.enable_peer_exchange,
            std::sync::atomic::Ordering::Release,
        );
        self.option_snapshot = Some(snapshot);
    }

    /// Pathweft (#841): whether the torrent's description, or the magnet made of it, says that it is private.
    pub fn is_private_torrent(&self) -> bool {
        self.get_download_context().is_some_and(|context| {
            context
                .get_attribute(crate::download::ContextAttributeType::BitTorrent)
                .and_then(|value| value.downcast_ref::<crate::download::TorrentAttribute>())
                .is_some_and(|torrent| torrent.private_torrent)
        }) || self
            .uris
            .iter()
            .any(|uri| aria2_protocol::bittorrent::magnet::is_marked_private(uri))
    }

    /// Return the creation snapshot with only already-applied runtime changes
    /// overlaid. Pending changes remain absent until a restart applies them.
    /// Pathweft (#841): what a private torrent does not do is off in it, so it stays off where its description is lost.
    pub fn effective_option_snapshot(&self) -> Option<HashMap<String, serde_json::Value>> {
        let mut options = self.option_snapshot.clone()?;
        options.extend(self.runtime_options());
        if self.is_private_torrent() {
            options.extend(NOT_IF_PRIVATE.map(|name| (name.to_string(), "false".into())));
        }
        Some(crate::config::project_initial_options(options))
    }

    /// Pathweft DL-26: what a saved session holds, typed and as given: a restored
    /// download has nothing to wait for, so the options that wait for this
    /// one's next start are in.
    pub fn options_to_save(
        &self,
    ) -> (
        super::super::DownloadOptions,
        Option<HashMap<String, serde_json::Value>>,
    ) {
        let mut options = self.options().clone();
        let pending = self.pending_options();
        for (key, value) in &pending {
            let _ = super::runtime_update::apply_runtime_option_value(&mut options, key, value);
        }
        if self.is_private_torrent() {
            options.enable_dht = false;
            options.enable_dht6 = false;
            options.enable_peer_exchange = false;
            options.bt_enable_lpd = false;
        }
        let snapshot = self.effective_option_snapshot().map(|mut snapshot| {
            snapshot.extend(pending);
            crate::config::project_initial_options(snapshot)
        });
        (options, snapshot)
    }
}
