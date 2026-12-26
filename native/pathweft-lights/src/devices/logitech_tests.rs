use super::*;
use std::{
    collections::VecDeque,
    sync::{Arc, Mutex},
};

/// A made-up mouse with eight lights that answers as the real protocol does: colours wait until the end of a picture.
#[derive(Default)]
struct Model {
    out: VecDeque<Vec<u8>>,
    requests: Vec<Vec<u8>>,
    waiting: Vec<(u8, Rgb)>,
    shown: BTreeMap<u8, Rgb>,
    flags: u8,
    /// Whether every light had a colour when the mouse handed its lights over.
    whole_at_hand_over: bool,
    busy: usize,
    lose_writes: usize,
    silent: bool,
    gone: bool,
    cards: bool,
}

#[derive(Clone)]
struct Fake(Arc<Mutex<Model>>);

const ZONES: [u8; 8] = [1, 2, 3, 4, 5, 6, 7, 8];
const ME: u8 = 1;

impl Model {
    fn say(&mut self, feature: u8, function: u8, data: &[u8]) {
        let mut r = vec![0u8; REPORT];
        r[..4].copy_from_slice(&[LONG, ME, feature, function]);
        r[4..4 + data.len()].copy_from_slice(data);
        self.out.push_back(r);
    }

    fn take(&mut self, r: &[u8]) {
        let (feature, function, d) = (r[2], r[3] & 0xF0, &r[4..20]);
        self.requests.push(r[2..].to_vec());
        if self.silent {
            return;
        }
        let echo: Vec<u8> = d.to_vec();
        match (feature, function) {
            (0, 0) => {
                let page = u16::from_be_bytes([d[0], d[1]]);
                let at = [EFFECTS, PER_LIGHT, ONBOARD, WIRELESS].iter().position(|p| *p == page).map_or(0, |i| i as u8 + 10);
                self.say(0, US, &[at, 0, 2]);
            }
            (10, 0) if d[..2] == [0xFF, 0xFF] => self.say(10, US, &[0xFF, 0xFF, 2]),
            (10, 0) if d[0] == 0xFF => {
                if self.cards {
                    self.say(10, US, &[0xFF, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0x20, 0x64]);
                } else {
                    self.say(ERROR, 10, &[US, 2]);
                }
            }
            (10, 0) if d[1] == 0xFF => self.say(10, US, &[d[0], 0xFF, 0, 1, 4]),
            // its two parts number their effects differently
            (10, 0) => self.say(10, US, &[d[0], d[1], 0, [[0, 1, 0x0A, 0x16], [0, 0x0A, 1, 7]][usize::from(d[0])][usize::from(d[1])]]),
            (10, POWER_TIMES) if d[0] == 0 => self.say(10, function | US, &[0, 0, 0, 0, 60, 0, 60]),
            (10, CONTROL) => {
                if d[2] == 5 && self.flags == 6 {
                    self.whole_at_hand_over = self.shown.len() == ZONES.len();
                }
                self.flags = d[2];
                self.say(10, function | US, &echo);
            }
            (11, 0) => {
                let mut map = [0u8; 16];
                if d[1] == 0 {
                    map[2] = 0xFF; // zone 0 is reported and not used
                    map[3] = 1;
                }
                self.say(11, US, &map);
            }
            (11, FRAME_END) => {
                if self.busy > 0 {
                    self.busy -= 1;
                    self.say(ERROR, 11, &[FRAME_END | US, BUSY]);
                } else {
                    self.shown.extend(std::mem::take(&mut self.waiting));
                    self.say(11, FRAME_END | US, &[]);
                }
            }
            (11, _) => {
                if self.lose_writes > 0 {
                    self.lose_writes -= 1;
                    return;
                }
                let mut said = Vec::new();
                match function {
                    SET_EACH => {
                        for c in d.chunks_exact(4).filter(|c| c[0] != 0) {
                            self.waiting.push((c[0], Rgb(c[1], c[2], c[3])));
                            said.push(c[0]);
                        }
                    }
                    SET_RANGE => {
                        for c in d.chunks_exact(5).filter(|c| c[0] != 0) {
                            self.waiting.extend((c[0]..=c[1]).map(|z| (z, Rgb(c[2], c[3], c[4]))));
                            said.push(c[0]);
                        }
                    }
                    _ => {
                        self.waiting.extend(d[3..].iter().filter(|z| **z != 0).map(|z| (*z, Rgb(d[0], d[1], d[2]))));
                        said = echo;
                    }
                }
                self.say(11, function | US, &said);
            }
            _ => self.say(feature, function | US, &echo),
        }
    }
}

impl Hid for Fake {
    fn write(&mut self, r: &[u8]) -> io::Result<()> {
        assert_eq!((r.len(), r[0], r[1]), (REPORT, LONG, ME));
        let mut m = self.0.lock().unwrap();
        if m.gone {
            return Err(io::ErrorKind::NotConnected.into());
        }
        m.take(r);
        Ok(())
    }
    fn read(&mut self, into: &mut [u8], _: Duration) -> io::Result<usize> {
        let mut m = self.0.lock().unwrap();
        if m.gone {
            return Err(io::ErrorKind::NotConnected.into());
        }
        let Some(next) = m.out.pop_front() else { return Ok(0) };
        into[..next.len()].copy_from_slice(&next);
        Ok(next.len())
    }
    fn send_feature(&mut self, _: &[u8]) -> io::Result<()> {
        unreachable!()
    }
    fn get_feature(&mut self, _: &mut [u8]) -> io::Result<usize> {
        unreachable!()
    }
}

fn mouse() -> (Fake, Mouse) {
    let fake = Fake(Arc::new(Mutex::new(Model { cards: true, ..Default::default() })));
    let light = Mouse::open(Box::new(fake.clone()), ME).unwrap().unwrap();
    fake.0.lock().unwrap().requests.clear();
    (fake, light)
}

fn picture(seed: u8) -> Vec<Rgb> {
    ZONES.iter().map(|z| Rgb(z * 10 + seed, seed, 1)).collect()
}

impl Fake {
    fn colours(&self) -> Vec<Rgb> {
        self.0.lock().unwrap().shown.values().copied().collect()
    }
    fn requests(&self) -> Vec<Vec<u8>> {
        std::mem::take(&mut self.0.lock().unwrap().requests)
    }
    fn event(&self, feature: u8, function: u8, data: &[u8]) {
        self.0.lock().unwrap().say(feature, function, data);
    }
}

#[test]
fn a_mouse_that_does_not_answer_is_asked_again_later_and_another_kind_is_not_offered() {
    let silent = Fake(Arc::new(Mutex::new(Model { silent: true, ..Default::default() })));
    assert!(Mouse::open(Box::new(silent), ME).unwrap().is_none());
    let plain = Fake(Arc::new(Mutex::new(Model::default())));
    assert_eq!(Mouse::open(Box::new(plain), ME).err().unwrap().kind(), io::ErrorKind::Unsupported);
}

#[test]
fn it_takes_over_in_the_order_the_mouse_needs() {
    let (fake, mut light) = mouse();
    assert_eq!(light.led_count(), 8);
    light.start().unwrap();
    assert!(fake.requests().is_empty(), "nothing before there are colours");
    light.show(&picture(0)).unwrap();
    let sent = fake.requests();
    let heads: Vec<Vec<u8>> = sent.iter().map(|r| r[..5].to_vec()).collect();
    assert_eq!(heads[0], [10, CONTROL | US, 1, 3, 6]);
    assert_eq!(heads[1], [10, POWER_MODE | US, 1, 1, 0]);
    assert_eq!(sent[2][..9], [10, POWER_TIMES | US, 1, 0, 0, 0, 60, 0, 60]);
    assert_eq!(heads[3], [12, 0x10 | US, 2, 0, 0]);
    assert_eq!(sent[4], [10, SET_EFFECT | US, 0xFF, 2, 0, 0, 0, 0, 0, 0, 0x20, 0x64, 0, 0, 1, 0, 0, 0]);
    assert_eq!(sent[5], [10, SET_EFFECT | US, 0xFF, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0]);
    assert_eq!(sent.last().unwrap()[..5], [10, CONTROL | US, 1, 3, 5]);
    assert!(fake.0.lock().unwrap().whole_at_hand_over);
    assert_eq!(fake.colours(), picture(0));
}

#[test]
fn equal_lights_go_as_a_range_and_lone_ones_four_to_a_message() {
    let mut by = BTreeMap::new();
    by.insert(0x0003_0201, vec![5, 1, 2, 3, 8]);
    by.insert(7, vec![9]);
    let p = Mouse::packets(by);
    let seen: Vec<(u8, &[u8])> = p.iter().map(|p| (p.function, &p.payload[..6])).collect();
    assert_eq!(seen, [(SET_RANGE, &[1, 3, 1, 2, 3, 0][..]), (SET_ONE_COLOUR, &[1, 2, 3, 5, 8, 0]), (SET_EACH, &[9, 7, 0, 0, 0, 0])]);
}

#[test]
fn later_pictures_send_what_changed_and_heal_a_lost_light() {
    let (fake, mut light) = mouse();
    light.show(&picture(0)).unwrap();
    fake.requests();
    let mut next = picture(0);
    next[3] = Rgb(9, 9, 9);
    light.show(&next).unwrap();
    assert_eq!(fake.colours(), next);
    let sent = fake.requests();
    assert!(sent.iter().all(|r| r[0] == 11) && sent.len() <= 3, "{sent:?}");

    fake.0.lock().unwrap().lose_writes = 1;
    let third = picture(2);
    light.show(&third).unwrap();
    light.show(&third).unwrap();
    assert_eq!(fake.colours(), third);
}

#[test]
fn a_busy_mouse_is_asked_to_show_the_picture_again() {
    let (fake, mut light) = mouse();
    fake.0.lock().unwrap().busy = 3;
    light.show(&picture(1)).unwrap();
    assert_eq!(fake.colours(), picture(1));
}

#[test]
fn it_sleeps_when_left_alone_and_comes_back_with_the_newest_picture() {
    let (fake, mut light) = mouse();
    light.show(&picture(0)).unwrap();
    fake.event(10, 0x10, &[0]);
    light.listen().unwrap();
    assert_eq!(light.power, Power::Idle);
    light.listen().unwrap(); // its two times are equal here: at once
    assert_eq!(light.power, Power::Asleep);
    fake.requests();
    light.show(&picture(5)).unwrap();
    assert!(fake.requests().is_empty(), "a colour would wake it");
    fake.event(10, 0x10, &[1]);
    light.listen().unwrap();
    assert_eq!((light.power, fake.colours()), (Power::Active, picture(5)));
    assert_eq!(fake.0.lock().unwrap().flags, 5);
}

#[test]
fn a_mouse_that_was_switched_off_is_taken_over_again() {
    let (fake, mut light) = mouse();
    light.show(&picture(0)).unwrap();
    {
        let mut m = fake.0.lock().unwrap();
        (m.flags, m.whole_at_hand_over) = (0, false);
        m.shown.clear();
    }
    fake.requests();
    fake.event(13, 0, &[1, 1]);
    light.listen().unwrap();
    assert_eq!(fake.requests()[0][..5], [10, CONTROL | US, 1, 3, 6]);
    assert_eq!(fake.colours(), picture(0));
}

#[test]
fn a_mouse_out_of_reach_is_left_alone_for_a_while() {
    let (fake, mut light) = mouse();
    light.show(&picture(0)).unwrap();
    fake.0.lock().unwrap().silent = true;
    for i in 0..DEAF {
        light.show(&picture(i + 1)).unwrap();
    }
    fake.requests();
    light.show(&picture(50)).unwrap();
    assert!(fake.requests().is_empty());
    fake.0.lock().unwrap().silent = false;
    light.deaf_until = Some(Instant::now());
    light.show(&picture(50)).unwrap();
    assert_eq!(fake.colours(), picture(50));
}

#[test]
fn an_unplugged_mouse_is_an_error_so_that_it_is_opened_again() {
    let (fake, mut light) = mouse();
    light.show(&picture(0)).unwrap();
    fake.0.lock().unwrap().gone = true;
    assert!(light.show(&picture(1)).is_err());
}

#[test]
fn it_gets_its_own_effect_back() {
    let (fake, mut light) = mouse();
    light.release().unwrap();
    assert!(fake.requests().is_empty(), "never taken over");
    light.show(&picture(0)).unwrap();
    fake.requests();
    light.release().unwrap();
    let sent = fake.requests();
    assert_eq!((&sent[0][..5], &sent[1][..3]), (&[10, CONTROL | US, 1, 0, 0][..], &[12, 0x10 | US, 1][..]));
}

#[test]
fn one_of_its_own_effects_is_held_until_it_is_let_go_of() {
    let (fake, mut light) = mouse();
    let effects = light.effects().unwrap();
    let names: Vec<String> = effects.iter().map(|e| e.id.clone()).collect();
    assert_eq!(names, [STORED, "off", "static", "breathing", "wave", "sound"]);
    assert_eq!(effects.iter().find(|e| e.id == "breathing").unwrap().speeds, 100);
    assert_eq!(effects.iter().find(|e| e.id == "static").unwrap().speeds, 0);
    assert_eq!((light.info().maker.as_str(), light.info().connection.as_str()), ("Logitech", "Wireless"));
    let choice = |id: &str| Choice { id: id.into(), speed: 100, brightness: 80, colours: vec![Rgb(1, 2, 3)], direction: "left".into(), ..Choice::default() };
    fake.requests();
    light.play(&choice("breathing")).unwrap();
    let set = |sent: Vec<Vec<u8>>| sent.into_iter().filter(|r| r[..2] == [10, SET_EFFECT | US] && r[2] != 0xFF).collect::<Vec<_>>();
    let sent = fake.requests();
    assert_eq!(sent.last().unwrap()[..5], [10, CONTROL | US, 1, 3, 5]);
    let sent = set(sent);
    assert_eq!(sent[0][2..], [0, 2, 1, 2, 3, 0x09, 0xC4, 0, 80, 0, 0, 0, 1, 0, 0, 0]);
    assert_eq!((sent.len(), &sent[1][2..4]), (2, &[1, 1][..]));
    // switched off and on again: once more
    fake.event(13, 0, &[1, 1]);
    light.listen().unwrap();
    assert_eq!(set(fake.requests()).len(), 2);
    light.play(&choice("wave")).unwrap();
    assert_eq!(set(fake.requests())[0][2..], [0, 3, 0, 0xFF, 0, 0, 0, 0, 0x09, 0xC4, 80, 6, 1, 0, 0, 0]);
    light.play(&choice("off")).unwrap();
    assert_eq!(fake.colours(), vec![Rgb::default(); 8]);
    fake.requests();
    light.play(&choice(STORED)).unwrap();
    assert_eq!(fake.requests()[0][..5], [10, CONTROL | US, 1, 0, 0]);
    light.listen().unwrap();
    assert!(fake.requests().is_empty(), "nothing is held any more");
    assert!(light.play(&choice("ripple")).is_err());
}

#[test]
fn every_kind_of_effect_has_its_own_order_of_values() {
    let choice = Choice { id: String::new(), speed: 1, brightness: 50, colours: vec![Rgb(1, 2, 3)], direction: "down".into(), ..Choice::default() };
    let values = |kind| effect_values(kind, &choice);
    assert_eq!(values(0x01), [1, 2, 3, 2, 0, 0, 0, 0, 0, 0]);
    assert_eq!(values(0x03), [0, 0, 0, 0, 0, 0x2E, 0xE0, 50, 0, 0]);
    assert_eq!(values(0x04), [0, 0, 0, 0, 0, 0, 0xE0, 2, 50, 0x2E]);
    assert_eq!(values(SOUND), [0, 1, 2, 3, 0, 0x2E, 0xE0, 0, 0, 0]);
    assert_eq!(values(0x0B), [1, 2, 3, 0, 0, 140, 0, 0, 0, 0]);
    assert_eq!(values(0x0E), [0, 0, 0, 0, 0, 0, 0x2E, 0xE0, 50, 0]);
    assert_eq!(values(0x15), [0, 0xFF, 0, 0, 0, 0, 0x2E, 0xE0, 50, 0]);
    assert_eq!(values(0x17), [1, 2, 3, 0xFF, 0, 0, 0, 140, 0, 0]);
    assert_eq!(effect_values(0x01, &Choice::default())[..4], [0; 4]);
    let mid = Choice { speed: 63, ..choice.clone() };
    assert_eq!(u16::from_be_bytes([effect_values(0x03, &mid)[5], effect_values(0x03, &mid)[6]]), 6051);
    let fast = Choice { speed: 100, ..choice };
    assert_eq!(u16::from_be_bytes([effect_values(0x03, &fast)[5], effect_values(0x03, &fast)[6]]), 2500);
    assert_eq!(u16::from_be_bytes([effect_values(0x0B, &fast)[4], effect_values(0x0B, &fast)[5]]), 20);
}
