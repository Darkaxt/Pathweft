//! AMB-16: how bright each light is: all lights, each light, fullscreen programs, night. Each level multiplies the others.
use crate::config::Settings;

/// The three channels of a display's gamma table.
pub type Ramp = [[u16; 256]; 3];

/// The brightness a dimmer has put into the gamma table, from 0 to 1. The strongest channel counts, so a warm screen does not
/// change the hue of the lights. `None`: a colour profile's curve, which says nothing about brightness.
pub fn ramp_brightness(ramp: &Ramp) -> Option<f64> {
    let mut strongest: f64 = 0.0;
    for channel in ramp {
        let slope = f64::from(channel[254]) / 254.0;
        // programs that dim the screen move the last value by a few steps to make the driver take the table
        if channel.iter().enumerate().any(|(i, v)| (f64::from(*v) - slope * i as f64).abs() > 8.0) {
            return None;
        }
        strongest = strongest.max(slope * 255.0 / 65535.0);
    }
    Some(strongest.clamp(0.0, 1.0))
}

/// The display's brightness as last seen. A table that cannot be read or understood leaves it as it was.
#[derive(Clone, Debug, PartialEq)]
pub struct Display {
    pub name: String,
    pub factor: f64,
    /// The factor has been read from this display; it is not just the one to begin with.
    pub valid: bool,
    pub error: Option<String>,
}

impl Default for Display {
    fn default() -> Self {
        Self { name: String::new(), factor: 1.0, valid: false, error: None }
    }
}

impl Display {
    pub fn see(&mut self, name: &str, ramp: Result<Ramp, String>) {
        if self.name != name {
            *self = Self { name: name.to_owned(), ..Self::default() };
        }
        let seen = ramp.and_then(|r| ramp_brightness(&r).ok_or_else(|| "the gamma table is a colour profile's".to_owned()));
        match seen {
            Ok(factor) => (self.factor, self.valid, self.error) = (factor, true, None),
            Err(e) => self.error = Some(e),
        }
    }
}

/// The program that fills the main display, if one does.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Fullscreen(pub Option<String>);

/// A light's level without day and night.
pub fn own(settings: &Settings, fullscreen: &Fullscreen, id: &str) -> f64 {
    let program = fullscreen.0.as_ref().map(|program| {
        settings.programs.get(program).and_then(|levels| levels.get(id)).copied().unwrap_or(settings.fullscreen_level)
    });
    settings.level / 100.0 * program.unwrap_or(100.0) / 100.0 * settings.levels.get(id).copied().unwrap_or(100.0) / 100.0
}

/// `night`: how much of the night there is, from 0 to 1, while Pathweft warms the screen. A light with a level for the night
/// goes there along with it; every other one follows the display.
pub fn day_and_night(settings: &Settings, id: &str, night: Option<f64>, display: f64) -> f64 {
    match (night, settings.night_levels.get(id)) {
        (Some(night), Some(level)) => 1.0 + (level / 100.0 - 1.0) * night,
        _ if settings.follow_display => display,
        _ => 1.0,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn ramp(factors: [f64; 3]) -> Ramp {
        factors.map(|f| std::array::from_fn(|i| (i as f64 * 257.0 * f).round() as u16))
    }

    #[test]
    fn a_dimmed_display_is_told_from_a_profile() {
        assert!((ramp_brightness(&ramp([1.0; 3])).unwrap() - 1.0).abs() < 1e-3);
        assert!((ramp_brightness(&ramp([0.5; 3])).unwrap() - 0.5).abs() < 1e-3);
        // warm: red stays
        assert!((ramp_brightness(&ramp([0.8, 0.6, 0.3])).unwrap() - 0.8).abs() < 1e-3);
        let mut nudged = ramp([0.7; 3]);
        nudged[0][255] += 4;
        assert!((ramp_brightness(&nudged).unwrap() - 0.7).abs() < 1e-3);
        let curve: Ramp = [std::array::from_fn(|i| ((i as f64 / 255.0).powf(1.2) * 65535.0) as u16); 3];
        assert_eq!(ramp_brightness(&curve), None);
        assert_eq!(ramp_brightness(&[[0; 256]; 3]), Some(0.0));
    }

    #[test]
    fn an_unreadable_table_leaves_the_brightness() {
        let mut d = Display::default();
        d.see("one", Ok(ramp([0.5; 3])));
        d.see("one", Err("refused".into()));
        assert!((d.factor - 0.5).abs() < 1e-3 && d.error.is_some() && d.valid, "the last one still counts");
        d.see("two", Err("refused".into()));
        assert_eq!((d.factor, d.valid), (1.0, false), "nothing has been read yet");
        d.see("two", Ok(ramp([0.25; 3])));
        assert!((d.factor - 0.25).abs() < 1e-3 && d.error.is_none());
    }

    #[test]
    fn levels_multiply_and_a_programs_level_replaces_the_shared_one() {
        let s = Settings::read(&json!({"lighting_intensity": 50, "device_intensity": {"a": 40}, "fullscreen_intensity": 50,
            "fullscreen_profiles": {"player.exe": {"a": 30, "b": 0}}}))
        .unwrap();
        let near = |a: f64, b: f64| assert!((a - b).abs() < 1e-9, "{a} {b}");
        let (none, player, other) = (Fullscreen(None), Fullscreen(Some("player.exe".into())), Fullscreen(Some("game.exe".into())));
        near(own(&s, &none, "a"), 0.2);
        near(own(&s, &none, "c"), 0.5);
        near(own(&s, &player, "a"), 0.06);
        near(own(&s, &player, "b"), 0.0);
        near(own(&s, &player, "c"), 0.25);
        near(own(&s, &other, "a"), 0.1);
    }

    #[test]
    fn a_night_level_fades_in_and_the_others_follow_the_display() {
        let s = Settings::read(&json!({"device_night_level": {"a": 50}})).unwrap();
        assert_eq!([0.0, 0.5, 1.0].map(|n| day_and_night(&s, "a", Some(n), 0.85)), [1.0, 0.75, 0.5]);
        assert_eq!(day_and_night(&s, "a", None, 0.85), 0.85);
        assert_eq!(day_and_night(&s, "b", Some(1.0), 0.85), 0.85);
        let still = Settings::read(&json!({"follow_display_brightness": false})).unwrap();
        assert_eq!(day_and_night(&still, "b", Some(1.0), 0.85), 1.0);
    }
}
