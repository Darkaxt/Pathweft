//! AMB-23: network lights are looked for, added and removed. The pairing key goes from the light into the protected file and
//! never into an answer, the log or the settings.
use super::{Answer, Ask, Desk, Held, House, PART};
use crate::{
    config::refused,
    devices::{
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

fn find(network: &dyn Network, known: &[Value]) -> io::Result<Value> {
    let (govee, strips) = std::thread::scope(|s| {
        let other = s.spawn(|| network.strips(None));
        (network.govee(None), other.join().unwrap_or_else(|_| Err(io::ErrorKind::Other.into())))
    });
    let entry = |kind: &str, address: IpAddr, device: &str, model: &str, usable: bool| {
        let address = address.to_string();
        json!({
            "kind": kind, "address": address, "device": device, "model": model, "usable": usable,
            "added": known.iter().any(|k| same(k, kind, &address, device, model)),
        })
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
            Ok(Join { light: json!({"kind": kind, "address": address.to_string(), "device": found.id, "model": found.model}), key: None })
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
            Ok(Join { light, key: Some(key) })
        }
        _ => Err(refused("a network light of this kind is not known")),
    }
}

impl House {
    pub(super) fn saved_network(&self) -> Vec<Value> {
        self.store.get(PART).and_then(|l| l["network"].as_array()).cloned().unwrap_or_default()
    }

    /// `find`, `add` (kind, address, sections) and `remove` (device; `id` is the number of the request). The first two wait for the network on the asker's thread.
    pub(super) fn network(&mut self, request: &Value) -> io::Result<Answer> {
        let (network, known) = (self.network.clone(), self.saved_network());
        match request["action"].as_str().unwrap_or_default() {
            "find" => Ok(Answer::Work(Box::new(move || find(network.as_ref(), &known)))),
            "add" => {
                let kind = request["kind"].as_str().unwrap_or_default().to_owned();
                let address: IpAddr =
                    request["address"].as_str().and_then(|a| a.trim().parse().ok()).ok_or_else(|| refused("an address is four numbers, as 192.168.1.20"))?;
                let sections = request["sections"].as_u64();
                if known.iter().any(|k| same(k, &kind, &address.to_string(), "", "")) {
                    return Err(refused("this light is there already"));
                }
                let desk: Desk = self.desk.clone();
                Ok(Answer::Work(Box::new(move || desk.join(meet(network.as_ref(), &kind, address, sections)?))))
            }
            "remove" => {
                let id = request["device"].as_str().filter(|id| known.iter().any(|k| k["id"] == **id)).ok_or_else(|| refused("this light is not known"))?;
                self.leave(id).map(Answer::Ready)
            }
            _ => Err(refused("this command is not known")),
        }
    }

    pub(super) fn join(&mut self, Join { mut light, key }: Join) -> io::Result<Value> {
        let (mut all, text) = (self.saved_network(), |of: &Value, key: &str| of[key].as_str().unwrap_or_default().to_owned());
        let kind = text(&light, "kind");
        if all.iter().any(|k| same(k, &kind, &text(&light, "address"), &text(&light, "device"), &text(&light, "model"))) {
            return Err(refused("this light is there already"));
        }
        if all.len() >= MOST {
            return Err(refused("there is no room for another network light"));
        }
        let taken = |id: &str| self.lights.iter().any(|l| l.family.id == id) || self.gone.iter().any(|(gone, _)| gone == id);
        let id = (1..).map(|n| format!("{kind}-{n}")).find(|id| !taken(id)).unwrap_or_default();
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
        all.push(light);
        if let Err(e) = self.store_network(all) {
            if keys.remove(&id).is_some() {
                let _ = keys::save(&path, &keys);
            }
            return Err(e);
        }
        self.lights.push(Held::new(family, None));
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

    /// What a page shows of the lights beyond the light map.
    pub(super) fn lights_json(&self, engine: &Engine) -> Vec<Value> {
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
