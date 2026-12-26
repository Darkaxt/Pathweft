use std::{
    sync::Arc,
    time::{Duration, Instant},
};

use crate::engine::bittorrent::peer::stats::SpeedWindow;
use crate::request::request_group::AtomicProgress;
use crate::util::received_speed::MIN_SPEED_SAMPLE;

const SAMPLE_INTERVAL: Duration = MIN_SPEED_SAMPLE;

struct DownloadSpeedSampler {
    last_sample: Instant,
    window: SpeedWindow,
}

impl DownloadSpeedSampler {
    fn new(now: Instant) -> Self {
        Self {
            last_sample: now,
            window: SpeedWindow::default(),
        }
    }

    fn record(&mut self, bytes: u64, now: Instant) {
        if bytes == 0 {
            return;
        }

        self.window.record(bytes, now);
    }

    /// Nothing while the window is too short to tell.
    fn speed_at(&mut self, now: Instant) -> Option<u64> {
        self.last_sample = now;
        match self.window.age_at(now) {
            Some(age) if age < MIN_SPEED_SAMPLE => None,
            _ => Some(self.window.speed_at(now)),
        }
    }

    fn next_deadline(&self) -> Option<Instant> {
        self.window
            .has_samples_at(self.last_sample)
            .then_some(self.last_sample + SAMPLE_INTERVAL)
    }
}

pub(crate) fn spawn(progress: Arc<AtomicProgress>) -> tokio::task::JoinHandle<()> {
    // Clear any leftover bytes from an earlier run before new producers start.
    let _ = progress.take_download_payload_bytes();
    let signal = progress.download_rate_signal();
    tokio::spawn(async move {
        let mut sampler = DownloadSpeedSampler::new(Instant::now());
        loop {
            let notified = signal.notified();
            tokio::pin!(notified);
            notified.as_mut().enable();

            let now = Instant::now();
            let bytes = progress.take_download_payload_bytes();
            sampler.record(bytes, now);
            if let Some(speed) = sampler.speed_at(now) {
                progress.set_download_speed(speed);
            }

            if let Some(deadline) = sampler.next_deadline() {
                tokio::select! {
                    _ = tokio::time::sleep_until(tokio::time::Instant::from_std(deadline)) => {}
                    _ = &mut notified => {}
                }
            } else {
                notified.await;
            }
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_first_block_is_not_a_speed() {
        let start = Instant::now();
        let mut sampler = DownloadSpeedSampler::new(start);
        assert_eq!(sampler.speed_at(start), Some(0));

        sampler.record(16 * 1024, start);
        assert_eq!(sampler.speed_at(start), None);
        assert_eq!(sampler.speed_at(start + Duration::from_millis(499)), None);
        assert_eq!(sampler.speed_at(start + SAMPLE_INTERVAL), Some(32 * 1024));
        assert_eq!(sampler.speed_at(start + Duration::from_secs(11)), Some(0));
    }

    #[tokio::test]
    async fn queued_payload_from_previous_run_is_not_counted_by_idle_next_run() {
        let progress = Arc::new(AtomicProgress::new());

        // Simulate a block recorded just before the prior run's reporter stopped.
        progress.record_download_payload(64 * 1024);

        let reporter = spawn(Arc::clone(&progress));
        tokio::time::sleep(SAMPLE_INTERVAL + Duration::from_millis(100)).await;
        assert_eq!(progress.download_speed(), 0);

        reporter.abort();
        let _ = reporter.await;
    }
}
