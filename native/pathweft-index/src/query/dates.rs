//! Dates in queries (`dm:`, `dc:`): date words, local days and UTC FILETIMEs.

/// Days since 1970-01-01 of a proleptic Gregorian date.
pub fn days_from_civil(y: i64, m: i64, d: i64) -> i64 {
    let y = if m <= 2 { y - 1 } else { y };
    let era = y.div_euclid(400);
    let yoe = y - era * 400;
    let mp = (m + 9) % 12;
    let doy = (153 * mp + 2) / 5 + d - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146_097 + doe - 719_468
}

pub fn civil_from_days(z: i64) -> (i64, i64, i64) {
    let z = z + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    (if m <= 2 { yoe + era * 400 + 1 } else { yoe + era * 400 }, m, d)
}

/// The local days `lo..hi` that one date word covers.
fn date_period(w: &str, today: i64) -> Option<(i64, i64)> {
    let (y, m, _) = civil_from_days(today);
    let monday = today - (today + 3).rem_euclid(7); // 1970-01-01 was a Thursday
    let month = |y: i64, m: i64| {
        let (ny, nm) = if m == 12 { (y + 1, 1) } else { (y, m + 1) };
        (days_from_civil(y, m, 1), days_from_civil(ny, nm, 1))
    };
    Some(match w {
        "today" => (today, today + 1),
        "yesterday" => (today - 1, today),
        "thisweek" => (monday, monday + 7),
        "lastweek" => (monday - 7, monday),
        "thismonth" => month(y, m),
        "lastmonth" => if m == 1 { month(y - 1, 12) } else { month(y, m - 1) },
        "thisyear" => (days_from_civil(y, 1, 1), days_from_civil(y + 1, 1, 1)),
        "lastyear" => (days_from_civil(y - 1, 1, 1), days_from_civil(y, 1, 1)),
        _ => {
            let parts: Vec<&str> = w.split(['-', '/']).collect();
            let num = |s: &str, len: std::ops::RangeInclusive<usize>| (len.contains(&s.len()) && s.bytes().all(|b| b.is_ascii_digit())).then(|| s.parse::<i64>().ok()).flatten();
            match parts.as_slice() {
                [ys] => {
                    let y = num(ys, 4..=4)?;
                    (days_from_civil(y, 1, 1), days_from_civil(y + 1, 1, 1))
                }
                [ys, ms] => {
                    let (y, m) = (num(ys, 4..=4)?, num(ms, 1..=2)?);
                    if !(1..=12).contains(&m) {
                        return None;
                    }
                    month(y, m)
                }
                [ys, ms, ds] => {
                    let (y, m, d) = (num(ys, 4..=4)?, num(ms, 1..=2)?, num(ds, 1..=2)?);
                    let day = days_from_civil(y, m, d);
                    if !(1..=12).contains(&m) || civil_from_days(day) != (y, m, d) {
                        return None;
                    }
                    (day, day + 1)
                }
                _ => return None,
            }
        }
    })
}

/// Parses a `dm:`/`dc:` argument into local days `lo..hi` (`i64::MIN`/`MAX`
/// for open ends): a date word, `a..b`, or `>`, `>=`, `<`, `<=`, `=` a date.
pub(super) fn parse_date(arg: &str, today: i64) -> Result<(i64, i64), String> {
    let bad = || {
        format!(
            "Unsupported date '{arg}'. Use dm:today, yesterday, thisweek, lastweek, thismonth, lastmonth, thisyear, lastyear, \
             YYYY, YYYY-MM or YYYY-MM-DD, a range a..b, or >, >=, <, <= a date."
        )
    };
    let a = arg.trim().to_ascii_lowercase();
    let period = |w: &str| date_period(w.trim(), today).ok_or_else(bad);
    if let Some((x, y)) = a.split_once("..") {
        let (lo, _) = period(x)?;
        let (_, hi) = period(y)?;
        return Ok((lo, hi));
    }
    for (op, rest) in [(">=", a.strip_prefix(">=")), ("<=", a.strip_prefix("<=")), (">", a.strip_prefix('>')), ("<", a.strip_prefix('<')), ("=", a.strip_prefix('='))] {
        if let Some(r) = rest {
            let (lo, hi) = period(r)?;
            return Ok(match op {
                ">=" => (lo, i64::MAX),
                ">" => (hi, i64::MAX),
                "<=" => (i64::MIN, hi),
                "<" => (i64::MIN, lo),
                _ => (lo, hi),
            });
        }
    }
    period(&a)
}
