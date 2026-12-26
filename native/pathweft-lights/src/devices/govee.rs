//! Govee lights with the LAN control, after OpenRGB's GoveeController (fork Darkaxt/OpenRGB at 3b7f97cd449).
use super::{
    effect::{Choice, Effect},
    wrong_count, Datagrams, Info, Light, Rgb,
};
use serde_json::{json, Value};
use std::{io, net::IpAddr};

pub const SCAN_PORT: u16 = 4001;
pub const ANSWER_PORT: u16 = 4002;
pub const CONTROL_PORT: u16 = 4003;

const ENABLE: [u8; 6] = [0xBB, 0, 1, 0xB1, 1, 0x0A];
const DISABLE: [u8; 6] = [0xBB, 0, 1, 0xB1, 0, 0x0B];

/// Number of lights of the models whose light order is known.
pub fn leds(model: &str) -> Option<usize> {
    match model {
        "H6609" | "H8048" => Some(20),
        _ => None,
    }
}

pub fn scan() -> Vec<u8> {
    message("scan", json!({ "account_topic": "reserve" }))
}

/// A light that answered `scan`.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Found {
    pub address: IpAddr,
    /// Stays the same when the address changes; empty when the light does not name one.
    pub id: String,
    pub model: String,
}

pub fn found(answer: &[u8]) -> Option<Found> {
    let end = answer.iter().position(|&b| b == 0).unwrap_or(answer.len());
    let all: Value = serde_json::from_slice(&answer[..end]).ok()?;
    let msg = all.get("msg")?;
    if msg.get("cmd")?.as_str()? != "scan" {
        return None;
    }
    let data = msg.get("data")?;
    let text = |name: &str| data.get(name).and_then(Value::as_str);
    Some(Found { address: text("ip")?.parse().ok()?, id: text("device").unwrap_or_default().to_owned(), model: text("sku")?.to_owned() })
}

/// The lights expect the text with a zero at its end.
fn message(command: &str, data: Value) -> Vec<u8> {
    let mut text = json!({ "msg": { "cmd": command, "data": data } }).to_string().into_bytes();
    text.push(0);
    text
}

fn stream(packet: &[u8]) -> Vec<u8> {
    message("razer", json!({ "pt": base64(packet) }))
}

fn base64(data: &[u8]) -> String {
    const SIGNS: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(data.len().div_ceil(3) * 4);
    for part in data.chunks(3) {
        let bits = (0..3).fold(0u32, |all, i| all << 8 | u32::from(part.get(i).copied().unwrap_or(0)));
        for i in 0..4 {
            out.push(if i <= part.len() { SIGNS[(bits >> (18 - 6 * i) & 63) as usize] as char } else { '=' });
        }
    }
    out
}

pub struct Govee {
    port: Box<dyn Datagrams>,
    model: String,
    leds: usize,
    info: Info,
    /// A message was lost on this PC: the light may have left stream mode.
    interrupted: bool,
}

impl Govee {
    pub fn open(port: Box<dyn Datagrams>, model: &str) -> Option<Self> {
        let info = Info { maker: "Govee".into(), model: model.to_owned(), firmware: String::new(), serial: String::new(), connection: "LAN".into() };
        Some(Self { port, model: model.to_owned(), leds: leds(model)?, info, interrupted: false })
    }

    pub fn with_serial(mut self, serial: String) -> Self {
        self.info.serial = serial;
        self
    }

    fn send(&mut self, data: &[u8]) -> io::Result<()> {
        let sent = self.port.send(data);
        self.interrupted |= sent.is_err();
        sent
    }
}

impl Light for Govee {
    fn led_count(&self) -> usize {
        self.leds
    }

    fn plan(&self) -> super::plan::Plan {
        super::plan::Plan::govee(&self.model, self.leds)
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        self.interrupted = false;
        self.send(&stream(&ENABLE))
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != self.leds {
            return Err(wrong_count(colours.len(), self.leds));
        }
        if self.interrupted {
            self.start()?;
        }
        let size = (2 + 3 * colours.len()) as u16;
        let [high, low] = size.to_be_bytes();
        // 0 after 0xB0: separate segments without a blend between them
        let mut packet = vec![0xBB, high, low, 0xB0, 0, colours.len() as u8];
        packet.extend(colours.iter().flat_map(|c| [c.0, c.1, c.2]));
        packet.push(packet.iter().fold(0, |sum, b| sum ^ b));
        self.send(&stream(&packet))?;
        self.send(&message("brightness", json!({ "value": 100 })))
    }

    /// Entering stream mode again makes these lights go dark for a moment; colours alone keep it alive.
    fn keep_alive(&mut self, colours: &[Rgb]) -> io::Result<()> {
        self.show(colours)
    }

    fn release(&mut self) -> io::Result<()> {
        self.send(&stream(&DISABLE))
    }

    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(vec![Effect { brightness: 100, colours: 1, ..Effect::new("static", "One colour") }])
    }

    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        let Some(c) = choice.colours.first() else { return Err(io::ErrorKind::Unsupported.into()) };
        self.release()?;
        self.send(&message("colorwc", json!({ "color": { "r": c.0, "g": c.1, "b": c.2 }, "colorTemInKelvin": "0" })))?;
        self.send(&message("brightness", json!({ "value": choice.brightness })))
    }
}

#[cfg(test)]
mod tests {
    use super::super::fake::Fake;
    use super::*;

    fn text(data: &[u8]) -> String {
        assert_eq!(data.last(), Some(&0));
        String::from_utf8(data[..data.len() - 1].to_vec()).unwrap()
    }

    #[test]
    fn base64_matches_the_standard_vectors() {
        for (plain, coded) in [("", ""), ("f", "Zg=="), ("fo", "Zm8="), ("foo", "Zm9v"), ("foobar", "Zm9vYmFy")] {
            assert_eq!(base64(plain.as_bytes()), coded);
        }
    }

    #[test]
    fn a_lost_message_enters_stream_mode_again() {
        let fake = Fake::default();
        let mut light = Govee::open(Box::new(fake.clone()), "H6609").unwrap();
        let colours = [Rgb(255, 0, 0); 20];
        light.start().unwrap();
        light.show(&colours).unwrap();
        assert_eq!(fake.drain().len(), 3);
        fake.0.lock().unwrap().fail_writes = 1;
        assert!(light.show(&colours).is_err());
        light.show(&colours).unwrap();
        let sent = fake.drain();
        assert_eq!(sent.len(), 3);
        assert!(text(&sent[0]).contains(&base64(&ENABLE)));
    }

    #[test]
    fn one_colour_ends_the_stream_first() {
        let fake = Fake::default();
        let mut light = Govee::open(Box::new(fake.clone()), "H6609").unwrap();
        light.play(&Choice { id: "static".into(), brightness: 40, colours: vec![Rgb(1, 2, 3)], ..Choice::default() }).unwrap();
        let sent: Vec<String> = fake.drain().iter().map(|d| text(d)).collect();
        assert_eq!(sent.len(), 3);
        assert!(sent[0].contains(&base64(&DISABLE)) && sent[2].contains(r#""value":40"#));
        assert!(sent[1].contains("colorwc") && sent[1].contains(r#""b":3,"g":2,"r":1"#), "{}", sent[1]);
    }

    #[test]
    fn answers_name_address_and_model() {
        let answer = br#"{"msg":{"cmd":"scan","data":{"ip":"192.0.2.7","device":"AB:CD","sku":"H8048"}}}"#;
        let lamp = Found { address: "192.0.2.7".parse().unwrap(), id: "AB:CD".into(), model: "H8048".into() };
        assert_eq!(found(answer), Some(lamp));
        assert_eq!(found(b"{"), None);
        assert!(Govee::open(Box::new(Fake::default()), "H0000").is_none());
    }
}
