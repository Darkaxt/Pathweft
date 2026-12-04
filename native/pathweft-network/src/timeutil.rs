//! Time helpers: Unix seconds (UTC) everywhere inside the service, RFC 3339
//! strings on the API.

/// 100 ns intervals between 1601-01-01 and 1970-01-01.
const FILETIME_UNIX_EPOCH: i64 = 116_444_736_000_000_000;

/// FILETIME (100 ns since 1601, UTC) to Unix seconds.
pub fn filetime_to_unix(ft: i64) -> i64 {
    (ft - FILETIME_UNIX_EPOCH).div_euclid(10_000_000)
}

pub fn unix_to_filetime(secs: i64) -> i64 {
    secs * 10_000_000 + FILETIME_UNIX_EPOCH
}

/// Current time as FILETIME (100 ns since 1601, UTC).
pub fn now_filetime() -> i64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| (d.as_nanos() / 100) as i64).unwrap_or(0) + FILETIME_UNIX_EPOCH
}

pub fn now_unix() -> i64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0)
}

/// Days since 1970-01-01 to (year, month, day), proleptic Gregorian.
pub fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = (doy - (153 * mp + 2) / 5 + 1) as u32;
    let month = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    let year = yoe + era * 400 + if month <= 2 { 1 } else { 0 };
    (year, month, day)
}

/// (year, month, day) to days since 1970-01-01.
pub fn days_from_civil(year: i64, month: u32, day: u32) -> i64 {
    let y = if month <= 2 { year - 1 } else { year };
    let era = y.div_euclid(400);
    let yoe = y.rem_euclid(400);
    let m = month as i64;
    let doy = (153 * (if m > 2 { m - 3 } else { m + 9 }) + 2) / 5 + day as i64 - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146_097 + doe - 719_468
}

/// Unix seconds to `YYYY-MM-DDTHH:MM:SSZ`.
pub fn rfc3339(secs: i64) -> String {
    let (days, rem) = (secs.div_euclid(86_400), secs.rem_euclid(86_400));
    let (y, m, d) = civil_from_days(days);
    format!("{y:04}-{m:02}-{d:02}T{:02}:{:02}:{:02}Z", rem / 3600, rem % 3600 / 60, rem % 60)
}

/// Parses `YYYY-MM-DDTHH:MM:SS[.fff](Z|+HH:MM|-HH:MM)` or `YYYY-MM-DD` (UTC midnight).
pub fn parse_rfc3339(s: &str) -> Option<i64> {
    let s = s.trim();
    let b = s.as_bytes();
    let num = |r: std::ops::Range<usize>| -> Option<i64> { s.get(r)?.parse().ok() };
    if b.len() < 10 || b[4] != b'-' || b[7] != b'-' {
        return None;
    }
    let (y, mo, d) = (num(0..4)?, num(5..7)? as u32, num(8..10)? as u32);
    if !(1..=12).contains(&mo) || !(1..=31).contains(&d) {
        return None;
    }
    let days = days_from_civil(y, mo, d);
    if b.len() == 10 {
        return Some(days * 86_400);
    }
    if b.len() < 19 || !(b[10] == b'T' || b[10] == b't' || b[10] == b' ') || b[13] != b':' || b[16] != b':' {
        return None;
    }
    let (h, mi, se) = (num(11..13)?, num(14..16)?, num(17..19)?);
    if h > 23 || mi > 59 || se > 60 {
        return None;
    }
    let mut i = 19;
    if b.get(i) == Some(&b'.') {
        i += 1;
        while b.get(i).is_some_and(|c| c.is_ascii_digit()) {
            i += 1;
        }
    }
    let offset = match b.get(i) {
        Some(b'Z') | Some(b'z') if i + 1 == b.len() => 0,
        Some(&c @ (b'+' | b'-')) if b.len() == i + 6 && b[i + 3] == b':' => {
            let o = num(i + 1..i + 3)? * 3600 + num(i + 4..i + 6)? * 60;
            if c == b'+' { o } else { -o }
        }
        _ => return None,
    };
    Some(days * 86_400 + h * 3600 + mi * 60 + se - offset)
}

/// `YYYYMMDD` for a day number.
pub fn day_key(days: i64) -> i64 {
    let (y, m, d) = civil_from_days(days);
    y * 10_000 + m as i64 * 100 + d as i64
}

/// Day number for a `YYYYMMDD` key.
pub fn days_of_key(key: i64) -> i64 {
    days_from_civil(key / 10_000, (key / 100 % 100) as u32, (key % 100) as u32)
}

/// Local UTC offset in seconds at `secs`, from Windows' time zone rules.
#[cfg(windows)]
pub fn local_offset(secs: i64) -> i64 {
    use crate::ffi::*;
    let ft = unix_to_filetime(secs) as u64;
    let ft = FILETIME { low: ft as u32, high: (ft >> 32) as u32 };
    let mut utc = SYSTEMTIME::default();
    let mut local = SYSTEMTIME::default();
    unsafe {
        if FileTimeToSystemTime(&ft, &mut utc) == 0 || SystemTimeToTzSpecificLocalTime(std::ptr::null(), &utc, &mut local) == 0 {
            return 0;
        }
    }
    let as_secs = |s: &SYSTEMTIME| days_from_civil(s.year as i64, s.month as u32, s.day as u32) * 86_400 + s.hour as i64 * 3600 + s.minute as i64 * 60 + s.second as i64;
    as_secs(&local) - as_secs(&utc)
}

#[cfg(not(windows))]
pub fn local_offset(_secs: i64) -> i64 {
    0
}

/// Caches local offsets per UTC hour (zone rules change on hour boundaries).
#[derive(Default)]
pub struct LocalDays {
    hour: i64,
    offset: i64,
    valid: bool,
}

impl LocalDays {
    pub fn offset(&mut self, secs: i64) -> i64 {
        let h = secs.div_euclid(3600);
        if !self.valid || h != self.hour {
            self.hour = h;
            self.offset = local_offset(secs);
            self.valid = true;
        }
        self.offset
    }
    /// Local `YYYYMMDD` of `secs`.
    pub fn day(&mut self, secs: i64) -> i64 {
        day_key((secs + self.offset(secs)).div_euclid(86_400))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn civil_round_trip() {
        for days in [-1000i64, 0, 59, 60, 10_957, 20_790, 30_000] {
            let (y, m, d) = civil_from_days(days);
            assert_eq!(days_from_civil(y, m, d), days);
        }
        assert_eq!(civil_from_days(0), (1970, 1, 1));
    }

    #[test]
    fn rfc3339_round_trip_and_offsets() {
        let t = 1_796_205_601; // 2026-12-02T10:00:01Z
        assert_eq!(rfc3339(t), "2026-12-02T10:00:01Z");
        assert_eq!(parse_rfc3339("2026-12-02T10:00:01Z"), Some(t));
        assert_eq!(parse_rfc3339("2026-12-02T12:00:01+02:00"), Some(t));
        assert_eq!(parse_rfc3339("2026-12-02T10:00:01.123Z"), Some(t));
        assert_eq!(parse_rfc3339("2026-12-02"), Some(t - 36_001));
        assert_eq!(parse_rfc3339("2026-13-02"), None);
        assert_eq!(parse_rfc3339("yesterday"), None);
    }

    #[test]
    fn filetime_conversion() {
        assert_eq!(filetime_to_unix(FILETIME_UNIX_EPOCH), 0);
        assert_eq!(filetime_to_unix(unix_to_filetime(1_796_205_601) + 9_999_999), 1_796_205_601);
    }

    #[test]
    fn day_keys() {
        let d = days_from_civil(2026, 12, 2);
        assert_eq!(day_key(d), 20_261_202);
        assert_eq!(days_of_key(20_261_202), d);
    }
}
