//! The time zone of a query. It is read from Windows once, with its rules for
//! each year, and everything converted for one query uses that: asked for each
//! time, Windows would answer with a zone changed meanwhile (issue 522).

use super::dates::{civil_from_days, days_from_civil};
use std::sync::{Arc, Mutex, PoisonError};

const DAY: u64 = 86_400 * 10_000_000;
/// 1970-01-01 counted from 1601-01-01.
const EPOCH: i64 = 134_774;
/// The years a zip can have; others have the rules of the nearest one.
const FIRST: i64 = 1980;
const LAST: i64 = 2107;

/// A `DYNAMIC_TIME_ZONE_INFORMATION`: the zone, and its rules of this year.
pub type ZoneKey = [u32; 108];
/// A `TIME_ZONE_INFORMATION`: rules without the name of the zone they are of.
type Rules = [u32; 43];

pub struct Zone {
    key: ZoneKey,
    years: Vec<Rules>,
}

impl Zone {
    /// The zone Windows uses now.
    pub fn read() -> ZoneKey {
        sys::zone()
    }

    pub fn new(key: ZoneKey) -> Zone {
        Zone { key, years: (FIRST..=LAST).map(|y| sys::rules(&key, y as u16)).collect() }
    }

    /// The zone Windows uses now, with its rules.
    pub fn current() -> Arc<Zone> {
        static LAST: Mutex<Option<Arc<Zone>>> = Mutex::new(None);
        let key = Zone::read();
        let mut last = LAST.lock().unwrap_or_else(PoisonError::into_inner);
        match &*last {
            Some(z) if z.key == key => z.clone(),
            _ => last.insert(Arc::new(Zone::new(key))).clone(),
        }
    }

    pub fn key(&self) -> &ZoneKey {
        &self.key
    }

    /// A wall-clock time without a zone, given as a FILETIME, as UTC by the
    /// rules for its year. Unchanged if Windows cannot convert it.
    pub fn utc(&self, local: u64) -> u64 {
        to_utc(local, |year| Some(&self.years[(year.clamp(FIRST, LAST) - FIRST) as usize]))
    }

    /// UTC FILETIME of local midnight starting `day` (since 1970-01-01); open
    /// ends map to 1 (so an unknown time, 0, never matches) and `u64::MAX`.
    pub(super) fn midnight(&self, day: i64) -> u64 {
        match day {
            i64::MIN => 1,
            i64::MAX => u64::MAX,
            _ => self.utc(day.saturating_add(EPOCH).max(0) as u64 * DAY).max(1),
        }
    }

    /// The local day at this UTC FILETIME.
    fn day_at(&self, utc: u64) -> i64 {
        let day = (utc / DAY) as i64 - EPOCH;
        (day - 1..=day + 1).rev().find(|&d| self.midnight(d) <= utc).unwrap_or(day)
    }
}

/// What the date words of one query mean.
#[derive(Clone)]
pub struct Calendar {
    pub(super) zone: Arc<Zone>,
    /// Today's local date (days since 1970-01-01).
    pub(super) today: i64,
}

impl Calendar {
    pub(super) fn now(zone: Arc<Zone>) -> Calendar {
        let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_nanos() as u64 / 100);
        Calendar { today: zone.day_at(now + EPOCH as u64 * DAY), zone }
    }
}

/// `rules` gives those for a year.
fn to_utc<'a>(local: u64, rules: impl FnOnce(i64) -> Option<&'a Rules>) -> u64 {
    if local == 0 {
        return 0;
    }
    let (y, m, d) = civil_from_days((local / DAY) as i64 - EPOCH);
    if !(1602..=30_000).contains(&y) {
        return local;
    }
    debug_assert_eq!(days_from_civil(y, m, d) + EPOCH, (local / DAY) as i64);
    let s = local % DAY / 10_000_000;
    sys::utc(rules(y), [y, m, d, (s / 3600) as i64, (s / 60 % 60) as i64, (s % 60) as i64].map(|v| v as u16)).map_or(local, |t| t + local % 10_000_000)
}

#[cfg(windows)]
mod sys {
    use super::{Rules, ZoneKey};
    use crate::ffi::{GetDynamicTimeZoneInformation, GetTimeZoneInformationForYear, SystemTimeToFileTime, TzSpecificLocalTimeToSystemTime, FILETIME, SYSTEMTIME};

    pub fn zone() -> ZoneKey {
        let mut key = [0; 108];
        // SAFETY: the structure has 432 bytes, all plain numbers.
        unsafe { GetDynamicTimeZoneInformation(&mut key) };
        key
    }

    pub fn rules(key: &ZoneKey, year: u16) -> Rules {
        let mut own = [0; 43];
        own.copy_from_slice(&key[..43]);
        // The name of the zone begins at 43. Without one, or with the clock not
        // set to follow summer time, the rules are the same for every year.
        if key[43] & 0xffff == 0 || key[107] & 0xff != 0 {
            return own;
        }
        let mut of_year = [0; 43];
        // SAFETY: as above; the rules have 172 bytes.
        if unsafe { GetTimeZoneInformationForYear(year, key, &mut of_year) } == 0 { own } else { of_year }
    }

    /// Without rules by those of the zone Windows uses now (tests).
    pub fn utc(rules: Option<&Rules>, [year, month, day, hour, minute, second]: [u16; 6]) -> Option<u64> {
        let local = SYSTEMTIME { year, month, day, hour, minute, second, ..Default::default() };
        let (mut utc, mut ft) = (SYSTEMTIME::default(), FILETIME::default());
        let rules = rules.map_or(std::ptr::null(), |r| r.as_ptr().cast());
        // SAFETY: null, or a whole TIME_ZONE_INFORMATION.
        let done = unsafe { TzSpecificLocalTimeToSystemTime(rules, &local, &mut utc) != 0 && SystemTimeToFileTime(&utc, &mut ft) != 0 };
        done.then(|| ft.value())
    }
}

#[cfg(not(windows))]
mod sys {
    use super::{Rules, ZoneKey};

    pub fn zone() -> ZoneKey {
        [0; 108]
    }

    pub fn rules(_: &ZoneKey, _: u16) -> Rules {
        [0; 43]
    }

    pub fn utc(_: Option<&Rules>, _: [u16; 6]) -> Option<u64> {
        None
    }
}

/// A zone Windows knows, by its English name (tests).
#[cfg(windows)]
#[doc(hidden)]
pub fn zone_named(name: &str) -> Option<ZoneKey> {
    let mut key = [0; 108];
    let mut i = 0;
    // SAFETY: the structure has 432 bytes, all plain numbers.
    while unsafe { crate::ffi::EnumDynamicTimeZoneInformation(i, &mut key) } == 0 {
        let is: Vec<u16> = key[43..107].iter().flat_map(|w| [*w as u16, (w >> 16) as u16]).take_while(|c| *c != 0).collect();
        if String::from_utf16_lossy(&is) == name {
            return Some(key);
        }
        i += 1;
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    const HOUR: u64 = DAY / 24;

    fn at(y: i64, m: i64, d: i64, hour: u64) -> u64 {
        (days_from_civil(y, m, d) + EPOCH) as u64 * DAY + hour * HOUR
    }

    #[test]
    fn the_current_zone_converts_as_windows_does() {
        let z = Zone::current();
        assert!(*z.key() == Zone::read() && Arc::ptr_eq(&z, &Zone::current()));
        let windows = |t: u64| to_utc(t, |_| None);
        // Every 47 minutes for six years, clock changes included.
        for i in 0..67_000 {
            let local = 133_000_000_000_000_000 + i * 47 * 60 * 10_000_000 + i;
            assert_eq!(z.utc(local), windows(local));
        }
        for local in [0, 1, DAY, at(1980, 1, 1, 0), at(2107, 12, 31, 23), u64::MAX] {
            assert_eq!(z.utc(local), windows(local));
        }
    }

    /// Issue 522: every year by its own rules, whatever zone Windows uses.
    #[test]
    fn a_zone_brings_its_rules_along() {
        let of = |name| Zone::new(zone_named(name).unwrap());
        let (pacific, tokyo) = (of("Pacific Standard Time"), of("Tokyo Standard Time"));
        // Summer time began in April until 2006, in March since.
        for (y, m, hours) in [(2006, 1, 8), (2006, 3, 8), (2006, 7, 7), (2026, 1, 8), (2026, 3, 7), (2026, 7, 7), (2150, 7, 7)] {
            let t = at(y, m, 20, 12);
            assert_eq!((pacific.utc(t), tokyo.utc(t)), (t + hours * HOUR, t - 9 * HOUR), "{y}-{m}");
        }
        // The day the clock changes, at two.
        assert_eq!([1, 3].map(|h| pacific.utc(at(2026, 3, 8, h))), [at(2026, 3, 8, 9), at(2026, 3, 8, 10)]);
        let day = days_from_civil(2026, 7, 1);
        assert_eq!(tokyo.midnight(day), at(2026, 6, 30, 15));
        assert_eq!([14, 15].map(|h| tokyo.day_at(at(2026, 6, 30, h))), [day - 1, day]);
        assert_eq!([6, 7].map(|h| pacific.day_at(at(2026, 7, 1, h))), [day - 1, day]);
        assert_eq!([i64::MIN, -EPOCH - 500, i64::MAX].map(|d| tokyo.midnight(d)), [1, 1, u64::MAX]);
    }
}
