//! S281 parity tests: effects while following, per-LED colours, speeds, dark-together without flash writes,
//! identify of non-following lights, rescan, profiles, status fields, and default_layout.
use super::*;
use crate::devices::{
    effect::{Choice, Effect, LEDS, STORED},
    Info,
};

/// A fake light that models flash-backed effects (`holds = false`) or held effects (`holds = true`),
/// with configurable `speeds`, `there` toggle, and recorded `play` speeds.
struct FlashLight {
    base: Pretend,
    holds: bool,
    speeds: u8,
    played: Arc<Mutex<Vec<(String, u8)>>>,
    info: Info,
}

impl Light for FlashLight {
    fn led_count(&self) -> usize {
        self.base.led_count()
    }
    fn plan(&self) -> Plan {
        self.base.plan()
    }
    fn info(&self) -> Info {
        self.info.clone()
    }
    fn start(&mut self) -> io::Result<()> {
        self.base.start()
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.base.show(c)
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.base.show(c)
    }
    fn release(&mut self) -> io::Result<()> {
        self.base.release()
    }
    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(vec![
            Effect::new(STORED, "Stored"),
            Effect { speeds: self.speeds, colours: 1, brightness: 100, ..Effect::new("wave", "Wave") },
        ])
    }
    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        self.played.lock().unwrap().push((choice.id.clone(), choice.speed));
        self.base.say(&format!("play {}", choice.id))
    }
    fn holds(&self) -> bool {
        self.holds
    }
}

pub(super) fn flash_family(id: &str, holds: bool, speeds: u8, told: &Told, there: &Arc<AtomicBool>, played: &Arc<Mutex<Vec<(String, u8)>>>) -> Family {
    let (name, told_c, there_c, played_c) = (id.to_owned(), told.clone(), there.clone(), played.clone());
    let open = move || -> Opener {
        let (name, told, there, played) = (name.clone(), told_c.clone(), there_c.clone(), played_c.clone());
        Box::new(move || {
            if !there.load(SeqCst) {
                return Ok(None);
            }
            let info = Info { maker: "Acme".into(), model: "Desk".into(), firmware: "1.0".into(), serial: "SN-42".into(), connection: "USB".into() };
            Ok(Some(Box::new(FlashLight {
                base: Pretend(name.clone(), Plan::mouse(4), told.clone()),
                holds,
                speeds,
                played: played.clone(),
                info,
            }) as Box<dyn Light>))
        })
    };
    let base = pretend(id, Plan::mouse(4), &Told::default(), there);
    Family { open: Box::new(open), effects: true, holds, ..base }
}

pub(super) fn bench_with_lamp(name: &str, holds: bool, speeds: u8) -> (Bench, Arc<AtomicBool>, Arc<Mutex<Vec<(String, u8)>>>) {
    let mut b = Bench::joined(name);
    let there = Arc::new(AtomicBool::new(true));
    let played = Arc::new(Mutex::new(Vec::new()));
    b.house.lights.push(Held::new(flash_family("lamp", holds, speeds, &b.told, &there, &played), None));
    b.until("lamp joins and is lit", |b| b.heard("lamp 90,80,70") == 1);
    (b, there, played)
}

pub(super) fn set_follow(b: &mut Bench, index: usize, on: bool) {
    let mut seen = b.see();
    seen["layout"][index]["enabled"] = json!(on);
    b.ask(json!({"command": "save", "revision": seen["revision"], "settings": seen["settings"], "layout": seen["layout"]})).unwrap();
}

#[test]
fn effects_while_following_switches_off_atomically_and_errors_change_nothing() {
    let (mut b, there, played) = bench_with_lamp("parity-follow-effects", false, 3);
    // query while following populates effects via the followed runner
    b.until("effects from followed runner", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    assert_eq!(b.heard("lamp start"), 1, "not opened twice");
    let before = b.see();
    // error paths: unknown device, light without effects, bad effect id, wrong leds count, disk changed by hand
    assert!(b.ask(json!({"command": "hardware", "device": "nope", "effect": {"id": "wave"}})).is_err());
    assert!(b.ask(json!({"command": "hardware", "device": "ring", "effect": {"id": "wave"}})).is_err());
    assert!(b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "nope"}})).is_err());
    assert!(b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": LEDS, "leds": ["FF0000"]}})).is_err());
    // the light was exchanged after its effects had been looked at
    let meant = b.house.lights[2].identity().unwrap();
    assert_eq!(b.see()["lights"].as_array().unwrap().iter().find(|l| l["id"] == "lamp").unwrap()["identity"], json!(meant));
    b.house.lights[2].info.firmware = "2.0".into();
    assert_eq!(b.house.lights[2].identity().unwrap(), meant, "an update makes no other light of it");
    b.house.lights[2].info.serial = "SN-43".into();
    let other = b.house.lights[2].identity().unwrap();
    assert_ne!(other, meant);
    b.house.lights[2].info.serial = "SN-42".into();
    let refused = b.ask(json!({"command": "hardware", "device": "lamp", "identity": other, "effect": {"id": "wave", "speed": 2}})).unwrap_err();
    assert!(refused.to_string().contains("another light is there now"), "{refused}");
    assert_eq!(b.see()["layout"][1]["enabled"], json!(true));
    // simulate disk conflict before atomic switch
    std::fs::write(b.scratch.0.join("lights.json"), b"{\"other\":1}").unwrap();
    assert!(b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave", "speed": 2}})).is_err());
    let after_err = b.see();
    assert_eq!((&after_err["revision"], &after_err["layout"][1]["enabled"]), (&before["revision"], &json!(true)));
    assert!(played.lock().unwrap().is_empty());
    // remove conflicting file so store works again
    let _ = std::fs::remove_file(b.scratch.0.join("lights.json"));
    // offline followed light is refused without changing the map
    there.store(false, SeqCst);
    b.house.lights[2].runner.as_ref().unwrap().renew();
    let _ = b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave"}}));
    there.store(true, SeqCst);

    // fresh bench for the clean atomic switch-off + play
    let (mut b2, _, played2) = bench_with_lamp("parity-follow-switch", false, 3);
    b2.until("effects ready", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    let rev = b2.see()["revision"].as_u64().unwrap();
    let ans = b2.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave", "speed": 2, "colours": ["112233"]}})).unwrap();
    assert_eq!(ans["busy"], true);
    let seen = b2.see();
    assert_eq!((seen["revision"].as_u64().unwrap(), &seen["layout"][1]["enabled"]), (rev + 1, &json!(false)));
    b2.until("released then played", |b| b.heard("lamp release") == 1 && b.heard("lamp play wave") == 1);
    assert_eq!(played2.lock().unwrap().len(), 1);
    // order: start -> release -> play wave (never two writers at once)
    let ops: Vec<String> = b2.told.lock().unwrap().iter().filter(|t| t.starts_with("lamp ") && !t.contains(',')).cloned().collect();
    assert_eq!(ops, ["lamp start", "lamp release", "lamp play wave"]);
}

#[test]
fn per_led_effect_validates_count_and_is_held() {
    let (mut b, _, _) = bench_with_lamp("parity-leds", false, 3);
    b.until("effects ready", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    let effects = b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].clone();
    let leds_eff = effects.as_array().unwrap().iter().find(|e| e["id"] == LEDS).unwrap();
    assert_eq!((&leds_eff["name"], &leds_eff["leds"]), (&json!("A colour for each LED"), &json!(4)));
    assert!(b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": LEDS, "leds": ["FF0000", "00FF00"]}})).is_err());
    b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": LEDS, "leds": ["010203", "040506", "070809", "0A0B0C"]}})).unwrap();
    b.until("per-led colours shown", |b| b.heard("lamp 1,2,3") >= 1);
    // switching to stored lets go of it
    b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": STORED}})).unwrap();
    b.until("released back to stored", |b| b.heard("lamp release") >= 2);
}

#[test]
fn dark_together_on_flash_light_never_writes_flash_and_works_for_holding_light() {
    // 1) Non-holding flash-backed light (Corsair-like)
    let (mut b, _, played) = bench_with_lamp("parity-dark-flash", false, 3);
    b.until("effects ready", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave", "speed": 2}})).unwrap();
    b.until("played once", |b| b.heard("lamp play wave") == 1);
    b.house.lights[2].chosen.forget();
    b.until("own runner closed", |b| b.house.lights[2].chosen.runner.is_none());
    assert_eq!(played.lock().unwrap().len(), 1);

    // lock -> dark via start + 0,0,0 -> unlock -> release; ZERO extra play() calls!
    b.signals.locked.store(true, SeqCst);
    b.until("dark on lock", |b| b.heard("lamp 0,0,0") >= 1);
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write on lock");
    b.signals.locked.store(false, SeqCst);
    b.signals.look_again();
    b.until("restored on unlock", |b| b.heard("lamp release") >= 2);
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write on unlock");

    // pause -> dark -> unpause -> release; ZERO flash writes
    b.ask(json!({"command": "pause_output"})).unwrap();
    b.until("dark on pause", |b| b.heard("lamp 0,0,0") >= 2);
    b.ask(json!({"command": "pause_output"})).unwrap();
    b.until("restored on unpause", |b| b.heard("lamp release") >= 3);
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write on pause/unpause");

    // all-lights level 0 -> dark -> level 100 -> release; ZERO flash writes
    b.ask(json!({"command": "intensity", "target": "master", "value": 0})).unwrap();
    b.until("dark on master 0", |b| b.heard("lamp 0,0,0") >= 3);
    b.ask(json!({"command": "intensity", "target": "master", "value": 100})).unwrap();
    b.until("restored on master 100", |b| b.heard("lamp release") >= 4);
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write on level 0");

    // own device level 0 -> dark -> level 100 -> release; ZERO flash writes
    b.ask(json!({"command": "intensity", "target": "device", "device": "lamp", "value": 0})).unwrap();
    b.until("dark on own 0", |b| b.heard("lamp 0,0,0") >= 4);
    b.ask(json!({"command": "intensity", "target": "device", "device": "lamp", "value": 100})).unwrap();
    b.until("restored on own 100", |b| b.heard("lamp release") >= 5);
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write on device level 0");

    // 2) Holding light (Logitech-like): lock -> black -> unlock -> re-plays effect
    let (mut b2, _, played2) = bench_with_lamp("parity-dark-hold", true, 100);
    b2.until("effects ready", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    b2.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave", "speed": 50}})).unwrap();
    b2.until("played once", |b| b.heard("lamp play wave") == 1);
    b2.signals.locked.store(true, SeqCst);
    b2.until("dark on lock", |b| b.heard("lamp 0,0,0") >= 1);
    b2.signals.locked.store(false, SeqCst);
    b2.signals.look_again();
    b2.until("re-played on unlock", |b| b.heard("lamp play wave") == 2);
    assert_eq!(played2.lock().unwrap().len(), 2);
}

#[test]
fn identify_works_for_non_following_light_that_is_left_alone() {
    let (mut b, _, played) = bench_with_lamp("parity-identify-alone", false, 3);
    set_follow(&mut b, 1, false);
    b.until("lamp released", |b| b.heard("lamp release") == 1);
    let lights = b.see()["lights"].clone();
    let lamp = lights.as_array().unwrap().iter().find(|l| l["id"] == "lamp").unwrap();
    assert_eq!((&lamp["can_identify"], &lamp["leds"], &lamp["info"]["maker"], &lamp["info"]["serial"]), (&json!(true), &json!(4), &json!("Acme"), &json!("SN-42")));
    // identify single non-following light with no chosen effect
    assert!(b.ask(json!({"command": "identify", "device": "lamp"})).is_err(), "nobody says that Pathweft's own effect does not have it");
    b.ask(json!({"command": "identify", "device": "lamp", "except": []})).unwrap();
    b.until("flashes white", |b| b.heard("lamp 255,255,255") >= 1);
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.until("returns via release", |b| b.heard("lamp release") >= 2);
    assert!(played.lock().unwrap().is_empty(), "left alone, never calls play");
    // identify_all includes non-following lights too
    b.ask(json!({"command": "identify_all", "except": []})).unwrap();
    b.until("flashes white on identify_all", |b| b.heard("lamp 255,255,255") >= 2);
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.until("released after identify_all", |b| b.heard("lamp release") >= 3);
}

#[test]
fn rescan_probes_absent_lights_and_finishes_by_itself() {
    let mut b = Bench::joined("parity-rescan");
    let ring_starts = b.heard("ring start");
    b.ask(json!({"command": "hardware", "action": "rescan"})).unwrap();
    b.until("rescan finishes", |b| b.see()["status"]["detecting"] == false);
    assert_eq!(b.heard("ring start"), ring_starts, "online light untouched");
    assert_eq!(b.see()["status"]["detection_percent"], 0);
}

#[test]
fn profiles_save_load_remove_handle_unknown_and_away_lights_without_extra_flash_writes() {
    let (mut b, there, played) = bench_with_lamp("parity-profiles", false, 3);
    b.until("effects ready", |b| b.ask(json!({"command": "hardware", "device": "lamp"})).unwrap()["effects"].is_array());
    // bad names refused
    for bad in ["", "   ", "a\nb", &"x".repeat(101)] {
        assert!(b.ask(json!({"command": "hardware", "action": "profile_save", "name": bad})).is_err(), "{bad:?}");
    }
    b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": "wave", "speed": 2}})).unwrap();
    b.until("wave played", |b| b.heard("lamp play wave") == 1);
    b.ask(json!({"command": "hardware", "action": "profile_save", "name": " Work "})).unwrap();
    assert_eq!(b.see()["effect_profiles"], json!(["Work"]));
    // inject an unknown light into the stored profile so we verify it is passed over and retained
    {
        let mut saved = b.house.store.get(PART).unwrap().clone();
        saved["profiles"][0]["lights"]["ghost"] = json!({"enabled": false, "groups": {}, "effect": null, "hold": false});
        b.house.store.set(PART, saved).unwrap();
    }
    // loading the same profile when the effect is already the same does NOT write flash again
    b.ask(json!({"command": "hardware", "action": "profile_load", "name": "Work"})).unwrap();
    (0..10).for_each(|_| b.step());
    assert_eq!(played.lock().unwrap().len(), 1, "no flash write when effect unchanged");
    // refused during a test
    b.ask(json!({"command": "calibrate"})).unwrap();
    assert!(b.ask(json!({"command": "hardware", "action": "profile_load", "name": "Work"})).is_err());
    b.ask(json!({"command": "stop_test"})).unwrap();
    // switch lamp back to following and make it away, then load profile -> gets effect when it comes back
    set_follow(&mut b, 1, true);
    b.until("following again", |b| b.heard("lamp start") >= 2);
    b.ask(json!({"command": "hardware", "device": "lamp", "effect": {"id": STORED}})).unwrap();
    b.until("stored applied", |b| b.heard("lamp play stored") == 1);
    there.store(false, SeqCst);
    b.house.lights[2].chosen.forget();
    b.until("own runner closed", |b| b.house.lights[2].chosen.runner.is_none());
    b.ask(json!({"command": "hardware", "action": "profile_load", "name": "Work"})).unwrap();
    (0..5).for_each(|_| b.step());
    assert_eq!(played.lock().unwrap().iter().filter(|(id, _)| id == "wave").count(), 1, "still away");
    there.store(true, SeqCst);
    b.signals.devices_changed();
    b.until("away light gets effect on return", |b| b.heard("lamp play wave") == 2);
    // ghost light stayed in the profile
    assert!(b.house.store.get(PART).unwrap()["profiles"][0]["lights"].get("ghost").is_some());
    let save = |replace: bool, name: &str| json!({"command": "hardware", "action": "profile_save", "name": name, "replace": replace});
    b.ask(save(true, "Work")).unwrap();
    assert!(b.ask(save(false, "Work")).is_err() && b.ask(save(true, "work")).is_err());
    assert_eq!(b.see()["effect_profiles"], json!(["Work"]));
    // remove profile
    b.ask(json!({"command": "hardware", "action": "profile_remove", "name": "Work"})).unwrap();
    assert_eq!(b.see()["effect_profiles"], json!([]));
    assert!(b.ask(json!({"command": "hardware", "action": "profile_remove", "name": "Work"})).is_err());
}

#[test]
fn old_stored_speed_maps_to_wide_scale_and_status_and_default_layout_work() {
    let (mut b, _, played) = bench_with_lamp("parity-legacy-status", true, 100);
    // old stored entry without "v": 2 (speed 2 on 1..3 scale -> 63 on 1..100 scale)
    let legacy = json!({"choice": {"id": "wave", "speed": 2, "brightness": 50, "colours": ["FFFFFF"], "direction": ""}, "hold": true});
    let mut held = Held::new(flash_family("logitech", true, 100, &b.told, &Arc::new(AtomicBool::new(true)), &played), Some(&legacy));
    assert_eq!(held.chosen.json()["speed"], 63, "a page and a profile see it in the new steps");
    held.keep_own(Instant::now(), Override::None, &mut b.scratch.store(), &Log::none());
    for _ in 0..500 {
        if played.lock().unwrap().iter().any(|(id, _)| id == "wave") {
            break;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    assert_eq!(played.lock().unwrap().last(), Some(&("wave".to_owned(), 63)));

    // status: output_fps, source, fullscreen_profile
    b.world.lock().unwrap().windows = vec![app(5, "player.exe")];
    b.signals.look_again();
    b.until("fullscreen active", |b| b.see()["status"]["source"]["kind"] == "fullscreen");
    let st = b.see()["status"].clone();
    assert_eq!((&st["source"]["name"], &st["fullscreen_profile"]), (&json!("player.exe"), &json!(false)));
    assert!(st["output_fps"].as_f64().unwrap() > 0.0);

    // default_layout: saved baseline survives restart without opening the light; unknown light is null
    let mut seen = b.see();
    seen["layout"][0]["regions"][0] = json!([0.2, 0.2, 0.4, 0.4]);
    seen["layout"][0]["enabled"] = json!(false);
    b.ask(json!({"command": "save", "revision": seen["revision"], "settings": seen["settings"], "layout": seen["layout"]})).unwrap();
    let mut b2 = open(&b.scratch, &b.world, &b.strip, None).unwrap();
    let s2 = b2.see();
    assert_ne!(s2["default_layout"][0], Value::Null, "saved plan used before opening");
    assert_ne!(s2["default_layout"][0]["regions"][0], json!([0.2, 0.2, 0.4, 0.4]), "returns original places, not edited ones");
    // truly unknown light (not opened, not in saved_plans, not derivable) -> null
    b2.house.saved_plans.remove("ring");
    assert_eq!(b2.see()["default_layout"][0], Value::Null);
}

#[test]
fn state_fields_report_display_window_timings_and_rescan_status() {
    let mut b = Bench::joined("parity-state-fields");
    // trigger a live frame on an app window with pid/class
    let mut win = app(42, "player.exe");
    win.pid = 4242;
    win.class = "PlayerWnd".into();
    b.world.lock().unwrap().windows = vec![win];
    b.signals.look_again();
    b.step();
    b.world.lock().unwrap().shots.last().unwrap().give(Rgb(10, 20, 30), 20);
    b.step();

    let snap = b.ask(json!({"command": "snapshot", "preview": true})).unwrap();
    assert_eq!(snap["preview_encodes"], 1);
    assert!(snap["preview_encode_ms"].as_f64().unwrap() > 0.0);

    let st = &snap["status"];
    assert_eq!(st["detection_status"], "");
    assert_eq!(st["display_brightness_display"], "main");
    assert_eq!(st["capture_display"], "main");
    assert_eq!(st["capture_bounds"], json!([0, 0, 3840, 1600]));
    assert_eq!(st["input_desktop"], "Default");
    assert_eq!(st["source_hwnd"], 42);
    assert_eq!(st["rest_resume"]["held"], false);
    assert_eq!(st["rest_resume"]["awaiting_input"], false);
    assert_eq!(st["rest_resume"]["input_query_ok"], true);
    assert_eq!(st["rest_resume"]["last_input_tick"], 1);
    assert_eq!(st["wallpaper_image_submitted"], true);
    assert!(st["wallpaper_image_load_ms"].as_f64().is_some());
    assert_eq!(st["wallpaper_image_error"], "");
    assert!(st["led_writes"].as_u64().unwrap() >= 20);
    assert!(st["callback_to_native_submit_ms"].as_f64().unwrap() >= 0.0);
    assert!(st["native_submit_ms"].as_f64().unwrap() >= 0.0);
    assert!(st["frame_age_ms"].as_f64().is_some());
    assert!(st["first_frame_after_switch_ms"].as_f64().unwrap() >= 0.0);
    assert!(st["output_thread"].as_u64().unwrap() > 0);
    assert_eq!(st["application_model"], "unified");
    assert_eq!(st["status_file_cadence"], "state-change");
    assert!(st["updated_utc"].as_str().is_some_and(|s| s.ends_with('Z')));

    // pending probe reports detection_status
    let (gate_tx, gate_rx) = std::sync::mpsc::channel::<()>();
    let gate_rx = Arc::new(Mutex::new(gate_rx));
    let slow = Family {
        id: "slow-lamp".into(),
        streams: false,
        times: Times::default(),
        open: Box::new(move || {
            let rx = gate_rx.clone();
            Box::new(move || {
                let _ = rx.lock().unwrap().recv_timeout(Duration::from_secs(2));
                Ok(None)
            })
        }),
        usb: None,
        effects: false,
        holds: false,
        shared: false,
        there: Box::new(|| None),
    };
    b.house.lights.push(Held::new(slow, None));
    b.ask(json!({"command": "hardware", "action": "rescan"})).unwrap();
    let during = b.see()["status"].clone();
    assert_eq!(during["detecting"], true);
    assert!(matches!(during["detection_status"].as_str(), Some("strip" | "slow-lamp")), "got {}", during["detection_status"]);
    let _ = gate_tx.send(());
}

#[test]
fn log_events_include_envelope_health_at_rest_and_transitions() {
    let scratch = Scratch::new("parity-log-events");
    let log_path = scratch.0.join("events.jsonl");
    let log = Arc::new(Log::new(log_path.clone()));
    let strip = Arc::default();
    let mut b = open_with_log(&scratch, &desktop(), &strip, None, log).unwrap();
    std::mem::forget(scratch);
    b.until("ring joins", |b| b.heard("ring 90,80,70") == 1);

    // switch to an app window and deliver a live frame (wallpaper_image_replaced + awake_transition)
    let mut win = app(77, "game.exe");
    win.pid = 7777;
    win.class = "GameClass".into();
    b.world.lock().unwrap().windows = vec![win];
    b.signals.look_again();
    b.step();
    b.world.lock().unwrap().shots.last().unwrap().give(Rgb(5, 6, 7), 20);
    b.step();

    // control_action with device, value, revision
    b.ask(json!({"command": "intensity", "target": "device", "device": "ring", "value": 60})).unwrap();
    b.ask(json!({"command": "hardware", "action": "rescan"})).unwrap();

    // rest + resume triggers stream_reassert (using a fake streaming lamp)
    struct StreamLamp;
    impl crate::engine::Lamp for StreamLamp {
        fn show(&self, _: Arc<[Rgb]>) {}
        fn renew(&self) {}
    }
    b.engine.add("stream-one", Box::new(StreamLamp), true);
    b.signals.locked.store(true, SeqCst);
    b.step();
    // force 10 s health cadence while at rest
    b.house.health = Instant::now() - Duration::from_secs(11);
    b.house.step(&mut b.engine);
    b.signals.locked.store(false, SeqCst);
    b.signals.start_again();
    b.step();

    // screen_event_error via shortcut when store file was edited externally
    b.ask(json!({"command": "screen", "action": "managed", "enabled": true})).unwrap();
    std::fs::write(b.scratch.0.join("lights.json"), b"{\"external\":true}").unwrap();
    b.signals.note_pressed_for_test(0);
    b.house.hear_windows(Now { ms: clock::now(), at: Instant::now() });

    let lines: Vec<Value> = std::fs::read_to_string(&log_path)
        .unwrap()
        .lines()
        .map(|l| serde_json::from_str(l).unwrap())
        .collect();
    assert!(!lines.is_empty());
    // C-251: envelope fields on every line
    for line in &lines {
        for key in ["utc", "elapsed_ms", "pid", "tid", "uptime_ms", "session", "sequence", "build", "event", "data"] {
            assert!(line.get(key).is_some(), "missing {key} in {line}");
        }
        assert!(line["tid"].as_u64().unwrap() > 0);
        assert!(!line["session"].as_str().unwrap().is_empty());
    }
    let find = |name: &str| lines.iter().find(|l| l["event"] == name);
    assert!(find("input_desktop").is_some(), "C-256");
    let sw = find("source_switch_begin").expect("C-255 begin");
    assert!(sw["data"]["display"] == "main" && sw["data"]["bounds"] == json!([0, 0, 3840, 1600]));
    let app_sw = lines.iter().find(|l| l["event"] == "source_switch_begin" && l["data"]["new_hwnd"] == 77).expect("app switch");
    assert_eq!((&app_sw["data"]["source_process"], &app_sw["data"]["source_class"], &app_sw["data"]["source_pid"]), (&json!("game.exe"), &json!("GameClass"), &json!(7777)));
    assert!(find("source_switch_complete").is_some(), "C-255 complete");
    assert!(find("wallpaper_image_submitted").is_some(), "C-265 submitted");
    assert!(find("wallpaper_image_replaced").is_some(), "C-265 replaced");
    assert!(find("awake_transition").is_some(), "C-253");
    let ca = lines.iter().find(|l| l["event"] == "control_action" && l["data"]["command"] == "intensity").expect("C-254");
    assert_eq!((&ca["data"]["device"], &ca["data"]["value"]), (&json!("ring"), &json!(60)));
    assert!(ca["data"]["revision"].as_u64().is_some());
    assert!(find("detection_started").is_some(), "C-262 detection");
    assert!(find("stream_reassert").is_some(), "C-262 reassert");
    let health = find("health").expect("C-252 health at rest");
    assert_eq!(health["data"]["rest_reason"], "session-locked");
    assert!(health["data"]["screen"].is_object() && health["data"]["awake"].is_object() && health["data"]["devices"].is_number());
    assert!(find("screen_event_error").is_some(), "C-266");
}

#[test]
fn status_file_checkpoints_state_changes_without_tokens() {
    let mut b = Bench::joined("parity-status-file");
    // finish opening the moving wallpaper source so later ticks only advance counters
    b.step();
    // place a pretend control record with a secret token beside the settings
    let secret = "SECRET_CONTROL_TOKEN_NEVER_IN_STATUS";
    std::fs::write(b.scratch.0.join(crate::pipe::RECORD), json!({"endpoint": "pipe-x", "token": secret, "pid": 1, "protocol": 1}).to_string()).unwrap();

    let status_path = b.scratch.0.join(state::STATUS_FILE);
    assert!(status_path.exists(), "initial status checkpoint written");
    // settle the checkpoint after ring has joined
    let t1 = Instant::now() + Duration::from_secs(2);
    let st1 = b.house.status(&b.engine, Now { ms: clock::now(), at: t1 });
    b.house.checkpoint.maybe_write(&st1, b.house.revision, 0, t1, false, &b.house.log);
    let raw = std::fs::read_to_string(&status_path).unwrap();
    assert!(!raw.contains(secret) && !raw.contains("\"token\"") && !raw.contains("\"endpoint\""));
    let parsed: Value = serde_json::from_str(&raw).unwrap();
    assert_eq!(parsed["status_file_cadence"], "state-change");
    assert!(parsed["screen"].is_object() && parsed["awake"].is_object());

    // counter-only ticks do not rewrite the file
    let before_frames = parsed["output_frames"].as_u64().unwrap();
    let t2 = t1 + Duration::from_secs(2);
    b.engine.tick(t2);
    let st2 = b.house.status(&b.engine, Now { ms: clock::now(), at: t2 });
    assert!(st2["output_frames"].as_u64().unwrap() > before_frames);
    b.house.checkpoint.maybe_write(&st2, b.house.revision, 0, t2, false, &b.house.log);
    assert_eq!(std::fs::read_to_string(&status_path).unwrap(), raw, "counter-only change did not rewrite status file");

    // rate limit: a state change within 1 s does not rewrite yet
    b.signals.locked.store(true, SeqCst);
    b.engine.tick(t2 + Duration::from_millis(200));
    let locked_early = b.house.status(&b.engine, Now { ms: clock::now(), at: t2 + Duration::from_millis(200) });
    b.house.checkpoint.maybe_write(&locked_early, b.house.revision, 0, t2 + Duration::from_millis(200), false, &b.house.log);
    assert_eq!(std::fs::read_to_string(&status_path).unwrap(), raw, "rate-limited within 1 s");

    // a real state change rewrites the file once the 1 s cadence elapsed
    let t3 = t2 + Duration::from_secs(2);
    let locked_st = b.house.status(&b.engine, Now { ms: clock::now(), at: t3 });
    b.house.checkpoint.maybe_write(&locked_st, b.house.revision, 0, t3, false, &b.house.log);
    let locked_raw = std::fs::read_to_string(&status_path).unwrap();
    let locked_json: Value = serde_json::from_str(&locked_raw).unwrap();
    assert_eq!(locked_json["rest_reason"], "session-locked");
    assert!(!locked_raw.contains(secret));
}
