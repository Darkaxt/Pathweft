//! Local times of archive entries (SPEC IDX-24). They are stored as the archive
//! has them and converted when a listing is read, so that they follow a change
//! of the time zone (issue 522).

use pathweft_index::{ffi, query};
use std::sync::atomic::{AtomicI16, Ordering};

const DAY: u64 = 86_400 * 10_000_000;
const MINUTE: u64 = 60 * 10_000_000;
/// The days the times of a zip can have: from 1980 to 2107, counted from 1601.
const FIRST: u64 = 138_426;
const DAYS: usize = 46_751;
/// Not asked yet, and a day on which the clock changes.
const UNKNOWN: i16 = i16::MIN;
const MIXED: i16 = i16::MAX;

/// The time zone conversions use.
#[derive(Clone, Copy)]
pub(super) struct Zone {
    /// Another value once the zone or its rules are changed.
    pub(super) key: fn() -> [u32; 43],
    pub(super) utc: fn(u64) -> u64,
}

impl Zone {
    pub(super) fn system() -> Zone {
        let key = || {
            let mut info = [0; 43];
            // SAFETY: a TIME_ZONE_INFORMATION has 172 bytes, all plain numbers.
            unsafe { ffi::GetTimeZoneInformation(&mut info) };
            info
        };
        Zone { key, utc: query::local_to_utc }
    }
}

/// Converts many times fast: Windows is asked about each day once, for all
/// searches. Asking for each time took longer than reading the listings.
pub(super) struct Times {
    /// The zone it is for.
    pub(super) key: [u32; 43],
    utc: fn(u64) -> u64,
    /// Minutes to add on each day.
    days: Vec<AtomicI16>,
}

impl Times {
    pub(super) fn new(zone: Zone) -> Times {
        Times { key: (zone.key)(), utc: zone.utc, days: (0..DAYS).map(|_| AtomicI16::new(UNKNOWN)).collect() }
    }

    pub(super) fn utc(&self, local: u64) -> u64 {
        let day = local / DAY;
        let Some(known) = day.checked_sub(FIRST).and_then(|d| self.days.get(d as usize)) else { return (self.utc)(local) };
        let mut add = known.load(Ordering::Relaxed);
        if add == UNKNOWN {
            let at = |t: u64| (self.utc)(t).wrapping_sub(t) as i64;
            let (first, last) = (at(day * DAY), at(day * DAY + DAY - 1));
            let minutes = first / MINUTE as i64;
            add = if first == last && first % MINUTE as i64 == 0 && minutes.abs() < 5000 { minutes as i16 } else { MIXED };
            known.store(add, Ordering::Relaxed);
        }
        if add == MIXED {
            return (self.utc)(local);
        }
        local.wrapping_add_signed(add as i64 * MINUTE as i64)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn times_are_converted_as_windows_does() {
        let t = Times::new(Zone::system());
        // Every 47 minutes for six years, clock changes included.
        for i in 0..67_000 {
            let local = 133_000_000_000_000_000 + i * 47 * 60 * 10_000_000 + i;
            assert_eq!(t.utc(local), query::local_to_utc(local));
        }
        for local in [0, 1, DAY, FIRST * DAY - 1, FIRST * DAY, (FIRST + DAYS as u64) * DAY - 1, (FIRST + DAYS as u64) * DAY, u64::MAX] {
            assert_eq!(t.utc(local), query::local_to_utc(local));
        }
        assert_eq!((Zone::system().key)(), (Zone::system().key)());
    }
}
