//! AMB-14: from the picture's colours to what each light shows: tests, standby effects, levels, smoothing.
//! After the output of OpenRGB-Ambient (https://github.com/krojew/OpenRGB-Ambient, fork Darkaxt/OpenRGB-Ambient at 2fb7f47).
use crate::{
    config::{Place, Settings, Standby},
    devices::Rgb,
};
use std::{f64::consts::TAU, sync::Arc};

/// What a page asks the lights to show instead of the picture.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub enum Test {
    #[default]
    None,
    /// White, on one light or on all; the others dark. `except`: these have an effect of Pathweft's own and are not opened for it.
    Identify { which: Option<String>, except: Vec<String> },
    /// Red to the right, green to the top, blue on every other light.
    Calibration,
    /// The standby effect.
    Standby,
}

pub struct Moment<'a> {
    pub settings: &'a Settings,
    pub map: &'a [Place],
    /// One colour for each light of the map in turn, or none yet.
    pub picture: &'a [Rgb],
    /// Resting, paused, off or at level 0: black at once.
    pub dark: bool,
    pub test: &'a Test,
    /// For the standby effect.
    pub seconds: f64,
    /// Each light's level from 0 to 1.
    pub gains: &'a [f64],
    pub elapsed_ms: f64,
}

/// What the lights show now.
#[derive(Default)]
pub struct Output {
    shown: Vec<Option<Vec<Rgb>>>,
}

impl Output {
    /// The map has changed: every light gets its colours again.
    pub fn forget(&mut self) {
        self.shown.clear();
    }

    pub fn shown(&self, light: usize) -> Option<&[Rgb]> {
        self.shown.get(light)?.as_deref()
    }

    /// For each light its new colours, or nothing when they stay as they are.
    pub fn step(&mut self, now: &Moment) -> Vec<Option<Arc<[Rgb]>>> {
        self.shown.resize(now.map.len(), None);
        if now.picture.is_empty() && !now.dark && *now.test == Test::None {
            return vec![None; now.map.len()];
        }
        let mut first = 0;
        let mut all = Vec::with_capacity(now.map.len());
        for (light, (place, shown)) in now.map.iter().zip(&mut self.shown).enumerate() {
            let next: Vec<Rgb> = (0..place.regions.len())
                .map(|led| {
                    let picture = now.picture.get(first + led).copied().unwrap_or_default();
                    now.one(light, led, picture, shown.as_ref().map(|s| s[led]))
                })
                .collect();
            first += place.regions.len();
            let changed = shown.as_ref() != Some(&next);
            all.push(changed.then(|| next.as_slice().into()));
            *shown = Some(next);
        }
        all
    }
}

impl Moment<'_> {
    fn one(&self, light: usize, led: usize, picture: Rgb, before: Option<Rgb>) -> Rgb {
        if self.dark {
            return Rgb::default();
        }
        let place = &self.map[light];
        let target = match self.test {
            Test::Identify { which, .. } => {
                return if which.as_ref().is_none_or(|id| *id == place.id) { Rgb(255, 255, 255) } else { Rgb::default() };
            }
            Test::Calibration => {
                let (x, y) = place.regions[led].centre();
                return Rgb((x * 255.0) as u8, ((1.0 - y) * 255.0) as u8, if led % 2 == 1 { 40 } else { 160 });
            }
            // a light that is left alone or shows an effect of its own takes part in it
            _ if !place.is_on(led) && (place.enabled || *self.test != Test::Standby) => return Rgb::default(),
            Test::Standby => standby(self.settings, picture, self.seconds, place.regions[led].centre()),
            Test::None => picture,
        };
        let target = dimmed(target, self.gains[light]);
        // the first colours of a light are shown as they are
        let Some(before) = before else { return target };
        let weight = smoothing(self.settings, self.elapsed_ms, difference(target, before));
        Rgb(adapted(target.0, before.0, weight), adapted(target.1, before.1, weight), adapted(target.2, before.2, weight))
    }
}

fn dimmed(c: Rgb, gain: f64) -> Rgb {
    let one = |v: u8| (f64::from(v) * gain).round().clamp(0.0, 255.0) as u8;
    Rgb(one(c.0), one(c.1), one(c.2))
}

fn difference(a: Rgb, b: Rgb) -> f64 {
    f64::from(a.0.abs_diff(b.0).max(a.1.abs_diff(b.1)).max(a.2.abs_diff(b.2)))
}

/// How much of the way to a new colour is gone now. A cut to another scene is not smoothed.
fn smoothing(s: &Settings, elapsed_ms: f64, difference: f64) -> f32 {
    if difference > s.scene_cut {
        return 1.0;
    }
    match s.ema {
        Some(alpha) => (1.0 - (1.0 - alpha).powf(elapsed_ms / (1000.0 / 15.0))) as f32,
        None if s.smoothing_ms <= 0.0 => 1.0,
        None => (1.0 - (-elapsed_ms / s.smoothing_ms).exp()) as f32,
    }
}

/// Always at least one step, so it arrives.
fn adapted(target: u8, before: u8, weight: f32) -> u8 {
    if target == before || weight <= 0.0 {
        return before;
    }
    let next = (f32::from(before) + f32::from(i16::from(target) - i16::from(before)) * weight.min(1.0)).round() as u8;
    match next == before {
        true if target > before => before + 1,
        true => before - 1,
        false => next,
    }
}

fn standby(s: &Settings, last: Rgb, seconds: f64, (x, y): (f32, f32)) -> Rgb {
    let mut level = s.standby_brightness;
    let held = [last.0, last.1, last.2].map(|v| f64::from(v) / 255.0);
    let place = |by: f32, of: f32| f64::from(of * by);
    let colour = match s.standby {
        Standby::Hold => held,
        Standby::Off => [0.0; 3],
        Standby::Fade => held.map(|v| v * (-seconds / 2.0).exp()),
        Standby::Dim => held.map(|v| v * level),
        Standby::Pulse => {
            level *= 0.25 + 0.75 * (0.5 + 0.5 * (seconds * 1.8).sin());
            held.map(|v| v * level)
        }
        Standby::Rotate => {
            let angle = (f64::from(y) - s.centre.1).atan2(f64::from(x) - s.centre.0);
            let hue = ((seconds * 0.04 + angle / TAU + 2.0) % 1.0) * 6.0;
            let t = 1.0 - (hue % 2.0 - 1.0).abs();
            let pure = match hue as u8 {
                0 => [1.0, t, 0.0],
                1 => [t, 1.0, 0.0],
                2 => [0.0, 1.0, t],
                3 => [0.0, t, 1.0],
                4 => [t, 0.0, 1.0],
                _ => [1.0, 0.0, t],
            };
            pure.map(|v| v * level)
        }
        Standby::Aurora => {
            let wave = 0.5 + 0.5 * (seconds * 0.7 + place(8.0, x) - place(3.0, y)).sin();
            [0.12 * level, level * (0.3 + 0.7 * wave), level * (1.0 - 0.6 * wave)]
        }
        Standby::Ember => {
            let glow = 0.5 + 0.25 * (seconds * 1.3 + place(17.0, x)).sin() + 0.25 * (seconds * 0.4 - place(13.0, y)).sin();
            [level * glow, level * glow * glow * 0.24, 0.0]
        }
    };
    let [r, g, b] = colour.map(|v| (v * 255.0).round().clamp(0.0, 255.0) as u8);
    Rgb(r, g, b)
}

#[cfg(test)]
#[path = "output_tests.rs"]
mod tests;
