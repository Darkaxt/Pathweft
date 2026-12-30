use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};

use tokio::sync::{Notify, oneshot};

use crate::error::Result;
use crate::filesystem::file_allocation::AllocationStrategy;

use super::cancelled_error;
use super::dispatch::SharedFileAllocationMan;
use super::queue::FileAllocationEntry;

async fn await_allocation(
    manager: &SharedFileAllocationMan,
    gid: u64,
    cancel: Arc<AtomicBool>,
    notify: Option<Arc<Notify>>,
    mut receiver: oneshot::Receiver<Result<()>>,
) -> Result<()> {
    let Some(notify) = notify else {
        return receiver.await.map_err(|_| cancelled_error())?;
    };
    loop {
        let notified = notify.notified();
        tokio::pin!(notified);
        notified.as_mut().enable();
        if cancel.load(Ordering::Acquire) {
            manager.write().await.cancel_gid(gid);
            return receiver.await.map_err(|_| cancelled_error())?;
        }
        tokio::select! {
            biased;
            result = &mut receiver => {
                return result.map_err(|_| cancelled_error())?;
            }
            _ = notified => {
                if cancel.load(Ordering::Acquire) {
                    manager.write().await.cancel_gid(gid);
                    return receiver.await.map_err(|_| cancelled_error())?;
                }
            }
        }
    }
}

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
        None,
    )
    .await
}

/// Queue single-file allocation tied to a group-owned cancellation token.
#[allow(clippy::too_many_arguments)]
pub async fn enqueue_path_with_cancel(
    manager: &SharedFileAllocationMan,
    path: &Path,
    length: u64,
    strategy: AllocationStrategy,
    secure_falloc: bool,
    gid: u64,
    cancel: Arc<AtomicBool>,
    notify: Option<Arc<Notify>>,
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
        Arc::clone(&cancel),
        sender,
    );
    manager.write().await.push_entry(entry);
    await_allocation(manager, gid, cancel, notify, receiver).await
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
        None,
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
    notify: Option<Arc<Notify>>,
) -> Result<()> {
    if files.is_empty() || strategy == AllocationStrategy::None {
        return Ok(());
    }

    let (sender, receiver) = oneshot::channel();
    let entry = FileAllocationEntry::multi_with_cancel(
        gid,
        files,
        strategy,
        secure_falloc,
        Arc::clone(&cancel),
        sender,
    );
    manager.write().await.push_entry(entry);
    await_allocation(manager, gid, cancel, notify, receiver).await
}

pub(crate) async fn cancel_gid(manager: &SharedFileAllocationMan, gid: u64) -> usize {
    manager.write().await.cancel_gid(gid)
}
