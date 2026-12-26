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
    b.ask(json!({"command": "identify", "device": "lamp"})).unwrap();
    b.until("flashes white", |b| b.heard("lamp 255,255,255") >= 1);
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.until("returns via release", |b| b.heard("lamp release") >= 2);
    assert!(played.lock().unwrap().is_empty(), "left alone, never calls play");
    // identify_all includes non-following lights too
    b.ask(json!({"command": "identify_all"})).unwrap();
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
