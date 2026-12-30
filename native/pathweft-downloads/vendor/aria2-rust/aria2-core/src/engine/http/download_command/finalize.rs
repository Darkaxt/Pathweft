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
                cleanup_owned_metalink_stages(&self.output_path, self.group.recover().gid().value())
                    .await;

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
/// `.aria2` control file) owned by this task after it completes cleanly (#885).
async fn cleanup_owned_metalink_stages(output_path: &std::path::Path, gid: u64) {
    let (Some(parent), Some(file_name)) = (
        output_path.parent(),
        output_path.file_name().and_then(|n| n.to_str()),
    ) else {
        return;
    };
    let prefix = format!(".{file_name}.metalink-{gid}-");
    let Ok(mut entries) = tokio::fs::read_dir(parent).await else {
        return;
    };
    while let Ok(Some(entry)) = entries.next_entry().await {
        let name = entry.file_name();
        let Some(name) = name.to_str() else {
            continue;
        };
        let Some(rest) = name.strip_prefix(&prefix).and_then(|s| s.strip_suffix(".part")) else {
            continue;
        };
        if rest.is_empty() || !rest.bytes().all(|b| b.is_ascii_digit()) {
            continue;
        }
        let stage_path = entry.path();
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
