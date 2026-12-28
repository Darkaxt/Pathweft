//! Local times of archive entries (SPEC IDX-24). They are stored as the archive
//! has them and converted when a listing is read, so that they follow a change
//! of the time zone (issue 522).

use pathweft_index::query::Zone;
use std::sync::atomic::{AtomicI16, Ordering};
use std::sync::Arc;

const DAY: u64 = 86_400 * 10_000_000;
const MINUTE: u64 = 60 * 10_000_000;
/// The days the times of a zip can have: from 1980 to 2107, counted from 1601.
const FIRST: u64 = 138_426;
const DAYS: usize = 46_751;
/// Not asked yet, and a day on which the clock changes.
const UNKNOWN: i16 = i16::MIN;
const MIXED: i16 = i16::MAX;

/// Converts many times fast: Windows is asked about each day once, for all
/// searches. Asking for each time took longer than reading the listings.
pub(super) struct Times {
    pub(super) zone: Arc<Zone>,
    /// Minutes to add on each day.
    days: Vec<AtomicI16>,
}

impl Times {
    pub(super) fn new(zone: Arc<Zone>) -> Times {
        Times { zone, days: (0..DAYS).map(|_| AtomicI16::new(UNKNOWN)).collect() }
    }

    pub(super) fn utc(&self, local: u64) -> u64 {
        let day = local / DAY;
        let Some(known) = day.checked_sub(FIRST).and_then(|d| self.days.get(d as usize)) else { return self.zone.utc(local) };
        let mut add = known.load(Ordering::Relaxed);
        if add == UNKNOWN {
            let at = |t: u64| self.zone.utc(t).wrapping_sub(t) as i64;
            let (first, last) = (at(day * DAY), at(day * DAY + DAY - 1));
            let minutes = first / MINUTE as i64;
            add = if first == last && first % MINUTE as i64 == 0 && minutes.abs() < 5000 { minutes as i16 } else { MIXED };
            known.store(add, Ordering::Relaxed);
        }
        if add == MIXED {
            return self.zone.utc(local);
        }
        local.wrapping_add_signed(add as i64 * MINUTE as i64)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use pathweft_index::query::zone_named;

    #[test]
    fn days_are_converted_as_single_times_are() {
        for zone in [Zone::current(), Arc::new(Zone::new(zone_named("Pacific Standard Time").unwrap()))] {
            let t = Times::new(zone.clone());
            // Every 47 minutes for six years, clock changes included.
            for i in 0..67_000 {
                let local = 133_000_000_000_000_000 + i * 47 * 60 * 10_000_000 + i;
                assert_eq!(t.utc(local), zone.utc(local));
            }
            for local in [0, 1, DAY, FIRST * DAY - 1, FIRST * DAY, (FIRST + DAYS as u64) * DAY - 1, (FIRST + DAYS as u64) * DAY, u64::MAX] {
                assert_eq!(t.utc(local), zone.utc(local));
            }
        }
    }
}
