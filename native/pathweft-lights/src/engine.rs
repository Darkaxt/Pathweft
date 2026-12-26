//! AMB-12 to AMB-16: the lights' own thread. On each beat it looks where the picture comes from, takes the newest colours,
//! brings them to their levels and hands each light what has changed. After OfficeAmbience.cpp of Darkaxt/OpenRGB-Ambient at 2fb7f47.
use crate::{
    capture::{ending, Camera, Look, Shot},
    config::{program_key, Place, Region, Settings},
    devices::Rgb,
    events::Signals,
    eyes::Eyes,
    levels::{self, Display, Fullscreen},
    log::Log,
    output::{Moment, Output, Test},
    rest::{Gate, Reason},
    runner::Runner,
    source::{self, Kind, Monitor, Rect},
};
use serde_json::{json, Value};
use std::{
    collections::{BTreeMap, VecDeque},
    sync::{atomic::Ordering::SeqCst, Arc},
    time::{Duration, Instant},
};

/// A capture that could not be started is tried again after this, so that a broken driver does not fill the log.
const RETRY: Duration = Duration::from_secs(1);
/// Without anything to capture: how often to look for something. A window that appears is told by Windows; what draws the
/// wallpaper may come without a word.
const LOOK: Duration = Duration::from_secs(1);
/// A wallpaper that cannot be read is tried again after this.
const REREAD: Duration = Duration::from_secs(30);
/// The gamma table changes without a word.
const BRIGHTNESS: Duration = Duration::from_secs(1);
const HEALTH: Duration = Duration::from_secs(60);
/// While nothing is shown, a beat is this long unless something happens.
const IDLE: Duration = Duration::from_millis(250);
/// Waiting for the bell is exact to 16 ms only, so times up to this are slept, and the bell is heard after them.
const EXACT: Duration = Duration::from_millis(100);
/// Pathweft's own effect asks for colours many times a second; after this it has stopped.
const GRID: Duration = Duration::from_secs(3);
/// How long white shows which light is which.
const IDENTIFY: Duration = Duration::from_secs(2);

/// A light as the engine sees it.
pub trait Lamp: Send {
    fn show(&self, colours: Arc<[Rgb]>);
    fn renew(&self);
}

impl Lamp for Arc<Runner> {
    fn show(&self, colours: Arc<[Rgb]>) {
        Runner::show(self, colours);
    }
    fn renew(&self) {
        Runner::renew(self);
    }
}

struct Light {
    lamp: Box<dyn Lamp>,
    /// It listens to colours only in a mode it can fall out of unseen, so it is taken over again whenever that does not show.
    streams: bool,
}

/// What the warm screen (AMB-17) knows of the display and the pauses.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Adjust {
    pub paused: bool,
    /// The brightness the warm screen has set, instead of asking the display.
    pub brightness: Option<f64>,
    /// How much of the night there is, from 0 to 1.
    pub night: Option<f64>,
}

/// What is on the main display, for keep awake (AMB-18).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Seen {
    pub app: bool,
    pub saver: bool,
}

struct Source {
    kind: Kind,
    window: isize,
    at: Rect,
    display: Rect,
    program: String,
    fullscreen: bool,
    /// `None`: it could not be captured.
    shot: Option<Arc<dyn Shot>>,
}

pub struct Parts {
    pub signals: Arc<Signals>,
    pub eyes: Box<dyn Eyes>,
    pub camera: Box<dyn Camera>,
    pub gate: Gate,
    pub log: Arc<Log>,
}

pub struct Engine {
    signals: Arc<Signals>,
    eyes: Box<dyn Eyes>,
    camera: Box<dyn Camera>,
    gate: Gate,
    log: Arc<Log>,
    settings: Settings,
    map: Vec<Place>,
    lights: BTreeMap<String, Light>,
    pub adjust: Adjust,

    monitor: Option<Monitor>,
    saver: bool,
    secure: bool,
    seen: Seen,
    fullscreen: Fullscreen,

    source: Option<Source>,
    number: u64,
    /// The Windows wallpaper, until a capture has given a picture.
    still: Option<Arc<dyn Shot>>,
    /// The wallpaper is shown first after a start, a rest or a pause.
    still_first: bool,
    still_after: Option<Instant>,
    retry: Option<Instant>,
    look: Option<Instant>,
    captures: bool,
    grid: Option<Instant>,
    picture: Arc<[Rgb]>,
    error: Option<String>,

    rest: Option<Reason>,
    woke: u64,
    display: Display,
    display_read: Option<Instant>,
    test: Test,
    test_from: Instant,
    output: Output,
    beat: Instant,
    health: Instant,
    beats: u64,
    sent: u64,
    frame_times: VecDeque<Instant>,
}

impl Engine {
    pub fn new(parts: Parts, settings: Settings, map: Vec<Place>, now: Instant) -> Self {
        let Parts { signals, eyes, camera, gate, log } = parts;
        signals.start_again();
        Self {
            signals,
            eyes,
            camera,
            gate,
            log,
            settings,
            map,
            lights: BTreeMap::new(),
            adjust: Adjust::default(),
            monitor: None,
            saver: false,
            secure: false,
            seen: Seen::default(),
            fullscreen: Fullscreen::default(),
            source: None,
            number: 0,
            still: None,
            still_first: true,
            still_after: None,
            retry: None,
            look: None,
            captures: true,
            grid: None,
            picture: Arc::default(),
            error: None,
            rest: None,
            woke: 0,
            display: Display::default(),
            display_read: None,
            test: Test::None,
            test_from: now,
            output: Output::default(),
            beat: now,
            health: now,
            beats: 0,
            sent: 0,
            frame_times: VecDeque::new(),
        }
    }

    /// `streams`: see `Light`. A light the map does not have stays dark until it has.
    pub fn add(&mut self, id: &str, lamp: Box<dyn Lamp>, streams: bool) {
        self.lights.insert(id.to_owned(), Light { lamp, streams });
        self.output.forget();
    }

    /// The light is handed back, to be let go of.
    pub fn remove(&mut self, id: &str) -> Option<Box<dyn Lamp>> {
        self.lights.remove(id).map(|l| l.lamp)
    }

    /// How often the PC has woken up.
    pub fn woke(&self) -> u64 {
        self.woke
    }

    /// Both take effect on the picture that is there.
    pub fn configure(&mut self, settings: Settings, map: Vec<Place>) {
        let ids = |map: &[Place]| map.iter().map(|p| (p.id.clone(), p.regions.len())).collect::<Vec<_>>();
        let same = ids(&self.map) == ids(&map);
        (self.settings, self.map) = (settings, map);
        self.signals.look_again();
        if !same {
            self.output.forget();
            self.release();
            self.signals.start_again();
            return;
        }
        let regions = self.regions();
        let shots = [self.source.as_ref().and_then(|s| s.shot.clone()), self.still.clone()];
        for shot in shots.into_iter().flatten() {
            if let Err(e) = shot.set(&self.settings, &regions) {
                self.log.write("settings_error", json!({"message": e.to_string()}));
                self.signals.start_again();
            }
        }
    }

    pub fn settings(&self) -> &Settings {
        &self.settings
    }

    pub fn map(&self) -> &[Place] {
        &self.map
    }

    /// Why everything is dark now, if nobody is there.
    pub fn rest(&self) -> Option<Reason> {
        self.rest
    }

    /// Whether nobody may be there, for keep awake. A display that is only dark does not count: something may go on without it.
    pub fn is_deserted(&self) -> bool {
        self.resting(false).is_some()
    }

    /// The name of the main display.
    pub fn display(&self) -> Option<&str> {
        self.monitor.as_ref().map(|m| m.name.as_str())
    }

    pub fn fullscreen(&self) -> Option<&str> {
        self.fullscreen.0.as_deref()
    }

    pub fn current_test(&self) -> &Test {
        &self.test
    }

    /// The part of the picture each light takes its colour from now, light after light.
    pub fn used(&self) -> Arc<[Region]> {
        self.shot().map(|s| s.look().used).unwrap_or_default()
    }

    pub fn seen(&self) -> Seen {
        self.seen
    }

    pub fn test(&mut self, test: Test, now: Instant) {
        (self.test, self.test_from) = (test, now);
    }

    /// The picture that is shown now, for previews.
    pub fn shot(&self) -> Option<Arc<dyn Shot>> {
        let live = self.source.as_ref().and_then(|s| s.shot.as_ref()).filter(|s| s.look().frames > 0);
        live.or(self.still.as_ref()).cloned()
    }

    /// AMB-35: Pathweft's own effect wants the picture. It gets it even while the lights here are at 0.
    pub fn shot_for_grid(&mut self, now: Instant) -> Option<Arc<dyn Shot>> {
        self.grid = Some(now);
        if self.rest.is_some() { None } else { self.shot() }
    }

    /// The colours each light of the map shows.
    pub fn shown(&self, light: usize) -> Option<&[Rgb]> {
        self.output.shown(light)
    }

    fn regions(&self) -> Vec<Region> {
        self.map.iter().flat_map(|p| p.regions.iter().copied()).collect()
    }

    fn muted(&self) -> bool {
        self.map.iter().all(|p| levels::own(&self.settings, &self.fullscreen, &p.id) == 0.0)
    }

    /// Black on purpose, though nobody is away.
    fn dark(&self) -> bool {
        self.adjust.paused || !self.settings.enabled || self.muted()
    }

    /// Whether a test is dark too. One that shows which light is which is also seen while the lights are switched off.
    pub fn is_test_dark(&self) -> bool {
        let shown = self.settings.enabled || matches!(self.test, Test::Identify { .. } | Test::Calibration);
        self.rest.is_some() || self.adjust.paused || self.muted() || !shown
    }

    /// How bright a light is now, from 0 to 1, with its level, the program's, the night's and the display's.
    fn gain(&self, id: &str) -> f64 {
        levels::day_and_night(&self.settings, id, self.adjust.night, self.display.factor) * levels::own(&self.settings, &self.fullscreen, id)
    }

    /// True when this specific light should be dark (rest, pause, off, or nothing is left of its brightness).
    pub fn is_dark_for(&self, id: &str) -> bool {
        self.rest.is_some() || self.adjust.paused || !self.settings.enabled || self.gain(id) == 0.0
    }

    fn needs_picture(&self, now: Instant) -> bool {
        !self.map.is_empty() && (!self.dark() || self.grid.is_some_and(|at| now.saturating_duration_since(at) < GRID))
    }

    /// `display`: a dark display is a reason too.
    fn resting(&self, display: bool) -> Option<Reason> {
        let s = &self.signals;
        [
            (s.locked.load(SeqCst), Reason::Locked),
            (s.suspended.load(SeqCst), Reason::Suspended),
            (display && s.display_off.load(SeqCst), Reason::DisplayOff),
            (self.saver, Reason::Screensaver),
            (self.secure, Reason::SecureDesktop),
            // before the first look nothing is known
            (self.monitor.is_none(), Reason::NoDisplay),
            (self.gate.held(), Reason::AwaitingInput),
        ]
        .into_iter()
        .find_map(|(so, reason)| so.then_some(reason))
    }

    fn drop_source(&mut self) {
        if let Some(shot) = self.source.take().and_then(|s| s.shot) {
            shot.retire();
        }
        self.retry = None;
    }

    fn drop_still(&mut self) {
        if let Some(shot) = self.still.take() {
            shot.retire();
        }
    }

    /// Nothing is looked at any more, and no old colours come back later.
    fn release(&mut self) {
        self.drop_source();
        self.drop_still();
        self.picture = Arc::default();
        (self.still_first, self.still_after, self.look, self.error) = (true, None, None, None);
    }

    fn set_captures(&mut self, wanted: bool) {
        if wanted == self.captures {
            return;
        }
        self.captures = wanted;
        self.release();
        self.signals.start_again();
        self.log.write("capture_pause", json!({"paused": !wanted}));
    }

    /// One beat. `now` is given so that tests need not wait.
    pub fn tick(&mut self, now: Instant) {
        self.set_captures(self.needs_picture(now));
        let s = self.signals.clone();
        // nobody tells when there was input, so it is asked for, but only while it is waited for
        if self.gate.held() && self.gate.is_new(self.eyes.last_input()) {
            s.look_again();
        }
        if self.look.is_some_and(|at| now >= at) {
            self.look = None;
            s.look_again();
        }
        if self.retry.is_some_and(|at| now >= at) {
            self.retry = None;
            s.start_again();
        }
        let away = [&s.locked, &s.display_off, &s.suspended].iter().any(|b| b.load(SeqCst));
        if !away && s.take_dirty() {
            self.choose(now);
        }
        self.note_rest();
        if self.rest.is_some() {
            // most ends of a rest are told; the others are found by looking
            let look = self.look.or(Some(now + LOOK));
            self.release();
            self.look = look;
            self.set_fullscreen(Fullscreen::default());
            self.seen = Seen::default();
        }
        self.read_brightness(now);
        self.take_picture();
        if matches!(self.test, Test::Identify { .. }) && now.saturating_duration_since(self.test_from) >= IDENTIFY {
            self.test = Test::None;
        }
        self.show(now);
        self.beat = now;
        self.beats += 1;
        if self.is_idle() {
            self.frame_times.clear();
        } else {
            while self.frame_times.front().is_some_and(|t| now.saturating_duration_since(*t) > Duration::from_secs(1)) {
                self.frame_times.pop_front();
            }
            self.frame_times.push_back(now);
        }
        if self.rest.is_none() && now.saturating_duration_since(self.health) >= HEALTH {
            self.health = now;
            self.log.write("health", self.report());
        }
    }

    fn note_rest(&mut self) {
        let reason = self.resting(true);
        let slept = reason.is_none() && self.signals.take_resumed();
        if reason == self.rest && !slept {
            return;
        }
        self.log.write("rest_transition", json!({"previous": self.rest.map(Reason::name), "reason": reason.map(Reason::name)}));
        self.woke += u64::from(slept);
        let left = self.rest.is_some() && reason.is_none();
        self.rest = reason;
        // the lights are still black, so taking them over again does not show
        for light in self.lights.values().filter(|l| slept || left && l.streams) {
            light.lamp.renew();
        }
    }

    fn set_fullscreen(&mut self, new: Fullscreen) {
        if new != self.fullscreen {
            self.log.write("fullscreen", json!({"program": new.0}));
            self.fullscreen = new;
        }
    }

    /// Looks at the desktop and decides what the lights follow.
    fn choose(&mut self, now: Instant) {
        let desk = self.eyes.desk();
        (self.saver, self.secure) = (desk.has_saver(), desk.is_secure());
        if self.monitor != desk.monitor {
            let display = desk.monitor.as_ref().map(|m| [m.bounds.0, m.bounds.1, m.bounds.2, m.bounds.3]);
            self.log.write("main_display", json!({"bounds": display}));
        }
        self.monitor = desk.monitor;
        let usable = !self.secure && self.monitor.is_some();
        let input = self.eyes.last_input();
        if self.gate.see(self.saver, usable, input) {
            self.release();
        }
        let Some(display) = self.monitor.clone().filter(|_| self.resting(true).is_none()) else { return };

        let windows = self.eyes.windows();
        let front = source::front(&windows, &display);
        self.seen = Seen {
            app: matches!(front, Some((Kind::App, _))),
            saver: matches!(front, Some((Kind::Screensaver, _))),
        };
        let program = front.filter(|(kind, w)| *kind == Kind::App && w.is_fullscreen(&display)).map(|(_, w)| w.program.clone());
        self.set_fullscreen(Fullscreen(program));
        // a program may have its own levels, or none at all
        self.set_captures(self.needs_picture(now));
        if !self.captures {
            return;
        }
        if self.signals.take_wallpaper() && self.source.is_none() {
            self.drop_still();
            self.still_after = None;
        }
        if self.still_first && !self.seen.saver {
            self.still_first = false;
            // starting a capture may take a while, so this picture is shown first
            if self.read_still(display.bounds, now) {
                // nothing is captured yet, so there is nothing to begin anew
                self.signals.take_invalid();
                self.signals.look_again();
                return;
            }
        }
        let found = match front {
            Some((kind, w)) => Some((kind, w.handle, w.bounds, program_key(&w.program), kind == Kind::Screensaver || w.is_fullscreen(&display))),
            None => source::wallpaper(&self.eyes.hosts(), &display).map(|h| (Kind::Wallpaper, h.handle, h.bounds, String::new(), false)),
        };
        match found {
            Some((kind, window, at, program, fullscreen)) => {
                self.follow(Source { kind, window, at, display: display.bounds, program, fullscreen, shot: None }, now)
            }
            None => self.follow_nothing(display.bounds, now),
        }
    }

    fn read_still(&mut self, display: Rect, now: Instant) -> bool {
        self.drop_still();
        let began = Instant::now();
        match self.camera.still(display, &self.regions(), &self.settings) {
            Ok(shot) => {
                self.still = Some(shot);
                self.log.write("wallpaper_ready", json!({"load_ms": began.elapsed().as_millis() as u64}));
                true
            }
            Err(e) => {
                self.still_after = Some(now + REREAD);
                self.log.write("wallpaper_error", json!({"message": e.to_string()}));
                false
            }
        }
    }

    /// No program fills the display and nothing draws a moving wallpaper: the Windows wallpaper is all there is.
    fn follow_nothing(&mut self, display: Rect, now: Instant) {
        self.look = Some(now + LOOK);
        let moved = self.signals.take_invalid();
        if self.source.is_some() {
            self.log.write("source", json!({"mode": "waiting"}));
        }
        if self.still.is_none() || moved {
            if self.still_after.is_some_and(|at| now < at) && !moved {
                return self.drop_source();
            }
            self.read_still(display, now);
        }
        // the last colours stay until the wallpaper gives others
        self.drop_source();
    }

    fn follow(&mut self, mut new: Source, now: Instant) {
        self.look = None;
        let force = self.signals.take_invalid();
        if let Some(old) = &mut self.source {
            let same = (old.kind, old.window, old.at, old.display) == (new.kind, new.window, new.at, new.display);
            if same && !force {
                old.program = new.program;
                old.fullscreen = new.fullscreen;
                return;
            }
        }
        self.drop_source();
        self.number += 1;
        match self.camera.live(new.window, new.at, new.display, &self.regions(), &self.settings, self.number) {
            Ok(shot) => {
                new.shot = Some(shot);
                self.error = None;
            }
            Err(e) => {
                self.retry = Some(now + RETRY);
                self.error = Some(e.to_string());
            }
        }
        self.log.write("source", json!({"generation": self.number, "mode": new.kind.name(), "forced": force, "error": self.error}));
        self.source = Some(new);
    }

    fn look_at_source(&self) -> Option<Look> {
        self.source.as_ref().and_then(|s| s.shot.as_ref()).map(|s| s.look())
    }

    fn take_picture(&mut self) {
        if let Some(look) = self.look_at_source() {
            if look.closed {
                self.drop_source();
                self.signals.start_again();
                return;
            }
            self.error = look.error;
            if look.frames > 0 {
                self.picture = look.colours;
                self.drop_still();
                return;
            }
        }
        if let Some(still) = &self.still {
            self.picture = still.look().colours;
        }
    }

    fn read_brightness(&mut self, now: Instant) {
        let Some(display) = self.monitor.as_ref().filter(|_| self.rest.is_none()) else { return };
        if let Some(factor) = self.adjust.brightness {
            self.display = Display { name: display.name.clone(), factor, error: None };
            self.display_read = None;
            return;
        }
        let due = self.display_read.is_none_or(|at| now.saturating_duration_since(at) >= BRIGHTNESS) || self.display.name != display.name;
        if !self.settings.follow_display || !due {
            return;
        }
        self.display_read = Some(now);
        let before = self.display.clone();
        let ramp = self.eyes.ramp(&display.name);
        self.display.see(&display.name, ramp);
        if (before.factor - self.display.factor).abs() >= 0.001 || before.error != self.display.error {
            self.log.write("display_brightness", json!({"factor": self.display.factor, "error": self.display.error}));
        }
    }

    fn show(&mut self, now: Instant) {
        let gains: Vec<f64> = self.map.iter().map(|p| self.gain(&p.id)).collect();
        let moment = Moment {
            settings: &self.settings,
            map: &self.map,
            picture: &self.picture,
            dark: self.is_test_dark(),
            test: &self.test,
            seconds: now.saturating_duration_since(self.test_from).as_secs_f64(),
            gains: &gains,
            elapsed_ms: now.saturating_duration_since(self.beat).as_secs_f64() * 1000.0,
        };
        for (place, colours) in self.map.iter().zip(self.output.step(&moment)) {
            if let (Some(light), Some(colours)) = (self.lights.get(&place.id), colours) {
                light.lamp.show(colours);
                self.sent += 1;
            }
        }
    }

    pub fn mode(&self) -> &'static str {
        match &self.source {
            _ if self.rest.is_some() => "resting",
            Some(source) => source.kind.name(),
            None if self.still.is_some() => Kind::Wallpaper.name(),
            None => "waiting",
        }
    }

    /// The state for pages and the log: no titles, addresses or keys.
    pub fn report(&self) -> Value {
        let look = self.look_at_source().unwrap_or_default();
        let output_fps = if self.is_idle() { 0.0 } else { self.frame_times.len() as f64 };
        let (source_kind, source_name) = match &self.source {
            _ if self.rest.is_some() => ("none", ""),
            Some(s) => match s.kind {
                Kind::Wallpaper => ("wallpaper", ""),
                Kind::Screensaver => ("fullscreen", s.program.as_str()),
                Kind::App => (if s.fullscreen { "fullscreen" } else { "maximized" }, s.program.as_str()),
            },
            None if self.still.is_some() => ("wallpaper", ""),
            None => ("none", ""),
        };
        let fullscreen_profile = self.fullscreen.0.as_ref().is_some_and(|p| self.settings.programs.contains_key(p));
        json!({
            "mode": self.mode(),
            "rest_reason": self.rest.map_or("", Reason::name),
            "rest_error": self.gate.error(),
            "source_generation": self.number,
            "source": {"kind": source_kind, "name": source_name},
            "capture_paused": !self.captures,
            "capture_active": self.source.as_ref().is_some_and(|s| s.shot.is_some()),
            "capture_releases_pending": ending(),
            "wallpaper_image_active": self.still.is_some(),
            "fullscreen_active": self.fullscreen.0.is_some(),
            "fullscreen_executable": self.fullscreen.0,
            "fullscreen_profile": fullscreen_profile,
            "intensity_muted": self.muted(),
            "display_brightness_factor": if self.settings.follow_display { self.display.factor } else { 1.0 },
            "display_brightness_error": self.display.error,
            "input_frames": look.frames,
            "changed_input_frames": look.changed,
            "sampling_passes": look.passes,
            "gpu_processing_ms": look.took.as_secs_f64() * 1000.0,
            "output_frames": self.beats,
            "output_fps": output_fps,
            "device_submissions": self.sent,
            "has_valid_frame": !self.picture.is_empty(),
            "error": self.error,
            "diagnostic_error": self.log.error(),
        })
    }

    /// Whether the next beat can wait: everything is black and stays so.
    fn is_idle(&self) -> bool {
        self.rest.is_some() || !self.captures && self.test == Test::None
    }

    /// Beats until `each` says that it is enough (`None`). `each` is for what others ask of the engine; it is called after
    /// every beat, when somebody rings the bell of the signals, and again after the time it returns.
    pub fn run(&mut self, mut each: impl FnMut(&mut Self) -> Option<Duration>) {
        let mut next = Instant::now();
        loop {
            let now = Instant::now();
            if now >= next {
                self.tick(now);
                let frame = Duration::from_secs_f64(1.0 / f64::from(self.settings.fps));
                // a late beat is not made up for
                next = if self.is_idle() { now + IDLE } else { (next + frame).max(Instant::now()) };
            }
            let Some(most) = each(self) else { return };
            let left = next.saturating_duration_since(Instant::now()).min(most);
            if !self.is_idle() && left <= EXACT {
                std::thread::sleep(left);
            } else if self.signals.wait(left) {
                next = Instant::now();
            }
        }
    }
}

impl Drop for Engine {
    fn drop(&mut self) {
        self.drop_source();
        self.drop_still();
    }
}

#[cfg(test)]
#[path = "engine_tests.rs"]
pub(crate) mod tests;
