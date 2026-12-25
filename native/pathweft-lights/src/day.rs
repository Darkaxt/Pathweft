//! AMB-17: the course of a day: sunrise and sunset, the warmth and brightness between them, and pauses. After Cycle.cs, SolarTimes.cs
//! and GammaService.cs of https://github.com/Tyrrrz/LightBulb (f7428578, MIT), by way of OfficeScreenPolicy.h of
//! Darkaxt/OpenRGB-Ambient at 2fb7f47.
use crate::{clock::DAY, config::refused};
use serde_json::{json, Value};
use std::{f64::consts::PI, io};

pub(crate) fn wrap(n: f64, range: f64) -> f64 {
    n - (n / range).floor() * range
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Tone {
    pub temperature: f64,
    pub brightness: f64,
    /// How much of the night there is, from 0 to 1. Lights with a night level of their own follow it; the screen does not.
    pub night: f64,
}

/// The screen as it is without us.
pub const PLAIN: Tone = Tone { temperature: 6600.0, brightness: 1.0, night: 0.0 };

/// When the changes begin and end, in seconds of the day.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Changes {
    pub rise: (f64, f64),
    pub set: (f64, f64),
}

/// `sun`: sunrise and sunset. `lead`: how much of the change lies on the day's side, from 0 to 1.
pub fn changes(sun: (f64, f64), length: f64, lead: f64) -> Changes {
    Changes {
        rise: (wrap(sun.0 - length * (1.0 - lead), DAY), wrap(sun.0 + length * lead, DAY)),
        set: (wrap(sun.1 - length * lead, DAY), wrap(sun.1 + length * (1.0 - lead), DAY)),
    }
}

pub fn tone(seconds: f64, sun: (f64, f64), length: f64, lead: f64, day: Tone, night: Tone) -> Tone {
    let now = wrap(seconds, DAY);
    let Changes { rise, set } = changes(sun, length, lead);
    let blend = |w: f64| Tone {
        temperature: day.temperature + (night.temperature - day.temperature) * w,
        brightness: day.brightness + (night.brightness - day.brightness) * w,
        night: w,
    };
    let within = |(from, to): (f64, f64)| length > 0.0 && wrap(now - from, DAY) + wrap(to - now, DAY) <= length + 0.000_001;
    let part = |from: f64| wrap(now - from, DAY) / length * PI / 2.0;
    if within(rise) {
        return blend(part(rise.0).cos());
    }
    if within(set) {
        return blend(part(set.0).sin());
    }
    if wrap(set.1 - now, DAY) < wrap(rise.1 - now, DAY) { Tone { night: 0.0, ..day } } else { Tone { night: 1.0, ..night } }
}

/// Sunrise and sunset at a place, in seconds of the day.
pub fn sun(latitude: f64, longitude: f64, day_of_year: i64, offset_hours: f64) -> (f64, f64) {
    let time = |rise: bool| {
        let lng = longitude / 15.0;
        let t = day_of_year as f64 + ((if rise { 6.0 } else { 18.0 }) - lng) / 24.0;
        let anomaly = 0.9856 * t - 3.289;
        let sun = wrap(anomaly + 282.634 + 1.916 * anomaly.to_radians().sin() + 0.020 * (2.0 * anomaly.to_radians()).sin(), 360.0);
        let ascension = wrap((0.91764 * sun.to_radians().tan()).atan().to_degrees(), 360.0);
        let ascension = (ascension + (sun / 90.0).floor() * 90.0 - (ascension / 90.0).floor() * 90.0) / 15.0;
        let sine = 0.39782 * sun.to_radians().sin();
        let cosine = sine.asin().cos();
        let latitude = latitude.to_radians();
        // beyond 1: the sun does not rise or set on this day
        let hours = ((90.83_f64.to_radians().cos() - sine * latitude.sin()) / (cosine * latitude.cos())).clamp(-1.0, 1.0).acos().to_degrees();
        let hours = (if rise { 360.0 - hours } else { hours }) / 15.0;
        wrap(wrap(hours + ascension - 0.06571 * t - 6.622 - lng, 24.0) + offset_hours, 24.0) * 3600.0
    };
    (time(true), time(false))
}

/// What red, green and blue are multiplied by.
pub fn gains(of: Tone) -> [f64; 3] {
    let t = of.temperature / 100.0;
    let part = |n: f64| (n / 255.0).clamp(0.0, 1.0);
    let (mut red, mut blue) = (1.0, 1.0);
    let green = if of.temperature > 6600.0 {
        red = part((t - 60.0).powf(-0.133_204_759_2) * 329.698_727_446);
        part((t - 60.0).powf(-0.075_514_849_2) * 288.122_169_528_3)
    } else {
        part(t.ln() * 99.470_802_586_1 - 161.119_568_166_1)
    };
    if of.temperature <= 1900.0 {
        blue = 0.0;
    } else if of.temperature < 6600.0 {
        blue = part((t - 10.0).ln() * 138.517_731_223_1 - 305.044_792_730_7);
    }
    [red, green, blue].map(|n| n * of.brightness)
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Until {
    #[default]
    None,
    Time,
    Sunrise,
    Forever,
}

const UNTIL: [(&str, Until); 4] = [("none", Until::None), ("duration", Until::Time), ("sunrise", Until::Sunrise), ("forever", Until::Forever)];

/// Times in milliseconds since 1970.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Pause {
    pub kind: Until,
    pub started: i64,
    pub until: i64,
}

impl Pause {
    pub fn is_active(&self, now: i64) -> bool {
        match self.kind {
            Until::None => false,
            Until::Forever => true,
            _ => now < self.until,
        }
    }

    /// It had an end, and that is over.
    pub fn is_over(&self, now: i64) -> bool {
        matches!(self.kind, Until::Time | Until::Sunrise) && !self.is_active(now)
    }

    pub fn json(&self) -> Value {
        let kind = UNTIL.iter().find(|(_, k)| *k == self.kind).map_or("none", |(name, _)| name);
        json!({"kind": kind, "started": self.started, "until": self.until})
    }

    pub fn read(of: Option<&Value>) -> io::Result<Self> {
        let Some(of) = of.filter(|v| v.is_object()) else { return Ok(Self::default()) };
        let name = of["kind"].as_str().unwrap_or("none");
        let kind = UNTIL.iter().find(|(n, _)| *n == name).map(|(_, k)| *k).ok_or_else(|| refused("a pause is not readable"))?;
        Ok(Self { kind, started: of["started"].as_i64().unwrap_or(0), until: of["until"].as_i64().unwrap_or(0) })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const DAYTIME: Tone = PLAIN;
    const NIGHT: Tone = Tone { temperature: 3600.0, brightness: 0.85, night: 1.0 };
    const HOUR: f64 = 3600.0;

    fn at(seconds: f64) -> Tone {
        tone(seconds, (7.0 * HOUR, 18.0 * HOUR), 5400.0, 0.0, DAYTIME, NIGHT)
    }

    // the cases of office_screen_policy_tests.cpp
    #[test]
    fn the_day_goes_over_into_the_night_and_back() {
        assert_eq!(at(14.0 * HOUR), DAYTIME);
        assert_eq!(at(2.0 * HOUR), NIGHT);
        let between = at(18.0 * HOUR + 1800.0);
        assert!(between.temperature > 3600.0 && between.temperature < 6600.0 && between.night > 0.0 && between.night < 1.0);
        assert!((between.brightness - (1.0 - 0.15 * between.night)).abs() < 1e-9);
        assert_eq!(at(0.0), at(86399.0));
        let no_change = tone(14.0 * HOUR, (7.0 * HOUR, 18.0 * HOUR), 0.0, 0.0, DAYTIME, NIGHT);
        assert_eq!(no_change, DAYTIME);
        let mut last: Option<Tone> = None;
        for minute in 0..=1440 {
            let new = tone(f64::from(minute) * 60.0, (26400.0, 84900.0), 5400.0, 0.0, DAYTIME, NIGHT);
            assert!(last.is_none_or(|l| (l.temperature - new.temperature).abs() < 1500.0), "a leap at {minute}");
            last = Some(new);
        }
    }

    #[test]
    fn the_change_can_lie_before_and_after_the_sun() {
        assert_eq!(changes((7.0 * HOUR, 18.0 * HOUR), HOUR, 0.0), Changes { rise: (6.0 * HOUR, 7.0 * HOUR), set: (18.0 * HOUR, 19.0 * HOUR) });
        assert_eq!(changes((7.0 * HOUR, 18.0 * HOUR), HOUR, 1.0), Changes { rise: (7.0 * HOUR, 8.0 * HOUR), set: (17.0 * HOUR, 18.0 * HOUR) });
        assert_eq!(changes((0.5 * HOUR, 23.5 * HOUR), HOUR, 0.0), Changes { rise: (23.5 * HOUR, 0.5 * HOUR), set: (23.5 * HOUR, 0.5 * HOUR) });
    }

    #[test]
    fn the_sun_is_where_the_almanac_says() {
        let cases = [
            (40.7128, -74.0060, 308, -5.0, 6.5, 16.0 + 49.0 / 60.0),
            (50.4547, 30.5238, 308, 2.0, 6.0 + 55.0 / 60.0, 16.0 + 29.0 / 60.0),
            (22.5333, 114.1333, 319, 8.0, 6.6, 17.0 + 40.0 / 60.0),
            (35.6762, 139.6503, 308, 9.0, 6.0 + 5.0 / 60.0, 16.0 + 43.0 / 60.0),
            (69.6489, 18.9551, 3, 1.0, 11.8, 11.8),
        ];
        for (latitude, longitude, day, offset, rise, set) in cases {
            let found = sun(latitude, longitude, day, offset);
            assert!((found.0 / HOUR - rise).abs() < 0.05 && (found.1 / HOUR - set).abs() < 0.05, "{latitude}: {found:?}");
        }
    }

    #[test]
    fn warm_takes_blue_away_and_brightness_counts_once() {
        let near = |a: f64, b: f64| (a - b).abs() < 0.000_001;
        let plain = gains(Tone { brightness: 0.85, ..PLAIN });
        assert!(near(plain[0], 0.85) && near(plain[1], 0.85) && near(plain[2], 0.85), "{plain:?}");
        let warm = gains(Tone { temperature: 3900.0, brightness: 0.85, night: 0.0 });
        assert!(warm[2] < warm[1] && warm[1] < warm[0] && near(warm[0], 0.85));
        assert_eq!(gains(Tone { temperature: 1900.0, ..PLAIN })[2], 0.0);
        assert!(gains(Tone { temperature: 9000.0, ..PLAIN })[0] < 1.0);
    }

    #[test]
    fn pauses_end_and_are_kept() {
        let mut pause = Pause { kind: Until::Time, started: 1000, until: 61000 };
        assert!(pause.is_active(60999) && !pause.is_active(61000) && pause.is_over(61000));
        assert_eq!(Pause::read(Some(&pause.json())).unwrap(), pause);
        pause.kind = Until::Forever;
        assert!(pause.is_active(i64::MAX) && !pause.is_over(i64::MAX));
        assert_eq!(Pause::read(None).unwrap(), Pause::default());
        assert!(!Pause::default().is_active(0) && !Pause::default().is_over(i64::MAX));
        assert!(Pause::read(Some(&json!({"kind": "whenever"}))).is_err());
    }
}
