//! A source download, the torrent description or link list that another download waits for, whose bytes are here already.
//!
//! It ends at once and fetches nothing, whatever the protocol of its address.

use std::sync::{Arc, RwLock};

use async_trait::async_trait;

use crate::engine::command::{Command, CommandStatus};
use crate::error::{Aria2Error, Result};
use crate::request::request_group::{GroupId, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

pub(crate) struct MemorySourceCommand {
    group: Arc<RwLock<RequestGroup>>,
    completed: bool,
}

impl MemorySourceCommand {
    /// `None` when `group` is no such download, or has to be fetched.
    pub(crate) async fn for_group(group: &Arc<RwLock<RequestGroup>>) -> Option<Self> {
        if !group.recover().is_in_memory_download() {
            return None;
        }
        #[cfg(feature = "bittorrent")]
        read_description(group).await;
        let here = group.recover().in_memory_data().is_some();
        here.then(|| Self {
            group: Arc::clone(group),
            completed: false,
        })
    }
}

/// Tries the description file that could not be read when the session was: what held it may be over.
#[cfg(feature = "bittorrent")]
async fn read_description(group: &Arc<RwLock<RequestGroup>>) {
    use crate::session::bt_metadata_store::load_metadata_from_ref;

    let unread = {
        let group = group.recover();
        if group.in_memory_data().is_some() {
            return;
        }
        group.unread_bt_metadata()
    };
    let Some((session_path, sha256)) = unread else {
        return;
    };
    let read = tokio::task::spawn_blocking(move || load_metadata_from_ref(&session_path, &sha256));
    if let Some(metadata) = read.await.ok().flatten() {
        group.recover().set_in_memory_data(metadata.bytes());
    }
}

#[async_trait]
impl Command for MemorySourceCommand {
    async fn execute(&mut self) -> Result<()> {
        // One guard for all of it: a second one taken while the first is held waits for ever.
        let mut group = self.group.recover_mut();
        let stopped = if group.is_removed() {
            Some("Download cancelled by user")
        } else if group.is_paused_flag() {
            Some("Download paused")
        } else if group.is_halt_requested() || group.is_force_halt_requested() {
            Some("Download halted")
        } else {
            None
        };
        if let Some(reason) = stopped {
            return Err(Aria2Error::DownloadFailed(reason.into()));
        }
        let length = group.in_memory_data().map_or(0, |data| data.len() as u64);
        group.start()?;
        group.set_total_length(length);
        group.set_completed_length(length);
        if group.content_type().is_none() {
            group.set_content_type("application/octet-stream");
        }
        group.complete()?;
        self.completed = true;
        Ok(())
    }

    fn status(&self) -> CommandStatus {
        if self.completed {
            CommandStatus::Completed
        } else {
            CommandStatus::Pending
        }
    }

    fn gid(&self) -> GroupId {
        self.group.recover().gid()
    }

    fn request_group(&self) -> Option<Arc<RwLock<RequestGroup>>> {
        Some(Arc::clone(&self.group))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::request::request_group::{DownloadOptions, DownloadStatus};
    use std::time::Duration;

    #[test]
    fn a_source_that_is_here_ends_at_once_and_fetches_nothing() {
        let (tell, told) = std::sync::mpsc::channel();
        // In a thread of its own: one that waits for a lock it holds itself never comes back, and no timeout of tokio's would tell.
        std::thread::spawn(move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()
                .unwrap();
            runtime.block_on(async {
                for uri in ["http://127.0.0.1:1/a.torrent", "ftp://127.0.0.1:1/a.torrent"] {
                    let group = Arc::new(RwLock::new(RequestGroup::new(
                        GroupId::new(1),
                        vec![uri.to_string()],
                        DownloadOptions::default(),
                    )));
                    assert!(MemorySourceCommand::for_group(&group).await.is_none());
                    group.recover().mark_in_memory_download();
                    assert!(MemorySourceCommand::for_group(&group).await.is_none());

                    group.recover().set_in_memory_data(vec![7u8; 5]);
                    let mut command = MemorySourceCommand::for_group(&group)
                        .await
                        .expect("its bytes are here");
                    command.execute().await.unwrap();
                    assert_eq!(command.status(), CommandStatus::Completed);
                    let group = group.recover();
                    assert_eq!(group.status(), DownloadStatus::Complete);
                    assert_eq!((group.total_length(), group.completed_length()), (5, 5));
                }
            });
            tell.send(()).unwrap();
        });
        told.recv_timeout(Duration::from_secs(30))
            .expect("it ends, and within the time");
    }
}
