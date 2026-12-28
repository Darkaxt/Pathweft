//! AMB-23: network lights are looked for, added and removed. The pairing key goes from the light into the protected file and
//! never into an answer, the log or the settings.
use super::{Answer, Ask, Desk, Held, House, PART};
use crate::{
    config::refused,
    devices::{
        effect::Effect,
        govee::{self, Found},
        nanoleaf::{Api, API_PORT, MAGRGB},
    },
    engine::Engine,
    keys::{self, Key, Keys},
    lights::{network_family, Family},
    net::{self, Http, Strip},
};
use serde_json::{json, Value};
use std::{
    io,
    net::{IpAddr, Ipv4Addr},
    path::Path,
    sync::Arc,
};

const MOST: usize = 16;
/// More than any strip of the known model can have.
const SECTIONS: std::ops::RangeInclusive<u64> = 1..=255;

/// The local network. `at`: only the light at this address is wanted.
pub trait Network: Send + Sync {
    fn govee(&self, at: Option<Ipv4Addr>) -> io::Result<Vec<Found>>;
    fn strips(&self, at: Option<IpAddr>) -> io::Result<Vec<Strip>>;
    fn pair(&self, at: IpAddr) -> io::Result<Key>;
    fn model(&self, at: IpAddr, key: &Key) -> io::Result<String>;
    fn family(&self, of: &Value, keys: &Keys) -> io::Result<Family>;
}

pub struct Real;

impl Network for Real {
    fn govee(&self, at: Option<Ipv4Addr>) -> io::Result<Vec<Found>> {
        let near: Vec<Ipv4Addr> = at.into_iter().collect();
        net::find_govee(&near, |f| at.is_some_and(|at| f.address == IpAddr::V4(at)))
    }
    fn strips(&self, at: Option<IpAddr>) -> io::Result<Vec<Strip>> {
        net::find_strips(|s| Some(s.address) == at)
    }
    fn pair(&self, at: IpAddr) -> io::Result<Key> {
        net::pair((at, API_PORT).into())
    }
    fn model(&self, at: IpAddr, key: &Key) -> io::Result<String> {
        let about = Http::new((at, API_PORT).into(), key.clone()).get("")?;
        Ok(about["model"].as_str().unwrap_or_default().to_owned())
    }
    fn family(&self, of: &Value, keys: &Keys) -> io::Result<Family> {
        network_family(of, keys)
    }
}

/// A light that was found, and paired if it needs that. Only the engine itself hands one in.
pub(super) struct Join {
    light: Value,
    key: Option<Key>,
    /// The light of the settings this has to be.
    again: Option<String>,
}

/// Returns what is wrong with one of them; the others are used.
pub(crate) fn add_saved(lights: &mut Vec<Family>, saved: Option<&Value>, folder: &Path, network: &dyn Network) -> Option<String> {
    let all = saved.and_then(|l| l["network"].as_array()).filter(|all| !all.is_empty())?;
    let (keys, mut error) = match keys::load(&folder.join("keys.bin")) {
        Ok(keys) => (keys, None),
        Err(e) => (Keys::new(), Some(e.to_string())),
    };
    for light in all {
        match network.family(light, &keys) {
            Ok(family) if lights.iter().any(|l| l.id == family.id) => error = Some("a network light is in the settings twice".into()),
            Ok(family) => lights.push(family),
            Err(e) => error = Some(e.to_string()),
        }
    }
    error
}

/// A lamp without an address is any lamp of its model.
fn same(a: &Value, kind: &str, address: &str, device: &str, model: &str) -> bool {
    let by_model = a["address"].is_null() && !model.is_empty() && a["model"] == model;
    a["kind"] == kind && (a["address"] == address || !device.is_empty() && a["device"] == device || by_model)
}

/// Whether a light that was met is this one of the settings, whose key is not on this PC. Its own name counts before its address.
fn is_again(waits: &Value, light: &Value) -> bool {
    let text = |of: &Value, key: &str| of[key].as_str().unwrap_or_default().to_owned();
    let (one, other) = (text(waits, "device"), text(light, "device"));
    let same = if one.is_empty() || other.is_empty() { waits["address"] == light["address"] } else { one == other };
    waits["kind"] == light["kind"] && same
}

/// `waits`: the lights of the settings that have to be paired on this PC.
fn find(network: &dyn Network, known: &[Value], waits: &[Value]) -> io::Result<Value> {
    let (govee, strips) = std::thread::scope(|s| {
        let other = s.spawn(|| network.strips(None));
        (network.govee(None), other.join().unwrap_or_else(|_| Err(io::ErrorKind::Other.into())))
    });
    let entry = |kind: &str, address: IpAddr, device: &str, model: &str, usable: bool| {
        let address = address.to_string();
        let mut light = json!({"kind": kind, "address": address, "device": device, "model": model, "usable": usable});
        match waits.iter().find(|w| is_again(w, &light)) {
            Some(again) => (light["again"], light["sections"], light["added"]) = (again["id"].clone(), again["sections"].clone(), json!(false)),
            None => light["added"] = json!(known.iter().any(|k| same(k, kind, &address, device, model))),
        }
        light
    };
    // one way of asking may be closed by another program; only both together mean that nothing can be said
    if let (Err(e), Err(_)) = (&govee, &strips) {
        return Err(io::Error::new(e.kind(), "the local network cannot be asked now"));
    }
    let mut all: Vec<Value> =
        govee.into_iter().flatten().map(|f| entry("govee", f.address, &f.id, &f.model, govee::leds(&f.model).is_some())).collect();
    all.extend(strips.into_iter().flatten().map(|s| entry("nanoleaf", s.address, &s.id, "", true)));
    Ok(json!({"found": all}))
}

/// Asks the light who it is. A light that does not answer, or that no driver knows, is not added.
fn meet(network: &dyn Network, kind: &str, address: IpAddr, sections: Option<u64>) -> io::Result<Join> {
    let silent = || refused("no light answers at this address");
    match (kind, address) {
        ("govee", IpAddr::V4(at)) => {
            let all = network.govee(Some(at)).map_err(|_| refused("another program uses the port the light answers to"))?;
            let found = all.into_iter().find(|f| f.address == address).ok_or_else(silent)?;
            if govee::leds(&found.model).is_none() {
                return Err(refused(format!("the order of the lights of a {} is not known", found.model)));
            }
            Ok(Join { light: json!({"kind": kind, "address": address.to_string(), "device": found.id, "model": found.model}), key: None, again: None })
        }
        ("nanoleaf", _) => {
            let sections = sections.filter(|n| SECTIONS.contains(n)).ok_or_else(|| refused("a strip has 1 to 255 sections"))?;
            let key = network.pair(address).map_err(|e| match e.kind() {
                io::ErrorKind::PermissionDenied => refused("the light is not ready to be paired; hold its power button until it flashes, then try again"),
                _ => silent(),
            })?;
            let model = network.model(address, &key).map_err(|_| silent())?;
            if model != MAGRGB {
                return Err(refused("the order of the lights of this model is not known"));
            }
            let device = network.strips(Some(address)).unwrap_or_default().into_iter().find(|s| s.address == address).map(|s| s.id);
            let light = json!({"kind": kind, "address": address.to_string(), "device": device.unwrap_or_default(), "model": model, "sections": sections});
            Ok(Join { light, key: Some(key), again: None })
        }
        _ => Err(refused("a network light of this kind is not known")),
    }
}

impl House {
    pub(super) fn saved_network(&self) -> Vec<Value> {
        self.store.get(PART).and_then(|l| l["network"].as_array()).cloned().unwrap_or_default()
    }

    /// AMB-64: those of the settings that this PC cannot reach, as after a backup from another PC, which has no keys in it.
    fn waiting(&self) -> Vec<Value> {
        let mut all = self.saved_network();
        all.retain(|k| !self.lights.iter().any(|l| l.family.id == k["id"]));
        all
    }

    /// The same for a page.
    pub(super) fn unpaired(&self) -> Vec<Value> {
        let one = |k: &Value| json!({"id": k["id"], "kind": k["kind"], "address": k["address"], "model": k["model"], "sections": k["sections"]});
        self.waiting().iter().map(one).collect()
    }

    /// `find`, `add` (kind, address, sections; `device`: the light of the settings that is paired again) and `remove` (device; `id` is
    /// the number of the request). The first two wait for the network on the asker's thread.
    pub(super) fn network(&mut self, request: &Value) -> io::Result<Answer> {
        let (network, known, waits) = (self.network.clone(), self.saved_network(), self.waiting());
        match request["action"].as_str().unwrap_or_default() {
            "find" => Ok(Answer::Work(Box::new(move || find(network.as_ref(), &known, &waits)))),
            "add" => {
                let kind = request["kind"].as_str().unwrap_or_default().to_owned();
                let address: IpAddr =
                    request["address"].as_str().and_then(|a| a.trim().parse().ok()).ok_or_else(|| refused("an address is four numbers, as 192.168.1.20"))?;
                let sections = request["sections"].as_u64();
                let again = request["device"].as_str().map(str::to_owned);
                if again.as_ref().is_some_and(|id| !waits.iter().any(|w| w["id"] == **id)) {
                    return Err(refused("this light does not have to be paired"));
                }
                if known.iter().any(|k| !waits.contains(k) && same(k, &kind, &address.to_string(), "", "")) {
                    return Err(refused("this light is there already"));
                }
                let desk: Desk = self.desk.clone();
                Ok(Answer::Work(Box::new(move || desk.join(Join { again, ..meet(network.as_ref(), &kind, address, sections)? }))))
            }
            "remove" => {
                let id = request["device"].as_str().filter(|id| known.iter().any(|k| k["id"] == **id)).ok_or_else(|| refused("this light is not known"))?;
                self.leave(id).map(Answer::Ready)
            }
            _ => Err(refused("this command is not known")),
        }
    }

    /// One that waits to be paired keeps its id, and with it its place in the light map, its levels and its effect.
    pub(super) fn join(&mut self, Join { mut light, key, again }: Join) -> io::Result<Value> {
        let (mut all, text) = (self.saved_network(), |of: &Value, key: &str| of[key].as_str().unwrap_or_default().to_owned());
        let kind = text(&light, "kind");
        let waits = self.waiting();
        let place = all.iter().position(|k| waits.contains(k) && is_again(k, &light));
        if again.is_some_and(|id| place.is_none_or(|at| all[at]["id"] != id)) {
            return Err(refused("another light answers at this address than the one that was added"));
        }
        if all.iter().any(|k| !waits.contains(k) && same(k, &kind, &text(&light, "address"), &text(&light, "device"), &text(&light, "model"))) {
            return Err(refused("this light is there already"));
        }
        if place.is_none() && all.len() >= MOST {
            return Err(refused("there is no room for another network light"));
        }
        let taken = |id: &str| all.iter().any(|k| k["id"] == id) || self.lights.iter().any(|l| l.family.id == id) || self.gone.iter().any(|(gone, _)| gone == id);
        let id = match place {
            Some(at) => text(&all[at], "id"),
            None => (1..).map(|n| format!("{kind}-{n}")).find(|id| !taken(id)).unwrap_or_default(),
        };
        if let Some(before) = place.map(|at| &all[at]) {
            light["sections"] = before["sections"].clone(); // the light map is made for these
            if text(&light, "device").is_empty() {
                light["device"] = before["device"].clone();
            }
        }
        light["id"] = json!(id);
        let path = self.folder.join("keys.bin");
        let mut keys = keys::load(&path)?;
        let paired = key.is_some();
        if let Some(key) = key {
            keys.insert(id.clone(), key);
        }
        let family = self.network.family(&light, &keys)?;
        if paired {
            keys::save(&path, &keys)?;
        }
        match place {
            Some(at) => all[at] = light,
            None => all.push(light),
        }
        if let Err(e) = self.store_network(all) {
            if keys.remove(&id).is_some() {
                let _ = keys::save(&path, &keys);
            }
            return Err(e);
        }
        // what was chosen for it before, as at a start
        let saved = self.store.get(PART).filter(|_| place.is_some()).and_then(|s| s["effects"].get(&id));
        self.lights.push(Held::new(family, saved));
        if self.waiting().is_empty() {
            self.error = None; // it said that one has to be paired
        }
        Ok(json!({"id": id}))
    }

    fn store_network(&mut self, all: Vec<Value>) -> io::Result<()> {
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["network"] = json!(all);
        self.store.set(PART, saved)
    }

    /// Everything about the light goes, its place in the light map too. Its runner ends by itself.
    fn leave(&mut self, id: &str) -> io::Result<Value> {
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        let without = |of: &mut Value| {
            if let Some(all) = of.as_array_mut() {
                all.retain(|e| e["id"] != id);
            }
        };
        without(&mut saved["network"]);
        if !saved["layout"].is_null() {
            without(&mut saved["layout"]);
        }
        let mut settings = self.settings.clone();
        for levels in ["device_intensity", "device_night_level"] {
            if let Some(all) = settings.get_mut(levels).and_then(Value::as_object_mut) {
                all.remove(id);
            }
            if let Some(all) = saved.get_mut("settings").and_then(|s| s.get_mut(levels)).and_then(Value::as_object_mut) {
                all.remove(id);
            }
        }
        if let Some(all) = saved.get_mut("effects").and_then(Value::as_object_mut) {
            all.remove(id);
        }
        if let Some(all) = saved.get_mut("plans").and_then(Value::as_object_mut) {
            all.remove(id);
        }
        self.store.set(PART, saved)?;
        self.saved_plans.remove(id);
        self.settings = settings;
        self.map.retain(|e| e["id"] != id);
        self.revision += 1;
        self.changed = true;
        if let Some(at) = self.lights.iter().position(|l| l.family.id == id) {
            let light = self.lights.remove(at);
            for runner in [light.runner, light.leaving, light.chosen.runner].into_iter().flatten() {
                runner.stop();
                self.gone.push((id.to_owned(), runner));
            }
        }
        let path = self.folder.join("keys.bin");
        let mut keys = keys::load(&path)?;
        if keys.remove(id).is_some() {
            keys::save(&path, &keys)?;
        }
        Ok(json!({"accepted": true}))
    }

    /// What a page shows of the lights beyond the light map. `effects`: AMB-63, also what each can show by itself, where it was open once.
    pub(super) fn lights_json(&self, engine: &Engine, effects: bool) -> Vec<Value> {
        let network = self.saved_network();
        let one = |light: &Held| {
            let id = &light.family.id;
            let follows = crate::map::find(&self.map, id).map(|e| e["enabled"] != false);
            let own = network.iter().find(|n| n["id"] == **id);
            let online = light.is_online();
            let leds = light.open_leds().unwrap_or_else(|| crate::map::find(&self.map, id).map_or(0, crate::map::count));
            json!({
                "id": id,
                "identity": light.identity(),
                "vendor": light.family.usb.map(|u| u.0),
                "kind": light.family.usb.map_or("network", |u| u.1),
                "shared": light.family.shared,
                "effects": light.family.effects,
                "kinds": light.effects.as_ref().filter(|_| effects).map(|all| all.iter().map(Effect::json).collect::<Vec<_>>()),
                "effect": light.chosen.json(),
                "held": light.is_held(follows),
                "online": online,
                "dark": engine.is_dark_for(id),
                "leds": leds,
                "info": light.info.json(),
                "about": match (light.family.usb, own.and_then(|n| n["kind"].as_str())) {
                    (Some((crate::devices::logitech::VENDOR, _)), _) => "Logitech HID++ 2.0",
                    (Some((crate::devices::corsair::VENDOR, _)), _) => "Corsair RGB peripheral",
                    (Some(_), _) if light.family.shared => "The laptop's own light controller",
                    (Some(_), _) => "Keyboard with a direct light mode in its firmware",
                    (None, Some("govee")) => "Govee light by its LAN control",
                    (None, Some("nanoleaf")) => "Nanoleaf light by its network control",
                    _ => "",
                },
                "can_identify": online,
                "error": light.state.fault.clone().or_else(|| light.chosen.fault().filter(|_| follows == Some(false))),
                "network": own.map(|n| json!({"kind": n["kind"], "address": n["address"], "model": n["model"], "sections": n["sections"]})),
            })
        };
        self.lights.iter().map(one).collect()
    }
}

impl Desk {
    fn join(&self, join: Join) -> io::Result<Value> {
        self.hand_in(|reply| Ask { request: Value::Null, join: Some(join), reply })
    }
}

/// For the tests and for a PC without a network.
pub struct Nowhere;

impl Network for Nowhere {
    fn govee(&self, _: Option<Ipv4Addr>) -> io::Result<Vec<Found>> {
        Ok(Vec::new())
    }
    fn strips(&self, _: Option<IpAddr>) -> io::Result<Vec<Strip>> {
        Ok(Vec::new())
    }
    fn pair(&self, _: IpAddr) -> io::Result<Key> {
        Err(io::ErrorKind::TimedOut.into())
    }
    fn model(&self, _: IpAddr, _: &Key) -> io::Result<String> {
        Err(io::ErrorKind::TimedOut.into())
    }
    fn family(&self, _: &Value, _: &Keys) -> io::Result<Family> {
        Err(refused("a network light is of a kind that is not known"))
    }
}

pub(crate) type Shared = Arc<dyn Network>;
