//! What the pages for single lights ask for: effects of the lights themselves and network lights.
use super::*;
use crate::{
    control::network::{Network, Nowhere},
    devices::{
        effect::{Choice, Effect, STORED},
        govee,
        nanoleaf::MAGRGB,
    },
    keys::{self, Key, Keys},
    net::Strip,
};
use std::net::{IpAddr, Ipv4Addr};

struct Playing(Pretend, bool);

impl Light for Playing {
    fn led_count(&self) -> usize {
        self.0.led_count()
    }
    fn plan(&self) -> Plan {
        self.0.plan()
    }
    fn start(&mut self) -> io::Result<()> {
        self.0.start()
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.0.show(c)
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.0.show(c)
    }
    fn release(&mut self) -> io::Result<()> {
        self.0.release()
    }
    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(vec![Effect::new(STORED, "Stored"), Effect { colours: 1, brightness: 100, ..Effect::new("breathing", "Breathing") }])
    }
    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        self.0.say(&choice.id)
    }
    fn holds(&self) -> bool {
        self.1
    }
}

fn playing(id: &str, holds: bool, told: &Told) -> Family {
    let (name, told) = (id.to_owned(), told.clone());
    let open = move || -> Opener {
        let (name, told) = (name.clone(), told.clone());
        Box::new(move || Ok(Some(Box::new(Playing(Pretend(name.clone(), Plan::mouse(8), told.clone()), holds)))))
    };
    let base = pretend(id, Plan::mouse(8), &Told::default(), &Arc::new(AtomicBool::new(true)));
    Family { open: Box::new(open), effects: true, holds, ..base }
}

impl Bench {
    /// With one more light, in the map and following the screen.
    fn with(name: &str, holds: bool) -> Self {
        let mut b = Self::joined(name);
        b.house.lights.push(Held::new(playing("mouse", holds, &b.told), None));
        b.until("the mouse joins and is lit", |b| b.heard("mouse 90,80,70") == 1);
        b
    }

    fn follow(&mut self, on: bool) {
        let mut seen = self.see();
        seen["layout"][1]["enabled"] = json!(on);
        self.ask(json!({"command": "save", "revision": seen["revision"], "settings": seen["settings"], "layout": seen["layout"]})).unwrap();
    }

    fn look(&mut self) -> Value {
        self.ask(json!({"command": "hardware", "device": "mouse"})).unwrap()
    }

    fn choose(&mut self, id: &str) -> io::Result<Value> {
        self.ask(json!({"command": "hardware", "device": "mouse", "effect": {"id": id, "colours": ["0000FF"], "brightness": 50}}))
    }

    /// As from another thread, which waits while the engine goes on.
    fn from_outside(&mut self, request: Value) -> io::Result<Value> {
        let desk = self.desk.clone();
        let page = std::thread::spawn(move || desk.ask(request));
        self.until("an answer", |_| page.is_finished());
        page.join().unwrap()
    }
}

#[test]
fn an_effect_can_be_chosen_while_following_or_when_switched_off() {
    let mut b = Bench::with("pages-held", true);
    // AMB-45: hardware query works while following, through the existing runner
    b.until("effects queried through followed runner", |b| b.look()["effects"].is_array());
    assert_eq!(b.heard("mouse start"), 1, "never opened a second time");
    assert!(b.ask(json!({"command": "hardware", "device": "ring"})).is_err());
    b.follow(false);
    b.until("it is let go of", |b| b.heard("mouse release") == 1);
    assert!(b.choose("breathing").is_err(), "not open yet");
    b.until("it is opened", |b| b.look()["online"] == true);
    let seen = b.look();
    assert_eq!((&seen["effects"][1]["id"], &seen["chosen"], &seen["busy"]), (&json!("breathing"), &Value::Null, &json!(false)));
    assert!(b.choose("other").is_err());
    b.choose("breathing").unwrap();
    b.until("it is shown", |b| b.look()["busy"] == false);
    assert_eq!((b.heard("mouse breathing"), b.heard("mouse start")), (1, 1));
    let lights = b.see()["lights"].clone();
    assert_eq!((&lights[2]["id"], &lights[2]["effect"]["colours"], &lights[2]["online"]), (&json!("mouse"), &json!(["0000FF"]), &json!(true)));
    // nobody looks any more: it is still held
    b.house.lights[2].chosen.forget();
    (0..5).for_each(|_| b.step());
    assert_eq!(b.heard("mouse release"), 1);
    // it follows the screen again: first let go of, then taken over
    b.follow(true);
    b.until("it follows", |b| b.heard("mouse start") == 2);
    let told = b.told.lock().unwrap().iter().filter(|t| t.starts_with("mouse") && !t.contains(',')).cloned().collect::<Vec<_>>();
    assert_eq!(told, ["mouse start", "mouse release", "mouse breathing", "mouse release", "mouse start"]);
    // chosen before: held again as soon as it is switched off, also by another start of the engine
    b.follow(false);
    b.until("it is back", |b| b.heard("mouse breathing") == 2);
    let saved = b.scratch.store().get(PART).unwrap()["effects"]["mouse"].clone();
    let mut again = Held::new(playing("mouse", true, &b.told), Some(&saved));
    again.keep_own(Instant::now(), Override::None, &mut b.scratch.store(), &Log::none());
    for _ in 0..1000 {
        if b.heard("mouse breathing") == 3 {
            break;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    assert_eq!(b.heard("mouse breathing"), 3);
    b.choose(STORED).unwrap();
    b.until("nothing is held", |b| b.look()["busy"] == false);
    b.house.lights[2].chosen.forget();
    b.step();
    b.until("it is closed", |b| b.house.lights[2].leaving.is_none());
    assert!(b.house.lights[2].chosen.runner.is_none());
}

#[test]
fn an_effect_the_light_stores_is_sent_once() {
    let mut b = Bench::with("pages-once", false);
    b.follow(false);
    b.look();
    b.until("it is opened", |b| b.look()["online"] == true);
    b.choose("breathing").unwrap();
    b.house.lights[2].chosen.forget();
    b.until("it is shown and closed", |b| b.heard("mouse breathing") == 1 && b.house.lights[2].chosen.runner.is_none());
    assert_eq!(b.see()["lights"][2]["effect"]["id"], "breathing");
    b.look();
    b.until("it is looked at again", |b| b.look()["online"] == true);
    (0..20).for_each(|_| b.step());
    assert_eq!(b.heard("mouse breathing"), 1);
    b.house.end(&mut b.engine);
    assert_eq!(b.heard("mouse release"), 1, "only when it followed the screen");
}

#[test]
fn a_light_pathweft_drives_too_is_waited_for() {
    let mut b = Bench::joined("pages-shared");
    let grid = |b: &mut Bench| b.ask(json!({"command": "grid", "columns": 1, "rows": 1})).unwrap()["keyboard"].clone();
    assert_eq!(grid(&mut b), false);
    b.house.lights.push(Held::new(Family { shared: true, ..playing("mouse", false, &b.told) }, None));
    b.ask(json!({"command": "keyboard_free"})).unwrap(); // from before it was wanted
    (0..5).for_each(|_| b.step());
    assert_eq!((grid(&mut b), b.heard("mouse start")), (json!(true), 0));
    assert_eq!(b.ask(json!({"command": "grid"})).unwrap(), json!({"keyboard": true}));
    assert!(b.claims.load(SeqCst) >= 5, "asked for until it is free");
    b.ask(json!({"command": "keyboard_free"})).unwrap();
    b.until("it is opened", |b| b.heard("mouse start") == 1);
    let claims = b.claims.load(SeqCst);
    (0..5).for_each(|_| b.step());
    assert_eq!(b.claims.load(SeqCst), claims);
    b.follow(false);
    b.until("it is let go of", |b| b.house.lights[2].leaving.is_none() && b.house.lights[2].runner.is_none());
    assert_eq!(grid(&mut b), false);
    // it can be found all the same: asked for again, white, and given back
    let (starts, claims) = (b.heard("mouse start"), b.claims.load(SeqCst));
    b.ask(json!({"command": "identify", "device": "mouse", "except": []})).unwrap();
    (0..3).for_each(|_| b.step());
    assert!(b.claims.load(SeqCst) > claims && grid(&mut b) == true && b.heard("mouse start") == starts);
    b.ask(json!({"command": "keyboard_free"})).unwrap();
    b.until("it is white", |b| b.heard("mouse 255,255,255") == 1);
    b.ask(json!({"command": "stop_test"})).unwrap();
    b.until("it is given back", |b| b.ask(json!({"command": "grid", "columns": 1, "rows": 1})).unwrap()["keyboard"] == false);
}

/// Lets go only when it may.
struct Slow(Pretend, Arc<AtomicBool>);

impl Light for Slow {
    fn led_count(&self) -> usize {
        self.0.led_count()
    }
    fn plan(&self) -> Plan {
        self.0.plan()
    }
    fn start(&mut self) -> io::Result<()> {
        self.0.start()
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.0.show(c)
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.0.show(c)
    }
    fn release(&mut self) -> io::Result<()> {
        while !self.1.load(SeqCst) {
            std::thread::sleep(Duration::from_millis(1));
        }
        self.0.release()
    }
}

#[test]
fn a_light_is_held_until_its_writer_has_ended() {
    let mut b = Bench::joined("pages-slow");
    let (told, may) = (b.told.clone(), Arc::new(AtomicBool::new(false)));
    let gate = may.clone();
    let open = move || -> Opener {
        let (told, gate) = (told.clone(), gate.clone());
        Box::new(move || Ok(Some(Box::new(Slow(Pretend("mouse".into(), Plan::mouse(8), told.clone()), gate.clone())))))
    };
    b.house.lights.push(Held::new(Family { open: Box::new(open), ..playing("mouse", false, &b.told) }, None));
    b.until("the mouse is lit", |b| b.heard("mouse 90,80,70") == 1);
    let held = |b: &mut Bench| b.see()["lights"][2]["held"].clone();
    assert_eq!(held(&mut b), true);
    assert!(b.ask(json!({"command": "hardware", "action": "let_go", "device": "mouse"})).is_err(), "it follows the screen");
    b.follow(false);
    assert_eq!(held(&mut b), true, "the answer comes before the light has been let go of");
    for _ in 0..20 {
        b.step();
        assert_eq!((held(&mut b), b.heard("mouse release")), (json!(true), 0));
        std::thread::sleep(Duration::from_millis(1));
    }
    may.store(true, SeqCst);
    b.until("it is free", |b| b.see()["lights"][2]["held"] == false);
    assert_eq!(b.heard("mouse release"), 1);
    assert_eq!(b.see()["lights"][1]["held"], false, "one that was never there and is not in the map");
}

#[test]
fn an_effect_the_light_shows_as_long_as_it_is_held_ends_for_pathwefts_own() {
    let mut b = Bench::with("pages-let-go", true);
    b.follow(false);
    b.look();
    b.until("it is opened", |b| b.look()["online"] == true);
    b.choose("breathing").unwrap();
    b.until("it is shown", |b| b.look()["busy"] == false);
    assert_eq!(b.see()["lights"][2]["held"], true);
    b.ask(json!({"command": "hardware", "action": "let_go", "device": "mouse"})).unwrap();
    b.until("it is free", |b| b.see()["lights"][2]["held"] == false);
    assert_eq!((b.heard("mouse release"), &b.see()["lights"][2]["effect"]), (2, &Value::Null));
    assert!(b.scratch.store().get(PART).unwrap()["effects"].get("mouse").is_none(), "also at the next start");
}

struct Home(Told);

const RING: IpAddr = IpAddr::V4(Ipv4Addr::new(192, 0, 2, 7));
const STRIP: IpAddr = IpAddr::V4(Ipv4Addr::new(192, 0, 2, 8));
const OLD: IpAddr = IpAddr::V4(Ipv4Addr::new(192, 0, 2, 9));

impl Network for Home {
    fn govee(&self, _: Option<Ipv4Addr>) -> io::Result<Vec<govee::Found>> {
        let one = |address, model: &str| govee::Found { address, id: format!("id-{model}"), model: model.into() };
        Ok(vec![one(RING, "H6609"), one(OLD, "H1")])
    }
    fn strips(&self, _: Option<IpAddr>) -> io::Result<Vec<Strip>> {
        Ok(vec![Strip { address: STRIP, id: "wall".into() }])
    }
    fn pair(&self, at: IpAddr) -> io::Result<Key> {
        self.0.lock().unwrap().push("pair".into());
        match at {
            STRIP if self.0.lock().unwrap().len() > 1 => Ok(Key::new("secretkey").unwrap()),
            STRIP => Err(io::ErrorKind::PermissionDenied.into()),
            _ => Nowhere.pair(at),
        }
    }
    fn model(&self, _: IpAddr, key: &Key) -> io::Result<String> {
        assert_eq!(key.text(), "secretkey");
        Ok(MAGRGB.into())
    }
    fn family(&self, of: &Value, keys: &Keys) -> io::Result<Family> {
        let id = of["id"].as_str().unwrap();
        assert_eq!(keys.contains_key(id), of["kind"] == "nanoleaf");
        Ok(playing(id, false, &Told::default()))
    }
}

#[test]
fn network_lights_are_found_added_and_removed() {
    let mut b = Bench::joined("pages-network");
    b.house.network = Arc::new(Home(Told::default()));
    let add = |kind: &str, address: IpAddr| json!({"command": "network", "action": "add", "kind": kind, "address": address.to_string(), "sections": 48});
    let found = b.from_outside(json!({"command": "network", "action": "find"})).unwrap()["found"].clone();
    assert_eq!(found[0], json!({"kind": "govee", "address": "192.0.2.7", "device": "id-H6609", "model": "H6609", "usable": true, "added": false}));
    assert_eq!((&found[1]["usable"], &found[2]["kind"]), (&json!(false), &json!("nanoleaf")));

    assert_eq!(b.from_outside(add("govee", RING)).unwrap(), json!({"id": "govee-1"}));
    b.until("it joins the map", |b| b.see()["layout"][1]["id"] == "govee-1");
    assert!(b.from_outside(add("govee", RING)).unwrap_err().to_string().contains("already"));
    for (kind, address, why) in [("govee", OLD, "not known"), ("govee", STRIP, "no light"), ("nanoleaf", RING, "no light"), ("lamp", RING, "not known")] {
        let said = b.from_outside(add(kind, address)).unwrap_err().to_string();
        assert!(said.contains(why), "{said}");
    }
    b.house.network = Arc::new(Home(Told::default()));
    assert!(b.from_outside(add("nanoleaf", STRIP)).unwrap_err().to_string().contains("power button"));
    assert_eq!(b.from_outside(add("nanoleaf", STRIP)).unwrap(), json!({"id": "nanoleaf-1"}));
    b.until("the strip joins", |b| b.see()["layout"][2]["id"] == "nanoleaf-1");
    let seen = b.see();
    let own = seen["lights"].as_array().unwrap().iter().find(|l| l["id"] == "nanoleaf-1").unwrap();
    assert_eq!(own["about"], "Nanoleaf light by its network control");
    assert_eq!(own["network"], json!({"kind": "nanoleaf", "address": "192.0.2.8", "model": MAGRGB, "sections": 48}));
    let stored = std::fs::read_to_string(b.scratch.0.join("lights.json")).unwrap();
    assert!(!seen.to_string().contains("secretkey") && !stored.contains("secretkey"));
    assert!(keys::load(&b.scratch.0.join("keys.bin")).unwrap().contains_key("nanoleaf-1"));
    assert_eq!(b.from_outside(json!({"command": "network", "action": "find"})).unwrap()["found"][2]["added"], true);

    let level = |device: &str| json!({"command": "intensity", "target": "device", "device": device, "value": 20});
    b.ask(level("nanoleaf-1")).unwrap();
    assert!(b.ask(json!({"command": "network", "action": "remove", "device": "ring"})).is_err(), "only network lights");
    b.ask(json!({"command": "network", "action": "remove", "device": "nanoleaf-1"})).unwrap();
    b.until("it is gone", |b| b.house.gone.is_empty());
    let seen = b.see();
    assert_eq!((seen["layout"].as_array().unwrap().len(), seen["colors"].as_array().unwrap().len()), (2, 2));
    assert_eq!((&seen["settings"]["device_intensity"], b.engine.woke()), (&json!({}), 0));
    assert!(keys::load(&b.scratch.0.join("keys.bin")).unwrap().is_empty());
    // the settings can be read again
    let store = b.scratch.store();
    assert_eq!(store.get(PART).unwrap()["network"].as_array().unwrap().len(), 1);
    Settings::read(&json!(with_defaults(store.get(PART).unwrap()["settings"].as_object().unwrap()))).unwrap();
    let mut families = Vec::new();
    assert!(crate::control::network::add_saved(&mut families, store.get(PART), &b.scratch.0, &Home(Told::default())).is_none());
    assert_eq!(families[0].id, "govee-1");
    // nobody can hand in a light from outside
    assert!(b.from_outside(json!({"command": "join", "light": {}})).is_err());
}

/// AMB-64: a backup from another PC has no keys in it.
#[test]
fn a_strip_of_the_settings_is_paired_in_its_place() {
    let mut b = Bench::joined("pages-paired-again");
    let restored = |b: &mut Bench, device: &str| {
        let mut saved = b.house.store.get(PART).cloned().unwrap_or(json!({}));
        saved["network"] = json!([{"id": "nanoleaf-1", "kind": "nanoleaf", "address": STRIP.to_string(), "device": device, "model": MAGRGB, "sections": 30}]);
        saved["effects"] = json!({"nanoleaf-1": {"choice": {"id": "Northern Lights", "speed": 2, "brightness": 50, "colours": [], "leds": [], "direction": "", "random": false}, "v": 2, "sent": "no"}});
        b.house.store.set(PART, saved).unwrap();
        b.house.network = Arc::new(Home(Told::default()));
    };
    let add = |device: Value| json!({"command": "network", "action": "add", "kind": "nanoleaf", "address": STRIP.to_string(), "sections": 48, "device": device});
    restored(&mut b, "wall");
    assert_eq!(b.see()["unpaired"], json!([{"id": "nanoleaf-1", "kind": "nanoleaf", "address": "192.0.2.8", "model": MAGRGB, "sections": 30}]));
    let found = b.from_outside(json!({"command": "network", "action": "find"})).unwrap()["found"][2].clone();
    assert_eq!((&found["added"], &found["again"], &found["sections"]), (&json!(false), &json!("nanoleaf-1"), &json!(30)));
    assert!(b.from_outside(add(json!("nanoleaf-1"))).unwrap_err().to_string().contains("power button"));
    assert_eq!(b.see()["unpaired"].as_array().unwrap().len(), 1, "it still waits");
    assert_eq!(b.from_outside(add(json!("nanoleaf-1"))).unwrap(), json!({"id": "nanoleaf-1"}));
    let own = &b.house.lights.iter().find(|l| l.family.id == "nanoleaf-1").unwrap().chosen;
    assert_eq!((&own.json()["id"], own.pending), (&json!("Northern Lights"), true), "what waited to be sent still does, without a new start");
    b.until("it is there again", |b| b.see()["lights"].as_array().unwrap().iter().any(|l| l["id"] == "nanoleaf-1" && l["online"] == true));
    assert_eq!(b.see()["unpaired"], json!([]));
    let stored = b.house.store.get(PART).unwrap()["network"].clone();
    assert_eq!((stored.as_array().unwrap().len(), &stored[0]["sections"], &stored[0]["device"]), (1, &json!(30), &json!("wall")));
    assert!(keys::load(&b.scratch.0.join("keys.bin")).unwrap().contains_key("nanoleaf-1"));
    assert!(b.from_outside(add(json!("nanoleaf-1"))).unwrap_err().to_string().contains("does not have to"));

    // another strip has the address now: it is not taken for the one that waits, and gets an id of its own
    let mut b = Bench::joined("pages-paired-other");
    restored(&mut b, "door");
    assert!(b.from_outside(add(json!("nanoleaf-1"))).is_err());
    assert!(b.from_outside(add(json!("nanoleaf-1"))).unwrap_err().to_string().contains("another light"));
    assert!(!b.scratch.0.join("keys.bin").exists(), "and no key is kept");
    assert_eq!(b.from_outside(add(Value::Null)).unwrap(), json!({"id": "nanoleaf-2"}));
    assert_eq!(b.see()["unpaired"][0]["id"], "nanoleaf-1");
}
