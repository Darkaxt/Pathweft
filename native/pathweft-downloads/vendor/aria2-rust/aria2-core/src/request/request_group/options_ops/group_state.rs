use std::collections::HashMap;
use std::sync::Arc;

use crate::util::rwlock_ext::RwLockRecover;

/// The options that look for peers without the torrent's own trackers.
const NOT_IF_PRIVATE: [&str; 5] = [
    "enable-dht",
    "enable-dht6",
    "enable-peer-exchange",
    "bt-enable-lpd",
    "enable-public-trackers",
];

fn look_nowhere_else(options: &mut super::super::DownloadOptions) {
    options.enable_dht = false;
    options.enable_dht6 = false;
    options.enable_peer_exchange = false;
    options.bt_enable_lpd = false;
    options.enable_public_trackers = false;
    options.bt_tracker = None;
}

/// These are about the file that described a followed torrent; the torrent does not use what it got of them.
const NOT_OF_A_TORRENT: [&str; 3] = ["out", "checksum", "follow-torrent"];

/// Pathweft (#858): the settings of a download that has no list of them, as one that the engine made of a torrent or a
/// link list: `global` with its `own` in the form of the session. What differs from `global` is told, and what it has at
/// the default while `global` does not.
pub(in super::super) fn told_without_snapshot(
    mut global: HashMap<String, serde_json::Value>,
    own: &HashMap<String, String>,
    torrent: bool,
) -> HashMap<String, serde_json::Value> {
    let texts = global
        .iter()
        .filter_map(|(name, value)| {
            Some((name.clone(), super::super::options::option_value_to_string(value)?))
        })
        .collect();
    let of_global = crate::session::session_entry::download_options_to_map(
        &super::super::DownloadOptions::from_option_strings(&texts),
    );
    global.retain(|name, _| !name.starts_with("pathweft-"));
    let registry = crate::config::OptionRegistry::new();
    let names = own.keys().chain(of_global.keys().filter(|name| !own.contains_key(*name)));
    for name in names {
        let Some(definition) = registry.get(name).filter(|_| !name.starts_with("pathweft-")) else {
            continue;
        };
        if of_global.get(name) == own.get(name)
            || (torrent && NOT_OF_A_TORRENT.contains(&name.as_str()))
        {
            continue;
        }
        let value =
            own.get(name).cloned().unwrap_or_else(|| definition.default_value().to_string());
        if value.is_empty() {
            global.remove(name);
        } else {
            global.insert(name.clone(), value.into());
        }
    }
    global
}

impl super::super::RequestGroup {
    /// Pathweft (#858): its effective settings for who asks. `global` counts only where it has no list of its own.
    pub fn told_options(
        &self,
        global: HashMap<String, serde_json::Value>,
    ) -> HashMap<String, serde_json::Value> {
        // Pathweft DL-26: what it starts again with counts already.
        let mut options = self.effective_option_snapshot().unwrap_or_else(|| {
            let own = crate::session::session_entry::download_options_to_map(&self.options_to_save().0);
            let mut options = told_without_snapshot(global, &own, self.is_torrent());
            options.extend(self.runtime_options());
            options
        });
        options.extend(self.pending_options());
        self.tell_own_trackers_only(&mut options);
        self.carried().tell_list_name(&mut options);
        options
    }

    pub(in crate::request::request_group) fn is_torrent(&self) -> bool {
        self.info_hash_hex().or_else(|| self.get_bt_info_hash_hex()).is_some()
    }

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
        if uris
            .iter()
            .any(|uri| aria2_protocol::bittorrent::magnet::is_marked_private(uri))
        {
            self.note_private();
        }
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
        self.keep_to_own_trackers();
    }

    /// Pathweft (#852): a private torrent asks its own trackers only. This is the one place that sees to it: everything
    /// that looks for peers reads these options. The two torrent commands call it before they look anywhere, and so does
    /// whatever changes the options later.
    pub(crate) fn keep_to_own_trackers(&mut self) {
        if self.is_private_torrent() {
            look_nowhere_else(Arc::make_mut(&mut self.options));
            self.bt_peer_exchange_enabled
                .store(false, std::sync::atomic::Ordering::Release);
        }
    }

    /// The same for options that are told or saved.
    pub fn off_if_private(options: &mut HashMap<String, serde_json::Value>) {
        options.extend(NOT_IF_PRIVATE.map(|name| (name.to_string(), "false".into())));
        options.remove("bt-tracker");
    }

    /// The same for options that are told or saved.
    pub fn tell_own_trackers_only(&self, options: &mut HashMap<String, serde_json::Value>) {
        if self.is_private_torrent() {
            Self::off_if_private(options);
        }
    }

    /// Pathweft (#841): whether the torrent is known to be private.
    pub fn is_private_torrent(&self) -> bool {
        self.known_private
            .load(std::sync::atomic::Ordering::Acquire)
    }

    /// Pathweft (#854): called where that is learned: from the mark in its magnet, from its description when that arrives,
    /// and from a saved session, whose description may not be readable. From then on it stays known.
    pub fn note_private(&self) {
        self.known_private
            .store(true, std::sync::atomic::Ordering::Release);
    }

    /// Return the creation snapshot with only already-applied runtime changes
    /// overlaid. Pending changes remain absent until a restart applies them.
    /// Pathweft (#841): what a private torrent does not do is off in it, so it stays off where its description is lost.
    pub fn effective_option_snapshot(&self) -> Option<HashMap<String, serde_json::Value>> {
        let mut options = self.option_snapshot.clone()?;
        options.extend(self.runtime_options());
        self.tell_own_trackers_only(&mut options);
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
            look_nowhere_else(&mut options);
        }
        let snapshot = self.effective_option_snapshot().map(|mut snapshot| {
            snapshot.extend(pending);
            self.tell_own_trackers_only(&mut snapshot);
            crate::config::project_initial_options(snapshot)
        });
        (options, snapshot)
    }
}

#[cfg(all(test, feature = "bittorrent"))]
mod tests {
    use super::super::super::{DownloadOptions, GroupId, RequestGroup};
    use crate::engine::bittorrent::magnet::download_command::MagnetDownloadCommand;
    use std::sync::{Arc, RwLock};

    /// What it may look with, now and with its next start.
    fn looks(group: &RequestGroup) -> [bool; 6] {
        let options = group.options();
        [
            options.enable_dht,
            options.enable_dht6,
            options.enable_peer_exchange,
            options.bt_enable_lpd,
            options.enable_public_trackers,
            group
                .bt_peer_exchange_enabled
                .load(std::sync::atomic::Ordering::Acquire),
        ]
    }

    #[test]
    fn a_private_torrent_cannot_be_told_to_look_elsewhere() {
        for (mark, public) in [("&x.private=1", false), ("", true)] {
            let magnet = format!("magnet:?xt=urn:btih:{}{mark}", "ab".repeat(20));
            let options = DownloadOptions {
                enable_dht: true,
                enable_dht6: true,
                enable_peer_exchange: true,
                bt_enable_lpd: true,
                enable_public_trackers: true,
                ..DownloadOptions::default()
            };
            let group = RequestGroup::new(GroupId::new(9), vec![magnet], options);
            let group = Arc::new(RwLock::new(group));
            let _command = MagnetDownloadCommand::new_with_group(Arc::clone(&group), None).unwrap();
            let mut group = group.write().unwrap();
            assert_eq!(looks(&group), [public; 6], "started");

            let on = super::NOT_IF_PRIVATE.map(|name| (name.to_string(), "true".into()));
            group.set_option_snapshot(on.clone().into());
            assert_eq!(looks(&group), [public; 6], "restored");
            for (name, value) in on.clone() {
                group.try_update_option(&name, value).unwrap();
            }
            assert_eq!(looks(&group), [public; 6], "changed");
            let more = ("bt-tracker", "http://127.0.0.1/more");
            group.try_update_option(more.0, more.1.into()).unwrap();
            assert_eq!(group.options().bt_tracker.is_some(), public);
            group.set_pending_options(on.into());
            group.set_pending_options([(more.0.to_string(), more.1.into())].into());
            let (typed, told) = group.options_to_save();
            let told = told.unwrap();
            assert_eq!(
                (typed.bt_tracker.is_some(), told.contains_key(more.0)),
                (public, public)
            );
            // Public trackers are saved with the typed options only.
            assert_eq!(typed.enable_public_trackers, public);
            for name in &super::NOT_IF_PRIVATE[..4] {
                assert_eq!(told[*name].to_string().contains("true"), public, "{name}");
            }
            group.apply_pending_options();
            assert_eq!(looks(&group), [public; 6], "started again");
            assert_eq!(
                group.options().bt_tracker.is_some(),
                public,
                "started again"
            );
        }
    }
}
