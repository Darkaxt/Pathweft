//! Corsair K95 RGB Platinum, after OpenRGB's CorsairPeripheralController and its keepalive (fork Darkaxt/OpenRGB at 3b7f97cd449).
use super::{
    effect::{Choice, Effect},
    wrong_count, Hid, Info, Light, Rgb,
};
use std::{io, time::Duration};

pub const VENDOR: u16 = 0x1B1C;
pub const K95_PLATINUM: u16 = 0x1B2D;
/// The interface that takes the commands.
pub const INTERFACE: u8 = 1;
pub const USAGE_PAGE: u16 = 0xFFC2;
pub const LEDS: usize = 139;

const REPORT: usize = 65;
const WRITE: u8 = 0x07;
const READ: u8 = 0x0E;
const STREAM: u8 = 0x7F;
const FIRMWARE: u8 = 0x01;
const SPECIAL_FUNCTION: u8 = 0x04;
const LIGHTING: u8 = 0x05;
const COLOUR_24: u8 = 0x28;
const HARDWARE: u8 = 1;
const SOFTWARE: u8 = 2;
const KEYBOARD: u8 = 0xC0;
const ISO: u8 = 1;

/// Position in the colour planes of every light: 120 keys, then the 19 of the light bar.
#[rustfmt::skip]
const PLACES: [u8; LEDS] = [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13, 14, 15, 17, 18,
    20, 21, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 36, 37, 38,
    39, 40, 42, 43, 44, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57,
    60, 61, 62, 63, 64, 66, 67, 68, 69, 72, 73, 74, 75, 76, 78,
    79, 80, 81, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 96, 97,
    98, 99, 100, 101, 102, 103, 104, 105, 108, 109, 110, 111, 112, 113, 115,
    116, 117, 120, 121, 122, 123, 124, 126, 127, 128, 129, 132, 133, 134, 135,
    136, 137, 139, 140, 141,
    16, 114, 10, 22, 34, 46, 58, 70, 125,
    144, 145, 146, 158, 160, 147, 148, 149, 150, 151, 152, 153,
    154, 155, 159, 162, 161, 156, 157,
];
const SKIPPED_ANSI: [u8; 12] = [0x31, 0x3F, 0x41, 0x42, 0x51, 0x53, 0x55, 0x6F, 0x7E, 0x7F, 0x80, 0x81];
const SKIPPED_ISO: [u8; 12] = [0x3F, 0x41, 0x42, 0x50, 0x53, 0x55, 0x6F, 0x78, 0x7E, 0x7F, 0x80, 0x81];

/// Of the speed and of the brightness of its own effects.
pub const STEPS: u8 = 3;
const ACROSS: &[&str] = &["left", "right"];
const ALL_WAYS: &[&str] = &["left", "right", "up", "down"];
const SPIRAL: u8 = 2;
const TYPE_KEY: u8 = 8;
/// Its own effects: number, id, name, colours, ways.
const EFFECTS: [(u8, &str, &str, usize, &[&str]); 9] = [
    (3, "rainbow_wave", "Rainbow wave", 0, ALL_WAYS),
    (SPIRAL, "spiral", "Spiral rainbow", 0, ACROSS),
    (1, "pulse", "Colour pulse", 2, &[]),
    (0, "shift", "Colour change", 2, &[]),
    (4, "wave", "Colour wave", 2, ALL_WAYS),
    (6, "rain", "Rain", 2, &[]),
    (5, "visor", "Visor", 2, &[]),
    (TYPE_KEY, "type_key", "Typed keys", 2, &[]),
    (9, "type_ripple", "Ripples from typed keys", 2, &[]),
];

pub struct K95 {
    hid: Box<dyn Hid>,
    iso: bool,
    info: Info,
}

impl K95 {
    /// Asks the keyboard who it is once. `None`: it gave no answer, which happens after a start or a reconnect;
    /// the caller asks again later (AMB-20).
    pub fn open(mut hid: Box<dyn Hid>) -> io::Result<Option<Self>> {
        let mut ask = [0u8; REPORT];
        ask[1] = READ;
        ask[2] = FIRMWARE;
        hid.write(&ask)?;
        let mut answer = [0u8; REPORT];
        let mut from = 0;
        if hid.read(&mut answer, Duration::from_secs(1))? == 0 {
            hid.send_feature(&ask)?;
            answer = [0; REPORT];
            hid.get_feature(&mut answer)?;
            from = 1; // a feature report starts with its number
        }
        if answer[0x14 + from] != KEYBOARD {
            return Ok(None);
        }
        let (minor, major) = (answer[0x08 + from], answer[0x09 + from]);
        let firmware = if major != 0 || minor != 0 { format!("{major:x}.{minor:02x}") } else { String::new() };
        let hid_info = hid.info();
        let info = Info {
            maker: if hid_info.maker.is_empty() { "Corsair".into() } else { hid_info.maker },
            model: if hid_info.model.is_empty() { "K95 RGB Platinum".into() } else { hid_info.model },
            firmware,
            serial: hid_info.serial,
            connection: if hid_info.connection.is_empty() { "USB".into() } else { hid_info.connection },
        };
        Ok(Some(Self { hid, iso: answer[0x17 + from] == ISO, info }))
    }

    fn command(&mut self, bytes: &[u8]) -> io::Result<()> {
        let mut report = [0u8; REPORT];
        report[1..=bytes.len()].copy_from_slice(bytes);
        self.hid.write(&report)
    }

    /// Software control of keys and lights, and which key numbers have a light.
    fn software_mode(&mut self) -> io::Result<()> {
        self.command(&[WRITE, SPECIAL_FUNCTION, SOFTWARE])?;
        self.command(&[WRITE, LIGHTING, SOFTWARE, 0, 3])?;
        self.command(&[WRITE, LIGHTING, 8, 0, 1])?;
        let skipped = if self.iso { SKIPPED_ISO } else { SKIPPED_ANSI };
        let mut keys = (0u8..).filter(|k| !skipped.contains(k));
        for _ in 0..4 {
            let mut message = vec![WRITE, 0x40, 0x1E, 0];
            for key in keys.by_ref().take(30) {
                message.extend([key, 0xC0]);
            }
            self.command(&message)?;
        }
        Ok(())
    }
}

impl Light for K95 {
    fn led_count(&self) -> usize {
        LEDS
    }

    fn plan(&self) -> super::plan::Plan {
        super::plan::Plan::k95()
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        self.software_mode()
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != LEDS {
            return Err(wrong_count(colours.len(), LEDS));
        }
        let mut planes = [[0u8; 168]; 3];
        for (&place, c) in PLACES.iter().zip(colours) {
            for (plane, value) in planes.iter_mut().zip([c.0, c.1, c.2]) {
                plane[place as usize] = value;
            }
        }
        for (channel, plane) in (1u8..).zip(&planes) {
            for (number, part) in (1u8..).zip([&plane[..60], &plane[60..120], &plane[120..]]) {
                let mut message = vec![STREAM, number, part.len() as u8, 0];
                message.extend(part);
                self.command(&message)?;
            }
            // the last colour also shows the whole picture
            self.command(&[WRITE, COLOUR_24, channel, 3, if channel == 3 { 2 } else { 1 }])?;
        }
        Ok(())
    }

    /// The keyboard can fall back to its own effect without being unplugged and then ignores colours.
    fn keep_alive(&mut self, colours: &[Rgb]) -> io::Result<()> {
        self.software_mode()?;
        self.show(colours)
    }

    fn keep_alive_always(&self) -> bool {
        true
    }

    fn release(&mut self) -> io::Result<()> {
        self.command(&[WRITE, SPECIAL_FUNCTION, HARDWARE])
    }

    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        let one = |&(_, id, name, colours, directions): &(u8, &str, &str, usize, &'static [&'static str])| Effect {
            speeds: STEPS,
            brightness: STEPS,
            colours,
            random: colours > 0,
            directions,
            ..Effect::new(id, name)
        };
        Ok(EFFECTS.iter().map(one).collect())
    }

    /// Stored in the keyboard, as the source program does it: once for each choice, never for a light of ours.
    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        let Some(&(number, _, _, colours, ways)) = EFFECTS.iter().find(|e| e.1 == choice.id) else {
            return Err(io::ErrorKind::Unsupported.into());
        };
        let way = ways.iter().position(|w| *w == choice.direction).map_or(0, |i| i as u8 + if number == SPIRAL { 5 } else { 1 });
        let mut effect = [0u8; 17];
        effect[..5].copy_from_slice(&[STREAM, 1, 13, 0, number]);
        effect[if number == TYPE_KEY { 8 } else { 5 }] = choice.speed;
        effect[7] = way;
        match &choice.colours[..] {
            [one, two, ..] => {
                effect[6] = 3;
                effect[9..13].copy_from_slice(&[one.0, one.1, one.2, 0xFF]);
                effect[13..17].copy_from_slice(&[two.0, two.1, two.2, 0xFF]);
            }
            _ if colours > 0 => effect[6] = 1,
            _ => {}
        }
        self.command(&[WRITE, LIGHTING, SOFTWARE, 0, choice.brightness])?;
        self.command(&[&[WRITE, 0x17, 5, 0][..], b"lght_00.d"].concat())?;
        self.command(&effect)?;
        self.command(&[WRITE, 0x17, 9])?;
        self.command(&[WRITE, 0x17, 8])?;
        self.release()
    }
}

#[cfg(test)]
mod tests {
    use super::super::fake::Fake;
    use super::*;

    fn answer(at: usize) -> Vec<u8> {
        let mut a = vec![0; REPORT];
        a[0x14 + at] = KEYBOARD;
        a[0x17 + at] = ISO;
        a
    }

    #[test]
    fn a_silent_keyboard_is_not_opened_and_nothing_else_is_sent() {
        let fake = Fake::default();
        assert!(K95::open(Box::new(fake.clone())).unwrap().is_none());
        assert_eq!(fake.drain().len(), 1);
    }

    #[test]
    fn it_opens_by_either_answer() {
        for feature in [false, true] {
            let fake = Fake::default();
            {
                let mut log = fake.0.lock().unwrap();
                if feature { log.feature_reads.push_back(answer(1)) } else { log.reads.push_back(answer(0)) }
            }
            assert!(K95::open(Box::new(fake)).unwrap().unwrap().iso);
        }
    }

    #[test]
    fn colours_go_to_their_places_in_three_planes() {
        assert_eq!(PLACES.iter().collect::<std::collections::HashSet<_>>().len(), LEDS);
        let fake = Fake::default();
        let mut light = K95 { hid: Box::new(fake.clone()), iso: true, info: Info::default() };
        let mut colours = [Rgb::default(); LEDS];
        colours[138] = Rgb(1, 2, 3); // place 157, the 38th of the third part
        light.show(&colours).unwrap();
        let sent = fake.drain();
        assert_eq!(sent.len(), 12);
        assert!(sent.iter().all(|r| r.len() == REPORT));
        for (channel, value) in [(0usize, 1u8), (1, 2), (2, 3)] {
            let third = &sent[channel * 4 + 2];
            assert_eq!(third[..5], [0, STREAM, 3, 48, 0]);
            assert_eq!(third[5 + 37], value);
            assert_eq!(sent[channel * 4 + 3][..6], [0, WRITE, COLOUR_24, channel as u8 + 1, 3, if channel == 2 { 2 } else { 1 }]);
        }
        assert!(light.show(&colours[..5]).is_err());
    }

    #[test]
    fn its_own_effect_is_stored_and_then_shown() {
        let fake = Fake::default();
        let mut light = K95 { hid: Box::new(fake.clone()), iso: true, info: Info::default() };
        let all = light.effects().unwrap();
        let play = |light: &mut K95, choice: serde_json::Value| {
            light.play(&Choice::read(&choice).unwrap().fitted(&all).unwrap()).unwrap();
            fake.drain()
        };
        let sent = play(&mut light, serde_json::json!({"id": "wave", "speed": 3, "brightness": 2, "direction": "down", "colours": ["010203", "040506"]}));
        assert_eq!(sent.len(), 6);
        assert_eq!(sent[0][..6], [0, WRITE, 5, 2, 0, 2]);
        assert_eq!(sent[1][..14], *b"\0\x07\x17\x05\0lght_00.d");
        assert_eq!(sent[2][..18], [0, STREAM, 1, 13, 0, 4, 3, 3, 4, 0, 1, 2, 3, 255, 4, 5, 6, 255]);
        assert_eq!((&sent[3][..4], &sent[4][..4], &sent[5][..4]), (&[0, WRITE, 0x17, 9][..], &[0, WRITE, 0x17, 8][..], &[0, WRITE, 4, HARDWARE][..]));
        let sent = play(&mut light, serde_json::json!({"id": "type_key", "speed": 1}));
        assert_eq!(sent[2][..11], [0, STREAM, 1, 13, 0, 8, 0, 1, 0, 1, 0]);
        let sent = play(&mut light, serde_json::json!({"id": "spiral", "direction": "right"}));
        assert_eq!(sent[2][..10], [0, STREAM, 1, 13, 0, 2, 2, 0, 6, 0]);
    }

    #[test]
    fn software_mode_names_120_lit_keys_without_the_skipped_ones() {
        let fake = Fake::default();
        K95 { hid: Box::new(fake.clone()), iso: true, info: Info::default() }.start().unwrap();
        let sent = fake.drain();
        assert_eq!(sent.len(), 7);
        let keys: Vec<u8> = sent[3..].iter().flat_map(|r| r[5..65].chunks(2).map(|k| k[0])).collect();
        assert_eq!(keys.len(), 120);
        assert!(keys.iter().all(|k| !SKIPPED_ISO.contains(k)));
    }
}
