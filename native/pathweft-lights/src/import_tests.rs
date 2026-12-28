use super::*;
use crate::{
    devices::plan::Plan,
    lights::Family,
    net::Strip,
    store::{Scratch, Store},
};

const RING: Ipv4Addr = Ipv4Addr::new(192, 0, 2, 7);
const BARS: Ipv4Addr = Ipv4Addr::new(192, 0, 2, 8);

/// The lamps that answer.
struct Home(Vec<(Ipv4Addr, &'static str)>);

impl Network for Home {
    fn govee(&self, _: Option<Ipv4Addr>) -> io::Result<Vec<govee::Found>> {
        Ok(self.0.iter().map(|(at, model)| govee::Found { address: IpAddr::V4(*at), id: format!("id-{model}"), model: model.to_string() }).collect())
    }
    fn strips(&self, _: Option<IpAddr>) -> io::Result<Vec<Strip>> {
        Err(io::ErrorKind::AddrInUse.into())
    }
    fn pair(&self, at: IpAddr) -> io::Result<Key> {
        Nowhere.pair(at)
    }
    fn model(&self, at: IpAddr, key: &Key) -> io::Result<String> {
        Nowhere.model(at, key)
    }
    fn family(&self, of: &Value, keys: &Keys) -> io::Result<Family> {
        Nowhere.family(of, keys)
    }
}

fn old() -> [(&'static str, Value); 4] {
    let mut mouse = Plan::mouse(8).json("Logitech");
    mouse["regions"][0] = json!([0.1, 0.2, 0.3, 0.4]);
    mouse["rotation_quarters"] = json!([1, 0, 0, 0, 0, 0, 0, 0]);
    let mut ring = Plan::govee("H6609", 20).json("H6609");
    ring["enabled"] = json!(false);
    let layout = json!([mouse, ring, Plan::govee("H8048", 20).json("H8048"), Plan::strip("Desk", 48).json("Secretlab"), Plan::strip("Lamp", 3).json("Unknown")]);
    let levels = json!({"H6609": 50, "H8048": 40, "Unknown": 10});
    [
        ("office-ambience.json", json!({
            "enabled": true, "fps": 30, "monitor": "\\\\.\\DISPLAY2", "saturation": 1.2, "something_else": 1, "layout": layout,
            "device_intensity": levels, "device_night_level": {"Secretlab": 20}, "fullscreen_profiles": {"player.exe": {"H8048": 30}},
        })),
        ("OpenRGB.json", json!({
            "GoveeDevices": {"devices": [{"ip": RING.to_string()}, {"ip": BARS.to_string()}]},
            "NanoleafDevices": {"devices": [{"ip": "192.0.2.9", "port": 16021, "auth_token": "secretkey", "zone_count": 48}]},
        })),
        ("office-screen.json", json!({
            "managed": true, "imported": true, "import_source": "elsewhere", "temperature_offset": 100.0, "brightness_offset": 0.0,
            "lighting_pause": {"kind": "none", "started": 0, "until": 0}, "screen_pause": {"kind": "none", "started": 0, "until": 0},
            "settings": {"NightConfiguration": {"Temperature": 3400, "Brightness": 0.7}, "IsAutoUpdateEnabled": true, "WhitelistedApplications": null},
        })),
        ("office-awake.json", json!({"imported_preferences": true, "mode": "off", "keep_screen_on": true, "until_ms": 0, "intervals": [{"label": "An hour", "seconds": 3600}]})),
    ]
}

/// The old folder, and the new one in it.
fn written(name: &str, files: &[(&str, Value)]) -> (Scratch, std::path::PathBuf) {
    let scratch = Scratch::new(name);
    for (name, all) in files {
        let data = [&b"\xef\xbb\xbf"[..], &serde_json::to_vec(all).unwrap()].concat();
        fs::write(scratch.0.join(name), data).unwrap();
    }
    let to = scratch.0.join("new");
    (scratch, to)
}

/// As it is done: looked at first.
fn moved(from: &Path, to: &Path, same: &[String], network: &dyn Network) -> io::Result<Value> {
    let seal = check(from, same)?["seal"].as_str().unwrap().to_owned();
    take_over(from, to, &seal, same, network)
}

#[test]
fn everything_is_taken_over_with_our_names_and_the_old_files_stay() {
    let (from, to) = written("import", &old());
    let before: Vec<_> = old().iter().map(|(name, _)| fs::read(from.0.join(name)).unwrap()).collect();
    assert_eq!(moved(&from.0, &to, &[], &Home(vec![(BARS, "H8048"), (RING, "H6609")])).unwrap(), json!({"lights": 4, "left": [], "seal": ""}));

    let store = Store::open(to.join("lights.json")).unwrap();
    let lights = store.get("lights").unwrap();
    let ids: Vec<_> = lights["layout"].as_array().unwrap().iter().map(|l| l["id"].as_str().unwrap()).collect();
    assert_eq!(ids, ["logitech", "govee-1", "govee-2", "nanoleaf-1"]);
    assert_eq!((&lights["layout"][0]["regions"][0], &lights["layout"][0]["rotation_quarters"][0]), (&json!([0.1, 0.2, 0.3, 0.4]), &json!(1)));
    assert_eq!(lights["layout"][1]["enabled"], false);
    assert_eq!(lights["network"][0], json!({"id": "govee-1", "kind": "govee", "address": "192.0.2.7", "device": "id-H6609", "model": "H6609"}));
    assert_eq!(lights["network"][1]["address"], "192.0.2.8");
    assert_eq!(lights["network"][2], json!({"id": "nanoleaf-1", "kind": "nanoleaf", "address": "192.0.2.9", "device": "", "model": MAGRGB, "sections": 48}));
    assert_eq!(
        lights["settings"],
        json!({
            "enabled": true, "fps": 30, "saturation": 1.2, "device_intensity": {"govee-1": 50, "govee-2": 40},
            "device_night_level": {"nanoleaf-1": 20}, "fullscreen_profiles": {"player.exe": {"govee-2": 30}},
        })
    );
    let screen = store.get("screen").unwrap();
    assert_eq!((&screen["managed"], &screen["temperature_offset"], &screen["settings"]["NightConfiguration"]["Temperature"]), (&json!(true), &json!(100.0), &json!(3400)));
    assert!(screen["settings"].get("IsAutoUpdateEnabled").is_none() && screen["settings"].get("DayConfiguration").is_some());
    assert_eq!(store.get("awake").unwrap(), &json!({"mode": "off", "keep_screen_on": true, "until_ms": 0, "imported": true, "intervals": [{"label": "An hour", "seconds": 3600}]}));

    assert!(keys::load(&to.join("keys.bin")).unwrap()["nanoleaf-1"] == Key::new("secretkey").unwrap());
    assert!(!fs::read_to_string(to.join("lights.json")).unwrap().contains("secretkey"));
    let after: Vec<_> = old().iter().map(|(name, _)| fs::read(from.0.join(name)).unwrap()).collect();
    assert!(before == after);
}

#[test]
fn one_silent_lamp_is_told_by_the_other_and_of_two_only_the_model_is_known() {
    let (from, to) = written("import-silent", &old());
    assert_eq!(moved(&from.0, &to, &[], &Home(Vec::new())).unwrap()["lights"], 4);
    let store = Store::open(to.join("lights.json")).unwrap();
    let lights = store.get("lights").unwrap();
    assert_eq!(lights["network"][0], json!({"id": "govee-1", "kind": "govee", "model": "H6609"}));
    assert_eq!((&lights["network"][1]["model"], &lights["layout"][2]["id"], &lights["settings"]["device_intensity"]["govee-2"]), (&json!("H8048"), &json!("govee-2"), &json!(40)));
    moved(&from.0, &to, &[], &Home(vec![(RING, "H6609")])).unwrap();
    let store = Store::open(to.join("lights.json")).unwrap();
    assert_eq!(store.get("lights").unwrap()["network"][1], json!({"id": "govee-2", "kind": "govee", "address": "192.0.2.8", "device": "", "model": "H8048"}));
}

#[test]
fn what_is_missing_or_broken_changes_nothing() {
    let (from, to) = written("import-broken", &[]);
    assert!(moved(&from.0, &to, &[], &Nowhere).is_err());
    let settings = |all: Value| fs::write(from.0.join("office-ambience.json"), all.to_string()).unwrap();
    settings(json!({"fps": 500}));
    assert!(moved(&from.0, &to, &[], &Nowhere).is_err());
    settings(json!({"fps": 20}));
    fs::write(from.0.join("office-screen.json"), b"{broken").unwrap();
    assert!(moved(&from.0, &to, &[], &Nowhere).unwrap_err().to_string().contains("office-screen.json"));
    assert!(!to.exists());
    fs::remove_file(from.0.join("office-screen.json")).unwrap();
    assert_eq!(moved(&from.0, &to, &[], &Nowhere).unwrap()["lights"], 0);
    assert!(to.join("lights.json").exists() && !to.join("keys.bin").exists());
}

#[test]
fn settings_and_keys_change_together_or_not_at_all() {
    use std::os::windows::fs::OpenOptionsExt;
    let (from, to) = written("import-pair", &old());
    let earlier = Keys::from([("nanoleaf-1".to_owned(), Key::new("earlier").unwrap())]);
    fs::create_dir_all(&to).unwrap();
    keys::save(&to.join("keys.bin"), &earlier).unwrap();
    fs::write(to.join("lights.json"), b"{\"lights\": {}}").unwrap();
    let same = || {
        assert!(keys::load(&to.join("keys.bin")).unwrap() == earlier);
        assert_eq!(fs::read(to.join("lights.json")).unwrap(), b"{\"lights\": {}}");
        assert!(!to.join(STAGED).exists() && !to.join(BEFORE).exists());
    };
    // the second file cannot be replaced: somebody reads it
    let reader = fs::File::options().read(true).share_mode(1).open(to.join("lights.json")).unwrap();
    assert!(moved(&from.0, &to, &[], &Home(Vec::new())).is_err());
    drop(reader);
    same();
    // it ends between the two
    fs::copy(to.join("keys.bin"), to.join(BEFORE)).unwrap();
    fs::write(to.join(STAGED), b"{}").unwrap();
    keys::save(&to.join("keys.bin"), &Keys::new()).unwrap();
    settle(&to).unwrap();
    same();
    // and right after both
    fs::write(to.join(BEFORE), b"").unwrap();
    settle(&to).unwrap();
    same();
    moved(&from.0, &to, &[], &Home(Vec::new())).unwrap();
    assert!(keys::load(&to.join("keys.bin")).unwrap()["nanoleaf-1"] == Key::new("secretkey").unwrap());
    assert!(!to.join(STAGED).exists() && !to.join(BEFORE).exists());
}

#[test]
fn effects_of_the_lights_are_taken_over() {
    let mode = json!({"index": 0, "zone": -1, "name": "Static", "color_mode": 2, "colors": [255]});
    let mut files = old().to_vec();
    files.push(("office-hardware.json", json!({"Logitech": {"owner": "hardware", "identity": "x", "modes": [mode]}})));
    let (from, to) = written("import-effects", &files);
    let same = ["Logitech".to_owned()];
    let agreed = check(&from.0, &same).unwrap();
    assert_eq!((&agreed["lights"], &agreed["left"]), (&json!(4), &json!([])));
    // the mouse was exchanged: that is said before anything is written
    let left = json!([{"light": "Logitech", "effect": "Static", "other": true}]);
    assert_eq!(check(&from.0, &[]).unwrap()["left"], left);
    assert!(!to.exists());
    assert_eq!(moved(&from.0, &to, &[], &Home(vec![])).unwrap()["left"], left);
    assert!(Store::open(to.join("lights.json")).unwrap().get("lights").unwrap()["effects"].is_null());

    // the lamps are asked only now; which is which is no part of what was agreed to
    take_over(&from.0, &to, agreed["seal"].as_str().unwrap(), &same, &Home(vec![(BARS, "H8048"), (RING, "H6609")])).unwrap();
    let store = Store::open(to.join("lights.json")).unwrap();
    let lights = store.get("lights").unwrap();
    assert_eq!(lights["layout"][0]["enabled"], false);
    let mouse = &lights["effects"]["logitech"];
    assert_eq!((&mouse["choice"]["id"], &mouse["choice"]["colours"], &mouse["sent"]), (&json!("static"), &json!(["FF0000"]), &json!("no")));
}

#[test]
fn what_was_changed_after_it_was_agreed_to_is_not_taken_over() {
    let of = |name: &str, colour: u32| json!({"Logitech": {"owner": "hardware", "identity": "x", "modes": [{"index": 0, "zone": -1, "name": name, "color_mode": 2, "colors": [colour]}]}});
    let mut files = old().to_vec();
    files.push(("office-hardware.json", of("Static", 255)));
    let (from, to) = written("import-changed", &files);
    let same = ["Logitech".to_owned()];
    let seal = check(&from.0, &same).unwrap()["seal"].as_str().unwrap().to_owned();
    let import = |same: &[String]| take_over(&from.0, &to, &seal, same, &Home(vec![]));
    let write = |all: Value| fs::write(from.0.join("office-hardware.json"), all.to_string()).unwrap();
    for other in [of("A later one", 255), of("Static", 254), json!({})] {
        write(other);
        assert!(import(&same).unwrap_err().to_string().contains("changed meanwhile"));
    }
    fs::remove_file(from.0.join("office-hardware.json")).unwrap();
    assert!(import(&same).is_err());
    write(of("Static", 255));
    assert!(import(&[]).is_err(), "it would be left out now");
    assert!(!to.exists(), "nothing was written");
    import(&same).unwrap();
}
