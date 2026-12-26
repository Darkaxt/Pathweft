//! AMB-28, AMB-45: the effects a light has in itself, and one of them as a page chose it.
use super::Rgb;
use crate::config::{refused, MOST_LIGHTS};
use serde_json::{json, Value};
use std::io;

/// Shows again what is stored in the light, for one that shows an effect only as long as we hold it.
pub const STORED: &str = "stored";
/// One colour for each LED, held by the engine.
pub const LEDS: &str = "leds";

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Effect {
    pub id: String,
    pub name: String,
    /// Number of speed steps; 0: it has no speed to choose.
    pub speeds: u8,
    /// Its highest brightness; 0: it has none to choose.
    pub brightness: u8,
    /// How many colours it takes.
    pub colours: usize,
    /// How many per-LED colours it takes; 0: not a per-LED effect.
    pub leds: usize,
    /// Its colours can be left to the light.
    pub random: bool,
    pub directions: &'static [&'static str],
}

impl Effect {
    pub fn new(id: &str, name: &str) -> Self {
        Self { id: id.to_owned(), name: name.to_owned(), ..Self::default() }
    }

    pub fn per_led(count: usize) -> Self {
        Self { leds: count, ..Self::new(LEDS, "A colour for each LED") }
    }

    pub fn json(&self) -> Value {
        json!({
            "id": self.id, "name": self.name, "speed": self.speeds > 0, "speeds": self.speeds,
            "brightness": self.brightness, "colours": self.colours, "leds": self.leds,
            "random": self.random, "directions": self.directions,
        })
    }
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Choice {
    pub id: String,
    /// 1 to `Effect::speeds`, or 0 when unspecified / the effect has no speed.
    pub speed: u8,
    pub brightness: u8,
    /// Empty: left to the light, or it takes none.
    pub colours: Vec<Rgb>,
    /// One colour per LED, for `LEDS`.
    pub leds: Vec<Rgb>,
    pub direction: String,
    /// True only when read from an old stored entry (before `speeds` > 3 existed).
    pub legacy_speed: bool,
}

fn colour(text: &Value) -> Option<Rgb> {
    let text = text.as_str().filter(|t| t.len() == 6 && t.bytes().all(|b| b.is_ascii_hexdigit()))?;
    let part = |at: usize| u8::from_str_radix(&text[at..at + 2], 16).ok();
    Some(Rgb(part(0)?, part(2)?, part(4)?))
}

impl Choice {
    /// Without knowing yet what the light can do.
    pub fn read(of: &Value) -> io::Result<Self> {
        let id = of["id"].as_str().filter(|t| (1..=200).contains(&t.len())).ok_or_else(|| refused("which effect is not said"))?;
        let number = |key: &str, usual: u64, most: u64| match &of[key] {
            Value::Null => Ok(usual as u8),
            n => n.as_u64().filter(|n| *n <= most).map(|n| n as u8).ok_or_else(|| refused("a value of the effect is out of its range")),
        };
        let colours = match &of["colours"] {
            Value::Null => Vec::new(),
            all => {
                let all = all.as_array().filter(|a| a.len() <= 8).ok_or_else(|| refused("the colours of the effect are not readable"))?;
                all.iter().map(colour).collect::<Option<_>>().ok_or_else(|| refused("the colours of the effect are not readable"))?
            }
        };
        let leds = match &of["leds"] {
            Value::Null => Vec::new(),
            all => {
                let all = all.as_array().filter(|a| a.len() <= MOST_LIGHTS).ok_or_else(|| refused("the LED colours of the effect are not readable"))?;
                all.iter().map(colour).collect::<Option<_>>().ok_or_else(|| refused("the LED colours of the effect are not readable"))?
            }
        };
        let direction = of["direction"].as_str().unwrap_or_default().to_owned();
        Ok(Self { id: id.to_owned(), speed: number("speed", 0, 255)?, brightness: number("brightness", 100, 100)?, colours, leds, direction, legacy_speed: false })
    }

    pub fn json(&self) -> Value {
        let hex = |all: &[Rgb]| all.iter().map(|c| format!("{:02X}{:02X}{:02X}", c.0, c.1, c.2)).collect::<Vec<_>>();
        json!({
            "id": self.id, "speed": self.speed, "brightness": self.brightness,
            "colours": hex(&self.colours), "leds": hex(&self.leds), "direction": self.direction,
        })
    }

    /// As this light can show it. An error: it has no such effect, or a value is out of range.
    pub fn fitted(mut self, all: &[Effect]) -> io::Result<Self> {
        let effect = all.iter().find(|e| e.id == self.id).ok_or_else(|| refused("the light does not have this effect"))?;
        if self.legacy_speed {
            self.legacy_speed = false;
            if effect.speeds > 3 {
                // old 1/2/3 were slow/medium/fast; map to the same periods on the wider scale
                self.speed = match self.speed {
                    1 => 1,
                    2 => 63.min(effect.speeds),
                    _ => effect.speeds,
                };
            }
        }
        if effect.speeds == 0 {
            self.speed = 0;
        } else if self.speed == 0 {
            self.speed = (effect.speeds + 1) / 2;
        } else if self.speed > effect.speeds {
            return Err(refused("a value of the effect is out of its range"));
        }
        self.brightness = self.brightness.min(effect.brightness);
        if !effect.random || !self.colours.is_empty() {
            self.colours.resize(effect.colours, *self.colours.last().unwrap_or(&Rgb(255, 255, 255)));
        }
        if effect.leds > 0 {
            if self.leds.len() != effect.leds {
                return Err(refused(format!("this effect needs {} LED colours, got {}", effect.leds, self.leds.len())));
            }
        } else {
            self.leds.clear();
        }
        if !effect.directions.contains(&self.direction.as_str()) {
            self.direction = effect.directions.first().copied().unwrap_or_default().to_owned();
        }
        Ok(self)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_choice_is_fitted_to_what_the_light_can_do() {
        let pulse = Effect { speeds: 3, brightness: 3, colours: 2, random: true, ..Effect::new("pulse", "Pulse") };
        let wave = Effect { directions: &["left", "right"], ..Effect::new("wave", "Wave") };
        let fast = Effect { speeds: 100, ..Effect::new("fast", "Fast") };
        let each = Effect::per_led(3);
        let all = [pulse, wave, fast, each];
        let one = Choice::read(&json!({"id": "pulse", "speed": 3, "colours": ["ff8000"]})).unwrap();
        let one = one.fitted(&all).unwrap();
        assert_eq!((one.speed, one.brightness, &one.colours[..]), (3, 3, &[Rgb(255, 128, 0); 2][..]));
        assert_eq!(Choice::read(&one.json()).unwrap(), one);
        let mid = Choice::read(&json!({"id": "pulse"})).unwrap().fitted(&all).unwrap();
        assert!(mid.colours.is_empty() && mid.speed == 2, "left to the light, middle speed");
        let wave = Choice::read(&json!({"id": "wave", "direction": "up", "colours": ["000000"]})).unwrap().fitted(&all).unwrap();
        assert_eq!((wave.direction.as_str(), wave.colours.len(), wave.speed), ("left", 0, 0));
        assert!(Choice::read(&json!({"id": "pulse", "speed": 4})).unwrap().fitted(&all).is_err());
        assert!(Choice::read(&json!({"id": "other"})).unwrap().fitted(&all).is_err());
        // old stored 1/2/3 speeds map to the wider scale
        for (old, mapped) in [(1, 1), (2, 63), (3, 100)] {
            let mut c = Choice::read(&json!({"id": "fast", "speed": old})).unwrap();
            c.legacy_speed = true;
            assert_eq!(c.fitted(&all).unwrap().speed, mapped);
        }
        // per-LED effect requires the exact count
        let ok = Choice::read(&json!({"id": LEDS, "leds": ["FF0000", "00FF00", "0000FF"]})).unwrap().fitted(&all).unwrap();
        assert_eq!(ok.leds, [Rgb(255, 0, 0), Rgb(0, 255, 0), Rgb(0, 0, 255)]);
        assert!(Choice::read(&json!({"id": LEDS, "leds": ["FF0000"]})).unwrap().fitted(&all).is_err());
        assert!(Choice::read(&json!({"id": LEDS})).unwrap().fitted(&all).is_err());
        for wrong in [json!({}), json!({"id": "x", "speed": 256}), json!({"id": "x", "colours": ["red"]}), json!({"id": "x", "colours": "FFFFFF"}), json!({"id": "x", "leds": ["nope"]})] {
            assert!(Choice::read(&wrong).is_err(), "{wrong}");
        }
    }
}
