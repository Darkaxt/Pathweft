use super::*;
use crate::{
    clock::Ahead,
    gamma::tests::{straight, Fake},
    store::Scratch,
};

const TODAY: i64 = 20_812;
const HOUR: f64 = 3600.0;
const NIGHT: (f64, f64) = (3900.0, 0.85);

struct Bench {
    scratch: Scratch,
    store: Store,
    fake: Fake,
    screen: Screen,
    now: Now,
}

/// One hour ahead of UTC.
fn wall(day: i64, hours: f64) -> i64 {
    Ahead(1.0).utc(Local { day, seconds: hours * HOUR })
}

impl Bench {
    /// Switched on at this hour, with the settings of a new PC: 07:20 and 16:30, changing for 40 minutes.
    fn at(name: &str, hours: f64) -> Self {
        let (scratch, fake) = (Scratch::new(name), Fake::with(&[("one", None)]));
        let mut store = scratch.store();
        let now = Now { ms: wall(TODAY, hours), at: Instant::now() };
        let mut screen = open(&scratch, &store, &fake, now);
        screen.command(&json!({"action": "managed", "enabled": true}), now, &mut store).unwrap();
        Self { scratch, store, fake, screen, now }
    }

    fn pass(&mut self, seconds: f64) {
        self.now.ms += (seconds * 1000.0) as i64;
        self.now.at += Duration::from_secs_f64(seconds);
        self.screen.tick(self.now, &mut self.store);
    }

    fn ask(&mut self, request: Value) -> io::Result<Value> {
        self.screen.command(&request, self.now, &mut self.store)
    }

    fn change(&mut self, key: &str, value: Value) -> io::Result<Value> {
        let shown = self.screen.snapshot(self.now, &self.store);
        let mut settings = shown["settings"].clone();
        settings[key] = value;
        self.ask(json!({"action": "save", "revision": shown["revision"], "settings": settings}))
    }

    fn shows(&self) -> (f64, f64) {
        let shown = self.screen.gamma.shown().unwrap();
        (shown.temperature, shown.brightness)
    }

    fn is_plain(&self) -> bool {
        self.fake.blue(0).abs_diff(straight()[2][200]) <= 5
    }
}

fn open(scratch: &Scratch, store: &Store, fake: &Fake, now: Now) -> Screen {
    let gamma = Gamma::new(Box::new(fake.clone()), scratch.0.join("displays.json"));
    Screen::new(store, gamma, Box::new(Ahead(1.0)), now).unwrap()
}

#[test]
fn the_screen_follows_the_day() {
    let mut b = Bench::at("screen-day", 12.0);
    b.pass(1.0);
    assert_eq!((b.shows(), b.screen.night()), ((6600.0, 1.0), Some(0.0)));
    assert!(b.is_plain());
    let state = b.screen.snapshot(b.now, &b.store);
    assert_eq!((&state["cycle_state"], &state["sunrise"], &state["sunset"]), (&json!("day"), &json!("07:20"), &json!("16:30")));
    // in the evening, step by step
    b.now.ms = wall(TODAY, 22.0);
    b.pass(1.0);
    assert_eq!(b.shows().0, 6000.0);
    assert!(b.screen.is_moving());
    b.pass(10.0);
    assert_eq!((b.shows(), b.screen.night(), b.screen.is_moving()), (NIGHT, Some(1.0), false));
    assert_eq!(b.screen.brightness("one"), Some(0.85));
    assert_eq!(b.screen.snapshot(b.now, &b.store)["cycle_state"], "night");
    // off: as if it had never been there
    b.ask(json!({"action": "managed", "enabled": false})).unwrap();
    assert!(b.fake.is_plain() && b.screen.night().is_none() && b.screen.brightness("one").is_none());
}

#[test]
fn pauses_end_at_their_time_and_survive_a_restart() {
    let mut b = Bench::at("screen-pause", 22.0);
    b.pass(10.0);
    let state = b.ask(json!({"action": "pause", "target": "screen", "mode": "sunrise"})).unwrap();
    assert_eq!(state["screen_pause"]["until"], wall(TODAY + 1, 7.0 + 1.0 / 3.0));
    b.pass(10.0);
    assert!(b.is_plain() && b.screen.snapshot(b.now, &b.store)["cycle_state"] == "paused");
    // the lights have a pause of their own
    assert!(!b.screen.lights_paused(b.now));
    b.ask(json!({"action": "pause", "target": "lighting", "mode": "duration", "minutes": 15})).unwrap();
    let store = b.scratch.store();
    let again = open(&Scratch::new("screen-pause-2"), &store, &Fake::default(), b.now);
    assert!(again.lights_paused(b.now) && again.managed());
    b.pass(901.0);
    assert!(!b.screen.lights_paused(b.now) && b.is_plain());
    b.ask(json!({"action": "pause", "target": "screen", "mode": "enable"})).unwrap();
    b.pass(10.0);
    assert_eq!(b.shows(), NIGHT);
    for bad in [json!({"mode": "duration", "minutes": 7}), json!({"mode": "later"})] {
        let mut request = bad.clone();
        (request["action"], request["target"]) = (json!("pause"), json!("screen"));
        assert!(b.ask(request).is_err(), "{bad}");
    }
}

#[test]
fn a_pause_until_sunrise_follows_the_settings() {
    let mut b = Bench::at("screen-sunrise", 22.0);
    b.ask(json!({"action": "pause", "target": "screen", "mode": "sunrise"})).unwrap();
    let state = b.change("ManualSunriseTime", json!("08:00:00")).unwrap();
    assert_eq!(state["screen_pause"]["until"], wall(TODAY + 1, 8.0));
    // a pause that is over is cleared, also when the file was changed by hand meanwhile
    std::fs::write(b.scratch.0.join("lights.json"), b"{}").unwrap();
    b.now.ms = wall(TODAY + 1, 8.0);
    b.pass(0.0);
    assert_eq!(b.screen.status(b.now, 0)["screen_disabled"], false);
}

#[test]
fn programs_pause_it_when_that_is_wanted() {
    let mut b = Bench::at("screen-front", 22.0);
    b.pass(10.0);
    let film = Front { path: r"C:\Films\Player.exe".into(), covers: true };
    b.screen.front_changed(film.clone());
    b.pass(10.0);
    assert_eq!(b.shows(), NIGHT, "not asked for");
    b.change("IsPauseWhenFullScreenEnabled", json!(true)).unwrap();
    b.pass(10.0);
    assert!(b.is_plain() && b.screen.status(b.now, 0)["automatic_pause"] == "fullscreen-application");
    b.screen.front_changed(Front { path: r"C:\Windows\explorer.exe".into(), covers: true });
    b.pass(10.0);
    assert_eq!(b.shows(), NIGHT, "the desktop is no program");
    b.change("IsPauseWhenFullScreenEnabled", json!(false)).unwrap();
    b.change("WhitelistedApplications", json!([{"ExecutableFilePath": r"c:\films\player.exe"}])).unwrap();
    b.screen.front_changed(film);
    b.pass(10.0);
    assert_eq!(b.shows(), NIGHT, "the list is not switched on");
    b.change("IsApplicationWhitelistEnabled", json!(true)).unwrap();
    b.change("IsDefaultToDayConfigurationEnabled", json!(true)).unwrap();
    b.change("DayConfiguration", json!({"Temperature": 5000, "Brightness": 0.9})).unwrap();
    b.pass(10.0);
    assert_eq!(b.shows(), (5000.0, 0.9));
}

#[test]
fn offsets_and_shortcuts_move_the_colour() {
    let mut b = Bench::at("screen-offset", 22.0);
    let saved = b.change("IncreaseTemperatureOffsetHotKey", json!("Ctrl+Alt+Up")).unwrap();
    assert_eq!((b.screen.shortcuts().len(), b.screen.shortcuts()[0].0), (1, 2));
    assert_eq!(saved["settings"]["IncreaseTemperatureOffsetHotKey"], "Ctrl+Alt+Up");
    let press = |b: &mut Bench, which| {
        let shown = b.screen.shortcut(which, b.now, &mut b.store);
        b.pass(10.0);
        shown
    };
    assert!(!press(&mut b, 2) && !press(&mut b, 5));
    assert_eq!(b.shows().0, 4000.0);
    assert!((b.shows().1 - 0.8).abs() < 1e-9);
    assert!(press(&mut b, 1));
    press(&mut b, 6);
    assert_eq!(b.shows(), NIGHT);
    press(&mut b, 0);
    assert!(b.is_plain());
    press(&mut b, 0);
    assert_eq!(b.shows(), NIGHT);
    assert!(b.ask(json!({"action": "offset", "name": "temperature_offset", "delta": 6000})).is_err());
    assert!(b.change("ToggleHotKey", json!("Ctrl+Home")).is_err());
}

#[test]
fn an_older_page_and_impossible_settings_change_nothing() {
    let mut b = Bench::at("screen-refuse", 12.0);
    let before = b.screen.snapshot(b.now, &b.store);
    let old = json!({"action": "save", "revision": 1, "settings": before["settings"]});
    let error = b.ask(old).unwrap_err().to_string();
    assert!(error.contains("changed in another"), "the client looks for these words: {error}");
    for (key, bad) in [
        ("DayConfiguration", json!({"Temperature": 100, "Brightness": 1})),
        ("NightConfiguration", json!({"Temperature": 3900, "Brightness": 0})),
        ("ConfigurationTransitionDuration", json!("04:00:00")),
        ("ManualSunsetTime", json!("25:00:00")),
        ("ManualSunsetTime", json!("half past four")),
        ("IsManualSunriseSunsetEnabled", json!(false)), // no place is set
        ("WhitelistedApplications", json!([{}])),
        ("IsGammaPollingEnabled", json!("yes")),
    ] {
        assert!(b.change(key, bad).is_err(), "{key}");
    }
    assert_eq!(b.screen.snapshot(b.now, &b.store), before);
}

#[test]
fn a_place_gives_the_sun_of_the_day() {
    let mut b = Bench::at("screen-place", 12.0);
    b.change("Location", json!({"Latitude": 48.2, "Longitude": 16.4})).unwrap();
    let state = b.change("IsManualSunriseSunsetEnabled", json!(false)).unwrap();
    // the almanac for 25 December: 07:43 and 16:06
    let minutes = |key: &str| {
        let text = state[key].as_str().unwrap();
        text[..2].parse::<i32>().unwrap() * 60 + text[3..].parse::<i32>().unwrap()
    };
    assert!((minutes("sunrise") - 463).abs() <= 4 && (minutes("sunset") - 966).abs() <= 4, "{} {}", state["sunrise"], state["sunset"]);
}

#[test]
fn the_preview_shows_a_day_and_ends() {
    let mut b = Bench::at("screen-preview", 12.0);
    b.pass(1.0);
    b.ask(json!({"action": "preview"})).unwrap();
    b.pass(6.0); // ten hours later
    assert_eq!(b.shows(), NIGHT);
    assert!(b.screen.is_moving());
    b.pass(8.5);
    b.pass(6.0);
    assert_eq!((b.shows(), b.screen.is_moving()), ((6600.0, 1.0), false));
    b.ask(json!({"action": "managed", "enabled": false})).unwrap();
    assert!(b.ask(json!({"action": "preview"})).is_err());
}

#[test]
fn it_stands_back_for_a_program_that_does_the_same() {
    let mut b = Bench::at("screen-other", 22.0);
    b.pass(10.0);
    b.screen.other_runs(true);
    b.pass(1.0);
    let theirs = [[9; 256]; 3];
    b.fake.0.borrow_mut().displays[0].ramp = theirs;
    b.pass(5.0);
    assert!(b.fake.0.borrow().displays[0].ramp == theirs && b.screen.status(b.now, 0)["error"] != "");
    assert!(b.ask(json!({"action": "managed", "enabled": true})).is_err());
    b.screen.other_runs(false);
    b.pass(1.0);
    assert_eq!((b.shows(), b.screen.status(b.now, 0)["error"].as_str()), (NIGHT, Some("")));
}

#[test]
fn a_crash_leaves_no_warm_screen_behind_when_it_is_off() {
    let mut b = Bench::at("screen-crash", 22.0);
    b.pass(10.0);
    // off in the file, and the program ended before it could put the display back
    b.store.set(PART, json!({"managed": false})).unwrap();
    let old = std::mem::replace(&mut b.screen.gamma, Gamma::new(Box::new(Fake::default()), b.scratch.0.join("none.json")));
    std::mem::forget(old);
    assert!(!b.fake.is_plain());
    let screen = open(&b.scratch, &b.store, &b.fake, b.now);
    assert!(b.fake.is_plain() && !screen.managed());
}

#[test]
fn a_shortcut_that_is_not_known_is_told_and_spoils_nothing_else() {
    let mut b = Bench::at("screen-odd-key", 22.0);
    b.change("ToggleHotKey", json!("Ctrl+Alt+F5")).unwrap();
    let mut all = b.store.get(PART).unwrap().clone();
    all["settings"]["FocusWindowHotKey"] = json!({"Key": 9999, "Modifiers": 2});
    b.store.set(PART, all).unwrap();
    b.screen = open(&Scratch::new("screen-odd-key-2"), &b.store, &b.fake, b.now);
    let told = |b: &Bench| b.screen.snapshot(b.now, &b.store)["hotkey_error"].as_str().unwrap().to_owned();
    assert!(told(&b).contains("show the page") && !told(&b).contains("warm screen"));
    assert_eq!(b.screen.shortcuts().len(), 1);
    b.change("IsPauseWhenFullScreenEnabled", json!(true)).unwrap();
    assert!(b.change("FocusWindowHotKey", json!("Ctrl+Home")).is_err(), "a new one has to be right");
    b.change("FocusWindowHotKey", json!("Ctrl+Alt+F6")).unwrap();
    assert_eq!((told(&b).as_str(), b.screen.shortcuts().len()), ("", 2));
}
