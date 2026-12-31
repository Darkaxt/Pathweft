//! Active output path registry — prevents silent filename collisions between concurrent downloads.
//!
//! When multiple `DownloadCommand` instances target the same output directory with the same
//! inferred filename, the last writer would silently overwrite previous results. This module
//! provides a process-wide registry that detects such collisions and automatically appends
//! a `.N` suffix (aria2-compatible style) to produce unique filenames.

use std::collections::HashSet;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard};
use tracing::{debug, info, warn};

use crate::error::{Aria2Error, Result};
use crate::filesystem::control_file::ControlFile;
#[cfg(feature = "bittorrent")]
use crate::filesystem::own_files::OwnFiles;

const MAX_OUTPUT_FILENAME_BYTES: usize = 255;

/// Compatibility policy used when selecting a local output path.
///
/// This captures the pre-local-file decisions made by aria2's
/// `RequestGroup::adjustFilename` and `shouldCancelDownloadForSafety`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct OutputPathPolicy {
    /// Permit replacing an existing output file from scratch.
    pub allow_overwrite: bool,
    /// Select a numbered output when an existing file cannot be reused.
    pub auto_file_renaming: bool,
    /// Reuse an existing file without a control file when it is no larger
    /// than the known remote file.
    pub continue_download: bool,
    /// Existing data is eligible for a pre-download integrity check.
    pub check_integrity: bool,
    /// Known remote length, when the protocol has already provided it. Zero is
    /// the length of an empty file.
    pub total_length: Option<u64>,
    /// Pathweft DL-38: the output this download has claimed before.
    pub own_output: Option<PathBuf>,
    /// Pathweft DL-38: the download would empty what is there, not go on with it.
    pub from_start: bool,
}

impl Default for OutputPathPolicy {
    fn default() -> Self {
        Self {
            allow_overwrite: false,
            auto_file_renaming: true,
            continue_download: true,
            check_integrity: false,
            total_length: None,
            own_output: None,
            from_start: false,
        }
    }
}

/// Process-wide registry of output paths claimed by active downloads.
///
/// HTTP and Metalink resolve collisions to a distinct filename. BitTorrent
/// reserves its complete file set and rejects an overlap, matching aria2's
/// duplicate-download contract. All paths share the same set so the policies
/// remain effective across protocols.
pub struct ActiveOutputRegistry {
    inner: Arc<Mutex<HashSet<PathBuf>>>,
}

/// Exact output paths owned by one BitTorrent command. Dropping the command
/// releases the complete reservation, including on failed or cancelled runs.
#[cfg(feature = "bittorrent")]
#[must_use = "dropping the reservation releases its output paths"]
pub(crate) struct OutputPathReservation {
    inner: Arc<Mutex<HashSet<PathBuf>>>,
    /// Each with the number of its file.
    paths: Mutex<Vec<(usize, PathBuf)>>,
    /// Pathweft #971: the evidence that every writer at these places asks for.
    own: Option<Arc<OwnFiles>>,
}

#[cfg(feature = "bittorrent")]
impl OutputPathReservation {
    pub(crate) fn guarded_by(mut self, own: Arc<OwnFiles>) -> Self {
        self.own_paths().iter().for_each(|(_, path)| own.guard(path));
        self.own = Some(own);
        self
    }

    fn own_paths(&self) -> MutexGuard<'_, Vec<(usize, PathBuf)>> {
        self.paths.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    /// Pathweft #971: one more place for this file. False when another download has it, or another file of this one.
    pub(crate) fn take(&self, file: usize, path: &Path) -> bool {
        let mut own = self.own_paths();
        if own.iter().any(|(of, taken)| *of == file && taken == path) {
            return true;
        }
        let mut registry = self.inner.lock().unwrap_or_else(std::sync::PoisonError::into_inner);
        let free = registry.insert(path.to_path_buf());
        if free {
            if let Some(files) = &self.own {
                files.guard(path);
            }
            own.push((file, path.to_path_buf()));
        }
        free
    }

    pub(crate) fn release(&self, file: usize, path: &Path) {
        let mut own = self.own_paths();
        if let Some(at) = own.iter().position(|(of, taken)| *of == file && taken == path) {
            let (_, path) = own.remove(at);
            if let Some(files) = &self.own {
                files.unguard(&path);
            }
            release_paths(&self.inner, [&path]);
        }
    }
}

/// The names beside this one that it can get, in their order.
#[cfg(feature = "bittorrent")]
pub(crate) fn numbered_places(path: &Path) -> impl Iterator<Item = PathBuf> {
    let (stem, ext) = split_filename_for_aria2(path);
    let parent = path.parent().unwrap_or_else(|| Path::new(".")).to_path_buf();
    (1..10_000u32).map(move |counter| parent.join(numbered_filename(&stem, &ext, counter)))
}

#[cfg(feature = "bittorrent")]
impl Drop for OutputPathReservation {
    fn drop(&mut self) {
        if let Some(own) = &self.own {
            self.own_paths().iter().for_each(|(_, path)| own.unguard(path));
        }
        release_paths(&self.inner, self.own_paths().iter().map(|(_, path)| path));
    }
}

impl Default for ActiveOutputRegistry {
    fn default() -> Self {
        Self::new()
    }
}

impl ActiveOutputRegistry {
    /// Create a new empty registry.
    pub fn new() -> Self {
        Self {
            inner: Arc::new(Mutex::new(HashSet::new())),
        }
    }

    fn lock_paths(&self) -> MutexGuard<'_, HashSet<PathBuf>> {
        self.inner
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    /// Atomically reserve a set of exact paths for a long-lived command.
    ///
    /// Unlike `resolve_with_policy`, this does not rename colliding paths or
    /// reject paths merely because a file already exists on disk.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn reserve_exact_paths(
        &self,
        paths: impl IntoIterator<Item = PathBuf>,
    ) -> std::result::Result<OutputPathReservation, PathBuf> {
        self.reserve_files(paths.into_iter().enumerate())
    }

    /// The same for some files of a torrent, each with its number.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn reserve_files(
        &self,
        paths: impl IntoIterator<Item = (usize, PathBuf)>,
    ) -> std::result::Result<OutputPathReservation, PathBuf> {
        let paths = paths
            .into_iter()
            .filter(|(_, path)| !path.as_os_str().is_empty())
            .collect::<Vec<_>>();

        let mut registry = self.lock_paths();
        if let Some((_, conflict)) = paths.iter().find(|(_, path)| registry.contains(path)) {
            return Err(conflict.clone());
        }
        registry.extend(paths.iter().map(|(_, path)| path.clone()));

        Ok(OutputPathReservation {
            inner: Arc::clone(&self.inner),
            paths: Mutex::new(paths),
            own: None,
        })
    }

    /// Resolve the final output path for a download, registering it to prevent collisions.
    ///
    /// If `desired` is not currently claimed by another active download, it is registered
    /// and returned as-is. If a collision is detected, the method appends `.1`, `.2`,
    /// etc. (before the file extension) until an unused name is found.
    ///
    /// # Returns
    ///
    /// The resolved `PathBuf` that the caller should use for all subsequent disk I/O.
    /// The caller **must** call [`Self::release`] when the download finishes (success or failure).
    pub async fn resolve(&self, desired: &Path) -> PathBuf {
        let mut registry = self.lock_paths();

        if !registry.contains(desired) {
            registry.insert(desired.to_path_buf());
            debug!(
                "Output path registered (no conflict): {}",
                desired.display()
            );
            return desired.to_path_buf();
        }

        // Collision detected — generate unique name with numeric suffix.
        let (stem, ext) = split_filename_for_aria2(desired);

        let parent = desired.parent().unwrap_or_else(|| Path::new("."));

        let mut counter: u32 = 1;
        loop {
            let candidate = parent.join(numbered_filename(&stem, &ext, counter));

            // Check both the in-progress registry AND the filesystem to avoid conflicts
            // with previously completed downloads that happened to use the same suffix.
            if !registry.contains(&candidate) && !candidate.exists() {
                registry.insert(candidate.clone());
                warn!(
                    "Filename collision: '{}' is already in use. Resolved to '{}'",
                    desired.display(),
                    candidate.display()
                );
                return candidate;
            }

            counter += 1;

            // Safety upper bound to prevent unbounded looping in pathological cases.
            if counter > 10_000 {
                let fallback = parent.join(numbered_filename(&stem, "", counter));
                registry.insert(fallback.clone());
                warn!(
                    "Exhausted normal suffix range for '{}', using fallback '{}'",
                    desired.display(),
                    fallback.display()
                );
                return fallback;
            }
        }
    }

    /// Resolve and register an output path using aria2-compatible file policy.
    ///
    /// The download's own output from before is taken again under aria2's rules
    /// (a control file, integrity checking, or a compatible `--continue`). Any
    /// other existing file is taken only when it can be this very file (Pathweft
    /// DL-38, `can_be_this_file`). Otherwise the original `.N` filename policy is
    /// applied, or `FileAlreadyExists` is returned when auto-renaming is off.
    pub async fn resolve_with_policy(
        &self,
        desired: &Path,
        policy: OutputPathPolicy,
    ) -> Result<PathBuf> {
        let (stem, ext) = split_filename_for_aria2(desired);
        let parent = desired.parent().unwrap_or_else(|| Path::new("."));
        let numbered = |counter| parent.join(numbered_filename(&stem, &ext, counter));
        let own = policy.own_output.as_deref();

        // After a restart only the name it wanted is known besides its own output.
        if let Some(own) = own.filter(|own| *own != desired && own.exists())
            && policy.goes_on_with(own)
            && (1..10_000).any(|counter| numbered(counter) == own)
            && self.lock_paths().insert(own.to_path_buf())
        {
            return Ok(own.to_path_buf());
        }

        let reused = desired.exists();
        let takes = !reused
            || policy.allow_overwrite
            || if own == Some(desired) {
                policy.goes_on_with(desired)
            } else {
                policy.can_be_this_file(desired).await
            };
        if takes && self.lock_paths().insert(desired.to_path_buf()) {
            debug!(path = %desired.display(), reused, "Output path registered");
            return Ok(desired.to_path_buf());
        }

        if !policy.auto_file_renaming {
            return Err(Aria2Error::FileAlreadyExists(desired.display().to_string()));
        }

        for counter in 1..10_000u32 {
            let candidate = numbered(counter);
            // Whatever has the next number, whole or begun, is another download's.
            if !candidate.exists() && self.lock_paths().insert(candidate.clone()) {
                warn!(
                    original = %desired.display(),
                    resolved = %candidate.display(),
                    "Filename collision resolved"
                );
                return Ok(candidate);
            }
        }

        Err(Aria2Error::FileRenamingFailed(
            desired.display().to_string(),
        ))
    }

    /// Release a previously-resolved path from the registry.
    ///
    /// Must be called when a download completes (success or failure) so that the path
    /// becomes available for future downloads if needed.
    pub async fn release(&self, path: &Path) {
        let mut registry = self.lock_paths();
        if registry.remove(path) {
            debug!("Output path released: {}", path.display());
        }
    }

    /// Return the number of paths currently registered (for diagnostics / testing).
    pub async fn len(&self) -> usize {
        self.lock_paths().len()
    }

    /// Check whether the registry is empty.
    pub async fn is_empty(&self) -> bool {
        self.lock_paths().is_empty()
    }
}

#[cfg(feature = "bittorrent")]
fn release_paths<'a>(
    inner: &Mutex<HashSet<PathBuf>>,
    paths: impl IntoIterator<Item = &'a PathBuf>,
) {
    let mut registry = inner
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    for path in paths {
        registry.remove(path);
    }
}

impl OutputPathPolicy {
    /// Whether the download's own output is still usable.
    fn goes_on_with(&self, own: &Path) -> bool {
        ControlFile::control_path_for(own).exists()
            || self.check_integrity
            || self.continue_download
                && compatible_existing_length(own, self.total_length.filter(|total| *total > 0))
    }

    /// Pathweft DL-38: whether an existing file this download has not claimed
    /// before can be the one it is to fetch. A file of another length is not, and
    /// neither is one begun for another length. Of an unknown length nothing can
    /// be said; it is kept unless it would be emptied.
    async fn can_be_this_file(&self, path: &Path) -> bool {
        let Ok(length) = tokio::fs::metadata(path).await.map(|file| file.len()) else {
            return false;
        };
        let goes_on = self.continue_download && !self.from_start;
        match (ControlFile::load(&ControlFile::control_path_for(path)).await, self.total_length) {
            (Ok(None), Some(total)) => {
                length == total && (self.continue_download || self.check_integrity)
            }
            (Ok(None), None) => goes_on || self.check_integrity && !self.from_start,
            (Ok(Some(begun)), Some(total)) if begun.total_length() > 0 => {
                begun.total_length() == total && self.continue_download
            }
            (Ok(Some(_)), Some(total)) => goes_on && length <= total,
            // One that cannot be read ends the download later, and nothing is lost.
            (Ok(Some(_)) | Err(_), None) => goes_on,
            (Err(_), Some(_)) => false,
        }
    }
}

fn compatible_existing_length(path: &Path, total_length: Option<u64>) -> bool {
    match total_length {
        Some(total_length) => std::fs::metadata(path)
            .map(|metadata| metadata.len() <= total_length)
            .unwrap_or(false),
        // A normal HTTP GET learns the entity length from its response. An
        // explicit --continue still makes an existing local prefix reusable
        // before that response arrives; the Range request validates it.
        None => path.exists(),
    }
}

/// Split a path using the same extension rules as aria2's
/// `RequestGroup::tryAutoFileRenaming`.
fn split_filename_for_aria2(path: &Path) -> (String, String) {
    let file_name = path
        .file_name()
        .map(|name| name.to_string_lossy().into_owned())
        .unwrap_or_default();
    let extension_start = file_name
        .rfind('.')
        .filter(|index| *index > 0 && *index + 1 < file_name.len());
    match extension_start {
        Some(index) => (
            file_name[..index].to_string(),
            file_name[index..].to_string(),
        ),
        None => (file_name, String::new()),
    }
}

/// Build an aria2-style numbered filename without exceeding the portable
/// basename limit. The suffix and extension are retained whenever possible;
/// the stem is shortened first because it carries the least structural value.
fn numbered_filename(stem: &str, ext: &str, counter: u32) -> String {
    let suffix = format!(".{counter}");
    let extension = truncate_utf8(ext, MAX_OUTPUT_FILENAME_BYTES.saturating_sub(suffix.len()));
    let stem_limit = MAX_OUTPUT_FILENAME_BYTES
        .saturating_sub(suffix.len())
        .saturating_sub(extension.len());
    let stem = truncate_utf8(stem, stem_limit);
    format!("{stem}{suffix}{extension}")
}

fn truncate_utf8(value: &str, max_bytes: usize) -> &str {
    let mut end = value.len().min(max_bytes);
    while end > 0 && !value.is_char_boundary(end) {
        end -= 1;
    }
    &value[..end]
}

// ---------------------------------------------------------------------------
// Global singleton — every download command shares the same instance so that
// cross-task collisions are caught regardless of how commands are spawned.
// ---------------------------------------------------------------------------

use std::sync::OnceLock;

/// Global singleton registry instance. Initialized on first access.
static GLOBAL_REGISTRY: OnceLock<ActiveOutputRegistry> = OnceLock::new();

/// Obtain a reference to the global `ActiveOutputRegistry`.
pub fn global_registry() -> &'static ActiveOutputRegistry {
    GLOBAL_REGISTRY.get_or_init(|| {
        info!("Global ActiveOutputRegistry initialized");
        ActiveOutputRegistry::new()
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::Aria2Error;
    use crate::filesystem::control_file::ControlFile;

    #[tokio::test]
    async fn test_no_collision_when_unique() {
        let reg = ActiveOutputRegistry::new();
        let p1 = reg.resolve(Path::new("/tmp/file.txt")).await;
        assert_eq!(p1, PathBuf::from("/tmp/file.txt"));
        assert_eq!(reg.len().await, 1);
    }

    #[tokio::test]
    async fn test_collision_generates_suffix() {
        let reg = ActiveOutputRegistry::new();

        let p1 = reg.resolve(Path::new("/tmp/file.txt")).await;
        let p2 = reg.resolve(Path::new("/tmp/file.txt")).await;

        assert_eq!(p1, PathBuf::from("/tmp/file.txt"));
        assert_eq!(p2, PathBuf::from("/tmp/file.1.txt"));
        assert_eq!(reg.len().await, 2);
    }

    #[tokio::test]
    async fn test_triple_collision() {
        let reg = ActiveOutputRegistry::new();

        let _p1 = reg.resolve(Path::new("/tmp/data.bin")).await;
        let _p2 = reg.resolve(Path::new("/tmp/data.bin")).await;
        let p3 = reg.resolve(Path::new("/tmp/data.bin")).await;

        assert_eq!(p3, PathBuf::from("/tmp/data.2.bin"));
    }

    #[tokio::test]
    async fn test_release_allows_reuse() {
        let reg = ActiveOutputRegistry::new();

        let p1 = reg.resolve(Path::new("/tmp/reusable.txt")).await;
        reg.release(&p1).await;
        assert!(reg.is_empty().await);

        // After release, the same path can be claimed again.
        let p2 = reg.resolve(Path::new("/tmp/reusable.txt")).await;
        assert_eq!(p2, PathBuf::from("/tmp/reusable.txt"));
    }

    #[tokio::test]
    async fn test_no_extension_handling() {
        let reg = ActiveOutputRegistry::new();

        let p1 = reg.resolve(Path::new("/tmp/Makefile")).await;
        let p2 = reg.resolve(Path::new("/tmp/Makefile")).await;

        assert_eq!(p1, PathBuf::from("/tmp/Makefile"));
        // Files without extension should still get suffixed correctly.
        assert_eq!(p2, PathBuf::from("/tmp/Makefile.1"));
    }

    #[tokio::test]
    async fn test_global_singleton() {
        let r1 = global_registry();
        let r2 = global_registry();
        // Both references must point to the same underlying registry.
        assert!(Arc::ptr_eq(&r1.inner, &r2.inner));
    }

    #[tokio::test]
    async fn existing_file_is_auto_renamed_by_default() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        tokio::fs::write(&desired, b"existing").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let resolved = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    continue_download: false,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();

        assert_eq!(resolved, dir.path().join("download.1.bin"));
        assert_eq!(tokio::fs::read(&desired).await.unwrap(), b"existing");
    }

    #[tokio::test]
    async fn policy_rename_keeps_extension_and_portable_length_limit() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join(format!("{}{}", "a".repeat(251), ".bin"));
        tokio::fs::write(&desired, b"existing").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let resolved = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    continue_download: false,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();
        let expected = format!("{}{}", "a".repeat(249), ".1.bin");

        assert_eq!(
            resolved.file_name().unwrap().to_str(),
            Some(expected.as_str())
        );
        assert_eq!(resolved.file_name().unwrap().len(), 255);
    }

    #[tokio::test]
    async fn active_collision_keeps_unextended_name_within_limit() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("a".repeat(255));

        let registry = ActiveOutputRegistry::new();
        let _first = registry.resolve(&desired).await;
        let resolved = registry.resolve(&desired).await;
        let expected = format!("{}{}", "a".repeat(253), ".1");

        assert_eq!(
            resolved.file_name().unwrap().to_str(),
            Some(expected.as_str())
        );
        assert_eq!(resolved.file_name().unwrap().len(), 255);
    }

    #[tokio::test]
    async fn concurrent_policy_reservations_are_unique() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("shared.bin");
        let registry = Arc::new(ActiveOutputRegistry::new());
        let mut tasks = Vec::new();

        for _ in 0..16 {
            let registry = Arc::clone(&registry);
            let desired = desired.clone();
            tasks.push(tokio::spawn(async move {
                registry
                    .resolve_with_policy(&desired, OutputPathPolicy::default())
                    .await
                    .unwrap()
            }));
        }

        let mut resolved = HashSet::new();
        for task in tasks {
            resolved.insert(task.await.unwrap());
        }

        assert_eq!(resolved.len(), 16);
        assert_eq!(registry.len().await, 16);
    }

    #[tokio::test]
    async fn allow_overwrite_keeps_existing_file() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        tokio::fs::write(&desired, b"existing").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let resolved = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    allow_overwrite: true,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();

        assert_eq!(resolved, desired);
    }

    #[tokio::test]
    async fn continue_keeps_partial_file_when_length_is_compatible() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        tokio::fs::write(&desired, b"partial").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let resolved = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    continue_download: true,
                    total_length: Some(100),
                    own_output: Some(desired.clone()),
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();

        assert_eq!(resolved, desired);
    }

    /// Pathweft DL-38: only a file that can be this one is gone on with.
    #[tokio::test]
    async fn a_file_of_another_length_is_left_alone() {
        // What is there, its checkpoint's total, the length of the new file, from the start.
        let cases: [(&[u8], Option<u64>, Option<u64>, bool, bool); 14] = [
            (b"abc", None, Some(8), false, false),
            (b"abc", None, Some(3), false, true),
            (b"abc", None, Some(3), true, true),
            (b"abc", None, Some(0), false, false),
            (b"abc", None, None, false, true),
            (b"abc", None, None, true, false),
            (b"", None, Some(8), false, false),
            (b"", None, Some(0), false, true),
            (b"abc", Some(20), Some(8), false, false),
            (b"abc", Some(8), Some(8), false, true),
            (b"abc", Some(8), Some(8), true, true),
            (b"abc", Some(20), Some(0), false, false),
            (b"abc", Some(20), None, false, true),
            (b"abc", Some(20), None, true, false),
        ];
        for (n, (there, begun, total_length, from_start, taken)) in cases.into_iter().enumerate() {
            let dir = tempfile::tempdir().unwrap();
            let desired = dir.path().join("download.bin");
            tokio::fs::write(&desired, there).await.unwrap();
            let control = ControlFile::control_path_for(&desired);
            if let Some(total) = begun {
                let mut c = ControlFile::open_or_create(&control, total, 1).await.unwrap();
                c.record_completed_prefix(3);
                c.save().await.unwrap();
            }
            let policy = OutputPathPolicy { total_length, from_start, ..Default::default() };
            let resolved = ActiveOutputRegistry::new().resolve_with_policy(&desired, policy).await.unwrap();
            assert_eq!(resolved == desired, taken, "case {n}");
            assert_eq!(tokio::fs::read(&desired).await.unwrap(), there);
            assert_eq!(control.exists(), begun.is_some());
        }
    }

    /// Pathweft DL-38 (#610): the next number can be another download's too.
    #[tokio::test]
    async fn a_begun_file_with_the_next_number_is_left_alone() {
        let dir = tempfile::tempdir().unwrap();
        let (desired, first) = (dir.path().join("download.bin"), dir.path().join("download.1.bin"));
        tokio::fs::write(&desired, b"abc").await.unwrap();
        tokio::fs::write(&first, b"abc").await.unwrap();
        for (file, total) in [(&desired, 8), (&first, 20)] {
            let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(file), total, 1).await.unwrap();
            c.record_completed_prefix(3);
            c.save().await.unwrap();
        }
        let registry = ActiveOutputRegistry::new();
        let policy = OutputPathPolicy { total_length: Some(8), ..Default::default() };
        assert_eq!(registry.resolve_with_policy(&desired, policy.clone()).await.unwrap(), desired);
        assert_eq!(registry.resolve_with_policy(&desired, policy).await.unwrap(), dir.path().join("download.2.bin"));

        // The download that has it goes on with it, also when it only wants the first name.
        let registry = ActiveOutputRegistry::new();
        let policy = OutputPathPolicy { total_length: Some(20), own_output: Some(first.clone()), ..Default::default() };
        assert_eq!(registry.resolve_with_policy(&desired, policy).await.unwrap(), first);
    }

    #[tokio::test]
    async fn existing_file_without_auto_rename_returns_file_exists() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        tokio::fs::write(&desired, b"existing").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let error = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    auto_file_renaming: false,
                    continue_download: false,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .expect_err("existing output must not be silently overwritten");

        assert!(matches!(error, Aria2Error::FileAlreadyExists(_)));
    }

    #[tokio::test]
    async fn existing_control_file_reuses_output_path() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        tokio::fs::write(&desired, b"partial").await.unwrap();
        let control = ControlFile::control_path_for(&desired);
        tokio::fs::write(&control, b"control").await.unwrap();

        let registry = ActiveOutputRegistry::new();
        let resolved = registry
            .resolve_with_policy(&desired, OutputPathPolicy::default())
            .await
            .unwrap();

        assert_eq!(resolved, desired);
    }

    #[tokio::test]
    async fn occupied_output_is_renamed_even_when_overwrite_is_allowed() {
        let dir = tempfile::tempdir().unwrap();
        let desired = dir.path().join("download.bin");
        let registry = ActiveOutputRegistry::new();
        let first = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    allow_overwrite: true,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();
        let second = registry
            .resolve_with_policy(
                &desired,
                OutputPathPolicy {
                    allow_overwrite: true,
                    ..OutputPathPolicy::default()
                },
            )
            .await
            .unwrap();

        assert_eq!(first, desired);
        assert_eq!(second, dir.path().join("download.1.bin"));
    }
}
