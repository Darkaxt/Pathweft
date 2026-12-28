//! AMB-11: what pages ask for, and everything around the engine that has to go on: the warm screen, keep awake, the lights that
//! come and go, the shortcuts. All of it on the lights' own thread, between two beats, so nothing is changed halfway.
//! After `command`, `snapshot` and `intensitySnapshot` of Darkaxt/OpenRGB-Ambient at 2fb7f47 (protocol 1).
use crate::{
    awake::{Awake, Context},
    capture::Shot,
    clock,
    config::{read_map, refused, Settings},
    devices::{effect::{Choice, Effect}, plan::Plan, Info},
    engine::{Adjust, Engine},
    events::Signals,
    lights::Family,
    log::Log,
    map,
    output::Test,
    outside::Outside,
    runner::{Override, Runner, State},
    screen::{Now, Screen, OTHER},
    shortcuts,
    store::Store,
};
use serde_json::{json, Map, Value};
use trial::{tested, Keeper, Spared};
use std::{
    io,
    path::PathBuf,
    sync::{
        atomic::Ordering::SeqCst,
        mpsc::{channel, sync_channel, Receiver, Sender, SyncSender},
        Arc, Weak,
    },
    time::{Duration, Instant},
};

mod hardware;
pub mod network;
mod profiles;
mod state;
mod trial;

const PART: &str = "lights";
/// AMB-32: the light program that drives the same lights. While it runs, this one touches nothing.
pub const RIVAL: &str = "openrgb.exe";
/// The screen's colour goes in steps of this.
const MOVING: Duration = Duration::from_millis(50);
const CALM: Duration = Duration::from_secs(1);
/// How often to look for a program that changes the lights or the screen too.
const OTHERS: Duration = Duration::from_secs(3);
/// A test ends when the page that began it has not kept it for so long: the page is gone. Nor are effects looked at any more.
const FORGOTTEN: Duration = Duration::from_secs(5);
/// A page waits 10 s for an answer.
const PATIENCE: Duration = Duration::from_secs(9);
/// How long the lights may take to be let go of at the end.
const FAREWELL: Duration = Duration::from_secs(3);

/// Everything a page may set, with the values of a new PC.
pub(crate) fn defaults() -> Map<String, Value> {
    let all = json!({
        "monitor": "primary", "enabled": true, "fps": 15, "smoothing_ms": 140.0,
        "strategy": "mapped", "depth": 10.0, "adaptive_min": 3.0, "adaptive_max": 20.0, "black_bar_detect": false,
        "blur": 0.0, "saturation": 1.0, "brightness": 1.0, "follow_display_brightness": true,
        "lighting_intensity": 100.0, "fullscreen_intensity": 50.0, "device_intensity": {}, "device_night_level": {}, "fullscreen_profiles": {},
        "min_luminance": 0.0, "ema_alpha": 0.35, "scene_cut": 255.0, "smoothing_mode": "time",
        "standby": "hold", "standby_brightness": 0.15, "effect_center_x": 0.5, "effect_center_y": 0.5,
    });
    all.as_object().cloned().unwrap_or_default()
}

fn with_defaults(own: &Map<String, Value>) -> Map<String, Value> {
    let mut all = defaults();
    all.extend(own.iter().map(|(k, v)| (k.clone(), v.clone())));
    all
}

fn base64(data: &[u8]) -> String {
    const SIGNS: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut text = String::with_capacity(data.len().div_ceil(3) * 4);
    for part in data.chunks(3) {
        let bits = (0..3).fold(0u32, |all, i| all << 8 | u32::from(part.get(i).copied().unwrap_or(0)));
        for i in 0..4 {
            text.push(if i <= part.len() { SIGNS[(bits >> (18 - 6 * i)) as usize & 63] as char } else { '=' });
        }
    }
    text
}

/// What is left to do on the thread of whoever asked, because it waits for the graphics card.
pub enum Answer {
    Ready(Value),
    Preview { all: Value, shot: Arc<dyn Shot>, of: String, known: String, blur: Option<f64> },
    Grid { shot: Option<Arc<dyn Shot>>, columns: u32, rows: u32, keyboard: bool },
    /// Waits for the network.
    Work(Box<dyn FnOnce() -> io::Result<Value> + Send>),
}

impl Answer {
    fn finish(self) -> io::Result<Value> {
        match self {
            Self::Ready(all) => Ok(all),
            Self::Preview { mut all, shot, of, known, blur } => {
                match shot.preview(blur) {
                    Ok(Some(preview)) => {
                        let key = format!("{of}:{}:{}", preview.number, blur.unwrap_or(-1.0));
                        if key != known {
                            all["preview_png"] = json!(base64(&preview.png));
                        }
                        all["preview_generation"] = json!(key);
                    }
                    Ok(None) => {}
                    Err(e) => all["preview_error"] = json!(e.to_string()),
                }
                let (encodes, encode_ms) = shot.preview_stats();
                all["preview_encodes"] = json!(encodes);
                all["preview_encode_ms"] = json!(encode_ms);
                Ok(all)
            }
            Self::Work(work) => work(),
            Self::Grid { shot, columns, rows, keyboard } => {
                let colours = shot.map(|s| s.grid(columns, rows)).transpose()?.flatten();
                Ok(json!({"colours": colours.map(|c| base64(&c)), "keyboard": keyboard}))
            }
        }
    }
}

struct Ask {
    request: Value,
    /// In place of a request; never from outside.
    join: Option<network::Join>,
    reply: SyncSender<io::Result<Answer>>,
}

/// Where requests are handed in, from any thread.
#[derive(Clone)]
pub struct Desk(Sender<Ask>, Arc<Signals>);

impl Desk {
    pub fn ask(&self, request: Value) -> io::Result<Value> {
        self.hand_in(|reply| Ask { request, join: None, reply })
    }

    fn hand_in(&self, make: impl FnOnce(SyncSender<io::Result<Answer>>) -> Ask) -> io::Result<Value> {
        let (reply, answer) = sync_channel(1);
        let ended = |_| io::Error::other("the ambient lights are ending");
        self.0.send(make(reply)).map_err(|_| ended(()))?;
        self.1.ring();
        answer.recv_timeout(PATIENCE).map_err(|_| ended(()))??.finish()
    }
}

/// Whether an effect other than the stored one was chosen for the light. `saved`: as it is in the settings.
pub(crate) fn has_own_effect(saved: &Value, family: &Family) -> bool {
    hardware::Chosen::read(saved, family).has_effect()
}

/// A choice for a light that has not been sent, as it is stored.
pub(crate) fn chosen(choice: &Choice) -> Value {
    hardware::Chosen::record(choice, hardware::Sent::No)
}

struct Held {
    family: Family,
    /// `None`: switched off in the light map.
    runner: Option<Arc<Runner>>,
    /// Still being let go of. The light is not opened again before that is done.
    leaving: Option<Arc<Runner>>,
    state: State,
    plan: Option<Arc<Plan>>,
    /// Cached device info (never logged).
    info: Info,
    /// Cached effect list from when this light was open.
    effects: Option<Arc<Vec<Effect>>>,
    /// For a light that is switched off.
    there: bool,
    /// It is to follow the screen.
    wanted: bool,
    /// For a light Pathweft drives too: it has let go of it since then.
    free: bool,
    chosen: hardware::Chosen,
}

impl Held {
    /// `chosen`: its own effect, as it is stored.
    fn new(family: Family, chosen: Option<&Value>) -> Self {
        let chosen = chosen.map(|of| hardware::Chosen::read(of, &family)).unwrap_or_default();
        Self {
            family,
            runner: None,
            leaving: None,
            state: State::default(),
            plan: None,
            info: Info::default(),
            effects: None,
            there: false,
            wanted: false,
            free: false,
            chosen,
        }
    }
}

pub struct Parts {
    pub signals: Arc<Signals>,
    pub log: Arc<Log>,
    pub store: Store,
    pub screen: Screen,
    pub awake: Awake,
    pub outside: Box<dyn Outside>,
    pub families: Vec<Family>,
    pub network: network::Shared,
    /// Where the settings are.
    pub folder: PathBuf,
    /// What went wrong with the lights before this, for the status.
    pub error: Option<String>,
    /// Shows Pathweft's page.
    pub show: Box<dyn Fn() + Send>,
    /// Asks Pathweft's helper to let go of the laptop's keyboard; it answers with `keyboard_free`.
    pub claim: Box<dyn Fn() + Send>,
}

pub struct House {
    signals: Arc<Signals>,
    log: Arc<Log>,
    store: Store,
    screen: Screen,
    awake: Awake,
    outside: Box<dyn Outside>,
    show: Box<dyn Fn() + Send>,
    claim: Box<dyn Fn() + Send>,
    lights: Vec<Held>,
    /// Lights that were removed and are still being let go of.
    gone: Vec<(String, Arc<Runner>)>,
    network: network::Shared,
    folder: PathBuf,
    desk: Desk,
    /// The map or the settings are to be handed to the engine.
    changed: bool,
    /// How often the PC had woken up when the lights were looked at last.
    woke: u64,
    settings: Map<String, Value>,
    /// The saved map, and after it the lights that joined since.
    map: Vec<Value>,
    /// Last known baseline plan per light id, for `default_layout` before a light opens in this run.
    saved_plans: Map<String, Value>,
    rescan: Option<profiles::Rescan>,
    revision: u64,
    asks: Receiver<Ask>,
    spared: Spared,
    /// The number of the last calibration or standby test.
    test: u64,
    keeper: Keeper,
    others: Option<Instant>,
    /// The other light program has been started.
    gives_way: bool,
    keys_changed: bool,
    /// Tells one picture's preview from another's.
    shot: Option<Weak<dyn Shot>>,
    shots: u64,
    health: Instant,
    checkpoint: state::Checkpoint,
    error: Option<String>,
}

impl House {
    /// Settings that make no sense are an error; nothing is started or overwritten then.
    pub fn new(parts: Parts, engine: &mut Engine) -> io::Result<(Self, Desk)> {
        let Parts { signals, log, store, screen, awake, outside, families, network, folder, error, show, claim } = parts;
        let saved = store.get(PART).cloned().unwrap_or(json!({}));
        let own = saved.get("settings").and_then(Value::as_object).cloned().unwrap_or_default();
        let map = saved.get("layout").map_or(Ok(Vec::new()), |l| l.as_array().cloned().ok_or_else(|| refused("the light map is not readable")))?;
        let saved_plans = saved.get("plans").and_then(Value::as_object).cloned().unwrap_or_default();
        let (ask, asks) = channel();
        let desk = Desk(ask, signals.clone());
        let checkpoint = state::Checkpoint::new(&folder);
        let held = |family: Family| {
            let chosen = saved["effects"].get(&family.id);
            Held::new(family, chosen)
        };
        let mut house = Self {
            signals,
            log,
            store,
            screen,
            awake,
            outside,
            show,
            claim,
            lights: families.into_iter().map(held).collect(),
            gone: Vec::new(),
            network,
            folder,
            desk: desk.clone(),
            changed: false,
            woke: 0,
            settings: with_defaults(&own),
            map,
            saved_plans,
            rescan: None,
            revision: 1,
            asks,
            spared: Spared::default(),
            // a page of an earlier start does not have the number of a test of this one
            test: clock::now() as u64,
            keeper: Keeper::Connection(0),
            others: None,
            gives_way: false,
            keys_changed: true,
            shot: None,
            shots: 0,
            health: Instant::now(),
            checkpoint,
            error,
        };
        house.apply(engine)?;
        for light in &mut house.lights {
            light.there = (light.family.there)().unwrap_or(false);
        }
        Ok((house, desk))
    }

    fn apply(&mut self, engine: &mut Engine) -> io::Result<()> {
        engine.configure(Settings::read(&json!(self.settings))?, read_map(&json!(self.map))?);
        Ok(())
    }

    /// What there is to do between two beats. Returns how long it may take until the next time; `None`: this is the end.
    pub fn step(&mut self, engine: &mut Engine) -> Option<Duration> {
        if self.signals.is_ending() {
            return None;
        }
        let now = Now { ms: clock::now(), at: Instant::now() };
        self.hear_windows(now);
        if self.gives_way {
            return None;
        }
        while let Ok(ask) = self.asks.try_recv() {
            let answer = match ask.join {
                Some(join) => self.join(join).map(Answer::Ready),
                None => self.answer(&ask.request, engine, now),
            };
            // whoever does not wait any more does not get it
            let _ = ask.reply.send(answer);
            self.signals.ring(); // the next beat shows it
        }
        if matches!(self.keeper, Keeper::Page(at) if now.at.saturating_duration_since(at) >= FORGOTTEN) {
            engine.test(Test::None, now.at);
            self.keeper = Keeper::Connection(0);
        }
        self.keep_lights(engine);
        self.screen.tick(now, &mut self.store);
        let awake_before = self.awake.status();
        self.awake.tick(self.context(engine), now.ms, &mut self.store);
        let awake_after = self.awake.status();
        if awake_after != awake_before {
            self.log.write("awake_transition", awake_after);
        }
        engine.adjust = Adjust {
            paused: self.screen.lights_paused(now),
            brightness: engine.display().and_then(|d| self.screen.brightness(d)),
            night: self.screen.night(),
        };
        if std::mem::take(&mut self.keys_changed) {
            self.signals.want_shortcuts(self.screen.shortcuts());
        }
        let health_due = now.at.saturating_duration_since(self.health) >= state::HEALTH;
        if health_due || self.checkpoint.is_due(now.at) {
            let status = self.status(engine, now);
            let preview_encodes = engine.shot().map_or(0, |s| s.preview_stats().0);
            self.checkpoint.maybe_write(&status, self.revision, preview_encodes, now.at, false, &self.log);
            if health_due {
                self.health = now.at;
                self.log.write("health", status);
            }
        }
        Some(if self.screen.is_moving() { MOVING } else { CALM })
    }

    fn hear_windows(&mut self, now: Now) {
        let signals = self.signals.clone();
        if signals.take_front() {
            self.screen.front_changed(self.outside.front());
        }
        if signals.take_colours() {
            self.screen.refresh();
        }
        if signals.take_displays() {
            self.screen.displays_changed();
        }
        if signals.take_clock() {
            let before = self.screen.error().map(str::to_owned);
            self.screen.clock_changed(&mut self.store);
            if let Some(msg) = self.screen.error().filter(|m| before.as_deref() != Some(*m)) {
                self.log.write("screen_event_error", json!({"source": "clock", "message": msg}));
            }
        }
        if signals.take_devices() {
            for light in &mut self.lights {
                match light.runner.as_ref().or(light.chosen.runner.as_ref()) {
                    Some(runner) => runner.look(),
                    None => light.there = (light.family.there)().unwrap_or(false),
                }
            }
        }
        if let Some(refused) = signals.take_refused() {
            let names: Vec<&str> = refused.iter().filter_map(|which| shortcuts::WORDS.get(*which).copied()).collect();
            self.screen.shortcut_error = (!names.is_empty()).then(|| format!("Another program has the shortcut for: {}", names.join(", ")));
        }
        for which in signals.take_pressed() {
            let before = self.screen.error().map(str::to_owned);
            if self.screen.shortcut(which, now, &mut self.store) {
                (self.show)();
            }
            if let Some(msg) = self.screen.error().filter(|m| before.as_deref() != Some(*m)) {
                self.log.write("screen_event_error", json!({"source": "shortcut", "which": which, "message": msg}));
            }
        }
        if self.others.is_none_or(|at| now.at >= at) {
            self.others = Some(now.at + OTHERS);
            self.gives_way = self.outside.runs(RIVAL);
            if self.screen.managed() {
                self.screen.other_runs(self.outside.runs(OTHER));
            }
        }
    }

    fn context(&self, engine: &Engine) -> Context {
        let seen = engine.seen();
        Context { app: seen.app, allowed: !engine.is_deserted() && !seen.saver, display_on: !self.signals.display_off.load(SeqCst) }
    }

    /// Lights come, go, join the map, and are taken or let go of as the map says.
    fn keep_lights(&mut self, engine: &mut Engine) {
        self.gone.retain(|(id, runner)| {
            engine.remove(id);
            !runner.has_ended()
        });
        let woke = self.woke != engine.woke();
        self.woke = engine.woke();
        let (mut joined, now) = (std::mem::take(&mut self.changed), Instant::now());
        self.poll_rescan(now);
        for light in &mut self.lights {
            let id = &light.family.id.clone();
            if light.leaving.as_ref().is_some_and(|r| r.has_ended()) {
                light.leaving = None;
            }
            let entry = map::find(&self.map, id);
            let wanted = entry.is_none_or(|e| e["enabled"] != false);
            if !wanted {
                if let Some(runner) = light.runner.take() {
                    engine.remove(id);
                    runner.stop();
                    light.there = light.state.online;
                    (light.leaving, light.state) = (Some(runner), State::default());
                    (light.wanted, light.free) = (false, false);
                    self.log.write("light", json!({"id": id, "released": true}));
                }
                if let Some(own) = light.chosen.runner.as_ref().filter(|_| woke) {
                    own.renew();
                }
                let mut override_ = tested(engine, &self.map, light, &self.spared);
                if light.family.shared {
                    light.wanted = override_ != Override::None && light.there;
                    if !light.wanted {
                        (light.free, override_) = (false, Override::None);
                    } else if !light.free {
                        (self.claim)();
                        override_ = Override::None;
                    }
                } else if override_ == Override::None && light.chosen.has_effect() && engine.is_dark_for(id) {
                    override_ = Override::Dark;
                }
                light.keep_own(now, override_, &mut self.store, &self.log);
                continue;
            }
            if light.runner.is_none() && light.may_start(&*self.claim) {
                match Runner::start(id, (light.family.open)(), light.family.times.clone()) {
                    Ok(runner) => {
                        let runner = Arc::new(runner);
                        engine.add(id, Box::new(runner.clone()), light.family.streams);
                        light.runner = Some(runner);
                    }
                    Err(e) => self.error = Some(e.to_string()),
                }
            }
            let Some(runner) = &light.runner else { continue };
            let state = runner.state();
            if state != light.state {
                self.log.write("light", json!({"id": id, "online": state.online, "leds": state.leds, "error": state.fault}));
                light.plan = runner.plan();
                light.state = state;
            }
            let info = runner.info();
            if !info.is_empty() {
                light.info = info;
            }
            if let Some(effects) = runner.own_effects().effects {
                light.effects = Some(effects);
            }
            if let (true, None, Some(plan)) = (light.state.online, entry, &light.plan) {
                if map::join(&mut self.map, id, plan) {
                    joined = true;
                    self.revision += 1;
                } else {
                    self.error = Some("there is no room for another light in the light map".into());
                }
            }
        }
        if joined {
            if let Err(e) = self.apply(engine) {
                self.error = Some(e.to_string());
            }
        }
    }

    fn follows(&self, id: &str) -> bool {
        map::find(&self.map, id).is_none_or(|e| e["enabled"] != false)
    }

    fn light(&self, id: &str) -> Option<&Held> {
        self.lights.iter().find(|l| l.family.id == id)
    }

    /// Lit by us, or there while it is switched off.
    fn is_online(&self, entry: &Value) -> bool {
        self.light(entry["id"].as_str().unwrap_or_default())
            .is_some_and(|l| if l.runner.is_some() { l.state.online && l.state.leds == map::count(entry) } else { l.there })
    }

    /// What is wrong with a light that is there.
    fn fault(&self) -> Option<String> {
        self.error.clone().or_else(|| self.lights.iter().find_map(|l| l.state.fault.clone())).or_else(|| {
            let odd = |e: &&Value| self.light(e["id"].as_str().unwrap_or_default()).is_some_and(|l| l.state.online && l.state.leds != map::count(e));
            self.map.iter().find(odd).map(|e| format!("{} has another number of lights than its place in the light map", e["name"].as_str().unwrap_or_default()))
        })
    }

    fn status(&self, engine: &Engine, now: Now) -> Value {
        let mut all = engine.report();
        all["awake"] = self.awake.status();
        all["screen"] = self.screen.status(now, self.store.revision("screen"));
        all["output_paused"] = json!(self.screen.lights_paused(now));
        all["devices"] = json!(self.map.len());
        all["leds"] = json!(self.map.iter().map(map::count).sum::<usize>());
        all["online_devices"] = json!(self.map.iter().filter(|e| self.is_online(e)).count());
        let (detecting, detection_percent, detection_status) = self.rescan_status();
        all["detecting"] = json!(detecting);
        all["detection_percent"] = json!(detection_percent);
        all["detection_status"] = json!(detection_status);
        all["controller_error"] = json!(self.fault().unwrap_or_default());
        all
    }

    fn intensity(&self, engine: &Engine) -> Value {
        let s = &self.settings;
        let device = |entry: &Value| {
            let id = entry["id"].as_str().unwrap_or_default();
            json!({
                "id": id,
                "name": entry["name"],
                "online": self.is_online(entry),
                "value": s["device_intensity"].get(id).cloned().unwrap_or(json!(100.0)),
                "night": s["device_night_level"].get(id),
            })
        };
        json!({
            "revision": self.revision,
            "master": s["lighting_intensity"],
            "fullscreen": s["fullscreen_intensity"],
            "fullscreen_active": engine.fullscreen().is_some(),
            "fullscreen_executable": engine.fullscreen().unwrap_or_default(),
            "night_weight": self.screen.night(),
            "devices": self.map.iter().map(device).collect::<Vec<_>>(),
        })
    }

    fn derived_plan(&self, id: &str, leds: usize) -> Option<Plan> {
        match id {
            "corsair" if leds == crate::devices::corsair::LEDS => Some(Plan::k95()),
            "qmk" if leds == crate::devices::qmk_signal::LEDS => Some(Plan::q6()),
            "logitech" if leds > 0 => Some(Plan::mouse(leds)),
            _ => {
                let net = self.saved_network();
                let own = net.iter().find(|n| n["id"] == id)?;
                match own["kind"].as_str()? {
                    "govee" => Some(Plan::govee(own["model"].as_str().unwrap_or_default(), leds)),
                    "nanoleaf" if leds > 0 => Some(Plan::strip("Nanoleaf strip", leds)),
                    _ => None,
                }
            }
        }
    }

    fn default_entry(&self, entry: &Value) -> Value {
        let id = entry["id"].as_str().unwrap_or_default();
        if let Some(plan) = self.light(id).and_then(|l| l.plan.as_deref()) {
            return map::standard(entry, Some(plan));
        }
        if let Some(stored) = self.saved_plans.get(id) {
            return map::standard_from(entry, stored);
        }
        if let Some(derived) = self.derived_plan(id, map::count(entry)) {
            return map::standard(entry, Some(&derived));
        }
        Value::Null
    }

    pub(super) fn save_plans_into(&self, saved: &mut Value) {
        let mut plans = self.saved_plans.clone();
        for light in &self.lights {
            if let Some(plan) = &light.plan {
                plans.insert(light.family.id.clone(), plan.json(&light.family.id));
            }
        }
        if !plans.is_empty() {
            saved["plans"] = Value::Object(plans);
        }
    }

    fn snapshot(&mut self, request: &Value, engine: &Engine, now: Now) -> io::Result<Answer> {
        let blur = match &request["preview_blur"] {
            Value::Null => None,
            b => Some(b.as_f64().filter(|b| (0.0..=10.0).contains(b)).ok_or_else(|| refused("the blur of the preview is 0 to 10 percent"))?),
        };
        let colours = |i| engine.shown(i).unwrap_or_default().iter().map(|c| [c.0, c.1, c.2]).collect::<Vec<_>>();
        let used = engine.used();
        let mut rest = &used[..];
        let mut effective = Vec::new();
        for entry in &self.map {
            // before the first picture nothing is used yet
            let (own, others) = rest.split_at(map::count(entry).min(rest.len()));
            effective.push(own.iter().map(|r| [r.0, r.1, r.2, r.3]).collect::<Vec<_>>());
            rest = others;
        }
        let (preview_encodes, preview_encode_ms) = engine.shot().map_or((0, 0.0), |s| s.preview_stats());
        let all = json!({
            "revision": self.revision,
            "online": self.map.iter().map(|e| self.is_online(e)).collect::<Vec<_>>(),
            "settings": self.settings,
            "intensity": self.intensity(engine),
            "layout": self.map,
            "lights": self.lights_json(engine, request["effects"] == true),
            "unpaired": self.unpaired(),
            "effect_profiles": self.profile_names(),
            "default_layout": self.map.iter().map(|e| self.default_entry(e)).collect::<Vec<_>>(),
            "status": self.status(engine, now),
            "screen": self.screen.snapshot(now, &self.store),
            "colors": (0..self.map.len()).map(colours).collect::<Vec<_>>(),
            "effective_regions": effective,
            "preview_png": "",
            "preview_generation": "",
            "preview_blur": blur.unwrap_or(-1.0),
            "preview_encodes": preview_encodes,
            "preview_encode_ms": preview_encode_ms,
            "preview_error": "",
            "test_mode": match engine.current_test() {
                Test::None => "none",
                Test::Identify { .. } => "identify",
                Test::Calibration => "calibration",
                Test::Standby => "standby",
            },
        });
        if request["preview"] != true {
            return Ok(Answer::Ready(all));
        }
        let Some(shot) = engine.shot() else {
            let mut all = all;
            all["preview_error"] = json!("there is no picture while the lights are dark");
            return Ok(Answer::Ready(all));
        };
        if !self.shot.as_ref().is_some_and(|s| s.ptr_eq(&Arc::downgrade(&shot))) {
            (self.shot, self.shots) = (Some(Arc::downgrade(&shot)), self.shots + 1);
        }
        let of = format!("{}:{}", std::process::id(), self.shots);
        let known = request["preview_generation"].as_str().unwrap_or_default().to_owned();
        Ok(Answer::Preview { all, shot, of, known, blur })
    }

    /// Stored first: either all of it counts, or nothing has changed.
    fn keep(&mut self, settings: Map<String, Value>, map: Option<Vec<Value>>, engine: &mut Engine) -> io::Result<()> {
        Settings::read(&json!(settings))?;
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        // what was never changed keeps following the program's own values
        let usual = defaults();
        let stored = saved["settings"].as_object().cloned().unwrap_or_default();
        let own: Map<String, Value> =
            settings.iter().filter(|(k, v)| stored.contains_key(*k) || usual.get(*k) != Some(*v)).map(|(k, v)| (k.clone(), v.clone())).collect();
        saved["settings"] = json!(own);
        if let Some(map) = &map {
            saved["layout"] = json!(map);
        }
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        self.settings = settings;
        if let Some(map) = map {
            self.map = map;
        }
        self.revision += 1;
        self.apply(engine)
    }

    fn known_light(&self, of: &Value) -> io::Result<String> {
        let known = of.as_str().filter(|id| map::find(&self.map, id).is_some());
        known.map(str::to_owned).ok_or_else(|| refused("this light is not known"))
    }

    fn set_intensity(&mut self, request: &Value, engine: &mut Engine) -> io::Result<Value> {
        let value = &request["value"];
        let level = value.as_f64().filter(|n| (0.0..=100.0).contains(n));
        let mut next = self.settings.clone();
        let target = request["target"].as_str().unwrap_or_default();
        if target == "night" {
            let id = self.known_light(&request["device"])?;
            match (value, level) {
                // it follows the screen again
                (Value::Null, _) => {
                    if let Some(all) = next["device_night_level"].as_object_mut() {
                        all.remove(&id);
                    }
                }
                (_, Some(_)) => next["device_night_level"][id] = value.clone(),
                _ => return Err(refused("a level is 0 to 100 percent")),
            }
        } else {
            if level.is_none() {
                return Err(refused("a level is 0 to 100 percent"));
            }
            match target {
                "master" => next["lighting_intensity"] = value.clone(),
                "fullscreen" => next["fullscreen_intensity"] = value.clone(),
                "device" => {
                    let id = self.known_light(&request["device"])?;
                    next["device_intensity"][id] = value.clone();
                }
                _ => return Err(refused("this level is not known")),
            }
        }
        if next != self.settings {
            self.keep(next, None, engine)?;
        }
        Ok(self.intensity(engine))
    }

    fn save(&mut self, request: &Value, engine: &mut Engine) -> io::Result<()> {
        if request["revision"].as_u64() != Some(self.revision) {
            return Err(refused(map::CHANGED));
        }
        let wanted = request["settings"].as_object().ok_or_else(|| refused("the settings are missing"))?;
        if wanted.get("monitor").is_some_and(|m| m != "primary") {
            return Err(refused("the lights always follow the main display"));
        }
        let mut next = self.settings.clone();
        for (key, value) in &mut next {
            if let Some(new) = wanted.get(key) {
                *value = new.clone();
            }
        }
        map::check(&request["layout"], &self.map)?;
        let map = request["layout"].as_array().cloned();
        self.keep(next, map, engine)
    }

    fn answer(&mut self, request: &Value, engine: &mut Engine, now: Now) -> io::Result<Answer> {
        let name = request["command"].as_str().unwrap_or_default();
        let accepted = || json!({"accepted": true});
        // nothing changes by it
        let looks = match name {
            "snapshot" | "grid" | "keep_test" | "client_gone" => true,
            "hardware" => request["effect"].is_null() && request["action"].is_null() || request["action"] == "profile_load" && request["check"] == true,
            "network" => request["action"] == "find",
            _ => false,
        };
        let done = match name {
            "snapshot" => self.snapshot(request, engine, now),
            "grid" if request["columns"].is_null() => Ok(Answer::Ready(json!({"keyboard": self.has_shared()}))),
            "grid" => {
                let size = |key: &str, most: u64| request[key].as_u64().filter(|n| (1..=most).contains(n)).ok_or_else(|| refused("the grid is too large"));
                let (columns, rows) = (size("columns", 64)? as u32, size("rows", 36)? as u32);
                Ok(Answer::Grid { shot: engine.shot_for_grid(now.at), columns, rows, keyboard: self.has_shared() })
            }
            "screen" => {
                if request["action"] == "managed" {
                    self.screen.other_runs(self.outside.runs(OTHER));
                }
                let answer = self.screen.command(request, now, &mut self.store);
                self.keys_changed = true;
                answer.map(Answer::Ready)
            }
            "awake" => {
                let before = self.awake.status();
                let answer = self.awake.command(request, now.ms, &mut self.store).map(Answer::Ready);
                let after = self.awake.status();
                if after != before {
                    self.log.write("awake_transition", after);
                }
                answer
            }
            "intensity" => self.set_intensity(request, engine).map(Answer::Ready),
            "recover" => {
                self.signals.start_again();
                for runner in self.lights.iter().filter_map(|l| l.runner.as_ref()) {
                    runner.renew();
                }
                let renewed: Vec<&str> = self.lights.iter().filter(|l| l.runner.is_some()).map(|l| l.family.id.as_str()).collect();
                self.log.write("stream_reassert", json!({"reason": "recover", "devices": renewed}));
                let missing = self.map.iter().any(|entry| !self.is_online(entry)) || self.lights.iter().any(|l| l.runner.is_some() && !l.state.online);
                if missing {
                    self.log.write("recover_rescan", json!({}));
                    self.rescan(now.at)?;
                }
                Ok(Answer::Ready(json!({"accepted": true, "rescan": missing})))
            }
            "pause_output" => {
                let mode = if self.screen.lights_paused(now) { "enable" } else { "forever" };
                self.screen.command(&json!({"action": "pause", "target": "lighting", "mode": mode}), now, &mut self.store)?;
                Ok(Answer::Ready(json!({"paused": self.screen.lights_paused(now)})))
            }
            "hardware" if request["action"] == "let_go" => self.let_go(&request["device"]),
            "hardware" if request["action"] == "rescan" => self.rescan(now.at),
            "hardware" if matches!(request["action"].as_str(), Some("profile_save" | "profile_load" | "profile_remove")) => {
                self.profile(request, engine)
            }
            "hardware" => self.hardware(request, engine, now.at),
            "keyboard_free" => {
                let mut came = false;
                for light in self.lights.iter_mut().filter(|l| l.family.shared && l.wanted && !l.free) {
                    (light.free, came) = (true, true);
                }
                // it is shown for as long as the others were
                if let (true, one @ Test::Identify { .. }) = (came, engine.current_test().clone()) {
                    engine.test(one, now.at);
                }
                Ok(Answer::Ready(accepted()))
            }
            "network" => self.network(request),
            "stop_test" if !request["test"].is_null() && !self.is_test(&request["test"], engine) => Ok(Answer::Ready(accepted())),
            "stop_test" => {
                engine.test(Test::None, now.at);
                Ok(Answer::Ready(accepted()))
            }
            "client_gone" => {
                if self.keeper == Keeper::Connection(request["client"].as_u64().unwrap_or(0)) {
                    engine.test(Test::None, now.at);
                }
                Ok(Answer::Ready(accepted()))
            }
            "preview_standby" => self.begin_test(Test::Standby, request, engine, now),
            "calibrate" => self.begin_test(Test::Calibration, request, engine, now),
            "keep_test" => {
                // one without a page stays with its connection
                let present = matches!(self.keeper, Keeper::Page(_)) && self.is_test(&request["test"], engine);
                if present {
                    self.keeper = Keeper::Page(now.at);
                }
                Ok(Answer::Ready(json!({"accepted": present})))
            }
            "identify_all" => self.begin_test(Test::Identify { which: None }, request, engine, now),
            "identify" => {
                let id = self.known_light(&request["device"])?;
                self.begin_test(Test::Identify { which: Some(id) }, request, engine, now)
            }
            "save" => {
                self.save(request, engine)?;
                self.snapshot(&json!({}), engine, now)
            }
            _ => Err(refused("this command is not known")),
        };
        if !looks {
            let mut data = json!({"command": name, "action": request["action"], "target": request["target"]});
            if !request["device"].is_null() {
                data["device"] = request["device"].clone();
            }
            if !request["value"].is_null() || (name == "intensity" && request["target"] == "night") {
                data["value"] = request["value"].clone();
            }
            if matches!(name, "intensity" | "save") && done.is_ok() {
                data["revision"] = json!(self.revision);
            } else if !request["revision"].is_null() {
                data["revision"] = request["revision"].clone();
            }
            if name == "save" && !request["settings"]["fps"].is_null() {
                data["fps"] = request["settings"]["fps"].clone();
            }
            // what was refused is not taken for something that was done
            if let Err(error) = &done {
                data["error"] = json!(error.to_string());
            }
            self.log.write("control_action", data);
        }
        done
    }

    /// Whether it ends because the other light program runs.
    pub fn gives_way(&self) -> bool {
        self.gives_way
    }

    /// Everything looks as it did without us. The screen first: the session may be ending.
    pub fn end(&mut self, engine: &mut Engine) {
        self.screen.end();
        let mut all: Vec<Arc<Runner>> = self.gone.drain(..).map(|(_, runner)| runner).collect();
        for light in &mut self.lights {
            engine.remove(&light.family.id);
            all.extend(light.runner.take());
            all.extend(light.leaving.take());
            all.extend(light.chosen.runner.take());
        }
        all.iter().for_each(|r| r.stop());
        let until = Instant::now() + FAREWELL;
        while !all.iter().all(|r| r.has_ended()) && Instant::now() < until {
            std::thread::sleep(Duration::from_millis(5));
        }
        self.log.write("lights_released", json!({"hanging": all.iter().filter(|r| !r.has_ended()).count()}));
        let now = Now { ms: clock::now(), at: Instant::now() };
        let status = self.status(engine, now);
        let preview_encodes = engine.shot().map_or(0, |s| s.preview_stats().0);
        self.checkpoint.maybe_write(&status, self.revision, preview_encodes, now.at, true, &self.log);
    }
}

#[cfg(test)]
#[path = "control_tests.rs"]
pub(crate) mod tests;
