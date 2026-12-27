//! What an audit found: effects that are sent once and only once, profiles, darkness, identify and tests that belong to a page.
use super::parity::{bench_with_lamp, flash_family, set_follow};
use super::*;

type Played = Arc<Mutex<Vec<(String, u8)>>>;

const LAMP: usize = 2;
const UNKNOWN: &str = "It is not known whether the light has this effect. Choose it again to send it.";

fn wave() -> Value {
    json!({"id": "wave", "speed": 2, "brightness": 100, "colours": ["112233"]})
}

/// Also when it follows the screen no more: its place in the map is the second.
fn lamp(enabled: bool, effect: Value) -> Value {
    json!({"enabled": enabled, "groups": {}, "effect": effect})
}

/// The lamp's effects are known, and it does not follow the screen.
fn left_alone(name: &str, holds: bool) -> (Bench, Arc<AtomicBool>, Played) {
    let (mut b, there, played) = bench_with_lamp(name, holds, 3);
    b.until("its effects are known", |b| b.look_at_lamp()["effects"].is_array());
    set_follow(&mut b, 1, false);
    b.until("it is let go of", |b| b.heard("lamp release") == 1 && b.house.lights[LAMP].leaving.is_none());
    (b, there, played)
}

impl Bench {
    fn look_at_lamp(&mut self) -> Value {
        self.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()
    }

    fn choose_for_lamp(&mut self) {
        self.until("it is opened", |b| b.look_at_lamp()["online"] == true);
        self.ask(json!({"command": "hardware", "device": "lamp", "effect": wave()})).unwrap();
    }

    fn profile(&mut self, name: &str, lamp: Value) {
        let mut saved = self.house.store.get(PART).unwrap().clone();
        let mut all = saved["profiles"].as_array().cloned().unwrap_or_default();
        all.push(json!({"name": name, "lights": {"lamp": lamp}}));
        saved["profiles"] = json!(all);
        self.house.store.set(PART, saved).unwrap();
    }

    fn load(&mut self, name: &str) -> io::Result<Value> {
        self.ask(json!({"command": "hardware", "action": "profile_load", "name": name}))
    }

    fn stored(&self) -> Value {
        self.scratch.store().get(PART).unwrap()["effects"]["lamp"].clone()
    }

    /// Long enough for a light's own thread to do what it was told.
    fn go_on(&mut self) {
        for _ in 0..40 {
            self.step();
            std::thread::sleep(Duration::from_millis(3));
        }
    }

    /// The engine is started again, with the lamp.
    fn again(&self, there: &Arc<AtomicBool>, played: &Played) -> Bench {
        let mut next = open(&self.scratch, &self.world, &self.strip, None).unwrap();
        next.house.lights.push(Held::new(flash_family("lamp", false, 3, &next.told, there, played), Some(&self.stored())));
        next
    }
}

fn come_back(b: &mut Bench, there: &Arc<AtomicBool>) {
    there.store(true, SeqCst);
    b.signals.devices_changed();
}

#[test]
fn a_profile_without_an_effect_takes_back_what_the_one_before_wanted() {
    for (name, holds) in [("audit-two-profiles", false), ("audit-two-profiles-held", true)] {
        let (mut b, there, played) = left_alone(name, holds);
        b.profile("A", lamp(false, wave()));
        b.profile("none", lamp(false, Value::Null));
        there.store(false, SeqCst);
        b.load("A").unwrap();
        b.until("it is looked for", |b| b.house.lights[LAMP].chosen.runner.as_ref().is_some_and(|r| r.attempts() > 0));
        b.load("none").unwrap();
        b.step();
        come_back(&mut b, &there);
        b.until("it is there", |b| b.look_at_lamp()["online"] == true);
        b.go_on();
        assert!(played.lock().unwrap().is_empty(), "{:?}", played.lock().unwrap());
    }
}

#[test]
fn a_held_effect_ends_with_a_profile_without_one() {
    let (mut b, _, _) = left_alone("audit-held-ends", true);
    b.profile("none", lamp(false, Value::Null));
    b.choose_for_lamp();
    b.until("it is shown", |b| b.heard("lamp play wave") == 1);
    b.load("none").unwrap();
    b.until("it is let go of", |b| b.heard("lamp release") == 2);
}

#[test]
fn an_effect_that_was_not_sent_is_sent_once_after_a_restart() {
    let (mut b, there, played) = left_alone("audit-restart", false);
    b.profile("A", lamp(false, wave()));
    there.store(false, SeqCst);
    b.load("A").unwrap();
    b.go_on();
    b.house.end(&mut b.engine);

    let mut b2 = b.again(&there, &played);
    b2.go_on();
    assert!(played.lock().unwrap().is_empty(), "still away");
    come_back(&mut b2, &there);
    b2.until("it is sent", |b| b.heard("lamp play wave") == 1);
    b2.until("that is noted", |b| b.stored()["sent"] == "yes");
    b2.go_on();
    b2.load("A").unwrap();
    b2.go_on();
    b2.house.end(&mut b2.engine);

    let mut b3 = b2.again(&there, &played);
    b3.until("it is there", |b| b.look_at_lamp()["online"] == true);
    b3.go_on();
    assert_eq!((played.lock().unwrap().len(), &b3.look_at_lamp()["error"]), (1, &Value::Null));
}

#[test]
fn an_effect_that_may_have_been_sent_is_said_and_not_sent_again_by_itself() {
    let (mut b, there, played) = left_alone("audit-begun", false);
    let mut choice = wave();
    (choice["leds"], choice["direction"]) = (json!([]), json!(""));
    let begun = json!({"choice": choice, "hold": false, "v": 2, "sent": "begun"});
    b.house.lights[LAMP] = Held::new(flash_family("lamp", false, 3, &b.told, &there, &played), Some(&begun));
    b.until("it is there", |b| b.look_at_lamp()["online"] == true);
    b.go_on();
    assert!(played.lock().unwrap().is_empty());
    assert_eq!((&b.look_at_lamp()["error"], &b.see()["lights"][LAMP]["error"]), (&json!(UNKNOWN), &json!(UNKNOWN)));
    b.choose_for_lamp();
    b.until("it is sent", |b| b.heard("lamp play wave") == 1);
    b.until("that is noted", |b| b.look_at_lamp()["error"].is_null() && b.stored()["sent"] == "yes");
    // chosen by hand it is always sent
    b.choose_for_lamp();
    b.until("it is sent again", |b| b.heard("lamp play wave") == 2);
}

#[test]
fn an_effect_waits_unsent_until_the_dark_is_over() {
    let (mut b, _, played) = left_alone("audit-dark-waits", false);
    b.signals.locked.store(true, SeqCst);
    b.choose_for_lamp();
    b.until("it is dark", |b| b.heard("lamp 0,0,0") >= 1);
    b.go_on();
    assert!(played.lock().unwrap().is_empty() && b.look_at_lamp()["busy"] == true);
    assert_eq!(b.stored()["sent"], "no");
    b.signals.locked.store(false, SeqCst);
    b.signals.look_again();
    b.until("it is sent", |b| b.heard("lamp play wave") == 1);
    b.until("that is noted", |b| b.stored()["sent"] == "yes");
}

#[test]
fn an_effect_that_cannot_be_noted_is_not_sent() {
    let (mut b, _, played) = left_alone("audit-not-noted", false);
    b.signals.locked.store(true, SeqCst);
    b.choose_for_lamp();
    b.until("it is dark", |b| b.heard("lamp 0,0,0") >= 1);
    std::fs::write(b.scratch.0.join("lights.json"), b"{}").unwrap();
    b.signals.locked.store(false, SeqCst);
    b.signals.look_again();
    b.until("it is said", |b| b.look_at_lamp()["error"].as_str().is_some_and(|e| e.contains("changed by another program")));
    b.go_on();
    assert!(played.lock().unwrap().is_empty());
}

#[test]
fn a_light_that_follows_the_screen_gets_its_unsent_effect_afterwards() {
    let (mut b, there, played) = left_alone("audit-follows-first", false);
    b.profile("A", lamp(false, wave()));
    there.store(false, SeqCst);
    b.load("A").unwrap();
    b.go_on();
    set_follow(&mut b, 1, true);
    come_back(&mut b, &there);
    b.until("it follows", |b| b.heard("lamp start") == 2);
    b.go_on();
    assert!(played.lock().unwrap().is_empty());
    set_follow(&mut b, 1, false);
    b.until("it is sent", |b| b.heard("lamp play wave") == 1);
}

#[test]
fn pathwefts_own_effect_ends_what_still_waits() {
    let (mut b, there, played) = left_alone("audit-let-go", false);
    b.profile("A", lamp(false, wave()));
    there.store(false, SeqCst);
    b.load("A").unwrap();
    b.until("it is looked for", |b| b.house.lights[LAMP].chosen.runner.as_ref().is_some_and(|r| r.attempts() > 0));
    b.ask(json!({"command": "hardware", "action": "let_go", "device": "lamp"})).unwrap();
    b.until("it is free", |b| b.see()["lights"][LAMP]["held"] == false);
    come_back(&mut b, &there);
    b.until("it is there", |b| b.look_at_lamp()["online"] == true);
    b.go_on();
    assert!(played.lock().unwrap().is_empty() && b.stored().is_null());
}

#[test]
fn a_damaged_profile_changes_nothing() {
    let (mut b, _, _) = left_alone("audit-damaged", false);
    b.choose_for_lamp();
    b.until("it is sent", |b| b.heard("lamp play wave") == 1);
    b.until("that is noted", |b| b.look_at_lamp()["busy"] == false);
    b.go_on();
    let with = |key: &str, value: Value| {
        let mut one = lamp(true, Value::Null);
        one[key] = value;
        one
    };
    let mut wrong = vec![Value::Null, json!([]), json!({"groups": {}, "effect": null}), json!({"enabled": true, "effect": null}), json!({"enabled": true, "groups": {}})];
    wrong.extend([with("enabled", json!("yes")), with("groups", json!([])), with("groups", json!({"all": 1})), with("effect", json!({})), with("effect", json!("wave"))]);
    wrong.push(with("effect", json!({"id": "leds", "leds": ["FF0000"]})));
    for (i, entry) in wrong.iter().enumerate() {
        b.profile(&format!("wrong {i}"), entry.clone());
    }
    b.profile("other", with("effect", json!({"id": "rain"})));
    let state = |b: &mut Bench| {
        let seen = b.see();
        (seen["revision"].clone(), seen["layout"].clone(), seen["lights"].clone(), b.house.store.get(PART).cloned())
    };
    let before = state(&mut b);
    for (i, entry) in wrong.iter().enumerate() {
        let said = b.load(&format!("wrong {i}")).expect_err(&entry.to_string()).to_string();
        assert!(said.contains("the profile is not readable"), "{entry}: {said}");
    }
    assert!(b.load("other").unwrap_err().to_string().contains("does not have this effect"));
    assert_eq!(state(&mut b), before);
    b.go_on();
    assert_eq!((b.heard("lamp start"), b.heard("lamp play wave")), (1, 1));
}

#[test]
fn a_profile_says_before_which_lights_it_takes() {
    let (mut b, _, _) = left_alone("audit-check", false);
    let shows = |b: &mut Bench, name: &str| b.ask(json!({"command": "hardware", "action": "profile_load", "name": name, "check": true}));
    let before = b.see()["revision"].clone();
    for (name, entry, taken) in [
        ("follows", lamp(true, Value::Null), json!(["lamp"])),
        ("wave", lamp(false, wave()), json!(["lamp"])),
        ("stored", lamp(false, json!({"id": "stored"})), json!([])),
        ("nothing", lamp(false, Value::Null), json!([])),
    ] {
        b.profile(name, entry);
        assert_eq!(shows(&mut b, name).unwrap(), json!({"lights": taken}), "{name}");
    }
    b.profile("wrong", Value::Null);
    assert!(shows(&mut b, "wrong").is_err() && shows(&mut b, "unknown").is_err());
    b.go_on();
    assert_eq!((&b.see()["revision"], &b.see()["lights"][LAMP]["effect"], b.heard("lamp start")), (&before, &Value::Null, 1));
}

#[test]
fn an_effect_is_dark_at_a_night_level_of_0_and_comes_back_without_being_sent() {
    let (mut b, _, played) = left_alone("audit-night", false);
    b.choose_for_lamp();
    b.until("it is sent", |b| b.heard("lamp play wave") == 1);
    b.ask(json!({"command": "intensity", "target": "night", "device": "lamp", "value": 0})).unwrap();
    let black = b.heard("lamp 0,0,0"); // when it was let go of
    b.go_on();
    assert_eq!(b.heard("lamp 0,0,0"), black, "it is day");
    let day = b.see()["lights"][LAMP]["dark"].clone();
    let released = b.heard("lamp release");
    b.until("it is dark at night", |b| {
        b.engine.adjust.night = Some(1.0); // until the next step
        b.heard("lamp 0,0,0") > black
    });
    let night = b.see()["lights"].clone();
    assert_eq!((day, &night[LAMP]["dark"], &night[0]["dark"]), (json!(false), &json!(true), &json!(false)), "it is said, and the others are not");
    b.engine.adjust.night = None;
    b.until("it is back", |b| b.heard("lamp release") > released);
    b.go_on();
    assert_eq!(played.lock().unwrap().len(), 1);
}

#[test]
fn identify_leaves_alone_what_pathwefts_own_effect_has() {
    let (mut b, _, _) = left_alone("audit-identify", false);
    let one = |name: &str| json!({"command": "identify", "device": name, "except": ["lamp", "ring"]});
    b.ask(json!({"command": "identify_all", "except": ["lamp", "ring"]})).unwrap();
    b.until("the ring follows the screen and is white", |b| b.heard("ring 255,255,255") >= 1);
    b.go_on();
    assert_eq!((b.heard("lamp start"), b.heard("lamp 255,255,255")), (1, 0));
    b.ask(json!({"command": "stop_test"})).unwrap();
    assert!(b.ask(one("lamp")).unwrap_err().to_string().contains("Pathweft's own effect has this light"));
    assert_eq!(b.see()["test_mode"], "none");
    b.ask(one("ring")).unwrap();
    assert!(b.ask(json!({"command": "identify_all", "except": "lamp"})).is_err());
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.go_on();
    // an older Pathweft names only what it has looked at: nothing is known of the others
    for name in ["ring", "lamp"] {
        assert_eq!(b.ask(json!({"command": "identify", "device": name})).is_ok(), name == "ring");
        b.go_on();
    }
    assert_eq!(b.heard("lamp start"), 1, "not even to be dark");
    b.ask(json!({"command": "identify", "device": "lamp", "except": []})).unwrap();
    b.until("nobody else has it", |b| b.heard("lamp 255,255,255") >= 1);
    // Pathweft's own effect is switched on meanwhile
    b.ask(json!({"command": "hardware", "action": "let_go", "device": "lamp"})).unwrap();
    b.until("it is let go of", |b| b.heard("lamp release") == 2 && b.house.lights[LAMP].leaving.is_none());
    assert_eq!(b.see()["test_mode"], "identify");
}

#[test]
fn a_test_ends_when_its_page_is_gone_although_others_ask() {
    let mut b = Bench::joined("audit-forgotten");
    b.ask(json!({"command": "preview_standby", "numbered": true})).unwrap();
    let (desk, signals) = (b.desk.clone(), b.signals.clone());
    // as the small panel does it
    let other = std::thread::spawn(move || {
        while desk.ask(json!({"command": "snapshot"})).is_ok_and(|_| !signals.is_ending()) {
            std::thread::sleep(Duration::from_millis(50));
        }
    });
    let end = Instant::now() + FORGOTTEN + Duration::from_secs(3);
    while b.see()["test_mode"] == "standby" && Instant::now() < end {
        b.step();
        std::thread::sleep(Duration::from_millis(5));
    }
    let mode = b.see()["test_mode"].clone();
    b.signals.ask_to_end();
    drop(b);
    other.join().unwrap();
    assert_eq!(mode, "none");
}

#[test]
fn a_page_keeps_and_stops_only_its_own_test() {
    let mut b = Bench::joined("audit-own-test");
    let begin = |b: &mut Bench, name: &str| b.ask(json!({"command": name, "numbered": true})).unwrap()["test"].clone();
    let (first, second) = (begin(&mut b, "calibrate"), begin(&mut b, "preview_standby"));
    assert!(first.is_u64() && second.is_u64() && first != second);
    let keep = |b: &mut Bench, test: &Value| b.ask(json!({"command": "keep_test", "test": test})).unwrap()["accepted"].clone();
    assert_eq!([keep(&mut b, &first), keep(&mut b, &second), keep(&mut b, &Value::Null)], [false, true, false]);
    b.ask(json!({"command": "stop_test", "test": first})).unwrap();
    assert_eq!(b.see()["test_mode"], "standby", "another page's");
    b.ask(json!({"command": "stop_test", "test": second})).unwrap();
    assert_eq!((&b.see()["test_mode"], keep(&mut b, &second)), (&json!("none"), json!(false)));
    begin(&mut b, "calibrate");
    b.ask(json!({"command": "stop_test"})).unwrap();
    assert_eq!(b.see()["test_mode"], "none");
}

#[test]
fn a_test_without_a_page_ends_with_its_connection_and_no_other() {
    let mut b = Bench::joined("audit-connection");
    let from = |b: &mut Bench, client: u64, command: &str| b.ask(json!({"command": command, "client": client})).unwrap();
    from(&mut b, 1, "calibrate");
    let end = Instant::now() + FORGOTTEN + Duration::from_millis(300);
    while Instant::now() < end {
        b.step();
        std::thread::sleep(Duration::from_millis(20));
    }
    assert_eq!(b.see()["test_mode"], "calibration", "nothing has to be said meanwhile");
    from(&mut b, 2, "client_gone");
    assert_eq!(b.see()["test_mode"], "calibration", "another one");
    from(&mut b, 2, "preview_standby");
    from(&mut b, 1, "client_gone");
    assert_eq!(b.see()["test_mode"], "standby", "it is the newer one's now");
    from(&mut b, 2, "client_gone");
    assert_eq!(b.see()["test_mode"], "none");
    from(&mut b, 3, "identify_all");
    assert_eq!(b.see()["test_mode"], "identify");
    from(&mut b, 3, "client_gone");
    assert_eq!(b.see()["test_mode"], "none");
    b.ask(json!({"command": "calibrate", "client": 4, "numbered": true})).unwrap();
    from(&mut b, 4, "client_gone");
    assert_eq!(b.see()["test_mode"], "calibration", "a page keeps it by its number");
}

#[test]
fn tests_are_shown_on_lights_that_do_not_follow_the_screen() {
    let (mut b, _, played) = left_alone("audit-tests-alone", false);
    let starts = |b: &Bench| b.heard("lamp start");
    for (n, command) in ["calibrate", "preview_standby"].into_iter().enumerate() {
        b.ask(json!({"command": command, "except": ["lamp"]})).unwrap();
        b.go_on();
        assert_eq!(starts(&b), n + 1, "Pathweft's own effect has it: {command}");
        let dark = b.heard("lamp 0,0,0");
        b.ask(json!({"command": command, "except": []})).unwrap();
        b.until("it takes part", |b| starts(b) == n + 2);
        b.go_on();
        assert_eq!(b.heard("lamp 0,0,0") > dark, command == "preview_standby", "it is switched off in the light map");
        b.ask(json!({"command": "stop_test"})).unwrap();
        b.until("it is let go of", |b| b.heard("lamp release") == n + 2);
    }
    assert!(b.ask(json!({"command": "calibrate", "except": 5})).is_err());
    // while another one is looked for it is dark
    let dark = b.heard("lamp 0,0,0");
    b.ask(json!({"command": "identify", "device": "ring", "except": []})).unwrap();
    b.until("only the ring is lit", |b| b.heard("lamp 0,0,0") > dark && b.heard("ring 255,255,255") > 0);
    assert!(played.lock().unwrap().is_empty(), "nothing is written into it");
}

#[test]
fn lights_that_are_switched_off_can_still_be_found() {
    let mut b = Bench::joined("audit-tests-off");
    let seen = b.see();
    let mut settings = seen["settings"].clone();
    settings["enabled"] = json!(false);
    b.ask(json!({"command": "save", "revision": seen["revision"], "settings": settings, "layout": seen["layout"]})).unwrap();
    b.until("dark", |b| b.heard("ring 0,0,0") == 1);
    b.ask(json!({"command": "identify_all"})).unwrap();
    b.until("white all the same", |b| b.heard("ring 255,255,255") == 1);
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.until("dark again", |b| b.heard("ring 0,0,0") == 2);
    b.ask(json!({"command": "pause_output"})).unwrap();
    b.go_on();
    b.ask(json!({"command": "identify_all"})).unwrap();
    b.go_on();
    assert_eq!(b.heard("ring 255,255,255"), 1, "a pause is dark for tests too");
}

#[test]
fn looking_anew_searches_lights_that_do_not_follow_too() {
    let (mut b, there, _) = left_alone("audit-recover", false);
    b.house.lights.retain(|l| l.family.id != "strip"); // that one is always away
    assert_eq!(b.ask(json!({"command": "recover"})).unwrap()["rescan"], false);
    there.store(false, SeqCst);
    b.signals.devices_changed();
    b.until("it is away", |b| b.see()["online"][1] == false);
    assert_eq!(b.ask(json!({"command": "recover"})).unwrap()["rescan"], true);
}
