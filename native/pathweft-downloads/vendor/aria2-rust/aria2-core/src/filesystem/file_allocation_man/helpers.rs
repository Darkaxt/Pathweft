use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::AtomicBool;

use tokio::sync::oneshot;

use crate::error::Result;
use crate::filesystem::file_allocation::AllocationStrategy;

use super::cancelled_error;
use super::dispatch::SharedFileAllocationMan;
use super::queue::FileAllocationEntry;

/// Queue single-file allocation and wait until the worker finishes it.
pub async fn enqueue_path(
    manager: &SharedFileAllocationMan,
    path: &Path,
    length: u64,
    strategy: AllocationStrategy,
    secure_falloc: bool,
    gid: u64,
) -> Result<()> {
    enqueue_path_with_cancel(
        manager,
        path,
        length,
        strategy,
        secure_falloc,
        gid,
        Arc::new(AtomicBool::new(false)),
    )
    .await
}

/// Queue single-file allocation tied to a group-owned cancellation token.
pub async fn enqueue_path_with_cancel(
    manager: &SharedFileAllocationMan,
    path: &Path,
    length: u64,
    strategy: AllocationStrategy,
    secure_falloc: bool,
    gid: u64,
    cancel: Arc<AtomicBool>,
) -> Result<()> {
    if length == 0 || strategy == AllocationStrategy::None {
        return Ok(());
    }

    let (sender, receiver) = oneshot::channel();
    let entry = FileAllocationEntry::single_with_cancel(
        gid,
        path.to_path_buf(),
        length,
        strategy,
        secure_falloc,
        cancel,
        sender,
    );
    manager.write().await.push_entry(entry);
    receiver.await.map_err(|_| cancelled_error())?
}

/// Queue multi-file allocation and wait until every file is allocated.
pub async fn enqueue_multi(
    manager: &SharedFileAllocationMan,
    files: Vec<(PathBuf, u64)>,
    strategy: AllocationStrategy,
    secure_falloc: bool,
    gid: u64,
) -> Result<()> {
    enqueue_multi_with_cancel(
        manager,
        files,
        strategy,
        secure_falloc,
        gid,
        Arc::new(AtomicBool::new(false)),
    )
    .await
}

/// Queue multi-file allocation tied to a group-owned cancellation token.
pub async fn enqueue_multi_with_cancel(
    manager: &SharedFileAllocationMan,
    files: Vec<(PathBuf, u64)>,
    strategy: AllocationStrategy,
    secure_falloc: bool,
    gid: u64,
    cancel: Arc<AtomicBool>,
) -> Result<()> {
    if files.is_empty() || strategy == AllocationStrategy::None {
        return Ok(());
    }

    let (sender, receiver) = oneshot::channel();
    let entry =
        FileAllocationEntry::multi_with_cancel(gid, files, strategy, secure_falloc, cancel, sender);
    manager.write().await.push_entry(entry);
    receiver.await.map_err(|_| cancelled_error())?
}

pub(crate) async fn cancel_gid(manager: &SharedFileAllocationMan, gid: u64) -> usize {
    manager.write().await.cancel_gid(gid)
}
