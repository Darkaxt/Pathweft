//! AMB-19: our drivers send byte for byte what the present program's own drivers send. `reference.txt` was recorded from
//! Darkaxt/OpenRGB at 3b7f97cd449: its controllers, built with a USB and network layer that writes down what it is given.
//! A line is the kind (W report, F feature report, U datagram, H request), the length, and the bytes without the zeros at the end.
//! The mouse is not in it: its controller answers to time and to the mouse, so its own tests stand for it.
use super::{fake::Fake, *};
use serde_json::{json, Value};
use std::sync::{Arc, Mutex};

fn recorded(light: &str, kind: &str) -> Vec<Vec<u8>> {
    let part = include_str!("reference.txt").split("= ").find(|p| p.lines().next() == Some(light)).expect("no such recording");
    let of_kind = part.lines().skip(1).filter_map(|l| l.strip_prefix(kind)?.strip_prefix(' ')?.split_once(' '));
    of_kind
        .map(|(length, hex)| {
            let mut data: Vec<u8> = (0..hex.len()).step_by(2).map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap()).collect();
            data.resize(length.parse().unwrap(), 0);
            data
        })
        .collect()
}

fn colours(count: usize) -> Vec<Rgb> {
    (0..count).map(|i| Rgb((i * 7 + 1) as u8, (i * 13 + 2) as u8, (i * 29 + 3) as u8)).collect()
}

fn same(sent: &[Vec<u8>], recorded: &[Vec<u8>]) {
    assert!(!recorded.is_empty());
    for (i, (ours, theirs)) in sent.iter().zip(recorded).enumerate() {
        assert_eq!(ours, theirs, "message {i}");
    }
    assert_eq!(sent.len(), recorded.len());
}

/// Takes the light over, shows a picture and lets it go.
fn drive(light: &mut dyn Light, keep_alive: bool) {
    let colours = colours(light.led_count());
    light.start().unwrap();
    light.show(&colours).unwrap();
    if keep_alive {
        light.keep_alive(&colours).unwrap();
    }
    light.release().unwrap();
}

#[test]
fn corsair() {
    for (name, layout, by_feature) in [("corsair iso", 1, false), ("corsair ansi", 0, true)] {
        let fake = Fake::default();
        let at = usize::from(by_feature);
        let mut answer = vec![0; 65];
        (answer[0x14 + at], answer[0x17 + at]) = (0xC0, layout);
        {
            let mut log = fake.0.lock().unwrap();
            if by_feature { log.feature_reads.push_back(answer) } else { log.reads.push_back(answer) }
        }
        drive(&mut corsair::K95::open(Box::new(fake.clone())).unwrap().unwrap(), true);
        same(&fake.drain(), &recorded(name, "W"));
        if by_feature {
            same(&fake.0.lock().unwrap().features, &recorded(name, "F"));
        }
    }
}

#[test]
fn qmk() {
    let fake = Fake::default();
    let reply = |start: &[u8]| [start, &vec![0; 32 - start.len()]].concat();
    fake.0.lock().unwrap().reads = [vec![], reply(&[0x22, 1, 0, 6]), vec![], reply(&[0x27, 109])].into();
    drive(&mut qmk_signal::QmkSignal::open(Box::new(fake.clone())).unwrap().unwrap(), false);
    same(&fake.drain(), &recorded("qmk", "W"));
}

#[test]
fn spectrum() {
    let fake = spectrum::tests::keyboard();
    fake.0.lock().unwrap().feature_reads.extend([vec![7, 0xCA, 0, 0, 4], vec![7, 0xCA, 0, 0, 5]]);
    drive(&mut spectrum::Spectrum::open(Box::new(fake.clone())).unwrap().unwrap(), false);
    same(&fake.0.lock().unwrap().features, &recorded("spectrum", "F"));
}

#[test]
fn govee() {
    for model in ["H6609", "H8048"] {
        let fake = Fake::default();
        drive(&mut govee::Govee::open(Box::new(fake.clone()), model).unwrap(), false);
        let sent = [vec![govee::scan()], fake.drain()].concat();
        same(&sent, &recorded(model, "U"));
    }
}

#[derive(Clone, Default)]
struct Requests(Arc<Mutex<Vec<Vec<u8>>>>);

impl nanoleaf::Api for Requests {
    fn get(&mut self, path: &str) -> io::Result<Value> {
        Ok(if path.is_empty() { json!({ "model": nanoleaf::MAGRGB }) } else { json!("Forest") })
    }
    fn put(&mut self, path: &str, body: &Value) -> io::Result<()> {
        self.0.lock().unwrap().push(format!("PUT /api/v1/key1{path} {body}").into_bytes());
        Ok(())
    }
}

#[test]
fn nanoleaf() {
    let (api, port) = (Requests::default(), Fake::default());
    let light = nanoleaf::Nanoleaf::open(Box::new(api.clone()), Box::new(port.clone()), 12, nanoleaf::Own::default());
    drive(&mut light.unwrap().unwrap(), false);
    same(&api.0.lock().unwrap(), &recorded("nanoleaf", "H"));
    same(&port.drain(), &recorded("nanoleaf", "U"));
}
