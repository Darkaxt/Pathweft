//! AMB-17: what the warm screen does to the displays: the gamma table, or the brightness of ordinary content on an HDR display.
//! The tables found at first are kept in a file until they are back, so that a crash leaves nothing behind.
//! After OfficeScreen.h of Darkaxt/OpenRGB-Ambient at 2fb7f47, whose way with drivers comes from https://github.com/Tyrrrz/LightBulb.
use crate::{
    day::{gains, Tone},
    levels::Ramp,
};
use serde_json::{json, Map, Value};
use std::{
    collections::BTreeMap,
    fs, io,
    path::PathBuf,
    time::{Duration, Instant},
};

/// Windows takes 1000 (80 nits) to 6000 (480 nits).
const WHITE: (f64, f64) = (1000.0, 6000.0);
/// Drivers round a table by a few steps.
const ROUNDING: u16 = 8;
/// How long after the found tables could not be kept it is tried again.
const AGAIN: Duration = Duration::from_secs(5);

/// A display as it was found.
#[derive(Clone, Debug, PartialEq)]
pub struct Found {
    pub name: String,
    pub ramp: Ramp,
    /// The brightness of ordinary content, when the display shows HDR. A gamma table would distort its colours.
    pub white: Option<u32>,
}

pub trait Displays {
    /// A display whose table cannot be read is left out and told as an error.
    fn list(&mut self) -> (Vec<Found>, Option<String>);
    fn ramp(&mut self, name: &str) -> io::Result<Ramp>;
    fn set_ramp(&mut self, name: &str, ramp: &Ramp) -> io::Result<()>;
    fn white(&mut self, name: &str) -> Option<u32>;
    /// False: this display does not let it be set, as the panels of laptops.
    fn set_white(&mut self, name: &str, white: u32) -> io::Result<bool>;
}

struct Display {
    name: String,
    ramp: Ramp,
    applied: Ramp,
    observed: Ramp,
    white: Option<u32>,
    white_applied: u32,
    /// Shows HDR and does not let its brightness be set.
    fixed: bool,
    /// It shows something of ours.
    owned: bool,
    /// It may still show something of ours from before it was listed: that was not put back. Whether anything new can be written to it
    /// does not matter.
    pending: bool,
    /// The brightness to put back on a pending display that does not tell its own now.
    missing: Option<u32>,
    valid: bool,
}

pub struct Gamma {
    displays: Box<dyn Displays>,
    file: PathBuf,
    all: Vec<Display>,
    /// From before a crash.
    kept: BTreeMap<String, Kept>,
    /// The displays have to be listed again.
    stale: bool,
    /// Not before this, because the found tables could not be kept.
    wait: Option<Instant>,
    again: bool,
    turn: u16,
    last: Option<Tone>,
    valid: bool,
    pub error: Option<String>,
}

#[derive(Clone)]
struct Kept {
    ramp: Ramp,
    white: Option<u32>,
}

fn difference(a: &Ramp, b: &Ramp) -> u16 {
    a.iter().flatten().zip(b.iter().flatten()).map(|(a, b)| a.abs_diff(*b)).max().unwrap_or(0)
}

fn white_for(baseline: u32, brightness: f64) -> u32 {
    (f64::from(baseline) * brightness).round().clamp(WHITE.0, WHITE.1) as u32
}

/// Refused, but the display shows it already: then there is nothing left to put back.
fn put_white(displays: &mut dyn Displays, name: &str, white: u32) -> io::Result<()> {
    let done = match displays.set_white(name, white) {
        Ok(true) => return Ok(()),
        Ok(false) => Err(io::ErrorKind::Unsupported.into()),
        Err(e) => Err(e),
    };
    if displays.white(name) == Some(white) { Ok(()) } else { done }
}

fn read(of: &Value) -> Option<Kept> {
    let all = of["ramp"].as_array().filter(|a| a.len() == 768)?;
    let mut ramp = [[0; 256]; 3];
    for (i, value) in all.iter().enumerate() {
        ramp[i / 256][i % 256] = u16::try_from(value.as_u64()?).ok()?;
    }
    Some(Kept { ramp, white: of["white"].as_u64().and_then(|n| u32::try_from(n).ok()).filter(|n| (1000..=6000).contains(n)) })
}

impl Gamma {
    pub fn new(displays: Box<dyn Displays>, file: PathBuf) -> Self {
        let saved: Option<Map<String, Value>> = fs::read(&file).ok().and_then(|data| serde_json::from_slice(&data).ok());
        let kept = saved.into_iter().flatten().filter_map(|(name, of)| Some((name, read(&of)?))).collect();
        Self { displays, file, all: Vec::new(), kept, stale: true, wait: None, again: true, turn: 0, last: None, valid: false, error: None }
    }

    /// Everything is set again, also when it seems to be right.
    pub fn refresh(&mut self) {
        (self.again, self.wait) = (true, None);
    }

    pub fn displays_changed(&mut self) {
        (self.stale, self.wait) = (true, None);
    }

    pub fn count(&self) -> usize {
        self.all.len()
    }

    /// HDR displays whose brightness is set, and those that do not let it be set.
    pub fn hdr(&self) -> (usize, usize) {
        let fixed = self.all.iter().filter(|d| d.fixed).count();
        (self.all.iter().filter(|d| d.white.is_some()).count() - fixed, fixed)
    }

    /// What all displays show now. `None`: not certain.
    pub fn shown(&self) -> Option<Tone> {
        self.last.filter(|_| self.valid)
    }

    /// The brightness we have put on this display.
    pub fn brightness(&self, name: &str) -> Option<f64> {
        let shown = self.shown()?;
        self.all.iter().any(|d| d.name == name && d.valid).then_some(shown.brightness)
    }

    /// False: the file is as it was before, and nothing may be changed that it does not know.
    fn save(&mut self) -> bool {
        let gone = self.kept.iter().map(|(name, k)| (name, &k.ramp, k.white));
        let here = self.all.iter().map(|d| (&d.name, &d.ramp, d.white.or(d.missing)));
        let all: Map<String, Value> =
            gone.chain(here).map(|(name, ramp, white)| (name.clone(), json!({"ramp": ramp.concat(), "white": white}))).collect();
        let done = serde_json::to_vec(&all).map_err(io::Error::from).and_then(|data| crate::replace(&self.file, &data));
        if let Err(e) = &done {
            self.error = Some(format!("the tables of the displays could not be kept: {e}"));
        }
        done.is_ok()
    }

    /// Every display shows again what it showed without us.
    pub fn restore(&mut self) {
        let any = !self.all.is_empty();
        for d in self.all.drain(..).filter(|d| d.owned || d.pending) {
            let (white, mut done) = (d.white.or(d.missing), Ok(()));
            if d.white.is_none() {
                done = self.displays.set_ramp(&d.name, &d.ramp);
            }
            if let Some(white) = white {
                done = done.and(put_white(self.displays.as_mut(), &d.name, white));
            }
            if let Err(e) = done {
                // a display that was unplugged has nothing to put back, but it may return
                self.kept.insert(d.name, Kept { ramp: d.ramp, white });
                self.error = Some(format!("a display could not be put back: {e}"));
            }
        }
        if self.kept.is_empty() {
            if self.file.exists() {
                let _ = fs::remove_file(&self.file);
            }
        } else if any {
            self.save(); // those that are back are not in it any more
        }
        (self.stale, self.valid) = (true, false);
    }

    /// Puts back what a crash has left, when the warm screen is not wanted any more.
    pub fn put_back(&mut self) {
        if !self.kept.is_empty() {
            self.find(); // the file has their tables already
            self.restore();
        }
    }

    /// Another program does the same now; it must not get our old tables.
    pub fn disown(&mut self) {
        for d in &mut self.all {
            (d.owned, d.pending, d.missing, d.valid) = (false, false, None, false);
        }
        (self.valid, self.again) = (false, true);
    }

    /// False: the tables found could not be kept, so nothing may be changed. After a crash they could not be put back.
    fn list(&mut self) -> bool {
        let before = self.find();
        if self.all.is_empty() || self.save() {
            return true;
        }
        self.all.clear();
        (self.kept, self.stale, self.wait) = (before, true, Some(Instant::now() + AGAIN));
        false
    }

    /// Returns what was still to be put back before.
    fn find(&mut self) -> BTreeMap<String, Kept> {
        // first put back, so that a dimmed table is never taken for the display's own
        self.restore();
        (self.stale, self.again) = (false, true);
        let (found, error) = self.displays.list();
        self.error = error.or(self.error.take());
        let before = self.kept.clone();
        for f in found {
            let kept = self.kept.remove(&f.name);
            let ramp = kept.as_ref().map_or(f.ramp, |k| k.ramp);
            let before = kept.as_ref().and_then(|k| k.white);
            self.all.push(Display {
                name: f.name,
                ramp,
                applied: f.ramp,
                observed: f.ramp,
                white: f.white.map(|now| before.unwrap_or(now)),
                white_applied: 0,
                fixed: false,
                owned: false,
                pending: kept.is_some(),
                missing: before.filter(|_| f.white.is_none()),
                valid: false,
            });
        }
        before
    }

    pub fn apply(&mut self, tone: Tone) {
        let near = |l: &Tone| (tone.temperature - l.temperature).abs() <= 15.0 && (tone.brightness - l.brightness).abs() <= 0.01;
        if !self.stale && !self.again && self.last.as_ref().is_some_and(near) {
            return;
        }
        if self.stale && (self.wait.is_some_and(|at| Instant::now() < at) || !self.list()) {
            return;
        }
        if self.again {
            self.turn = (self.turn + 1) % 5;
        }
        let gains = gains(tone);
        let mut error = None;
        for d in self.all.iter_mut().filter(|d| !d.fixed) {
            let done = match d.white {
                Some(white) => d.set_white(self.displays.as_mut(), white_for(white, tone.brightness)),
                None => d.set_ramp(self.displays.as_mut(), &gains, self.turn, self.again),
            };
            error = done.err().or(error);
        }
        self.again = false;
        self.valid = !self.all.is_empty() && error.is_none();
        if self.valid {
            (self.last, self.error) = (Some(tone), None);
        } else if error.is_some() {
            self.error = error;
        }
    }

    /// Windows does not tell when another program changes a table, so it is looked at from time to time, and set again only
    /// when it is another one.
    pub fn watch(&mut self) {
        let mut moved = Vec::new();
        for (i, d) in self.all.iter_mut().enumerate().filter(|(_, d)| d.owned) {
            if let Some(white) = d.white {
                let Some(now) = self.displays.white(&d.name) else { continue };
                let brightness = self.last.map_or(1.0, |l| l.brightness);
                if now.abs_diff(d.white_applied) > 10 {
                    (d.valid, self.again) = (false, true);
                    // back at the display's own brightness: something has only undone ours. Another one: the slider of Windows
                    // was moved, and that is the display's own brightness from now on
                    if now != white && brightness > 0.0 {
                        d.white = Some(white_for(now, 1.0 / brightness));
                        moved.push((i, white));
                    }
                }
            } else if let Ok(now) = self.displays.ramp(&d.name) {
                if now != d.observed {
                    d.observed = now;
                    self.again |= difference(&now, &d.applied) > ROUNDING;
                }
            }
        }
        if !moved.is_empty() && !self.save() {
            // what the file has stays the display's own
            for (i, white) in moved {
                self.all[i].white = Some(white);
            }
        }
    }
}

impl Drop for Gamma {
    fn drop(&mut self) {
        self.restore();
    }
}

impl Display {
    fn set_white(&mut self, displays: &mut dyn Displays, wanted: u32) -> Result<(), String> {
        if self.valid && wanted == self.white_applied {
            return Ok(());
        }
        self.valid = false;
        match displays.set_white(&self.name, wanted) {
            Ok(false) => {
                self.fixed = true;
                return Ok(());
            }
            Ok(true) => (self.owned, self.white_applied) = (true, wanted),
            Err(e) => return Err(format!("Windows did not take the brightness of an HDR display: {e}")),
        }
        self.valid = displays.white(&self.name).is_some_and(|now| now.abs_diff(wanted) <= 10);
        if self.valid { Ok(()) } else { Err("an HDR display shows another brightness than it was given".into()) }
    }

    fn set_ramp(&mut self, displays: &mut dyn Displays, gains: &[f64; 3], turn: u16, again: bool) -> Result<(), String> {
        let mut wanted = self.ramp;
        for (channel, gain) in wanted.iter_mut().zip(gains) {
            for value in channel.iter_mut() {
                *value = (f64::from(*value) * gain).round().clamp(0.0, 65535.0) as u16;
            }
            // a driver may ignore a table equal to the last one, so the last step changes a little
            channel[255] = channel[255].saturating_sub(turn);
        }
        if !again && self.valid && wanted == self.applied {
            return Ok(());
        }
        (self.applied, self.valid) = (wanted, false);
        displays.set_ramp(&self.name, &wanted).map_err(|e| format!("Windows did not take a gamma table: {e}"))?;
        self.owned = true;
        self.observed = displays.ramp(&self.name).map_err(|e| format!("a gamma table could not be read back: {e}"))?;
        self.valid = difference(&self.observed, &wanted) <= ROUNDING;
        if self.valid { Ok(()) } else { Err("a display shows another gamma table than it was given".into()) }
    }
}

#[cfg(test)]
#[path = "gamma_tests.rs"]
pub(crate) mod tests;
