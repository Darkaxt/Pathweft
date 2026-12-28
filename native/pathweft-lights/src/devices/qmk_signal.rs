//! QMK keyboards with the SRGBmods module (https://github.com/SRGBmods/QMK_Community_Module, protocol 1.0.6),
//! after RGBController_KeychronSignal of Darkaxt/OpenRGB at 3b7f97cd449. Lighting is direct and temporary.
use super::{
    effect::{Choice, Effect, STORED},
    wrong_count, Hid, Info, Light, Rgb,
};
use std::{io, time::Duration};

pub const VENDOR: u16 = 0x3434;
pub const Q6_HE_ISO: u16 = 0x0B61;
pub const INTERFACE: u8 = 1;
pub const USAGE_PAGE: u16 = 0xFF60;
pub const LEDS: usize = 109;

const PROTOCOL: u8 = 0x22;
const COLOURS: u8 = 0x24;
const DIRECT_ON: u8 = 0x25;
const DIRECT_OFF: u8 = 0x26;
const COUNT: u8 = 0x27;
const REPORT: usize = 33;
const PER_REPORT: usize = 9;

pub struct QmkSignal {
    hid: Box<dyn Hid>,
    info: Info,
}

impl QmkSignal {
    /// `None`: the keyboard has other firmware, or another number of lights.
    pub fn open(hid: Box<dyn Hid>) -> io::Result<Option<Self>> {
        let hid_info = hid.info();
        let mut light = Self { hid, info: Info::default() };
        let Some(proto) = light.ask(PROTOCOL)? else { return Ok(None) };
        let known = proto[1..4] == [1, 0, 6] && matches!(light.ask(COUNT)?, Some(a) if a[1] as usize == LEDS);
        if !known {
            return Ok(None);
        }
        light.info = Info {
            maker: if hid_info.maker.is_empty() { "Keychron".into() } else { hid_info.maker },
            model: if hid_info.model.is_empty() { "Q6 HE ISO".into() } else { hid_info.model },
            firmware: format!("{}.{}.{}", proto[1], proto[2], proto[3]),
            serial: hid_info.serial,
            connection: if hid_info.connection.is_empty() { "USB".into() } else { hid_info.connection },
        };
        Ok(Some(light))
    }

    /// VIA repeats an answer, also after the next question: old ones are read away and never asked for again.
    fn drain(&mut self) -> io::Result<()> {
        let mut old = [0u8; 32];
        while self.hid.read(&mut old, Duration::ZERO)? > 0 {}
        Ok(())
    }

    fn ask(&mut self, command: u8) -> io::Result<Option<[u8; 32]>> {
        self.drain()?;
        self.command(&[command])?;
        let mut answer = [0u8; 32];
        loop {
            match self.hid.read(&mut answer, Duration::from_secs(1))? {
                0 => return Ok(None),
                32 if answer[0] == command => return Ok(Some(answer)),
                _ => {}
            }
        }
    }

    fn command(&mut self, bytes: &[u8]) -> io::Result<()> {
        let mut report = [0u8; REPORT];
        report[1..=bytes.len()].copy_from_slice(bytes);
        self.hid.write(&report)
    }
}

impl Light for QmkSignal {
    fn led_count(&self) -> usize {
        LEDS
    }

    fn plan(&self) -> super::plan::Plan {
        super::plan::Plan::q6()
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        self.command(&[DIRECT_ON])
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != LEDS {
            return Err(wrong_count(colours.len(), LEDS));
        }
        for (part, some) in colours.chunks(PER_REPORT).enumerate() {
            let mut message = vec![COLOURS, (part * PER_REPORT) as u8, some.len() as u8];
            message.extend(some.iter().flat_map(|c| [c.0, c.1, c.2]));
            self.command(&message)?;
        }
        self.drain()
    }

    fn keep_alive(&mut self, _: &[Rgb]) -> io::Result<()> {
        Ok(())
    }

    fn release(&mut self) -> io::Result<()> {
        self.command(&[DIRECT_OFF])
    }

    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(vec![Effect::new(STORED, "As stored in the keyboard")])
    }

    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        if choice.id == STORED { self.release() } else { Err(io::ErrorKind::Unsupported.into()) }
    }
}

#[cfg(test)]
mod tests {
    use super::super::fake::Fake;
    use super::*;

    fn reply(start: &[u8]) -> Vec<u8> {
        let mut r = start.to_vec();
        r.resize(32, 0);
        r
    }

    #[test]
    fn a_repeated_answer_is_passed_over() {
        let fake = Fake::default();
        // drain sees nothing, then the answer; drain sees nothing, then a late repeat before the count
        fake.0.lock().unwrap().reads = [vec![], reply(&[PROTOCOL, 1, 0, 6]), vec![], reply(&[PROTOCOL, 1, 0, 6]), reply(&[COUNT, 109])].into();
        assert!(QmkSignal::open(Box::new(fake)).unwrap().is_some());
    }

    #[test]
    fn other_firmware_is_left_alone() {
        let fake = Fake::default();
        fake.0.lock().unwrap().reads = [vec![], reply(&[PROTOCOL, 1, 0, 5])].into();
        assert!(QmkSignal::open(Box::new(fake.clone())).unwrap().is_none());
        assert_eq!(fake.drain().len(), 1);
    }

    #[test]
    fn colours_go_out_nine_at_a_time() {
        let fake = Fake::default();
        let mut colours = [Rgb::default(); LEDS];
        colours[108] = Rgb(7, 8, 9);
        QmkSignal { hid: Box::new(fake.clone()), info: Info::default() }.show(&colours).unwrap();
        let sent = fake.drain();
        assert_eq!(sent.len(), 13);
        assert_eq!(sent[12][..7], [0, COLOURS, 108, 1, 7, 8, 9]);
    }
}
