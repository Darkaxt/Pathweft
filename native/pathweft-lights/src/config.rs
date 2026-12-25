//! The settings the colours depend on, with the names, limits and defaults of the present program (AMB-13, AMB-14, AMB-16).
//! Reading and storing the file is not done here.
use serde_json::{Map, Value};
use std::{collections::BTreeMap, io};

/// The shader's table has room for this many lights.
pub const MOST_LIGHTS: usize = 512;

pub(crate) fn refused(text: impl Into<String>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, text.into())
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Strategy {
    Mapped,
    Fixed,
    Adaptive,
    Percentile,
    Dominant,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Standby {
    Hold,
    Fade,
    Dim,
    Pulse,
    Rotate,
    Aurora,
    Ember,
    Off,
}

/// Levels in percent by the light's name.
pub type Levels = BTreeMap<String, f64>;

#[derive(Clone, Debug, PartialEq)]
pub struct Settings {
    pub enabled: bool,
    pub fps: u32,
    pub smoothing_ms: f64,
    pub strategy: Strategy,
    pub depth: f64,
    pub adaptive: (f64, f64),
    pub black_bars: bool,
    pub blur: f64,
    pub saturation: f64,
    pub brightness: f64,
    pub follow_display: bool,
    pub level: f64,
    pub fullscreen_level: f64,
    pub levels: Levels,
    pub night_levels: Levels,
    /// By the program's file name in small letters.
    pub programs: BTreeMap<String, Levels>,
    pub least_luminance: f64,
    /// Exponential smoothing with this weight at 15 updates a second; `None`: smoothing by time.
    pub ema: Option<f64>,
    pub scene_cut: f64,
    pub standby: Standby,
    pub standby_brightness: f64,
    pub centre: (f64, f64),
}

impl Default for Settings {
    fn default() -> Self {
        Self::read(&Value::Object(Map::new())).expect("the defaults are valid")
    }
}

fn flag(of: &Value, key: &str, or: bool) -> io::Result<bool> {
    match of.get(key) {
        None => Ok(or),
        Some(v) => v.as_bool().ok_or_else(|| refused(format!("{key} is on or off"))),
    }
}

fn number(of: &Value, key: &str, or: f64, least: f64, most: f64) -> io::Result<f64> {
    let Some(value) = of.get(key) else { return Ok(or) };
    value.as_f64().filter(|n| (least..=most).contains(n)).ok_or_else(|| refused(format!("{key} is a number from {least} to {most}")))
}

fn choice<T: Copy>(of: &Value, key: &str, all: &[(&str, T)]) -> io::Result<T> {
    let Some(value) = of.get(key) else { return Ok(all[0].1) };
    let known = value.as_str().and_then(|name| all.iter().find(|(n, _)| *n == name));
    known.map(|(_, v)| *v).ok_or_else(|| refused(format!("{key} is not known")))
}

fn members<'a>(of: &'a Value, key: &str) -> io::Result<Vec<(&'a String, &'a Value)>> {
    match of.get(key) {
        None => Ok(Vec::new()),
        Some(Value::Object(all)) => Ok(all.iter().collect()),
        Some(_) => Err(refused(format!("{key} is a list of names"))),
    }
}

fn levels(of: &Value, key: &str) -> io::Result<Levels> {
    let one = |(name, value): (&String, &Value)| {
        let level = value.as_f64().filter(|n| !name.is_empty() && (0.0..=100.0).contains(n));
        level.map(|n| (name.clone(), n)).ok_or_else(|| refused(format!("{key} has levels from 0 to 100")))
    };
    members(of, key)?.into_iter().map(one).collect()
}

/// A program is known by its file name, wherever it is installed and whatever its version.
pub fn program_key(path: &str) -> String {
    path.rsplit(['/', '\\']).next().unwrap_or_default().trim().to_lowercase()
}

fn is_program(key: &str) -> bool {
    key.len() <= 255 && key.ends_with(".exe") && key == program_key(key) && !key.contains(|c| c < ' ' || r#":*?"<>|"#.contains(c))
}

impl Settings {
    /// What is missing has its default. Anything impossible is refused as a whole, so half a change is never used.
    pub fn read(of: &Value) -> io::Result<Self> {
        if !of.is_object() {
            return Err(refused("the settings are not readable"));
        }
        let mut programs = BTreeMap::new();
        for (name, _) in members(of, "fullscreen_profiles")? {
            if !is_program(name) {
                return Err(refused("a program is named by its file, like player.exe"));
            }
            programs.insert(name.clone(), levels(&of["fullscreen_profiles"], name)?);
        }
        let fps = number(of, "fps", 15.0, 1.0, 60.0)?;
        if fps.fract() != 0.0 {
            return Err(refused("fps is a whole number"));
        }
        let alpha = number(of, "ema_alpha", 0.35, 0.05, 1.0)?;
        let settings = Self {
            enabled: flag(of, "enabled", true)?,
            fps: fps as u32,
            smoothing_ms: number(of, "smoothing_ms", 140.0, 0.0, 2000.0)?,
            strategy: choice(
                of,
                "strategy",
                &[
                    ("mapped", Strategy::Mapped),
                    ("fixed", Strategy::Fixed),
                    ("adaptive", Strategy::Adaptive),
                    ("percentile", Strategy::Percentile),
                    ("dominant", Strategy::Dominant),
                ],
            )?,
            depth: number(of, "depth", 10.0, 0.1, 50.0)?,
            adaptive: (number(of, "adaptive_min", 3.0, 0.1, 50.0)?, number(of, "adaptive_max", 20.0, 0.1, 50.0)?),
            black_bars: flag(of, "black_bar_detect", false)?,
            blur: number(of, "blur", 0.0, 0.0, 10.0)?,
            saturation: number(of, "saturation", 1.0, 0.0, 2.5)?,
            brightness: number(of, "brightness", 1.0, 0.0, 2.0)?,
            follow_display: flag(of, "follow_display_brightness", true)?,
            level: number(of, "lighting_intensity", 100.0, 0.0, 100.0)?,
            fullscreen_level: number(of, "fullscreen_intensity", 50.0, 0.0, 100.0)?,
            levels: levels(of, "device_intensity")?,
            night_levels: levels(of, "device_night_level")?,
            programs,
            least_luminance: number(of, "min_luminance", 0.0, 0.0, 255.0)?,
            ema: choice(of, "smoothing_mode", &[("time", None), ("ema", Some(alpha))])?,
            scene_cut: number(of, "scene_cut", 255.0, 0.0, 255.0)?,
            standby: choice(
                of,
                "standby",
                &[
                    ("hold", Standby::Hold),
                    ("fade", Standby::Fade),
                    ("dim", Standby::Dim),
                    ("pulse", Standby::Pulse),
                    ("rotate", Standby::Rotate),
                    ("aurora", Standby::Aurora),
                    ("ember", Standby::Ember),
                    ("off", Standby::Off),
                ],
            )?,
            standby_brightness: number(of, "standby_brightness", 0.15, 0.0, 1.0)?,
            centre: (number(of, "effect_center_x", 0.5, 0.0, 1.0)?, number(of, "effect_center_y", 0.5, 0.0, 1.0)?),
        };
        if settings.adaptive.0 > settings.adaptive.1 {
            return Err(refused("the smallest adaptive depth is above the largest"));
        }
        Ok(settings)
    }

    /// The shader's options, in its order.
    pub(crate) fn shader(&self) -> [f32; 16] {
        let mut all = [0.0; 16];
        let used = [
            self.strategy as u8 as f32,
            self.depth as f32 / 100.0,
            self.adaptive.0 as f32 / 100.0,
            self.adaptive.1 as f32 / 100.0,
            self.blur as f32 / 100.0,
            self.saturation as f32,
            self.brightness as f32,
            self.least_luminance as f32 / 255.0,
            f32::from(u8::from(self.black_bars)),
        ];
        all[..used.len()].copy_from_slice(&used);
        all
    }
}

/// The part of the picture a light shows: left, top, right, bottom, each from 0 to 1.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Region(pub f32, pub f32, pub f32, pub f32);

impl Region {
    fn read(of: &Value) -> Option<Self> {
        let all = of.as_array().filter(|a| a.len() == 4)?;
        let at = |i: usize| all[i].as_f64().map(|n| n as f32);
        let r = Self(at(0)?, at(1)?, at(2)?, at(3)?);
        (r.0 >= 0.0 && r.1 >= 0.0 && r.2 <= 1.0 && r.3 <= 1.0 && r.2 > r.0 && r.3 > r.1).then_some(r)
    }

    pub fn centre(&self) -> (f32, f32) {
        ((self.0 + self.2) / 2.0, (self.1 + self.3) / 2.0)
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct Group {
    pub first: usize,
    pub count: usize,
    pub enabled: bool,
}

/// A light's place in the picture.
#[derive(Clone, Debug, PartialEq)]
pub struct Place {
    pub id: String,
    pub enabled: bool,
    pub regions: Vec<Region>,
    pub groups: Vec<Group>,
}

impl Place {
    pub fn is_on(&self, led: usize) -> bool {
        self.enabled && self.groups.iter().all(|g| g.enabled || !(g.first..g.first + g.count).contains(&led))
    }
}

/// The light map as the present program stores it (`layout`). Names and drawing hints are for the page and ignored here.
pub fn read_map(of: &Value) -> io::Result<Vec<Place>> {
    let broken = || refused("the light map is not readable");
    let mut all: Vec<Place> = Vec::new();
    for light in of.as_array().ok_or_else(broken)? {
        let id = light["id"].as_str().filter(|id| !id.is_empty()).ok_or_else(broken)?;
        if all.iter().any(|p| p.id == id) {
            return Err(refused("a light is in the light map twice"));
        }
        let regions = light["regions"].as_array().ok_or_else(broken)?;
        let regions: Vec<Region> = regions.iter().map(Region::read).collect::<Option<_>>().ok_or_else(broken)?;
        let mut groups = Vec::new();
        for group in light.get("groups").and_then(Value::as_array).into_iter().flatten() {
            let size = |key: &str| group[key].as_u64().and_then(|n| usize::try_from(n).ok()).filter(|n| *n <= MOST_LIGHTS).ok_or_else(broken);
            groups.push(Group { first: size("first")?, count: size("count")?, enabled: flag(group, "enabled", true)? });
        }
        all.push(Place { id: id.to_owned(), enabled: flag(light, "enabled", true)?, regions, groups });
    }
    if all.iter().map(|p| p.regions.len()).sum::<usize>() > MOST_LIGHTS {
        return Err(refused(format!("the light map has more than {MOST_LIGHTS} lights")));
    }
    Ok(all)
}

#[cfg(test)]
#[path = "config_tests.rs"]
mod tests;
