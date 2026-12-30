use std::sync::Arc;

use crate::checksum::checksum::Checksum;
use crate::checksum::message_digest::HashType;
use crate::engine::active_output_registry::global_registry;
use crate::error::{Aria2Error, Result};
use crate::util::rwlock_ext::RwLockRecover;

use super::DownloadCommand;

impl DownloadCommand {
    pub(super) async fn finalize_attempt(&mut self, download_result: Result<()>) -> Result<()> {
        self.update_tail_reclaim_progress();

        let result = async {
            if download_result.is_ok() {
                let checksum_config = {
                    let group = self.group.recover();
                    group.options().checksum.clone()
                };
                if let Some((ref algorithm, ref expected)) = checksum_config
                    && let Some(hash_type) = HashType::from_str(algorithm)
                {
                    let checksum = Checksum::new(hash_type, expected)?;
                    let total_length = self.group.recover().total_length();
                    let verified =
                        crate::checksum::check_integrity::man::enqueue_file_checksum_for_group(
                            &crate::checksum::check_integrity::man::shared(),
                            Arc::clone(&self.group),
                            &self.output_path,
                            total_length,
                            checksum,
                        )
                        .await?;
                    if !verified {
                        tracing::error!(
                            algorithm,
                            path = %self.output_path.display(),
                            "Checksum mismatch"
                        );
                        return Err(Aria2Error::Checksum(format!(
                            "{} checksum mismatch for {}",
                            algorithm,
                            self.output_path.display()
                        )));
                    }
                    tracing::info!(
                        algorithm,
                        path = %self.output_path.display(),
                        "Checksum verified successfully"
                    );
                    self.group.recover().set_checksum_verified(true);
                }
                crate::util::pathweft_crypt::verify(&self.group, self.output_path.clone()).await?;
                let metalink_stage = {
                    let group = self.group.recover();
                    let from_metalink = group.output_name().is_some()
                        || group.following_gid().is_some()
                        || group.options().pathweft_mark.is_some()
                        || group.options().out.is_some();
                    from_metalink.then(|| (group.gid().value(), group.uris().len().max(1)))
                };
                if let Some((gid, source_count)) = metalink_stage {
                    cleanup_owned_metalink_stages(&self.output_path, gid, source_count).await;
                }

                self.completed = true;
                let group = self.group.recover();
                let total = group.total_length();
                group.update_progress(total);
                group.set_completed_length(total);
            }
            download_result
        }
        .await;

        self.release_output_path().await;
        result
    }

    pub(super) async fn release_output_path(&self) {
        if self.output_path_resolved && !self.output_path.exists() {
            // Nothing was written: whatever gets the name now is not this download's.
            self.group.recover_mut().set_own_output(None);
        }
        global_registry().release(&self.output_path).await;
    }
}

/// Remove Metalink staging parts (`.<name>.metalink-<gid>-<idx>.part` and its
/// `.aria2` control file) owned by this task after it completes cleanly, by exact
/// path without listing the destination directory (#885).
async fn cleanup_owned_metalink_stages(
    output_path: &std::path::Path,
    gid: u64,
    source_count: usize,
) {
    let Some(file_name) = output_path.file_name().and_then(|n| n.to_str()) else {
        return;
    };
    for source_index in 0..source_count {
        let stage_path =
            output_path.with_file_name(format!(".{file_name}.metalink-{gid}-{source_index}.part"));
        for candidate in [
            stage_path.clone(),
            crate::filesystem::control_file::ControlFile::control_path_for(&stage_path),
        ] {
            if let Err(error) = tokio::fs::remove_file(&candidate).await
                && error.kind() != std::io::ErrorKind::NotFound
            {
                tracing::warn!(
                    path = %candidate.display(),
                    %error,
                    "Failed to remove retired Metalink staging file"
                );
            }
        }
    }
}
