use super::*;
use crate::{
    awake,
    capture::Camera,
    clock::Ahead,
    engine::{
        self,
        tests::{app, moving_wallpaper, FakeCamera, FakeEyes, Shared, World, MAIN},
    },
    gamma::{self, Gamma},
    rest::Gate,
    runner::{Opener, Times},
    screen::Front,
    source::{Desk as Windows, Monitor},
    store::Scratch,
};
use crate::devices::{Light, Rgb};
use std::sync::{
    atomic::{AtomicBool, AtomicUsize},
    Mutex, PoisonError,
};

/// What the pretended lights were told: the light and the word, or its first colour.
pub(crate) type Told = Arc<Mutex<Vec<String>>>;

struct Pretend(String, Plan, Told);

impl Pretend {
    fn say(&self, what: &str) -> io::Result<()> {
        self.2.lock().unwrap_or_else(PoisonError::into_inner).push(format!("{} {what}", self.0));
        Ok(())
    }
}

impl Light for Pretend {
    fn led_count(&self) -> usize {
        self.1.leds.len()
    }
    fn plan(&self) -> Plan {
        self.1.clone()
    }
    fn start(&mut self) -> io::Result<()> {
        self.say("start")
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.say(&format!("{},{},{}", c[0].0, c[0].1, c[0].2))
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.show(c)
    }
    fn release(&mut self) -> io::Result<()> {
        self.say("release")
    }
}

/// A light that is there while `there` says so.
pub(crate) fn pretend(id: &str, plan: Plan, told: &Told, there: &Arc<AtomicBool>) -> Family {
    let (name, told, one, two) = (id.to_owned(), told.clone(), there.clone(), there.clone());
    let open = move || -> Opener {
        let (name, plan, told, there) = (name.clone(), plan.clone(), told.clone(), one.clone());
        Box::new(move || Ok(there.load(SeqCst).then(|| Box::new(Pretend(name.clone(), plan.clone(), told.clone())) as Box<dyn Light>)))
    };
    let times = Times { listen: Duration::from_millis(2), ..Times::default() };
    Family { id: id.to_owned(), streams: false, times, open: Box::new(open), usb: None, effects: false, holds: false, shared: false, there: Box::new(move || Some(two.load(SeqCst))) }
}

/// A desktop with a display named "main" and a moving wallpaper that has given no picture yet.
pub(crate) fn desktop() -> Shared {
    let monitor = Some(Monitor { handle: 1, bounds: MAIN, name: "main".into() });
    Arc::new(Mutex::new(World {
        desk: Windows { monitor, desktop: Some("Default".into()), saver: false },
        hosts: moving_wallpaper(),
        input: Some(1),
        dimmed: Some(1.0),
        ..World::default()
    }))
}

#[derive(Clone, Default)]
pub(crate) struct Street(pub Arc<Mutex<(Front, Vec<String>)>>);

impl Outside for Street {
    fn front(&mut self) -> Front {
        self.0.lock().unwrap().0.clone()
    }
    fn runs(&mut self, program: &str) -> bool {
        self.0.lock().unwrap().1.iter().any(|p| p == program)
    }
}

struct Bench {
    scratch: Scratch,
    world: Shared,
    signals: Arc<Signals>,
    engine: Engine,
    house: House,
    desk: Desk,
    told: Told,
    strip: Arc<AtomicBool>,
    street: Street,
    screens: gamma::tests::Fake,
    power: awake::tests::Fake,
    /// How often the helper was asked for the keyboard.
    claims: Arc<AtomicUsize>,
}

fn open(scratch: &Scratch, world: &Shared, strip: &Arc<AtomicBool>, saved: Option<Value>) -> io::Result<Bench> {
    open_with_log(scratch, world, strip, saved, Arc::new(Log::none()))
}

fn open_with_log(scratch: &Scratch, world: &Shared, strip: &Arc<AtomicBool>, saved: Option<Value>, log: Arc<Log>) -> io::Result<Bench> {
    let mut store = scratch.store();
    if let Some(saved) = saved {
        store.set(PART, saved)?;
    }
    let (signals, told, street) = (Arc::new(Signals::default()), Told::default(), Street::default());
    let (screens, power) = (gamma::tests::Fake::with(&[("main", None)]), awake::tests::Fake::default());
    let now = Now { ms: clock::now(), at: Instant::now() };
    let gamma = Gamma::new(Box::new(screens.clone()), scratch.0.join("displays.json"));
    let screen = Screen::new(&store, gamma, Box::new(Ahead(1.0)), now)?;
    let awake = Awake::new(&store, Box::new(power.clone()))?;
    let camera: Box<dyn Camera> = Box::new(FakeCamera(world.clone()));
    let parts = engine::Parts { signals: signals.clone(), eyes: Box::new(FakeEyes(world.clone())), camera, gate: Gate::default(), log: log.clone() };
    let mut engine = Engine::new(parts, Settings::default(), Vec::new(), now.at);
    let on = Arc::new(AtomicBool::new(true));
    let network = Arc::new(network::Nowhere);
    let families = vec![pretend("ring", Plan::govee("H6609", 20), &told, &on), pretend("strip", Plan::strip("Strip", 3), &told, strip)];
    let pressed = signals.clone();
    let show = Box::new(move || pressed.devices_changed());
    let claims = Arc::new(AtomicUsize::new(0));
    let counted = claims.clone();
    let claim = Box::new(move || {
        counted.fetch_add(1, SeqCst);
    });
    let parts = Parts { signals: signals.clone(), log, store, screen, awake, outside: Box::new(street.clone()), families, network, folder: scratch.0.clone(), error: None, show, claim };
    let (house, desk) = House::new(parts, &mut engine)?;
    let scratch = Scratch(scratch.0.clone());
    Ok(Bench { scratch, world: world.clone(), signals, engine, house, desk, told, strip: strip.clone(), street, screens, power, claims })
}

impl Bench {
    fn new(name: &str) -> Self {
        let scratch = Scratch::new(name);
        let bench = open(&scratch, &desktop(), &Arc::default(), None).unwrap();
        std::mem::forget(scratch); // the bench has the folder now
        bench
    }

    fn step(&mut self) {
        self.engine.tick(Instant::now());
        self.house.step(&mut self.engine);
    }

    fn until(&mut self, what: &str, so: impl Fn(&mut Self) -> bool) {
        for _ in 0..1000 {
            self.step();
            if so(self) {
                return;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        panic!("never came: {what}; {:?}", self.told.lock().unwrap());
    }

    fn heard(&self, what: &str) -> usize {
        self.told.lock().unwrap().iter().filter(|t| *t == what).count()
    }

    fn ask(&mut self, request: Value) -> io::Result<Value> {
        let now = Now { ms: clock::now(), at: Instant::now() };
        self.house.answer(&request, &mut self.engine, now)?.finish()
    }

    fn see(&mut self) -> Value {
        self.ask(json!({"command": "snapshot"})).unwrap()
    }

    fn joined(name: &str) -> Self {
        let mut bench = Self::new(name);
        // the wallpaper's colour, on the light that was not in the map
        bench.until("the ring joins and is lit", |b| b.heard("ring 90,80,70") == 1);
        bench
    }
}

#[test]
fn everything_that_can_be_set_has_the_value_the_colours_use() {
    assert_eq!(Settings::read(&json!(defaults())).unwrap(), Settings::default());
    assert_eq!([&b""[..], b"f", b"fo", b"foo", b"foobar"].map(base64), ["", "Zg==", "Zm8=", "Zm9v", "Zm9vYmFy"]);
}

#[test]
fn a_new_light_joins_the_map_with_its_own_names_and_places() {
    let mut b = Bench::joined("control-join");
    let seen = b.see();
    assert_eq!((&seen["revision"], &seen["online"]), (&json!(2), &json!([true])));
    assert_eq!(seen["layout"], seen["default_layout"]);
    assert_eq!((&seen["layout"][0]["name"], &seen["layout"][0]["groups"][1]["id"]), (&json!("Govee H6609"), &json!("top")));
    assert_eq!((&seen["colors"][0][19], &seen["settings"]["fps"]), (&json!([90, 80, 70]), &json!(15)));
    let light = &seen["intensity"]["devices"][0];
    assert_eq!((&light["id"], &light["online"], &light["value"], &light["night"]), (&json!("ring"), &json!(true), &json!(100.0), &Value::Null));
    assert_eq!((&seen["status"]["awake"]["mode"], &seen["screen"]["managed"]), (&json!("automatic"), &json!(false)));
    assert_eq!((&seen["status"]["online_devices"], &seen["status"]["controller_error"]), (&json!(1), &json!("")));
    assert!(!b.scratch.0.join("lights.json").exists(), "nothing is stored that nobody has changed");
    // the other one is plugged in: it comes after the first
    b.strip.store(true, SeqCst);
    b.signals.devices_changed();
    b.until("the strip joins", |b| b.heard("strip 90,80,70") == 1);
    assert_eq!((&b.see()["revision"], &b.see()["layout"][1]["id"]), (&json!(3), &json!("strip")));
}

#[test]
fn a_light_switched_off_in_the_map_is_let_go_of_and_comes_back() {
    let mut b = Bench::joined("control-off");
    let mut seen = b.see();
    seen["layout"][0]["enabled"] = json!(false);
    let save = |seen: &Value| json!({"command": "save", "revision": seen["revision"], "settings": seen["settings"], "layout": seen["layout"]});
    let mut after = b.ask(save(&seen)).unwrap();
    b.until("it is released", |b| b.heard("ring release") == 1);
    assert_eq!(b.see()["online"], json!([true]), "it is still there");
    let starts = b.heard("ring start");
    b.signals.devices_changed();
    (0..5).for_each(|_| b.step());
    assert_eq!(b.heard("ring start"), starts);
    // also after a new start it is not touched
    let again = open(&b.scratch, &b.world, &b.strip, None).unwrap();
    let mut b2 = again;
    (0..5).for_each(|_| b2.step());
    assert_eq!(b2.see()["online"], json!([true]));
    assert!(b2.told.lock().unwrap().is_empty());
    after["layout"][0]["enabled"] = json!(true);
    b.ask(save(&after)).unwrap();
    b.until("it is taken again", |b| b.heard("ring start") == starts + 1);
}

#[test]
fn a_page_cannot_overwrite_what_another_one_has_saved() {
    let mut b = Bench::joined("control-save");
    let seen = b.see();
    let save = |seen: &Value, key: &str, value: Value| {
        let mut settings = seen["settings"].clone();
        settings[key] = value;
        json!({"command": "save", "revision": seen["revision"], "settings": settings, "layout": seen["layout"]})
    };
    let after = b.ask(save(&seen, "fps", json!(30))).unwrap();
    assert_eq!((&after["settings"]["fps"], &after["revision"], b.engine.settings().fps), (&json!(30), &json!(3), 30));
    // Pathweft looks for these words
    assert!(b.ask(save(&seen, "fps", json!(20))).unwrap_err().to_string().contains("changed in another"));
    let mut unknown = save(&after, "a_later_setting", json!(1));
    b.ask(unknown.clone()).unwrap();
    unknown["revision"] = json!(4);
    for (key, value) in [("fps", json!(0)), ("monitor", json!("second")), ("standby", json!("dance")), ("device_intensity", json!({"ring": 101}))] {
        let mut wrong = unknown.clone();
        wrong["settings"][key] = value;
        assert!(b.ask(wrong).is_err(), "{key}");
    }
    assert_eq!((&b.see()["revision"], &b.see()["settings"]["fps"]), (&json!(4), &json!(30)));
    let stored = b.scratch.store().get(PART).unwrap().clone();
    assert_eq!((&stored["settings"], stored["layout"].as_array().unwrap().len()), (&json!({"fps": 30}), 1));
}

#[test]
fn levels_reach_the_lights_and_the_file() {
    let mut b = Bench::joined("control-levels");
    let level = |target: &str, value: Value| json!({"command": "intensity", "target": target, "device": "ring", "value": value});
    let answer = b.ask(level("master", json!(50))).unwrap();
    assert_eq!((&answer["master"], &answer["revision"]), (&json!(50), &json!(3)));
    b.until("half as bright", |b| b.heard("ring 45,40,35") > 0);
    assert_eq!(b.ask(level("master", json!(50))).unwrap()["revision"], 3, "nothing has changed");
    assert_eq!(b.ask(level("device", json!(20))).unwrap()["devices"][0]["value"], 20);
    assert_eq!(b.ask(level("night", json!(5))).unwrap()["devices"][0]["night"], 5);
    assert_eq!(b.ask(level("night", Value::Null)).unwrap()["devices"][0]["night"], Value::Null);
    assert_eq!(b.ask(level("fullscreen", json!(0))).unwrap()["fullscreen"], 0);
    for wrong in [level("master", json!(101)), level("master", Value::Null), level("moon", json!(1)), json!({"command": "intensity", "target": "device", "device": "x", "value": 1})] {
        assert!(b.ask(wrong).is_err());
    }
    let stored = b.scratch.store().get(PART).unwrap()["settings"].clone();
    assert_eq!(stored, json!({"lighting_intensity": 50, "device_intensity": {"ring": 20}, "device_night_level": {}, "fullscreen_intensity": 0}));
}

#[test]
fn the_warm_screen_and_pauses_steer_the_lights() {
    let mut b = Bench::joined("control-screen");
    b.street.0.lock().unwrap().1.push(OTHER.into());
    assert!(b.ask(json!({"command": "screen", "action": "managed", "enabled": true})).is_err(), "two programs would fight");
    b.street.0.lock().unwrap().1.clear();
    b.ask(json!({"command": "screen", "action": "managed", "enabled": true})).unwrap();
    b.step();
    assert!(b.engine.adjust.night.is_some() && b.engine.adjust.brightness.is_some());
    b.ask(json!({"command": "screen", "action": "offset", "name": "brightness_offset", "delta": -0.5})).unwrap();
    b.until("the screen gets darker", |b| !b.screens.is_plain() && b.engine.adjust.brightness.is_some_and(|f| f < 0.6));
    b.ask(json!({"command": "screen", "action": "pause", "target": "lighting", "mode": "forever"})).unwrap();
    b.until("the lights go dark", |b| b.heard("ring 0,0,0") > 0);
    assert_eq!(b.see()["status"]["output_paused"], true);
    assert_eq!(b.ask(json!({"command": "pause_output"})).unwrap(), json!({"paused": false}));
    // the shortcut for the page only calls it
    let which = shortcuts::NAMES.iter().position(|n| *n == "FocusWindowHotKey").unwrap();
    assert!(b.house.screen.shortcut(which, Now { ms: clock::now(), at: Instant::now() }, &mut b.house.store));
    b.house.end(&mut b.engine);
    assert!(b.screens.is_plain() && b.heard("ring release") == 1);
}

#[test]
fn a_program_that_fills_the_display_keeps_the_pc_awake() {
    let mut b = Bench::joined("control-awake");
    assert!(b.power.0.borrow().0.is_empty());
    b.world.lock().unwrap().windows = vec![app(3, "player.exe")];
    b.signals.look_again();
    b.until("awake", |b| b.see()["status"]["awake"]["active"] == true);
    b.signals.locked.store(true, SeqCst);
    b.until("nobody is there", |b| b.see()["status"]["awake"]["active"] == false);
}

#[test]
fn a_dark_display_does_not_let_the_pc_sleep_but_a_locked_pc_does() {
    let mut b = Bench::joined("control-awake-dark");
    b.ask(json!({"command": "awake", "action": "mode", "mode": "indefinite"})).unwrap();
    let is_active = |b: &mut Bench| b.see()["status"]["awake"]["active"] == true;
    b.until("awake", is_active);
    b.signals.display_off.store(true, SeqCst);
    b.until("the lights rest", |b| b.engine.rest().is_some());
    (0..5).for_each(|_| b.step());
    assert!(is_active(&mut b), "the PC goes on without its display");
    b.signals.locked.store(true, SeqCst);
    b.until("nobody is there", |b| !is_active(b));
    b.signals.locked.store(false, SeqCst);
    b.until("somebody is back", is_active);
    b.ask(json!({"command": "awake", "action": "display", "enabled": true})).unwrap();
    b.until("a display that is off is not kept on", |b| !is_active(b));
}

#[test]
fn tests_end_with_the_page_that_began_them() {
    let mut b = Bench::joined("control-tests");
    let first = b.ask(json!({"command": "calibrate", "numbered": true})).unwrap()["test"].clone();
    b.step();
    assert_eq!(b.see()["test_mode"], "calibration");
    // only its own page keeps it going, not another one that asks for something
    for (request, then) in [(json!({"command": "keep_test", "test": first}), "calibration"), (json!({"command": "snapshot"}), "none")] {
        b.house.keeper = Keeper::Page(Instant::now().checked_sub(FORGOTTEN).unwrap());
        b.desk.0.send(Ask { request, join: None, reply: sync_channel(1).0 }).unwrap();
        b.step();
        assert_eq!(b.see()["test_mode"], then);
    }
    b.ask(json!({"command": "identify", "device": "ring"})).unwrap();
    assert_eq!(b.see()["test_mode"], "identify");
    b.ask(json!({"command": "stop_test"})).unwrap();
    assert_eq!(b.see()["test_mode"], "none");
    assert!(b.ask(json!({"command": "identify", "device": "moon"})).is_err() && b.ask(json!({"command": "fly"})).is_err() && b.ask(json!(5)).is_err());
    assert_eq!(b.ask(json!({"command": "recover"})).unwrap(), json!({"accepted": true, "rescan": true}), "the strip is away");
}

#[test]
fn pictures_are_sent_once_and_the_grid_as_asked() {
    let mut b = Bench::joined("control-preview");
    let ask = |known: &Value| json!({"command": "snapshot", "preview": true, "preview_blur": 2, "preview_generation": known});
    let first = b.ask(ask(&json!(""))).unwrap();
    assert!(first["preview_png"].as_str().unwrap().starts_with(&base64(b"\x89PNG\r\n\x1a\n")[..10]) && first["preview_blur"] == 2.0);
    let second = b.ask(ask(&first["preview_generation"])).unwrap();
    assert_eq!((&second["preview_png"], &second["preview_generation"]), (&json!(""), &first["preview_generation"]));
    assert!(b.ask(json!({"command": "snapshot", "preview_blur": 11})).is_err());
    let grid = b.ask(json!({"command": "grid", "columns": 2, "rows": 1})).unwrap();
    assert_eq!(grid["colours"], base64(&[90, 80, 70, 90, 80, 70]));
    assert!(b.ask(json!({"command": "grid", "columns": 65, "rows": 1})).is_err());
}

#[test]
fn requests_come_from_other_threads_and_end_with_the_engine() {
    let mut b = Bench::joined("control-threads");
    let (desk, signals) = (b.desk.clone(), b.signals.clone());
    let page = std::thread::spawn(move || {
        let answer = desk.ask(json!({"command": "intensity", "target": "master", "value": 10})).unwrap();
        signals.ask_to_end();
        (answer, desk)
    });
    let (house, engine) = (&mut b.house, &mut b.engine);
    engine.run(|engine| house.step(engine));
    let (answer, desk) = page.join().unwrap();
    assert_eq!(answer["master"], 10);
    drop(b);
    assert!(desk.ask(json!({"command": "snapshot"})).is_err());
}

#[test]
fn settings_that_make_no_sense_start_nothing() {
    let scratch = Scratch::new("control-broken");
    let strip = Arc::default();
    for (i, saved) in [json!({"settings": {"fps": "fast"}}), json!({"layout": 5}), json!({"layout": [{"id": "ring"}]})].into_iter().enumerate() {
        assert!(open(&scratch, &desktop(), &strip, Some(saved)).is_err(), "{i}");
    }
}

#[path = "control/pages_tests.rs"]
mod pages;
#[path = "control/parity_tests.rs"]
mod parity;
#[path = "control/audit_tests.rs"]
mod audit;
