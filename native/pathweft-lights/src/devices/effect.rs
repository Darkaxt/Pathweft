//! AMB-28: the effects a light has in itself, and one of them as a page chose it. Offered for the lights whose effects the
//! source program offers too.
use super::Rgb;
use crate::config::refused;
use serde_json::{json, Value};
use std::io;

/// Shows again what is stored in the light, for one that shows an effect only as long as we hold it.
pub const STORED: &str = "stored";

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Effect {
    pub id: String,
    pub name: String,
    /// It has a slow, a medium and a fast speed.
    pub speed: bool,
    /// Its highest brightness; 0: it has none to choose.
    pub brightness: u8,
    /// How many colours it takes.
    pub colours: usize,
    /// Its colours can be left to the light.
    pub random: bool,
    pub directions: &'static [&'static str],
}

impl Effect {
    pub fn new(id: &str, name: &str) -> Self {
        Self { id: id.to_owned(), name: name.to_owned(), ..Self::default() }
    }

    pub fn json(&self) -> Value {
        json!({
            "id": self.id, "name": self.name, "speed": self.speed, "brightness": self.brightness,
            "colours": self.colours, "random": self.random, "directions": self.directions,
        })
    }
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Choice {
    pub id: String,
    /// 1 to 3.
    pub speed: u8,
    pub brightness: u8,
    /// Empty: left to the light, or it takes none.
    pub colours: Vec<Rgb>,
    pub direction: String,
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
        let direction = of["direction"].as_str().unwrap_or_default().to_owned();
        Ok(Self { id: id.to_owned(), speed: number("speed", 2, 3)?.max(1), brightness: number("brightness", 100, 100)?, colours, direction })
    }

    pub fn json(&self) -> Value {
        let colours: Vec<String> = self.colours.iter().map(|c| format!("{:02X}{:02X}{:02X}", c.0, c.1, c.2)).collect();
        json!({"id": self.id, "speed": self.speed, "brightness": self.brightness, "colours": colours, "direction": self.direction})
    }

    /// As this light can show it. An error: it has no such effect.
    pub fn fitted(mut self, all: &[Effect]) -> io::Result<Self> {
        let effect = all.iter().find(|e| e.id == self.id).ok_or_else(|| refused("the light does not have this effect"))?;
        self.brightness = self.brightness.min(effect.brightness);
        if !effect.random || !self.colours.is_empty() {
            self.colours.resize(effect.colours, *self.colours.last().unwrap_or(&Rgb(255, 255, 255)));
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
        let pulse = Effect { speed: true, brightness: 3, colours: 2, random: true, ..Effect::new("pulse", "Pulse") };
        let wave = Effect { directions: &["left", "right"], ..Effect::new("wave", "Wave") };
        let all = [pulse, wave];
        let one = Choice::read(&json!({"id": "pulse", "speed": 3, "colours": ["ff8000"]})).unwrap();
        let one = one.fitted(&all).unwrap();
        assert_eq!((one.speed, one.brightness, &one.colours[..]), (3, 3, &[Rgb(255, 128, 0); 2][..]));
        assert_eq!(Choice::read(&one.json()).unwrap(), one);
        assert!(Choice::read(&json!({"id": "pulse"})).unwrap().fitted(&all).unwrap().colours.is_empty(), "left to the light");
        let wave = Choice::read(&json!({"id": "wave", "direction": "up", "colours": ["000000"]})).unwrap().fitted(&all).unwrap();
        assert_eq!((wave.direction.as_str(), wave.colours.len()), ("left", 0));
        assert!(Choice::read(&json!({"id": "other"})).unwrap().fitted(&all).is_err());
        for wrong in [json!({}), json!({"id": "x", "speed": 4}), json!({"id": "x", "colours": ["red"]}), json!({"id": "x", "colours": "FFFFFF"})] {
            assert!(Choice::read(&wrong).is_err(), "{wrong}");
        }
    }
}
