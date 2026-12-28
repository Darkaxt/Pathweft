//! AMB-31: takes over what the present Ambilight has stored (Darkaxt/OpenRGB with OpenRGB-Ambient at 2fb7f47). Its files are only
//! read, and either all of it is taken over or nothing.
use crate::{
    awake,
    config::{read_map, refused, Settings},
    control::{
        defaults,
        network::{Network, Nowhere},
    },
    devices::{govee, nanoleaf::MAGRGB},
    keys::{self, Key, Keys},
    screen,
};
use serde_json::{json, Map, Value};
use std::{
    fs, io,
    net::{IpAddr, Ipv4Addr},
    path::Path,
};

/// Its names for the USB lights, and ours.
const USB: [(&str, &str); 4] = [("Corsair", "corsair"), ("Keychron", "qmk"), ("Legion", "lenovo"), ("Logitech", "logitech")];
const STRIP: &str = "Secretlab";

#[path = "import_effects.rs"]
mod effects;

/// `None`: there is no such file.
fn read(folder: &Path, name: &str) -> io::Result<Option<Value>> {
    let data = match fs::read(folder.join(name)) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        other => other?,
    };
    let data = data.strip_prefix(b"\xef\xbb\xbf").unwrap_or(&data);
    serde_json::from_slice(data).map(Some).map_err(|_| refused(format!("{name} of Ambilight is not readable")))
}

fn address(of: &Value) -> Option<IpAddr> {
    of["ip"].as_str()?.trim().parse().ok()
}

fn listed<'a>(of: &'a Value, kind: &str) -> &'a [Value] {
    of[kind]["devices"].as_array().map_or(&[], Vec::as_slice)
}

/// Which lamp has which address. The old settings do not say it, so the lamps are asked. The last one left over needs no answer; of
/// several silent ones only the model is known, and the engine finds each when it answers.
fn lamps(models: &[&str], known: &[Ipv4Addr], network: &dyn Network) -> Vec<Value> {
    let mut left: Vec<Ipv4Addr> = known.to_vec();
    let mut open: Vec<&str> = models.to_vec();
    let mut all = Vec::new();
    for at in known {
        let found = network.govee(Some(*at)).unwrap_or_default();
        let Some(one) = found.into_iter().find(|f| f.address == IpAddr::V4(*at)) else { continue };
        left.retain(|a| a != at);
        if let Some(i) = open.iter().position(|m| *m == one.model) {
            open.remove(i);
            all.push(json!({"kind": "govee", "address": at.to_string(), "device": one.id, "model": one.model}));
        }
    }
    match (&open[..], &left[..]) {
        ([model], [at]) => all.push(json!({"kind": "govee", "address": at.to_string(), "device": "", "model": model})),
        _ => all.extend(open.iter().map(|model| json!({"kind": "govee", "model": model}))),
    }
    all
}

/// The network lights with our names, their keys, and our name for each of the old ones.
struct Lights {
    names: Vec<(String, String)>,
    network: Vec<Value>,
    keys: Keys,
}

fn lights(layout: &[Value], old: &Value, network: &dyn Network) -> io::Result<Lights> {
    let ids: Vec<&str> = layout.iter().filter_map(|l| l["id"].as_str()).collect();
    let mut names: Vec<(String, String)> = USB.iter().filter(|(id, _)| ids.contains(id)).map(|(id, ours)| (id.to_string(), ours.to_string())).collect();
    let (mut all, mut keys) = (Vec::new(), Keys::new());

    let models: Vec<&str> = ids.iter().copied().filter(|id| govee::leds(id).is_some()).collect();
    if !models.is_empty() {
        let known: Vec<Ipv4Addr> = listed(old, "GoveeDevices").iter().filter_map(address).filter_map(|a| if let IpAddr::V4(a) = a { Some(a) } else { None }).collect();
        for (i, mut lamp) in lamps(&models, &known, network).into_iter().enumerate() {
            let ours = format!("govee-{}", i + 1);
            names.push((lamp["model"].as_str().unwrap_or_default().to_owned(), ours.clone()));
            lamp["id"] = json!(ours);
            all.push(lamp);
        }
    }
    if ids.contains(&STRIP) {
        let missing = || refused("the strip has no address or key in Ambilight's settings");
        let strip = listed(old, "NanoleafDevices").first().ok_or_else(missing)?;
        let at = address(strip).ok_or_else(missing)?;
        let key = strip["auth_token"].as_str().and_then(Key::new).ok_or_else(missing)?;
        let sections = strip["zone_count"].as_u64().filter(|n| (1..=255).contains(n)).ok_or_else(missing)?;
        // its own name helps to find it again when its address changes; without an answer it is found by its address
        let device = network.strips(Some(at)).unwrap_or_default().into_iter().find(|s| s.address == at).map_or(String::new(), |s| s.id);
        all.push(json!({"id": "nanoleaf-1", "kind": "nanoleaf", "address": at.to_string(), "device": device, "model": MAGRGB, "sections": sections}));
        names.push((STRIP.to_owned(), "nanoleaf-1".to_owned()));
        keys.insert("nanoleaf-1".to_owned(), key);
    }
    Ok(Lights { names, network: all, keys })
}

/// Levels by light, with our names. A light we do not have is left out.
fn renamed(levels: &Value, names: &[(String, String)]) -> Value {
    let one = |(id, level): (&String, &Value)| names.iter().find(|(old, _)| old == id).map(|(_, ours)| (ours.clone(), level.clone()));
    Value::Object(levels.as_object().map(|all| all.iter().filter_map(one).collect()).unwrap_or_default())
}

/// The parts of an import that is under way. `lights.staged` is there until the new settings count; `keys.before` has the keys that
/// belong to the old ones (empty: there were none).
const STAGED: &str = "lights.staged";
const BEFORE: &str = "keys.before";

fn gone(path: &Path) -> io::Result<()> {
    fs::remove_file(path).or_else(|e| if e.kind() == io::ErrorKind::NotFound { Ok(()) } else { Err(e) })
}

/// Ends an import that was cut off: the settings and the keys belong together, both old or both new.
pub(crate) fn settle(folder: &Path) -> io::Result<()> {
    let (staged, before, keys) = (folder.join(STAGED), folder.join(BEFORE), folder.join("keys.bin"));
    if staged.exists() {
        match fs::read(&before) {
            Ok(old) if old.is_empty() => gone(&keys)?,
            Ok(old) => crate::replace(&keys, &old)?,
            Err(e) if e.kind() == io::ErrorKind::NotFound => {} // the keys were not touched yet
            Err(e) => return Err(e),
        }
    }
    // in this order: without the old keys the staged settings mean nothing any more
    if staged.exists() {
        gone(&staged)?;
    }
    gone(&before)
}

/// Either all of it counts, or everything is as before.
fn store(to: &Path, all: &Value, new: &Keys) -> io::Result<()> {
    fs::create_dir_all(to)?;
    settle(to)?;
    let (staged, keys) = (to.join(STAGED), to.join("keys.bin"));
    let commit = || {
        if !new.is_empty() {
            let old = fs::read(&keys).or_else(|e| if e.kind() == io::ErrorKind::NotFound { Ok(Vec::new()) } else { Err(e) })?;
            crate::replace(&to.join(BEFORE), &old)?;
        }
        crate::replace(&staged, &serde_json::to_vec_pretty(all)?)?;
        if !new.is_empty() {
            keys::save(&keys, new)?;
        }
        fs::rename(&staged, to.join("lights.json"))
    };
    match commit() {
        Ok(()) => {
            let _ = settle(to); // what is left over is cleared at the next start
            Ok(())
        }
        Err(e) => {
            let _ = settle(to);
            Err(e)
        }
    }
}

/// Returns how many lights were taken over, as `lights`, and as `left` the effects that were not. Nothing may run that uses `to`.
/// `same`: the old names of the lights that are still those their effects were chosen for. `seal`: what `check` has said. When the
/// effects, or what would become of one, are no longer the same, nothing is taken over.
pub fn take_over(from: &Path, to: &Path, seal: &str, same: &[String], network: &dyn Network) -> io::Result<Value> {
    let (all, keys, said) = read_all(from, same, network)?;
    if said["seal"] != seal {
        return Err(refused("the effects of the lights were changed meanwhile, so nothing was taken over"));
    }
    store(to, &all, &keys)?;
    Ok(said)
}

/// What `take_over` would return. Nothing is written and no lamp is asked: the old program may still run.
pub fn check(from: &Path, same: &[String]) -> io::Result<Value> {
    read_all(from, same, &Nowhere).map(|(_, _, said)| said)
}

fn read_all(from: &Path, same: &[String], network: &dyn Network) -> io::Result<(Value, Keys, Value)> {
    let mut old = read(from, "office-ambience.json")?.filter(Value::is_object).ok_or_else(|| refused("Ambilight's settings are not there"))?;
    let mut layout = old["layout"].take().as_array().cloned().unwrap_or_default();
    let devices = read(from, "OpenRGB.json")?.unwrap_or_default();
    let Lights { names, network, keys } = lights(&layout, &devices, network)?;

    layout.retain_mut(|light| {
        let ours = names.iter().find(|(old, _)| light["id"] == **old).map(|(_, ours)| json!(ours));
        ours.map(|id| light["id"] = id).is_some()
    });
    let known = defaults();
    let mut settings: Map<String, Value> = old.as_object().into_iter().flatten().filter(|(k, _)| known.contains_key(*k)).map(|(k, v)| (k.clone(), v.clone())).collect();
    settings.remove("monitor"); // the lights follow the main display
    for key in ["device_intensity", "device_night_level"] {
        if let Some(levels) = settings.get_mut(key) {
            *levels = renamed(levels, &names);
        }
    }
    for levels in settings.get_mut("fullscreen_profiles").and_then(Value::as_object_mut).into_iter().flat_map(Map::values_mut) {
        *levels = renamed(levels, &names);
    }
    let own = read(from, "office-hardware.json")?.map(|old| effects::taken_over(&old, &names, same, &mut layout)).unwrap_or_default();
    let (settings, layout) = (Value::Object(settings), Value::Array(layout));
    Settings::read(&settings)?;
    let count = read_map(&layout)?.len();

    let mut all = json!({"lights": {"settings": settings, "layout": layout, "network": network}});
    if !own.effects.is_empty() {
        all["lights"]["effects"] = json!(own.effects);
    }
    if let Some(old) = read(from, "office-screen.json")? {
        all["screen"] = screen::taken_over(&old)?;
    }
    if let Some(old) = read(from, "office-awake.json")? {
        all["awake"] = awake::taken_over(&old)?;
    }
    Ok((all, keys, json!({"lights": count, "left": own.left, "seal": own.seal})))
}

#[cfg(test)]
#[path = "import_tests.rs"]
mod tests;
