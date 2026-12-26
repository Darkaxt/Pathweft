//! The one rule for a published download speed (Pathweft DL-51): only bytes received in this run count,
//! over at least half a second.

use std::time::{Duration, Instant};

/// A few milliseconds turn one network read into gigabytes a second.
pub(crate) const MIN_SPEED_SAMPLE: Duration =
    Duration::from_millis(crate::constants::HTTP_SPEED_UPDATE_INTERVAL_MS);

/// A sample is taken when bytes arrive, so the last one stays when no more
/// come. The time is that of the segment and torrent speed windows.
pub(crate) const SPEED_STALE_AFTER: Duration = Duration::from_secs(10);

/// Bytes a second, or nothing while the time is too short to tell. `received` is without what a continued file already had.
pub(crate) fn received_speed(received: u64, elapsed: Duration) -> Option<u64> {
    (elapsed >= MIN_SPEED_SAMPLE).then(|| (received as f64 / elapsed.as_secs_f64()) as u64)
}

/// Speed samples of a transfer that counts its progress from the start of the file.
pub(crate) struct ReceivedSpeed {
    started: Instant,
    already_there: u64,
    last_sample: Instant,
    last_completed: u64,
}

impl ReceivedSpeed {
    pub(crate) fn new(already_there: u64, now: Instant) -> Self {
        Self {
            started: now,
            already_there,
            last_sample: now,
            last_completed: already_there,
        }
    }

    /// The speed since the last sample, once that is long enough ago; after a long idle time it is zero and a new one starts.
    pub(crate) fn sample(&mut self, completed: u64, now: Instant) -> Option<u64> {
        if now.saturating_duration_since(self.last_sample) >= SPEED_STALE_AFTER {
            self.last_sample = now;
            self.last_completed = completed;
            return Some(0); // or the speed from before the idle time would stay
        }
        let speed = received_speed(
            completed.saturating_sub(self.last_completed),
            now.saturating_duration_since(self.last_sample),
        )?;
        self.last_sample = now;
        self.last_completed = completed;
        Some(speed)
    }

    /// The average of this run.
    pub(crate) fn average(&self, completed: u64, now: Instant) -> Option<u64> {
        received_speed(
            completed.saturating_sub(self.already_there),
            now.saturating_duration_since(self.started),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const MIB: u64 = 1024 * 1024;
    const THERE: u64 = 5 * 1024 * MIB;

    #[test]
    fn a_continued_file_counts_only_what_arrived() {
        let start = Instant::now();
        let mut speed = ReceivedSpeed::new(THERE, start);
        let second = start + Duration::from_secs(1);
        assert_eq!(speed.sample(THERE + 2 * MIB, second), Some(2 * MIB));
        let third = second + Duration::from_secs(1);
        assert_eq!(speed.sample(THERE + 5 * MIB, third), Some(3 * MIB));
        assert_eq!(
            speed.average(THERE + 5 * MIB, third),
            Some(5 * MIB / 2),
            "the end of a continued file is the average of this run"
        );
    }

    #[test]
    fn a_short_sample_is_not_published_and_its_bytes_are_kept() {
        let start = Instant::now();
        let mut speed = ReceivedSpeed::new(0, start);
        assert_eq!(speed.sample(MIB, start + Duration::from_millis(3)), None);
        assert_eq!(speed.average(MIB, start + Duration::from_millis(3)), None);
        assert_eq!(speed.sample(MIB, start + Duration::from_millis(499)), None);
        assert_eq!(
            speed.sample(MIB, start + Duration::from_millis(500)),
            Some(2 * MIB)
        );
    }

    #[test]
    fn bytes_from_before_an_idle_time_are_no_speed() {
        let start = Instant::now();
        let mut speed = ReceivedSpeed::new(0, start);
        assert_eq!(speed.sample(8192, start + Duration::from_millis(100)), None);
        let late = start + Duration::from_secs(11);
        assert_eq!(speed.sample(9216, late), Some(0));
        assert_eq!(
            speed.sample(10240, late + Duration::from_secs(1)),
            Some(1024)
        );
        assert_eq!(
            speed.average(9216, late),
            Some(837),
            "the average of the run keeps them"
        );
    }

    #[test]
    fn a_restart_from_zero_does_not_underflow() {
        let start = Instant::now();
        let mut speed = ReceivedSpeed::new(THERE, start);
        let later = start + Duration::from_secs(1);
        assert_eq!(speed.average(MIB, later), Some(0));
        assert_eq!(speed.sample(MIB, later), Some(0));
        assert_eq!(
            speed.sample(3 * MIB, later + Duration::from_secs(1)),
            Some(2 * MIB)
        );
    }
}
