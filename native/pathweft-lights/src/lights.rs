//! AMB-19, AMB-20: how each family of lights is found and handed to its driver.
use crate::{
    config::refused,
    control::has_own_effect,
    devices::{
        corsair::{self, K95},
        effect::{Choice, Effect, LEDS, STORED},
        govee::{self, Found, Govee},
        logitech::{self, Mouse},
        nanoleaf::{self, Nanoleaf, Own},
        plan::Plan,
        qmk_signal::{self, QmkSignal},
        spectrum::{self, Spectrum},
        Hid, Info, Light, Rgb,
    },
    keys::{Key, Keys},
    net,
    runner::{Opener, Times},
    store::Store,
    usb::{Bus, Want},
};
use serde_json::Value;
use std::{
    io,
    net::{IpAddr, Ipv4Addr},
    path::Path,
    sync::Arc,
    time::Duration,
};

const CORSAIR: Want = Want {
    vendor: corsair::VENDOR,
    product: Some(corsair::K95_PLATINUM),
    interface: Some(corsair::INTERFACE),
    usage_page: corsair::USAGE_PAGE,
    usage: None,
};
const QMK: Want = Want {
    vendor: qmk_signal::VENDOR,
    product: Some(qmk_signal::Q6_HE_ISO),
    interface: Some(qmk_signal::INTERFACE),
    usage_page: qmk_signal::USAGE_PAGE,
    usage: None,
};
const SPECTRUM: Want = Want {
    vendor: spectrum::VENDOR,
    product: Some(spectrum::GENERATION_8),
    interface: None,
    usage_page: spectrum::USAGE_PAGE,
    usage: Some(spectrum::USAGE),
};
/// Mice on a cable and all receivers.
const LOGITECH: Want =
    Want { vendor: logitech::VENDOR, product: None, interface: None, usage_page: logitech::USAGE_PAGE, usage: Some(logitech::USAGE) };

type Made = io::Result<Option<Box<dyn Light>>>;

fn boxed<L: Light + 'static>(light: io::Result<Option<L>>) -> Made {
    Ok(light?.map(|l| Box::new(l) as Box<dyn Light>))
}

pub fn corsair(bus: Arc<dyn Bus>) -> Opener {
    usb(bus, CORSAIR, &[0], |hid, _| boxed(K95::open(hid)))
}

pub fn qmk_signal(bus: Arc<dyn Bus>) -> Opener {
    usb(bus, QMK, &[0], |hid, _| boxed(QmkSignal::open(hid)))
}

pub fn spectrum(bus: Arc<dyn Bus>) -> Opener {
    usb(bus, SPECTRUM, &[0], |hid, _| boxed(Spectrum::open(hid)))
}

/// The cable first: a mouse that has both answers there.
pub fn logitech(bus: Arc<dyn Bus>) -> Opener {
    usb(bus, LOGITECH, &[logitech::WIRED, 1, 2, 3, 4, 5, 6], |hid, number| boxed(Mouse::open(hid, number)))
}

/// A sleeping mouse behind a receiver makes no device come or go when it wakes, so it is asked more often.
pub fn logitech_times() -> Times {
    Times { again: [5, 15, 30].map(Duration::from_secs).to_vec(), ..Times::default() }
}

/// The first collection and number behind which the driver finds its light.
fn usb(bus: Arc<dyn Bus>, want: Want, numbers: &'static [u8], make: fn(Box<dyn Hid>, u8) -> Made) -> Opener {
    Box::new(move || {
        let paths = bus.find(&want)?;
        let (mut silent, mut other) = (paths.is_empty(), None);
        for &number in numbers {
            for path in &paths {
                match bus.open(path).and_then(|hid| make(hid, number)) {
                    Ok(Some(light)) => {
                        return Ok(Some(Box::new(Plugged { light, bus: bus.clone(), want, paths: paths.clone() })));
                    }
                    Ok(None) => silent = true,
                    Err(e) if e.kind() == io::ErrorKind::Unsupported => other = other.or(Some(e)),
                    Err(e) => return Err(e),
                }
            }
        }
        match other {
            Some(e) if !silent => Err(e),
            _ => Ok(None),
        }
    })
}

/// A USB light that notices when its own kind came or went, for example a mouse that got its cable.
struct Plugged {
    light: Box<dyn Light>,
    bus: Arc<dyn Bus>,
    want: Want,
    paths: Vec<String>,
}

impl Light for Plugged {
    fn led_count(&self) -> usize {
        self.light.led_count()
    }
    fn plan(&self) -> Plan {
        self.light.plan()
    }
    fn info(&self) -> Info {
        self.light.info()
    }
    fn start(&mut self) -> io::Result<()> {
        self.light.start()
    }
    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        self.light.show(colours)
    }
    fn keep_alive(&mut self, colours: &[Rgb]) -> io::Result<()> {
        self.light.keep_alive(colours)
    }
    fn keep_alive_always(&self) -> bool {
        self.light.keep_alive_always()
    }
    fn listen(&mut self) -> io::Result<()> {
        self.light.listen()
    }
    fn devices_changed(&mut self) -> io::Result<()> {
        if self.bus.find(&self.want)? == self.paths {
            return Ok(());
        }
        Err(io::Error::new(io::ErrorKind::NotConnected, "it was plugged in or out"))
    }
    fn release(&mut self) -> io::Result<()> {
        self.light.release()
    }
    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        self.light.effects()
    }
    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        self.light.play(choice)
    }
    fn holds(&self) -> bool {
        self.light.holds()
    }
}

/// Where the settings say a network light is; nowhere (0.0.0.0) for a lamp that was taken over without an answer from it. The id finds it again when the router gives it another address.
#[derive(Clone, Debug)]
pub struct Place {
    pub address: IpAddr,
    pub id: Option<String>,
}

pub type FindGovee = Box<dyn FnMut(&Place) -> Vec<Found> + Send>;

pub fn find_govee() -> FindGovee {
    Box::new(|place| {
        let near: Vec<Ipv4Addr> = match place.address {
            IpAddr::V4(address) if !address.is_unspecified() => vec![address],
            _ => Vec::new(),
        };
        // the port may be taken by another program; the light is then used as the settings know it
        net::find_govee(&near, |found| is_at(found, place)).unwrap_or_default()
    })
}

fn is_at(found: &Found, place: &Place) -> bool {
    match &place.id {
        Some(id) => found.id == *id,
        None => found.address == place.address,
    }
}

/// `model`: from the settings, for a light that does not answer when it is looked for. `None` without an answer: not there.
pub fn govee(mut place: Place, model: Option<String>, mut find: FindGovee) -> Opener {
    Box::new(move || {
        let all = find(&place);
        let mut model = model.clone();
        if place.address.is_unspecified() {
            // known by its model alone, as long as there is one such lamp
            let mut same = all.iter().filter(|f| Some(&f.model) == model.as_ref());
            let (Some(found), None) = (same.next(), same.next()) else { return Ok(None) };
            (place.address, place.id) = (found.address, Some(found.id.clone()).filter(|id| !id.is_empty()));
        }
        if let Some(found) = all.iter().find(|f| is_at(f, &place)) {
            place.address = found.address;
            model = Some(found.model.clone());
        } else if all.iter().any(|f| f.address == place.address) {
            return Ok(None); // another light has its address now
        }
        let Some(model) = model else { return Ok(None) };
        let port = net::datagrams((place.address, govee::CONTROL_PORT).into())?;
        match Govee::open(Box::new(port), &model) {
            Some(light) => {
                let light = match place.id.clone() {
                    Some(serial) => light.with_serial(serial),
                    None => light,
                };
                Ok(Some(Box::new(light)))
            }
            None => Err(io::Error::new(io::ErrorKind::Unsupported, "a model whose light order is not known")),
        }
    })
}

pub type FindStrip = Box<dyn FnMut(&str) -> Option<IpAddr> + Send>;

pub fn find_strip() -> FindStrip {
    Box::new(|id| net::find_strips(|s| s.id == id).ok()?.into_iter().find(|s| s.id == id).map(|s| s.address))
}

/// The ports of a Nanoleaf light: requests, colours.
pub const STRIP_PORTS: (u16, u16) = (nanoleaf::API_PORT, nanoleaf::STREAM_PORT);

pub fn nanoleaf(mut place: Place, key: Key, sections: usize, ports: (u16, u16), mut find: FindStrip) -> Opener {
    let own = Own::default();
    let open = move |address: IpAddr| -> Made {
        let api = net::Http::new((address, ports.0).into(), key.clone());
        let port = net::datagrams((address, ports.1).into())?;
        match Nanoleaf::open(Box::new(api), Box::new(port), sections, own.clone())? {
            Some(light) => Ok(Some(Box::new(light))),
            None => Err(io::Error::new(io::ErrorKind::Unsupported, "another model or an impossible number of sections")),
        }
    };
    Box::new(move || {
        let mut made = open(place.address);
        if made.is_err() {
            if let Some(new) = place.id.as_deref().and_then(&mut find).filter(|a| *a != place.address) {
                place.address = new;
                made = open(new);
            }
        }
        match made {
            // switched off at the wall
            Err(e) if is_absent(&e) => Ok(None),
            other => other,
        }
    })
}

fn is_absent(e: &io::Error) -> bool {
    use io::ErrorKind::*;
    matches!(e.kind(), TimedOut | WouldBlock | ConnectionRefused | ConnectionReset | ConnectionAborted | HostUnreachable | NetworkUnreachable)
}

/// A light the engine may have: how it is opened, and what is to be known of it before.
pub struct Family {
    pub id: String,
    /// See `engine::Light`.
    pub streams: bool,
    pub times: Times,
    pub open: Box<dyn Fn() -> Opener + Send>,
    /// The maker's number and the kind of a USB light, for Pathweft to know it again among Windows' own lights.
    pub usb: Option<(u16, &'static str)>,
    /// It has effects of its own that can be chosen here.
    pub effects: bool,
    /// It shows them only as long as we hold it.
    pub holds: bool,
    /// Pathweft's hardware service drives it too, and has to let go first.
    pub shared: bool,
    /// Whether it is there, without opening it. `None`: that cannot be told.
    pub there: Box<dyn Fn() -> Option<bool> + Send>,
}

impl Family {
    /// Whether the light shows this only as long as we hold it. Everything else goes into its memory.
    pub fn is_held(&self, choice: &Choice) -> bool {
        choice.id == LEDS || self.holds && choice.id != STORED
    }
}

/// One light of each kind that is connected by USB. The ids are what the light map and the levels know them by.
pub fn usb_families(bus: &Arc<dyn Bus>) -> Vec<Family> {
    let family = |id: &str, want: Want, kind: &'static str, effects: bool, times: Times, opener: fn(Arc<dyn Bus>) -> Opener| {
        let (one, two) = (bus.clone(), bus.clone());
        Family {
            id: id.to_owned(),
            streams: false,
            times,
            open: Box::new(move || opener(one.clone())),
            usb: Some((want.vendor, kind)),
            effects,
            holds: want.vendor == logitech::VENDOR,
            shared: want.vendor == spectrum::VENDOR,
            there: Box::new(move || two.find(&want).ok().map(|found| !found.is_empty())),
        }
    };
    vec![
        family("corsair", CORSAIR, "keyboard", true, Times::default(), corsair),
        family("qmk", QMK, "keyboard", true, Times::default(), qmk_signal),
        family("lenovo", SPECTRUM, "keyboard", false, Times::default(), spectrum),
        family("logitech", LOGITECH, "mouse", true, logitech_times(), logitech),
    ]
}

/// Whether any of them is plugged in, and a line with the maker and the kind of each such light that the engine will write to: the
/// light map lets it follow the screen, or it has an effect of its own. A light that is new to the map follows the screen.
pub fn present(families: &[Family], folder: &Path) -> (bool, String) {
    let lights = Store::open(folder.join("lights.json")).ok().and_then(|s| s.get("lights").cloned()).unwrap_or_default();
    let left_alone = |id: &str| lights["layout"].as_array().is_some_and(|all| all.iter().any(|l| l["id"] == id && l["enabled"] == false));
    let has_effect = |f: &Family| !f.shared && has_own_effect(&lights["effects"][&f.id], f);
    let there: Vec<&Family> = families.iter().filter(|f| (f.there)() == Some(true)).collect();
    let line = |f: &&Family| f.usb.filter(|_| !left_alone(&f.id) || has_effect(f)).map(|(vendor, kind)| format!("{vendor} {kind}\n"));
    (!there.is_empty(), there.iter().filter_map(line).collect())
}

/// A network light as the settings have it: `{"id", "kind": "govee", "address", "device", "model"}` or
/// (no address: a lamp that is known by its model alone) or `{"id", "kind": "nanoleaf", "address", "device", "sections"}`; its key is among the protected ones by the same id.
pub fn network_family(of: &Value, keys: &Keys) -> io::Result<Family> {
    let text = |key: &str| of[key].as_str().filter(|t| !t.is_empty()).map(str::to_owned);
    let id = text("id").ok_or_else(|| refused("a network light has no id"))?;
    let kind = text("kind").unwrap_or_default();
    let address = match text("address") {
        None if kind == "govee" && text("model").is_some() => Some(IpAddr::V4(Ipv4Addr::UNSPECIFIED)),
        given => given.and_then(|a| a.parse().ok()),
    };
    let address = address.ok_or_else(|| refused("a network light has no address"))?;
    let place = Place { address, id: text("device") };
    let open: Box<dyn Fn() -> Opener + Send> = match kind.as_str() {
        "govee" => {
            let model = text("model");
            Box::new(move || govee(place.clone(), model.clone(), find_govee()))
        }
        "nanoleaf" => {
            let key = keys.get(&id).cloned().ok_or_else(|| refused("a network light has to be paired again"))?;
            let sections = of["sections"].as_u64().and_then(|n| usize::try_from(n).ok()).unwrap_or(0);
            Box::new(move || nanoleaf(place.clone(), key.clone(), sections, STRIP_PORTS, find_strip()))
        }
        _ => return Err(refused("a network light is of a kind that is not known")),
    };
    Ok(Family { id, streams: kind == "govee", times: Times::default(), open, usb: None, effects: true, holds: false, shared: false, there: Box::new(|| None) })
}

#[cfg(test)]
#[path = "lights_tests.rs"]
mod tests;
