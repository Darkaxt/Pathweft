//! Whether the work of a download has to end (Pathweft #825).

use std::sync::RwLock;

use super::{DownloadStatus, RequestGroup};
use crate::error::{Aria2Error, Result};
use crate::util::rwlock_ext::RwLockRecover;

/// For loops that come by again by themselves: while someone changes the group, the answer is that it goes on.
pub(crate) fn check_in_passing(group: &RwLock<RequestGroup>) -> Result<()> {
    let Ok(group) = group.try_read() else { return Ok(()) };
    let Ok(status) = group.status.try_read().map(|status| status.clone()) else { return Ok(()) };
    ended(&group, &status)
}

/// For the check beside a sleep on the lifecycle notifier. A stop wakes its waiters while it still holds the group, and wakes
/// them once, so this one waits for that change instead of guessing.
pub(crate) fn check_before_sleep(group: &RwLock<RequestGroup>) -> Result<()> {
    let group = group.recover();
    ended(&group, &group.status())
}

fn ended(group: &RequestGroup, status: &DownloadStatus) -> Result<()> {
    let reason = match status {
        DownloadStatus::Removed => "Download cancelled by user",
        DownloadStatus::Paused => "Download paused",
        _ if group.is_force_halt_requested() || group.is_halt_requested() => "Download halted",
        _ => return Ok(()),
    };
    Err(Aria2Error::DownloadFailed(reason.into()))
}
