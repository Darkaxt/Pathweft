//! Local time as the day's number since 1970 and the seconds of that day. Windows knows the time zone's rules; tests bring their own.
use std::time::{SystemTime, UNIX_EPOCH};
use windows_sys::Win32::{
    Foundation::{FILETIME, SYSTEMTIME},
    System::Time::{FileTimeToSystemTime, SystemTimeToFileTime, SystemTimeToTzSpecificLocalTimeEx, TzSpecificLocalTimeToSystemTimeEx},
};

pub const DAY: f64 = 86400.0;

/// A moment on the clock at the wall.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Local {
    pub day: i64,
    pub seconds: f64,
}

pub trait Zone: Send {
    /// Milliseconds since 1970 in UTC to the clock at the wall.
    fn local(&self, ms: i64) -> Local;
    fn utc(&self, at: Local) -> i64;

    /// The day's distance to UTC in hours, at noon: a change of the clocks in the night does not move the whole day.
    fn offset(&self, day: i64) -> f64 {
        let noon = Local { day, seconds: DAY / 2.0 };
        ((day * 86_400_000 + 43_200_000) - self.utc(noon)) as f64 / 3_600_000.0
    }
}

pub fn now() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_millis() as i64)
}

/// The day's place in its year, from 1. After Howard Hinnant, as in `log`.
pub fn day_of_year(day: i64) -> i64 {
    let z = day + 719_468;
    let of_era = z.rem_euclid(146_097);
    let year_of_era = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
    // counted from the first of March
    let of_year = of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    if of_year >= 306 {
        return of_year - 305;
    }
    let year = year_of_era + z.div_euclid(146_097) * 400;
    let leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    of_year + 60 + i64::from(leap)
}

/// The time zone of this PC.
pub struct Windows;

/// Windows counts in steps of 100 ns since 1601.
const SINCE_1601: i64 = 11_644_473_600_000;

fn split(ms: i64) -> SYSTEMTIME {
    let ticks = ((ms + SINCE_1601).max(0) as u64) * 10_000;
    let file = FILETIME { dwLowDateTime: ticks as u32, dwHighDateTime: (ticks >> 32) as u32 };
    let mut parts = SYSTEMTIME::default();
    // SAFETY: both are plain values of ours
    unsafe { FileTimeToSystemTime(&file, &mut parts) };
    parts
}

fn join(parts: &SYSTEMTIME) -> i64 {
    let mut file = FILETIME::default();
    // SAFETY: both are plain values of ours
    unsafe { SystemTimeToFileTime(parts, &mut file) };
    ((u64::from(file.dwHighDateTime) << 32 | u64::from(file.dwLowDateTime)) / 10_000) as i64 - SINCE_1601
}

impl Zone for Windows {
    fn local(&self, ms: i64) -> Local {
        let (utc, mut local) = (split(ms), SYSTEMTIME::default());
        // SAFETY: null stands for the present time zone
        let wall = if unsafe { SystemTimeToTzSpecificLocalTimeEx(std::ptr::null(), &utc, &mut local) } != 0 { join(&local) } else { ms };
        Local { day: wall.div_euclid(86_400_000), seconds: wall.rem_euclid(86_400_000) as f64 / 1000.0 }
    }

    fn utc(&self, at: Local) -> i64 {
        let wall = at.day * 86_400_000 + (at.seconds * 1000.0).round() as i64;
        let (local, mut utc) = (split(wall), SYSTEMTIME::default());
        // SAFETY: null stands for the present time zone
        if unsafe { TzSpecificLocalTimeToSystemTimeEx(std::ptr::null(), &local, &mut utc) } != 0 { join(&utc) } else { wall }
    }
}

/// A zone that is always the same number of hours ahead of UTC.
#[cfg(test)]
pub(crate) struct Ahead(pub f64);

#[cfg(test)]
impl Zone for Ahead {
    fn local(&self, ms: i64) -> Local {
        let wall = ms + (self.0 * 3_600_000.0) as i64;
        Local { day: wall.div_euclid(86_400_000), seconds: wall.rem_euclid(86_400_000) as f64 / 1000.0 }
    }
    fn utc(&self, at: Local) -> i64 {
        at.day * 86_400_000 + ((at.seconds - self.0 * 3600.0) * 1000.0).round() as i64
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn days_have_their_place_in_the_year() {
        // 1970-01-01, 1970-12-31, 2000-02-29, 2000-03-01, 2000-12-31, 2026-03-01, 2026-12-25
        let days = [(0, 1), (364, 365), (11_016, 60), (11_017, 61), (11_322, 366), (20_513, 60), (20_812, 359)];
        for (day, place) in days {
            assert_eq!(day_of_year(day), place, "{day}");
        }
    }

    #[test]
    fn windows_goes_there_and_back() {
        for ms in [0, 951_782_400_123, 1_798_228_395_800] {
            let local = Windows.local(ms);
            assert!((0.0..DAY).contains(&local.seconds));
            assert!((local.day * 86_400_000 + (local.seconds * 1000.0) as i64 - ms).abs() <= 15 * 3_600_000);
            assert!((Windows.offset(local.day)).abs() <= 15.0);
        }
        // noon is never skipped or told twice
        let noon = Local { day: 20_812, seconds: DAY / 2.0 };
        assert_eq!(Windows.local(Windows.utc(noon)), noon);
        assert_eq!(Ahead(2.0).offset(20_812), 2.0);
        assert_eq!(Ahead(-5.0).local(Ahead(-5.0).utc(noon)), noon);
    }
}
