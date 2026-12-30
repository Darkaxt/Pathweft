//! Runs one Metalink source through the ordinary protocol command adapters.

use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::{Duration, Instant};

use crate::engine::protocol_adapter::{
    ProtocolAdapterRegistry, ProtocolCommandRequest, ProtocolServices,
};
use crate::error::{Aria2Error, FatalError, Result};
use crate::request::request_group::{GroupId, HaltReason, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

pub(crate) struct ProtocolRuntime {
    pub(super) adapters: Arc<ProtocolAdapterRegistry>,
    pub(super) services: ProtocolServices,
}

const METALINK_HTTP_CONNECT_TIMEOUT_SECS: u64 = 30;

fn options_for_source(
    options: &crate::request::request_group::DownloadOptions,
    url: &str,
) -> crate::request::request_group::DownloadOptions {
    let mut options = options.clone();
    if url.split_once("://").is_some_and(|(scheme, _)| {
        scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https")
    }) {
        options.connect_timeout = Some(
            options
                .connect_timeout
                .unwrap_or(METALINK_HTTP_CONNECT_TIMEOUT_SECS),
        );
        // The former Metalink transfer path issued one sequential GET per
        // mirror. Keep that request pattern while reusing the standard HTTP
        // command's DNS, proxy, TLS, and output handling.
        options.force_sequential = true;
    }
    // Metalink owns source retry policy. A child protocol command gets
    // exactly one attempt so retries are not multiplied at two layers.
    options.max_retries = 1;
    options
}

impl super::MetalinkDownloadCommand {
    pub(super) fn stage_path(&self, output_path: &Path, source_index: usize) -> PathBuf {
        let file_name = output_path
            .file_name()
            .unwrap_or_else(|| std::ffi::OsStr::new("payload"))
            .to_string_lossy();
        let gid = self.group.recover().gid().value();
        output_path.with_file_name(format!(".{file_name}.metalink-{gid}-{source_index}.part"))
    }

    pub(super) async fn download_source_to_path(
        &self,
        url: &str,
        output_path: &Path,
    ) -> Result<()> {
        if let Some(error) = self.lifecycle_error() {
            return Err(error);
        }
        // Clear any rate left by a prior mirror or file before starting this source.
        self.group.recover().invalidate_speed_sample();

        let parent = output_path.parent().unwrap_or_else(|| Path::new("."));
        tokio::fs::create_dir_all(parent)
            .await
            .map_err(|error| Aria2Error::FileIo(error.to_string()))?;

        let mut options = options_for_source(self.group.recover().options(), url);
        options.dir = Some(parent.to_string_lossy().into_owned());
        options.out = Some(
            output_path
                .file_name()
                .ok_or_else(|| {
                    Aria2Error::Fatal(FatalError::Config(
                        "Metalink staging path has no filename".into(),
                    ))
                })?
                .to_string_lossy()
                .into_owned(),
        );
        let child_group = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId::new_random(),
            vec![url.to_owned()],
            options.clone(),
        )));
        let runtime = self.protocol_runtime();
        let mut services = runtime.services;
        if self.global_limiter.is_some() {
            services.global_limiter = self.global_limiter.clone();
        }

        let mut command = runtime
            .adapters
            .create(
                ProtocolCommandRequest {
                    group: Arc::clone(&child_group),
                    first_uri: url.to_owned(),
                    options: Arc::new(options),
                },
                &services,
            )
            .await?;

        self.group.recover().note_metalink_stage(output_path);
        let notifier = self.group.recover().lifecycle_notifier();
        let notified = notifier.notified();
        tokio::pin!(notified);
        notified.as_mut().enable();
        if self.lifecycle_error().is_some() {
            self.relay_lifecycle(&child_group);
        }
        let mut last_child_activity = child_group.recover().last_network_activity();
        let mut interval = tokio::time::interval(Duration::from_millis(200));
        let result = {
            let mut execution = Box::pin(command.execute());
            loop {
                tokio::select! {
                    result = &mut execution => break result,
                    _ = interval.tick() => {
                        self.copy_child_progress(&child_group, &mut last_child_activity);
                    }
                    _ = &mut notified => {
                        if self.relay_lifecycle(&child_group) {
                            // A Metalink lifecycle transition ends this source task.
                            // The protocol command owns flushing its partial output.
                            break execution.await;
                        }
                        // Pathweft #880: non-terminal notification (e.g. session save);
                        // rearm so the next stop, pause, or removal is still forwarded.
                        notified.set(notifier.notified());
                        notified.as_mut().enable();
                    }
                }
            }
        };
        command.shutdown().await;
        self.copy_child_progress(&child_group, &mut last_child_activity);
        self.group.recover().invalidate_speed_sample();
        if let Some(error) = self.lifecycle_error() {
            if self.group.recover().is_removed() {
                discard_stage(&self.group, output_path).await;
            }
            return Err(error);
        }
        result
    }

    fn protocol_runtime(&self) -> ProtocolRuntime {
        self.protocol_runtime.as_ref().map_or_else(
            || ProtocolRuntime {
                adapters: Arc::new(ProtocolAdapterRegistry::source_protocols(Arc::new(
                    crate::ftp::connection_pool::FtpConnectionPool::new(4),
                ))),
                services: ProtocolServices {
                    dns_cache: Arc::new(tokio::sync::Mutex::new(
                        crate::dns::dns_cache::DnsCache::new(),
                    )),
                    outbound_network_policy: Arc::clone(&self.outbound_network_policy),
                    global_limiter: self.global_limiter.clone(),
                },
            },
            |runtime| ProtocolRuntime {
                adapters: Arc::clone(&runtime.adapters),
                services: runtime.services.clone(),
            },
        )
    }

    fn copy_child_progress(
        &self,
        child_group: &std::sync::RwLock<RequestGroup>,
        last_child_activity: &mut Instant,
    ) {
        relay_child_progress(
            &self.group,
            child_group,
            self.progress_offset,
            last_child_activity,
            Instant::now(),
        );
    }

    fn relay_lifecycle(&self, child_group: &std::sync::RwLock<RequestGroup>) -> bool {
        let parent = self.group.recover();
        let mut child = child_group.recover_mut();
        if parent.is_removed() {
            child.mark_removed();
            true
        } else if parent.is_paused_flag() || parent.is_pause_requested() {
            if parent.is_force_halt_requested() {
                let _ = child.force_pause();
            } else {
                let _ = child.pause();
            }
            true
        } else if parent.is_force_halt_requested() {
            child.request_force_halt(HaltReason::UserRequest);
            true
        } else if parent.is_halt_requested() {
            child.request_halt(HaltReason::UserRequest);
            true
        } else {
            false
        }
    }
}

fn relay_child_progress(
    parent_group: &std::sync::RwLock<RequestGroup>,
    child_group: &std::sync::RwLock<RequestGroup>,
    progress_offset: u64,
    last_child_activity: &mut Instant,
    now: Instant,
) {
    let (completed, total, speed, child_activity, child_terminal) = {
        let child = child_group.recover();
        (
            child.progress.completed_length(),
            child.progress.total_length(),
            child.live_download_speed_at(now),
            child.last_network_activity(),
            child.status().is_terminal(),
        )
    };
    let parent = parent_group.recover();
    if total > 0 && progress_offset.saturating_add(total) > parent.total_length() {
        parent.set_total_length(progress_offset.saturating_add(total));
    }
    parent.update_progress(progress_offset.saturating_add(completed));
    if child_terminal {
        parent.invalidate_speed_sample();
    } else {
        if child_activity > *last_child_activity {
            parent.progress.advance_network_activity(child_activity);
            *last_child_activity = child_activity;
        }
        parent.progress.set_download_speed(speed);
    }
}

/// Pathweft (#885): a download that is complete needs none of the parts its files were fetched into. That is also one that
/// came out of a session as an ordinary download of any protocol. One that never had a part looks for nothing.
pub(crate) async fn retire_stages(group: &std::sync::RwLock<RequestGroup>) {
    let stages = group.recover().metalink_stages();
    for stage in stages {
        discard_stage(group, &stage).await;
    }
}

pub(super) async fn discard_stage(group: &std::sync::RwLock<RequestGroup>, path: &Path) {
    for candidate in [
        path.to_path_buf(),
        crate::filesystem::control_file::ControlFile::control_path_for(path),
    ] {
        if let Err(error) = tokio::fs::remove_file(&candidate).await
            && error.kind() != std::io::ErrorKind::NotFound
        {
            tracing::warn!(path = %candidate.display(), %error, "Failed to remove Metalink staging file");
        }
    }
    group.recover().forget_metalink_stage(path);
}

#[cfg(test)]
mod tests {
    use std::time::{Duration, Instant};

    use super::{options_for_source, relay_child_progress};
    use crate::request::request_group::{DownloadOptions, GroupId, RequestGroup};
    use crate::util::received_speed::SPEED_STALE_AFTER;
    use crate::util::rwlock_ext::RwLockRecover;

    #[test]
    fn child_speed_and_activity_are_relayed_and_cleared_on_source_change() {
        let parent = std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(520),
            vec!["http://mirror1.example/file.bin".into()],
            DownloadOptions::default(),
        ));
        parent.recover_mut().start().expect("start parent");

        let child = std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(521),
            vec!["http://mirror1.example/file.bin".into()],
            DownloadOptions::default(),
        ));
        let mut last_child_activity = child.recover().last_network_activity();
        let t1 = last_child_activity + Duration::from_secs(1);

        {
            let c = child.recover();
            c.set_total_length(8192);
            c.update_progress(4096);
            c.progress.record_network_activity_at(t1);
            c.set_download_speed_cached(65_536);
        }

        // Relay with a non-zero grouped offset: parent speed must be the child's
        // live rate, never the offset or cumulative length.
        relay_child_progress(&parent, &child, 10_000, &mut last_child_activity, t1);
        {
            let p = parent.recover();
            assert_eq!(p.completed_length(), 14_096);
            assert_eq!(p.live_download_speed_at(t1), 65_536);
            assert!(p.last_network_activity() >= t1);
        }

        // Once the child stalls past SPEED_STALE_AFTER, the relayed rate drops to 0.
        let t_stale = t1 + SPEED_STALE_AFTER + Duration::from_secs(1);
        relay_child_progress(&parent, &child, 10_000, &mut last_child_activity, t_stale);
        assert_eq!(parent.recover().live_download_speed_at(t_stale), 0);

        // Source change invalidates the parent speed sample before the next mirror starts.
        parent.recover().set_download_speed_cached(65_536);
        parent.recover().invalidate_speed_sample();
        assert_eq!(parent.recover().live_download_speed_at(Instant::now()), 0);
    }

    #[test]
    fn http_source_keeps_metalinks_legacy_connect_timeout_fallback() {
        let defaults = options_for_source(
            &DownloadOptions::default(),
            "https://mirror.example/payload.bin",
        );
        assert_eq!(defaults.connect_timeout, Some(30));
        assert!(defaults.force_sequential);
        assert_eq!(defaults.max_retries, 1);

        let explicit = options_for_source(
            &DownloadOptions {
                connect_timeout: Some(47),
                ..DownloadOptions::default()
            },
            "http://mirror.example/payload.bin",
        );
        assert_eq!(explicit.connect_timeout, Some(47));
        assert!(explicit.force_sequential);
    }

    #[test]
    fn non_http_source_keeps_its_protocol_connect_timeout_defaults() {
        let options = options_for_source(
            &DownloadOptions::default(),
            "ftp://mirror.example/payload.bin",
        );
        assert_eq!(options.connect_timeout, None);
        assert!(!options.force_sequential);
    }

    #[tokio::test]
    async fn save_signal_does_not_disable_next_stop_on_silent_metalink_transfer() {
        use std::sync::Arc;
        use tokio::io::{AsyncReadExt, AsyncWriteExt};
        use tokio::net::TcpListener;
        use super::super::MetalinkDownloadCommand;
        use crate::request::request_group::{DownloadOptions, GroupId, HaltReason};
        use crate::util::rwlock_ext::RwLockRecover;

        let listener = TcpListener::bind("127.0.0.1:0").await.expect("bind");
        let addr = listener.local_addr().expect("local_addr");
        let (sent_tx, sent_rx) = tokio::sync::oneshot::channel::<()>();
        let server = tokio::spawn(async move {
            if let Ok((mut socket, _)) = listener.accept().await {
                let mut buf = [0u8; 1024];
                let _ = socket.read(&mut buf).await;
                let header = "HTTP/1.1 200 OK\r\nContent-Length: 1024\r\n\r\nhello";
                let _ = socket.write_all(header.as_bytes()).await;
                let _ = sent_tx.send(());
                // Hold the socket open silently mid-body.
                tokio::time::sleep(Duration::from_secs(30)).await;
            }
        });

        let dir = tempfile::tempdir().expect("tempdir");
        let output_path = dir.path().join("stage.bin");
        let mut options = DownloadOptions::default();
        options.dir = Some(dir.path().to_string_lossy().into_owned());
        options.use_head = false;
        let uri = format!("http://{addr}/payload.bin");
        let cmd = MetalinkDownloadCommand::new(
            GroupId::new(8801),
            b"<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"payload.bin\"><url>http://example.test/payload.bin</url></file></metalink>",
            &options,
            None,
        )
        .expect("create metalink command");
        let group = Arc::clone(&cmd.group);
        let task = tokio::spawn(async move { cmd.download_source_to_path(&uri, &output_path).await });

        tokio::time::timeout(Duration::from_secs(2), sent_rx)
            .await
            .expect("server should send partial body")
            .expect("sent signal");

        // Trigger a non-terminal control-file save notification first.
        group.recover().lifecycle_notifier().notify_waiters();
        tokio::time::sleep(Duration::from_millis(50)).await;

        // Now request shutdown halt: must still be forwarded and stop promptly.
        group.recover().request_halt(HaltReason::ShutdownSignal);
        let result = tokio::time::timeout(Duration::from_secs(2), task)
            .await
            .expect("shutdown after save must stop the silent transfer promptly")
            .expect("task should not panic");
        assert!(result.is_err());
        server.abort();
    }
}
