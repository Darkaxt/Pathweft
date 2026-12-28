//! AMB-17: the warm screen. What it should look like now: by the time of day, pauses, the program in front and the owner's
//! offsets; how it goes there; and the commands of the pages. After OfficeScreen.h of Darkaxt/OpenRGB-Ambient at 2fb7f47, a
//! native version of https://github.com/Tyrrrz/LightBulb, whose names the settings keep.
use crate::{
    clock::{day_of_year, Local, Zone, DAY},
    config::refused,
    day::{self, Pause, Tone, Until, PLAIN},
    gamma::Gamma,
    shortcuts,
    store::Store,
};
use serde_json::{json, Map, Value};
use std::{
    io,
    time::{Duration, Instant},
};

const PART: &str = "screen";
/// The program that does the same. Both at once would fight for the tables.
pub const OTHER: &str = "lightbulb.exe";
const WATCH: Duration = Duration::from_secs(1);
/// A day in the preview takes 14.4 s.
const PREVIEW: Duration = Duration::from_millis(14_400);
const PREVIEW_SPEED: f64 = 6000.0;
const PAUSES: [i64; 9] = [1, 5, 15, 30, 60, 180, 360, 720, 1440];

/// The program in front.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Front {
    pub path: String,
    /// It covers its whole display without a title bar.
    pub covers: bool,
}

#[derive(Clone, Copy, Debug)]
pub struct Now {
    /// Milliseconds since 1970.
    pub ms: i64,
    pub at: Instant,
}

/// The settings in the form they are used in.
#[derive(Clone, Debug, PartialEq)]
struct Rules {
    day: Tone,
    night: Tone,
    change: f64,
    lead: f64,
    /// How long the way to a new colour takes at most; `None`: at once.
    smooth: Option<f64>,
    sun: Sun,
    day_when_paused: bool,
    pause_fullscreen: bool,
    poll: bool,
    excluded: Vec<String>,
}

#[derive(Clone, Copy, Debug, PartialEq)]
enum Sun {
    Clock(f64, f64),
    Place(f64, f64),
}

fn defaults() -> Map<String, Value> {
    let all = json!({
        "DayConfiguration": {"Temperature": 6600, "Brightness": 1.0},
        "NightConfiguration": {"Temperature": 3900, "Brightness": 0.85},
        "ConfigurationTransitionDuration": "00:40:00",
        "ConfigurationTransitionOffset": 0.0,
        "ConfigurationSmoothingMaxDuration": "00:00:05",
        "IsManualSunriseSunsetEnabled": true,
        "ManualSunriseTime": "07:20:00",
        "ManualSunsetTime": "16:30:00",
        "Location": null,
        "IsDefaultToDayConfigurationEnabled": false,
        "IsConfigurationSmoothingEnabled": true,
        "IsPauseWhenFullScreenEnabled": false,
        "IsGammaPollingEnabled": false,
        "IsApplicationWhitelistEnabled": false,
        "WhitelistedApplications": [],
    });
    all.as_object().cloned().unwrap_or_default()
}

/// HH:MM:SS in seconds, where the seconds may have a fraction.
fn time(of: &Value, most: f64, what: &str) -> io::Result<f64> {
    let parts: Option<Vec<f64>> = of.as_str().map(|s| s.split(':').map(|p| p.parse::<f64>().ok().filter(|n| *n >= 0.0)).collect()).unwrap_or(None);
    match parts.as_deref() {
        Some([h, m, s]) if *m < 60.0 && *s < 60.0 && h * 3600.0 + m * 60.0 + s <= most => Ok(h * 3600.0 + m * 60.0 + s),
        _ => Err(refused(format!("{what} is a time like 07:30:00"))),
    }
}

fn number(of: &Value, least: f64, most: f64, what: &str) -> io::Result<f64> {
    of.as_f64().filter(|n| (least..=most).contains(n)).ok_or_else(|| refused(format!("{what} is a number from {least} to {most}")))
}

impl Rules {
    fn read(of: &Map<String, Value>) -> io::Result<Self> {
        let get = |key: &str| of.get(key).unwrap_or(&Value::Null);
        let flag = |key: &str| get(key).as_bool().ok_or_else(|| refused(format!("{key} is on or off")));
        let tone = |key: &str| -> io::Result<Tone> {
            Ok(Tone {
                temperature: number(&get(key)["Temperature"], 500.0, 20000.0, "a colour temperature")?,
                brightness: number(&get(key)["Brightness"], 0.1, 1.0, "the brightness of the screen")?,
                night: 0.0,
            })
        };
        let clock = (time(get("ManualSunriseTime"), DAY - 1.0, "sunrise")?, time(get("ManualSunsetTime"), DAY - 1.0, "sunset")?);
        let sun = if flag("IsManualSunriseSunsetEnabled")? {
            Sun::Clock(clock.0, clock.1)
        } else {
            let place = get("Location");
            Sun::Place(number(&place["Latitude"], -90.0, 90.0, "the latitude")?, number(&place["Longitude"], -180.0, 180.0, "the longitude")?)
        };
        let excluded = match get("WhitelistedApplications") {
            Value::Null => Vec::new(),
            Value::Array(all) if all.len() <= 200 => {
                let paths: Option<Vec<String>> = all.iter().map(|a| a["ExecutableFilePath"].as_str().map(|p| p.to_lowercase().replace('/', "\\"))).collect();
                paths.ok_or_else(|| refused("an excluded program is not readable"))?
            }
            _ => return Err(refused("the excluded programs are not readable")),
        };
        let smooth = time(get("ConfigurationSmoothingMaxDuration"), 60.0, "the time for a change of colour")?;
        // a shortcut that is not known makes nothing else wrong: see `Screen::unread`
        Ok(Self {
            day: tone("DayConfiguration")?,
            night: tone("NightConfiguration")?,
            change: time(get("ConfigurationTransitionDuration"), 10800.0, "the time from day to night")?,
            lead: number(get("ConfigurationTransitionOffset"), 0.0, 1.0, "the place of the change")?,
            smooth: Some(smooth).filter(|s| *s >= 0.1 && of["IsConfigurationSmoothingEnabled"] == true),
            sun,
            day_when_paused: flag("IsDefaultToDayConfigurationEnabled")?,
            pause_fullscreen: flag("IsPauseWhenFullScreenEnabled")?,
            poll: flag("IsGammaPollingEnabled")?,
            excluded: if flag("IsApplicationWhitelistEnabled")? { excluded } else { Vec::new() },
        })
    }
}

/// What is stored.
#[derive(Clone, Debug, PartialEq)]
struct Saved {
    settings: Map<String, Value>,
    managed: bool,
    lights: Pause,
    screen: Pause,
    temperature: f64,
    brightness: f64,
    /// They came from LightBulb.
    imported: bool,
}

impl Saved {
    fn read(of: Option<&Value>) -> io::Result<Self> {
        let of = of.unwrap_or(&Value::Null);
        let mut settings = defaults();
        settings.extend(of["settings"].as_object().cloned().unwrap_or_default());
        Ok(Self {
            settings,
            managed: of["managed"].as_bool().unwrap_or(false),
            lights: Pause::read(of.get("lighting_pause"))?,
            screen: Pause::read(of.get("screen_pause"))?,
            temperature: of["temperature_offset"].as_f64().unwrap_or(0.0),
            brightness: of["brightness_offset"].as_f64().unwrap_or(0.0),
            imported: of["imported"] == true,
        })
    }

    fn json(&self) -> Value {
        json!({
            "settings": self.settings,
            "managed": self.managed,
            "lighting_pause": self.lights.json(),
            "screen_pause": self.screen.json(),
            "temperature_offset": self.temperature,
            "brightness_offset": self.brightness,
            "imported": self.imported,
        })
    }
}

/// AMB-31: what the present program has stored, in our form. What it needs for itself stays behind.
pub(crate) fn taken_over(of: &Value) -> io::Result<Value> {
    let (known, mut of) = (defaults(), of.clone());
    if let Some(all) = of.get_mut("settings").and_then(Value::as_object_mut) {
        all.retain(|key, _| known.contains_key(key) || shortcuts::NAMES.contains(&key.as_str()));
    }
    let saved = Saved::read(Some(&of))?;
    Rules::read(&saved.settings)?;
    Ok(saved.json())
}

pub struct Screen {
    zone: Box<dyn Zone>,
    gamma: Gamma,
    saved: Saved,
    rules: Rules,
    current: Tone,
    target: Tone,
    /// From where and to where the colour is on its way.
    way: Option<(Tone, Tone)>,
    front: Front,
    /// Another program that warms the screen runs.
    other: bool,
    preview: Option<(i64, Instant)>,
    last: Instant,
    watched: Instant,
    error: Option<String>,
    pub shortcut_error: Option<String>,
}

impl Screen {
    /// Also when the settings make no sense, nothing of a crash stays on the displays.
    pub fn new(store: &Store, mut gamma: Gamma, zone: Box<dyn Zone>, now: Now) -> io::Result<Self> {
        let read = Saved::read(store.get(PART)).and_then(|saved| Ok((Rules::read(&saved.settings)?, saved)));
        let (rules, saved) = read.inspect_err(|_| gamma.put_back())?;
        let mut screen = Self {
            zone,
            gamma,
            saved,
            rules,
            current: PLAIN,
            target: PLAIN,
            way: None,
            front: Front::default(),
            other: false,
            preview: None,
            last: now.at,
            watched: now.at,
            error: None,
            shortcut_error: None,
        };
        if !screen.saved.managed {
            screen.gamma.put_back();
        }
        Ok(screen)
    }

    pub fn managed(&self) -> bool {
        self.saved.managed
    }

    pub fn error(&self) -> Option<&str> {
        self.error.as_deref()
    }

    pub fn lights_paused(&self, now: Now) -> bool {
        self.saved.lights.is_active(now.ms)
    }

    /// The brightness this display has from us. `None`: it has to be asked.
    pub fn brightness(&self, display: &str) -> Option<f64> {
        self.gamma.brightness(display).filter(|_| self.saved.managed)
    }

    /// How much of the night there is. `None`: the lights follow the display alone.
    pub fn night(&self) -> Option<f64> {
        self.saved.managed.then_some(self.current.night.clamp(0.0, 1.0))
    }

    /// The colour is on its way, so the next look should come soon.
    pub fn is_moving(&self) -> bool {
        self.saved.managed && (self.preview.is_some() || self.current != self.target)
    }

    pub fn front_changed(&mut self, front: Front) {
        self.front = front;
    }

    /// What Windows may have reset: after sleep, another desktop, other settings.
    pub fn refresh(&mut self) {
        self.gamma.refresh();
    }

    pub fn displays_changed(&mut self) {
        self.gamma.displays_changed();
    }

    /// Told by whoever looks at the running programs.
    pub fn other_runs(&mut self, runs: bool) {
        self.other = runs;
    }

    /// The clock or the time zone was changed.
    pub fn clock_changed(&mut self, store: &mut Store) {
        self.refresh();
        let next = self.with_sunrise(self.saved.clone());
        if next != self.saved {
            if let Err(e) = self.keep(next, store) {
                self.error = Some(e.to_string());
            }
        }
    }

    fn sun(&self, day: i64) -> (f64, f64) {
        match self.rules.sun {
            Sun::Clock(rise, set) => (rise, set),
            Sun::Place(latitude, longitude) => day::sun(latitude, longitude, day_of_year(day), self.zone.offset(day)),
        }
    }

    fn next_sunrise(&self, after: i64) -> i64 {
        let today = self.zone.local(after).day;
        let at = |day: i64| self.zone.utc(Local { day, seconds: self.sun(day).0.round() });
        // of three days one always has it
        (today..today + 3).map(at).find(|ms| *ms > after).unwrap_or(after + 86_400_000)
    }

    /// Pauses until sunrise follow the settings and the clock.
    fn with_sunrise(&self, mut of: Saved) -> Saved {
        for pause in [&mut of.lights, &mut of.screen] {
            if pause.kind == Until::Sunrise {
                pause.until = self.next_sunrise(pause.started);
            }
        }
        of
    }

    fn keep(&mut self, next: Saved, store: &mut Store) -> io::Result<()> {
        store.set(PART, next.json())?;
        self.saved = next;
        Ok(())
    }

    /// Why it is paused by itself.
    fn reason(&self) -> &'static str {
        let path = self.front.path.to_lowercase();
        let name = path.rsplit('\\').next().unwrap_or_default();
        if matches!(name, "explorer.exe" | "shellexperiencehost.exe" | "startmenuexperiencehost.exe") {
            return "";
        }
        if self.rules.pause_fullscreen && self.front.covers {
            return "fullscreen-application";
        }
        if !path.is_empty() && self.rules.excluded.contains(&path) { "excluded-application" } else { "" }
    }

    /// The moment the screen is coloured for.
    fn moment(&self, now: Now) -> Local {
        let ms = match self.preview {
            Some((from, began)) => from + (now.at.saturating_duration_since(began).as_secs_f64() * 1000.0 * PREVIEW_SPEED) as i64,
            None => now.ms,
        };
        self.zone.local(ms)
    }

    fn wanted(&self, now: Now) -> Tone {
        if self.preview.is_none() && (self.saved.screen.is_active(now.ms) || !self.reason().is_empty()) {
            return if self.rules.day_when_paused { self.rules.day } else { PLAIN };
        }
        let at = self.moment(now);
        let r = &self.rules;
        let tone = day::tone(at.seconds, self.sun(at.day), r.change, r.lead, r.day, r.night);
        Tone {
            temperature: (tone.temperature + self.saved.temperature).clamp(500.0, 20000.0),
            brightness: (tone.brightness + self.saved.brightness).clamp(0.1, 1.0),
            night: tone.night,
        }
    }

    pub fn tick(&mut self, now: Now, store: &mut Store) {
        let seconds = now.at.saturating_duration_since(self.last).as_secs_f64();
        self.last = now.at;
        self.end_pauses(now, store);
        if !self.saved.managed {
            return;
        }
        if self.other {
            self.error = Some("LightBulb is running; close it, so that only one program changes the screen".into());
            self.gamma.disown();
            return;
        }
        if now.at.saturating_duration_since(self.watched) >= WATCH {
            self.watched = now.at;
            self.gamma.watch();
            if self.rules.poll {
                self.gamma.refresh();
            }
        }
        if self.preview.is_some_and(|(_, began)| now.at.saturating_duration_since(began) >= PREVIEW) {
            self.preview = None;
        }
        self.target = self.wanted(now);
        let before = self.current;
        self.step(seconds);
        if self.current == self.target && self.current != before {
            self.gamma.refresh(); // the last small step counts too
        }
        self.gamma.apply(self.current);
        self.error = self.gamma.error.clone();
    }

    fn end_pauses(&mut self, now: Now, store: &mut Store) {
        let mut next = self.saved.clone();
        for pause in [&mut next.lights, &mut next.screen] {
            if pause.is_over(now.ms) {
                *pause = Pause::default();
            }
        }
        if next != self.saved {
            // it ends also when that cannot be stored
            if let Err(e) = self.keep(next.clone(), store) {
                self.saved = next;
                self.error = Some(e.to_string());
            }
        }
    }

    fn step(&mut self, seconds: f64) {
        let Some(smooth) = self.rules.smooth.filter(|_| self.preview.is_none()) else {
            (self.current, self.way) = (self.target, None);
            return;
        };
        let (from, to) = match self.way {
            Some((from, to)) if to == self.target => (from, to),
            _ => (self.current, self.target),
        };
        self.way = Some((from, to));
        // small ways are not made slower than this
        let go = |now: f64, from: f64, to: f64, least: f64| {
            let most = ((to - from).abs() / smooth).max(least) * seconds;
            now + (to - now).clamp(-most, most)
        };
        self.current = Tone {
            temperature: go(self.current.temperature, from.temperature, to.temperature, 600.0),
            brightness: go(self.current.brightness, from.brightness, to.brightness, 1.6),
            night: go(self.current.night, from.night, to.night, 1.6),
        };
    }

    /// The state without the settings.
    pub fn status(&self, now: Now, revision: u64) -> Value {
        let sun = self.sun(self.moment(now).day);
        let clock = |s: f64| format!("{:02}:{:02}", (s / 3600.0) as u32 % 24, (s / 60.0) as u32 % 60);
        let shown = self.gamma.shown().unwrap_or(self.current);
        let (hdr, fixed) = self.gamma.hdr();
        json!({
            "managed": self.saved.managed,
            "screen_disabled": self.saved.screen.is_active(now.ms),
            "lighting_disabled": self.saved.lights.is_active(now.ms),
            "screen_pause": self.saved.screen.json(),
            "lighting_pause": self.saved.lights.json(),
            "automatic_pause": self.reason(),
            "temperature": shown.temperature,
            "brightness": shown.brightness,
            "target_temperature": self.target.temperature,
            "target_brightness": self.target.brightness,
            "gamma_valid": self.gamma.shown().is_some(),
            "night_weight": self.current.night.clamp(0.0, 1.0),
            "display_count": self.gamma.count(),
            "hdr_displays": hdr,
            "hdr_fixed_displays": fixed,
            "error": self.error.as_deref().unwrap_or(""),
            "hotkey_error": self.unread().into_iter().chain(self.shortcut_error.clone()).collect::<Vec<_>>().join(" "),
            "preview": self.preview.is_some(),
            "sunrise": clock(sun.0),
            "sunset": clock(sun.1),
            "revision": revision,
        })
    }

    pub fn snapshot(&self, now: Now, store: &Store) -> Value {
        let mut all = self.status(now, store.revision(PART));
        let at = self.moment(now);
        let times = day::changes(self.sun(at.day), self.rules.change, self.rules.lead);
        all["settings"] = json!(self.saved.settings);
        all["imported"] = json!(self.saved.imported);
        all["temperature_offset"] = json!(self.saved.temperature);
        all["brightness_offset"] = json!(self.saved.brightness);
        all["cycle_seconds"] = json!(at.seconds);
        all["cycle_times"] = json!({
            "sunrise_start": times.rise.0, "sunrise_end": times.rise.1, "sunset_start": times.set.0, "sunset_end": times.set.1,
        });
        let within = |from: f64, to: f64| day::wrap(at.seconds - from, DAY) < day::wrap(to - from, DAY);
        let paused = self.preview.is_none() && (self.saved.screen.is_active(now.ms) || !self.reason().is_empty());
        all["cycle_state"] = json!(match () {
            () if !self.saved.managed => "disabled",
            () if paused => "paused",
            () if self.current != self.target => "transition",
            () if within(times.rise.1, times.set.0) => "day",
            () if within(times.set.1, times.rise.0) => "night",
            () => "transition",
        });
        all
    }

    /// Stored shortcuts with a key that is not known here. They stay as they are until they are set again.
    fn unread(&self) -> Option<String> {
        let odd = |name: &str| shortcuts::read(self.saved.settings.get(name)).is_err();
        let odd: Vec<&str> = shortcuts::NAMES.iter().zip(shortcuts::WORDS).filter(|(name, _)| odd(name)).map(|(_, word)| word).collect();
        (self.saved.managed && !odd.is_empty()).then(|| format!("These shortcuts have a key that cannot be used and have to be set again: {}.", odd.join(", ")))
    }

    /// The shortcuts that are to be taken, by the place of their name in `shortcuts::NAMES`.
    pub fn shortcuts(&self) -> Vec<(usize, shortcuts::Shortcut)> {
        if !self.saved.managed {
            return Vec::new();
        }
        let read = |(i, name): (usize, &&str)| Some((i, shortcuts::read(self.saved.settings.get(*name)).ok()??));
        shortcuts::NAMES.iter().enumerate().filter_map(read).collect()
    }

    /// True: the page should be shown.
    pub fn shortcut(&mut self, which: usize, now: Now, store: &mut Store) -> bool {
        let offset = |name: &str, delta: f64| json!({"action": "offset", "name": name, "delta": delta});
        let request = match which {
            0 => {
                let mode = if self.saved.screen.is_active(now.ms) { "enable" } else { "forever" };
                json!({"action": "pause", "target": "screen", "mode": mode})
            }
            1 => return true,
            2 => offset("temperature_offset", 100.0),
            3 => offset("temperature_offset", -100.0),
            4 => offset("brightness_offset", 0.05),
            5 => offset("brightness_offset", -0.05),
            _ => json!({"action": "offset_reset"}),
        };
        if let Err(e) = self.command(&request, now, store) {
            self.error = Some(e.to_string());
        }
        false
    }

    pub fn command(&mut self, request: &Value, now: Now, store: &mut Store) -> io::Result<Value> {
        let mut next = self.saved.clone();
        match request["action"].as_str() {
            Some("pause") => {
                let pause = self.pause(request, now)?;
                match request["target"].as_str() {
                    Some("lighting") => next.lights = pause,
                    Some("screen") => next.screen = pause,
                    _ => return Err(refused("the lights or the screen can be paused")),
                }
                self.keep(next, store)?;
                self.preview = None;
            }
            Some("save") => {
                if request["revision"].as_u64() != Some(store.revision(PART)) {
                    return Err(refused(crate::map::CHANGED));
                }
                next.settings = request["settings"].as_object().cloned().ok_or_else(|| refused("the settings are missing"))?;
                let rules = Rules::read(&next.settings)?;
                for name in shortcuts::NAMES.iter().filter(|name| next.settings.get(**name) != self.saved.settings.get(**name)) {
                    shortcuts::read(next.settings.get(*name))?;
                }
                let old = std::mem::replace(&mut self.rules, rules);
                next = self.with_sunrise(next);
                if let Err(e) = self.keep(next, store) {
                    self.rules = old;
                    return Err(e);
                }
            }
            Some("managed") => {
                next.managed = request["enabled"].as_bool().ok_or_else(|| refused("the warm screen is on or off"))?;
                if next.managed && self.other {
                    return Err(refused("close LightBulb first, so that only one program changes the screen"));
                }
                self.keep(next, store)?;
                if !self.saved.managed {
                    self.gamma.restore();
                    (self.current, self.target, self.way, self.preview, self.error) = (PLAIN, PLAIN, None, None, None);
                }
            }
            Some("preview") => {
                if !self.saved.managed {
                    return Err(refused("switch the warm screen on to see a day"));
                }
                self.preview = if self.preview.is_some() { None } else { Some((now.ms, now.at)) };
            }
            Some("offset_reset") => {
                (next.temperature, next.brightness) = (0.0, 0.0);
                self.keep(next, store)?;
            }
            Some("offset") => {
                match request["name"].as_str() {
                    Some("temperature_offset") => next.temperature += number(&request["delta"], -5000.0, 5000.0, "the change of colour")?,
                    Some("brightness_offset") => next.brightness += number(&request["delta"], -1.0, 1.0, "the change of brightness")?,
                    _ => return Err(refused("the colour or the brightness can be moved")),
                }
                self.keep(next, store)?;
            }
            _ => return Err(refused("the warm screen does not know this")),
        }
        self.gamma.refresh();
        self.tick(now, store);
        Ok(self.snapshot(now, store))
    }

    fn pause(&self, request: &Value, now: Now) -> io::Result<Pause> {
        let (kind, until) = match request["mode"].as_str() {
            Some("enable") => return Ok(Pause::default()),
            Some("forever") => (Until::Forever, 0),
            Some("sunrise") => (Until::Sunrise, self.next_sunrise(now.ms)),
            Some("duration") => {
                let minutes = request["minutes"].as_i64().filter(|m| PAUSES.contains(m));
                (Until::Time, now.ms + minutes.ok_or_else(|| refused("a pause has one of the lengths on the page"))? * 60_000)
            }
            _ => return Err(refused("a pause does not know this end")),
        };
        Ok(Pause { kind, started: now.ms, until })
    }

    /// Everything looks as it did without us. Nothing is done after this.
    pub fn end(&mut self) {
        self.gamma.restore();
        self.saved.managed = false;
    }
}

#[cfg(test)]
#[path = "screen_tests.rs"]
mod tests;
