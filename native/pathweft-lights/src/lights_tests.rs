use super::*;
use crate::{
    devices::fake::Fake,
    net::tests::{ok, serve, DONE},
};
use serde_json::json;
use std::{
    collections::BTreeMap,
    net::UdpSocket,
    sync::{atomic::AtomicUsize, atomic::Ordering, Mutex},
};

/// Paths and what is behind them; `None` cannot be opened.
#[derive(Default)]
struct Desk {
    plugged: Mutex<BTreeMap<&'static str, Option<Fake>>>,
    opened: AtomicUsize,
}

impl Bus for Desk {
    fn find(&self, _: &Want) -> io::Result<Vec<String>> {
        Ok(self.plugged.lock().unwrap().keys().map(|p| p.to_string()).collect())
    }
    fn open(&self, path: &str) -> io::Result<Box<dyn Hid>> {
        self.opened.fetch_add(1, Ordering::Relaxed);
        match self.plugged.lock().unwrap().get(path) {
            Some(Some(hid)) => Ok(Box::new(hid.clone())),
            _ => Err(io::ErrorKind::PermissionDenied.into()),
        }
    }
}

fn desk(plugged: &[(&'static str, Option<Fake>)]) -> Arc<Desk> {
    let desk = Desk::default();
    desk.plugged.lock().unwrap().extend(plugged.iter().cloned());
    Arc::new(desk)
}

fn keyboard() -> Fake {
    let fake = Fake::default();
    let mut answer = vec![0u8; 64];
    answer[0x14] = 0xC0;
    answer[0x17] = 1;
    fake.0.lock().unwrap().reads.push_back(answer);
    fake
}

#[test]
fn a_keyboard_is_opened_when_it_answers() {
    let bus = desk(&[]);
    let mut open = corsair(bus.clone());
    assert!(open().unwrap().is_none(), "nothing plugged in");
    let silent = Fake::default();
    silent.0.lock().unwrap().feature_reads.push_back(vec![0; 65]);
    bus.plugged.lock().unwrap().insert("a", Some(silent));
    assert!(open().unwrap().is_none(), "plugged in and silent");
    bus.plugged.lock().unwrap().insert("a", Some(keyboard()));
    assert_eq!(open().unwrap().unwrap().led_count(), corsair::LEDS);
}

#[test]
fn a_device_that_cannot_be_opened_is_a_fault() {
    assert_eq!(corsair(desk(&[("a", None)]))().err().unwrap().kind(), io::ErrorKind::PermissionDenied);
}

#[test]
fn a_change_among_its_own_kind_opens_a_light_again() {
    let bus = desk(&[("a", Some(keyboard()))]);
    let mut light = corsair(bus.clone())().unwrap().unwrap();
    light.devices_changed().unwrap();
    bus.plugged.lock().unwrap().insert("b", None);
    assert!(light.devices_changed().is_err());
}

fn numbered(numbers: &'static [u8], make: fn(Box<dyn Hid>, u8) -> Made) -> (Made, usize) {
    let bus = desk(&[("a", Some(Fake::default())), ("b", Some(Fake::default()))]);
    let made = usb(bus.clone(), LOGITECH, numbers, make)();
    (made, bus.opened.load(Ordering::Relaxed))
}

#[test]
fn all_numbers_of_all_receivers_are_tried() {
    let none = |_: Box<dyn Hid>, _: u8| -> Made { Ok(None) };
    let (made, opened) = numbered(&[0xFF, 1, 2], none);
    assert!(made.unwrap().is_none());
    assert_eq!(opened, 6);

    // others that answered do not hide one that may still wake up
    let mixed = |_: Box<dyn Hid>, n: u8| -> Made { if n == 1 { Ok(None) } else { Err(io::ErrorKind::Unsupported.into()) } };
    assert!(numbered(&[0xFF, 1, 2], mixed).0.unwrap().is_none());

    let never = |_: Box<dyn Hid>, _: u8| -> Made { Err(io::ErrorKind::Unsupported.into()) };
    assert_eq!(numbered(&[0xFF, 1], never).0.err().unwrap().kind(), io::ErrorKind::Unsupported);
}

const OLD: Ipv4Addr = Ipv4Addr::new(127, 0, 0, 2);
const NEW: Ipv4Addr = Ipv4Addr::new(127, 0, 0, 3);

fn place(id: Option<&str>) -> Place {
    Place { address: OLD.into(), id: id.map(str::to_owned) }
}

fn lamp(address: Ipv4Addr, id: &str, model: &str) -> Found {
    Found { address: address.into(), id: id.into(), model: model.into() }
}

/// Whether a light was opened, or the kind of the error.
fn look(id: Option<&str>, model: Option<&str>, found: Vec<Found>) -> Result<bool, io::ErrorKind> {
    let mut open = govee(place(id), model.map(str::to_owned), Box::new(move |_| found.clone()));
    open().map(|l| l.is_some()).map_err(|e| e.kind())
}

#[test]
fn a_lamp_is_found_by_its_id_by_its_address_or_taken_as_the_settings_know_it() {
    assert_eq!(look(Some("x"), None, vec![lamp(NEW, "x", "H6609")]), Ok(true));
    assert_eq!(look(None, None, vec![lamp(OLD, "y", "H6609")]), Ok(true));
    assert_eq!(look(Some("x"), Some("H8048"), vec![]), Ok(true));
    assert_eq!(look(None, None, vec![]), Ok(false));
    assert_eq!(look(Some("x"), Some("H8048"), vec![lamp(OLD, "y", "H6609")]), Ok(false), "another lamp has the address now");
    assert_eq!(look(None, Some("H0000"), vec![]), Err(io::ErrorKind::Unsupported));
}

#[test]
fn a_lamp_without_an_address_is_found_by_its_model_when_it_is_the_only_one() {
    let nowhere = |found: Vec<Found>| {
        let mut open = govee(Place { address: Ipv4Addr::UNSPECIFIED.into(), id: None }, Some("H8048".into()), Box::new(move |_| found.clone()));
        open().map(|l| l.is_some()).map_err(|e| e.kind())
    };
    assert_eq!(nowhere(vec![lamp(OLD, "x", "H6609"), lamp(NEW, "y", "H8048")]), Ok(true));
    assert_eq!(nowhere(vec![lamp(OLD, "x", "H6609")]), Ok(false));
    assert_eq!(nowhere(vec![lamp(OLD, "x", "H8048"), lamp(NEW, "y", "H8048")]), Ok(false));
    let family = |of: serde_json::Value| network_family(&of, &Keys::new()).is_ok();
    assert!(family(serde_json::json!({"id": "a", "kind": "govee", "model": "H8048"})));
    assert!(!family(serde_json::json!({"id": "a", "kind": "govee"})));
}

#[test]
fn a_strip_is_opened_streams_and_gets_its_effect_back_also_after_a_lost_connection() {
    let (at, heard) = serve(vec![
        ok(&json!({ "model": nanoleaf::MAGRGB })),
        ok(&json!("Forest")),
        DONE.into(),
        // the connection was lost; the light is still under our control
        ok(&json!({ "model": nanoleaf::MAGRGB })),
        ok(&json!("*ExtControl*")),
        DONE.into(),
        DONE.into(),
    ]);
    let colours = UdpSocket::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    colours.set_read_timeout(Some(Duration::from_secs(5))).unwrap();
    let ports = (at.port(), colours.local_addr().unwrap().port());
    let here = Place { address: Ipv4Addr::LOCALHOST.into(), id: None };
    let mut open = nanoleaf(here, Key::new("key1").unwrap(), 2, ports, Box::new(|_| None));
    let mut light = open().unwrap().unwrap();
    light.start().unwrap();
    light.show(&[Rgb(1, 2, 3), Rgb(4, 5, 6)]).unwrap();
    let mut data = [0u8; 64];
    assert_eq!(colours.recv(&mut data).unwrap(), 18);
    drop(light);
    let mut light = open().unwrap().unwrap();
    light.start().unwrap();
    light.release().unwrap();
    assert!(heard.join().unwrap().last().unwrap().ends_with(r#"{"select":"Forest"}"#));
}

#[test]
fn a_strip_that_moved_is_found_by_its_id_and_one_that_is_off_is_absent() {
    let (at, heard) = serve(vec![ok(&json!({ "model": nanoleaf::MAGRGB }))]);
    let key = Key::new("key1").unwrap();
    let find = |id: &str| (id == "x").then(|| Ipv4Addr::LOCALHOST.into());
    let mut open = nanoleaf(place(Some("x")), key.clone(), 2, (at.port(), 9), Box::new(find));
    assert!(open().unwrap().is_some());
    heard.join().unwrap();
    let mut open = nanoleaf(place(None), key, 2, (at.port(), 9), Box::new(|_| None));
    assert!(open().unwrap().is_none());
}

#[test]
fn only_plugged_in_lights_that_will_be_written_to_are_listed() {
    let scratch = crate::store::Scratch::new("lights-present");
    let families = |bus: Arc<Desk>| usb_families(&(bus as Arc<dyn Bus>));
    assert_eq!(present(&families(desk(&[])), &scratch.0), (false, String::new()));
    let plugged = desk(&[("a", None)]);
    let all = present(&families(plugged.clone()), &scratch.0);
    assert!(all.0 && all.1.lines().count() == 4 && all.1.starts_with(&format!("{} keyboard\n", corsair::VENDOR)), "{all:?}");
    let map = json!({"layout": [{"id": "corsair", "enabled": false}, {"id": "logitech", "enabled": true}]});
    scratch.store().set("lights", map).unwrap();
    let some = present(&families(plugged.clone()), &scratch.0);
    assert!(some.0 && some.1.lines().count() == 3 && !some.1.contains(&corsair::VENDOR.to_string()), "{some:?}");
    // left alone, but with an effect of its own; the shared keyboard counts only when it follows
    let one = |id: &str| json!({"choice": {"id": id}, "hold": false, "v": 2});
    let map = json!({"layout": [{"id": "corsair", "enabled": false}, {"id": "qmk", "enabled": false}, {"id": "lenovo", "enabled": false}],
        "effects": {"corsair": one("wave"), "qmk": one("stored"), "lenovo": one("wave")}});
    scratch.store().set("lights", map).unwrap();
    let own = present(&families(plugged.clone()), &scratch.0);
    assert_eq!(own.1, format!("{} keyboard\n{} mouse\n", corsair::VENDOR, logitech::VENDOR));
    assert_eq!(plugged.opened.load(Ordering::Relaxed), 0, "none is opened");
}
