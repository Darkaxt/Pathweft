use std::sync::Arc;
use std::time::Instant;
use tokio::sync::mpsc;

use crate::engine::command::{ProgressMessage, ProgressUpdate};
use crate::request::global_net_stat::GlobalNetStat;
use crate::request::request_group::AtomicProgress;
use crate::util::perf_monitor::{AtomicMetrics, PerformanceMonitor};
use crate::util::received_speed::{MIN_SPEED_SAMPLE, SPEED_STALE_AFTER, received_speed};

pub struct ProgressUpdater {
    progress_sender: Option<mpsc::Sender<ProgressMessage>>,
    global_net_stat: Option<Arc<GlobalNetStat>>,
    /// Direct access to progress counters — avoids `RwLock` on the hot path.
    progress: Arc<AtomicProgress>,
    atomic_metrics: Arc<AtomicMetrics>,
    perf_monitor: Option<Arc<PerformanceMonitor>>,
    last_speed_update: Instant,
    last_completed: u64,
    last_progress_update: u64,
    last_progress_time: Instant,
    last_global_progress: u64,
    seen_speed_epoch: u64,
}

impl Clone for ProgressUpdater {
    fn clone(&self) -> Self {
        Self {
            progress_sender: self.progress_sender.clone(),
            global_net_stat: self.global_net_stat.clone(),
            progress: Arc::clone(&self.progress),
            atomic_metrics: Arc::clone(&self.atomic_metrics),
            perf_monitor: self.perf_monitor.clone(),
            last_speed_update: self.last_speed_update,
            last_completed: self.last_completed,
            last_progress_update: self.last_progress_update,
            last_progress_time: self.last_progress_time,
            last_global_progress: self.last_global_progress,
            seen_speed_epoch: self.seen_speed_epoch,
        }
    }
}

impl ProgressUpdater {
    pub(crate) fn new(
        progress_sender: Option<mpsc::Sender<ProgressMessage>>,
        global_net_stat: Option<Arc<GlobalNetStat>>,
        progress: Arc<AtomicProgress>,
        atomic_metrics: Arc<AtomicMetrics>,
        perf_monitor: Option<Arc<PerformanceMonitor>>,
    ) -> Self {
        let now = Instant::now();
        let seen_speed_epoch = progress.speed_sample_epoch();
        Self {
            progress_sender,
            global_net_stat,
            progress,
            atomic_metrics,
            perf_monitor,
            last_speed_update: now,
            last_completed: 0,
            last_progress_update: 0,
            last_progress_time: now,
            last_global_progress: 0,
            seen_speed_epoch,
        }
    }

    pub fn reset(&mut self, completed_bytes: u64) {
        let now = Instant::now();
        self.last_speed_update = now;
        self.last_completed = completed_bytes;
        self.last_progress_update = completed_bytes;
        self.last_progress_time = now;
        self.last_global_progress = completed_bytes;
        self.seen_speed_epoch = self.progress.speed_sample_epoch();
    }

    pub async fn update_progress(
        &mut self,
        completed_bytes: u64,
        progress_update_threshold: u64,
        speed_update_interval_ms: u64,
    ) {
        self.update_progress_inner(
            completed_bytes,
            progress_update_threshold,
            speed_update_interval_ms,
            true,
        )
        .await;
    }

    /// Update progress accounting when another component owns the live speed
    /// estimate. The channel receives length-only messages and preserves the
    /// directly published speed value.
    pub(crate) async fn update_progress_without_speed(
        &mut self,
        completed_bytes: u64,
        progress_update_threshold: u64,
        speed_update_interval_ms: u64,
    ) {
        self.update_progress_inner(
            completed_bytes,
            progress_update_threshold,
            speed_update_interval_ms,
            false,
        )
        .await;
    }

    async fn update_progress_inner(
        &mut self,
        completed_bytes: u64,
        progress_update_threshold: u64,
        speed_update_interval_ms: u64,
        publish_speed: bool,
    ) {
        self.update_progress_inner_at(
            completed_bytes,
            progress_update_threshold,
            speed_update_interval_ms,
            publish_speed,
            Instant::now(),
        )
        .await;
    }

    async fn update_progress_inner_at(
        &mut self,
        completed_bytes: u64,
        progress_update_threshold: u64,
        speed_update_interval_ms: u64,
        publish_speed: bool,
        now: Instant,
    ) {
        if completed_bytes > self.last_global_progress {
            let delta = completed_bytes - self.last_global_progress;
            if let Some(global) = self.global_net_stat.as_ref() {
                global.update_download(delta);
            }
            self.last_global_progress = completed_bytes;
        }

        let bytes_since_update = completed_bytes.saturating_sub(self.last_progress_update);
        let time_since_update = now.saturating_duration_since(self.last_progress_time);
        // Refresh by time as well as byte count so a slow trickle after a stall
        // publishes its real rate without waiting for 256 KiB.
        if bytes_since_update < progress_update_threshold
            && (bytes_since_update == 0 || time_since_update < MIN_SPEED_SAMPLE)
        {
            return;
        }

        let elapsed = now.saturating_duration_since(self.last_speed_update);
        let current_epoch = self.progress.speed_sample_epoch();
        let speed = if !publish_speed {
            0
        } else if current_epoch != self.seen_speed_epoch || elapsed >= SPEED_STALE_AFTER {
            if elapsed >= SPEED_STALE_AFTER {
                self.progress.invalidate_speed_sample();
            }
            self.seen_speed_epoch = self.progress.speed_sample_epoch();
            self.last_speed_update = now;
            self.last_completed = completed_bytes;
            0
        } else if elapsed.as_millis() >= speed_update_interval_ms as u128 {
            let delta = completed_bytes.saturating_sub(self.last_completed);
            let sample = received_speed(delta, elapsed);
            if sample.is_some() {
                self.last_speed_update = now;
                self.last_completed = completed_bytes;
            }
            sample.unwrap_or(0)
        } else {
            0
        };

        if let Some(ref sender) = self.progress_sender {
            let update = ProgressUpdate {
                completed_bytes,
                download_speed: speed,
                upload_speed: 0,
            };
            let message = if publish_speed {
                ProgressMessage::Update {
                    update,
                    received: bytes_since_update,
                }
            } else {
                ProgressMessage::LengthOnly(update)
            };
            let _ = sender.send(message).await;
        } else {
            self.progress.set_completed_length(completed_bytes);
            if publish_speed && speed > 0 {
                self.progress.set_download_speed(speed);
                self.progress.set_upload_speed(0);
            }
        }

        if speed > 0 {
            self.atomic_metrics.record_throughput(speed);
            if let Some(ref monitor) = self.perf_monitor {
                let metrics = crate::util::perf_monitor::Metrics::new(
                    speed,
                    elapsed.as_millis() as u64,
                    0,
                    0,
                )
                .with_label("download_speed");
                monitor.record_metric("download_speed", metrics);
            }
        }

        self.last_progress_update = completed_bytes;
        self.last_progress_time = now;
    }

    pub fn last_progress_update(&self) -> u64 {
        self.last_progress_update
    }
}

#[cfg(test)]
mod tests {
    use super::ProgressUpdater;
    use crate::engine::command::ProgressMessage;
    use crate::request::global_net_stat::GlobalNetStat;
    use crate::request::request_group::{DownloadOptions, GroupId, RequestGroup};
    use crate::util::rwlock_ext::RwLockRecover;
    use std::sync::Arc;

    #[tokio::test]
    async fn restored_offset_is_not_counted_as_new_global_download_bytes() {
        let group = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(1),
            Vec::new(),
            DownloadOptions::default(),
        )));
        let global = Arc::new(GlobalNetStat::default());
        group.recover_mut().set_global_net_stat(Arc::clone(&global));
        let progress = group.recover().progress.clone();
        let mut updater = ProgressUpdater::new(
            None,
            group.recover().global_net_stat(),
            progress,
            Arc::new(crate::util::perf_monitor::AtomicMetrics::new()),
            None,
        );

        updater.reset(1024);
        updater.update_progress(1100, 4096, 1_000).await;
        updater.update_progress(1100, 4096, 1_000).await;
        updater.update_progress(1200, 4096, 1_000).await;

        assert_eq!(global.session_download_length_for_test(), 176);
    }

    #[tokio::test]
    async fn external_speed_updates_do_not_publish_a_second_speed_sample() {
        let group = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(1),
            Vec::new(),
            DownloadOptions::default(),
        )));
        let global = Arc::new(GlobalNetStat::default());
        group.recover_mut().set_global_net_stat(Arc::clone(&global));
        let progress = group.recover().progress.clone();
        progress.set_download_speed(12_345);
        let (sender, mut receiver) = tokio::sync::mpsc::channel(1);
        let mut updater = ProgressUpdater::new(
            Some(sender),
            group.recover().global_net_stat(),
            Arc::clone(&progress),
            Arc::new(crate::util::perf_monitor::AtomicMetrics::new()),
            None,
        );

        updater
            .update_progress_without_speed(4096, 1, u64::MAX)
            .await;

        assert!(matches!(
            receiver.try_recv(),
            Ok(ProgressMessage::LengthOnly(update)) if update.completed_bytes == 4096
        ));
        assert_eq!(progress.download_speed(), 12_345);
        assert_eq!(global.session_download_length_for_test(), 4096);
        assert_eq!(updater.last_progress_update(), 4096);
    }

    #[tokio::test]
    async fn stalled_fast_transfer_refreshes_on_slow_trickle_before_256kib() {
        use std::time::{Duration, Instant};

        const THRESHOLD: u64 = crate::constants::PROGRESS_UPDATE_BYTES as u64;
        const INTERVAL_MS: u64 = crate::constants::HTTP_SPEED_UPDATE_INTERVAL_MS;
        const FAST_BYTES: u64 = 10 * 1024 * 1024;
        const TRICKLE_CHUNK: u64 = 1024;

        let group = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(518),
            Vec::new(),
            DownloadOptions::default(),
        )));
        group.recover_mut().start().expect("start download");
        let progress = Arc::clone(&group.recover().progress);
        let mut updater = ProgressUpdater::new(
            None,
            None,
            Arc::clone(&progress),
            Arc::new(crate::util::perf_monitor::AtomicMetrics::new()),
            None,
        );

        let t0 = Instant::now();
        updater.last_speed_update = t0;
        updater.last_progress_time = t0;
        progress.record_network_activity_at(t0);

        // Fast transfer establishes 10 MiB/s.
        let t_fast = t0 + Duration::from_secs(1);
        progress.record_network_activity_at(t_fast);
        updater
            .update_progress_inner_at(FAST_BYTES, THRESHOLD, INTERVAL_MS, true, t_fast)
            .await;
        assert_eq!(group.recover().live_download_speed_at(t_fast), FAST_BYTES);

        // Stall past SPEED_STALE_AFTER: the row reads zero.
        let t_stalled = t_fast + super::SPEED_STALE_AFTER + Duration::from_secs(1);
        assert_eq!(group.recover().live_download_speed_at(t_stalled), 0);

        // First tiny 1 KiB chunk renews activity, well below 256 KiB: the old
        // 10 MiB/s rate must not reappear.
        let t_trickle_1 = t_stalled + Duration::from_millis(100);
        progress.record_network_activity_at(t_trickle_1);
        updater
            .update_progress_inner_at(
                FAST_BYTES + TRICKLE_CHUNK,
                THRESHOLD,
                INTERVAL_MS,
                true,
                t_trickle_1,
            )
            .await;
        assert_eq!(group.recover().live_download_speed_at(t_trickle_1), 0);

        // Second tiny 1 KiB chunk 1 s later (2 KiB total, still << 256 KiB):
        // time-based refresh publishes the real 1 KiB/s trickle.
        let t_trickle_2 = t_trickle_1 + Duration::from_secs(1);
        progress.record_network_activity_at(t_trickle_2);
        updater
            .update_progress_inner_at(
                FAST_BYTES + 2 * TRICKLE_CHUNK,
                THRESHOLD,
                INTERVAL_MS,
                true,
                t_trickle_2,
            )
            .await;
        assert_eq!(
            group.recover().live_download_speed_at(t_trickle_2),
            TRICKLE_CHUNK
        );
    }
}
