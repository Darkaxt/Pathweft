//! Logitech mice with lights of their own (HID++ 2.0 features 0x8071 and 0x8081), after OpenRGB's LogitechHIDPP20Controller
//! (fork Darkaxt/OpenRGB at 3b7f97cd449). Only the path of mice with effect cards is here; others are not offered.
use super::{
    effect::{Choice, Effect, STORED},
    wrong_count, Hid, Info, Light, Rgb,
};
use std::{
    collections::BTreeMap,
    io,
    time::{Duration, Instant},
};

pub const VENDOR: u16 = 0x046D;
/// The collection that takes the 20-byte messages.
pub const USAGE_PAGE: u16 = 0xFF00;
pub const USAGE: u16 = 2;
/// The number of a mouse on its own cable; behind a receiver it is 1 to 6.
pub const WIRED: u8 = 0xFF;

const LONG: u8 = 0x11;
const SHORT: u8 = 0x10;
const REPORT: usize = 20;
/// Marks our requests; the mouse's own messages carry another number.
const US: u8 = 0x07;
const ERROR: u8 = 0xFF;
const BUSY: u8 = 0x08;

const EFFECTS: u16 = 0x8071;
const PER_LIGHT: u16 = 0x8081;
const ONBOARD: u16 = 0x8100;
const PROFILES: u16 = 0x8101;
const WIRELESS: u16 = 0x1D4B;

const SET_EFFECT: u8 = 0x10;
const CONTROL: u8 = 0x50;
const POWER_TIMES: u8 = 0x70;
const POWER_MODE: u8 = 0x80;
const SET_EACH: u8 = 0x10;
const SET_RANGE: u8 = 0x50;
const SET_ONE_COLOUR: u8 = 0x60;
const FRAME_END: u8 = 0x70;

const ANSWER: Duration = Duration::from_millis(400);
const WRITE_ANSWER: Duration = Duration::from_millis(60);
const COMMIT: Duration = Duration::from_millis(250);
const IN_FLIGHT: usize = 8;
const AGAIN: [u64; 5] = [20, 40, 80, 160, 320];
/// Frames without an answer after which the mouse counts as asleep.
const DEAF: u8 = 5;
const DEAF_FOR: Duration = Duration::from_secs(5);

const SOUND: u16 = 0x07;
const WAYS: &[&str] = &["right", "left", "up", "down", "out", "in"];
/// Its own effects that can be shown: kind, id, name, whether they have a brightness, colours, ways.
const OWN_EFFECTS: [(u16, &str, &str, bool, usize, &[&str]); 12] = [
    (0x01, "static", "One colour", false, 1, &[]),
    (0x0A, "breathing", "Breathing", true, 1, &[]),
    (0x03, "cycle", "Colour change", true, 0, &[]),
    (0x15, "cycle", "Colour change", true, 0, &[]),
    (0x04, "wave", "Wave", true, 0, &[]),
    (0x16, "wave", "Wave", true, 0, WAYS),
    (0x0B, "ripple", "Ripples", false, 1, &[]),
    (0x17, "ripple", "Ripples", false, 1, &[]),
    (SOUND, "sound", "Follows the sound", false, 1, &[]),
    (0x0E, "decomposition", "Decomposition", true, 0, &[]),
    (0x0F, "signature_1", "Signature 1", true, 0, &[]),
    (0x10, "signature_2", "Signature 2", true, 0, &[]),
];

/// The ten values of an effect, after its number. Every kind has its own order.
fn effect_values(kind: u16, choice: &Choice) -> [u8; 10] {
    let c = choice.colours.first().copied().unwrap_or_default();
    // 1 (slowest) to 100 (fastest); a ripple is a quick thing
    let s = u32::from(choice.speed.clamp(1, 100) - 1);
    let (slow, fast) = if matches!(kind, 0x0B | 0x17) { (140u32, 20u32) } else { (12_000u32, 2_500u32) };
    let period = (slow - (slow - fast) * s / 99) as u16;
    let ([high, low], level) = (period.to_be_bytes(), choice.brightness.max(1));
    let way = match choice.direction.as_str() {
        "left" => 6,
        "up" => 7,
        "down" => 2,
        "out" => 3,
        "in" => 8,
        _ => 1,
    };
    match kind {
        0x01 => [c.0, c.1, c.2, if c == Rgb::default() { 0 } else { 2 }, 0, 0, 0, 0, 0, 0],
        0x0A => [c.0, c.1, c.2, high, low, 0, level, 0, 0, 0],
        0x03 | 0x0F | 0x10 => [0, 0, 0, 0, 0, high, low, level, 0, 0],
        SOUND => [choice.colours.is_empty().into(), c.0, c.1, c.2, 0, high, low, 0, 0, 0],
        0x0E => [0, 0, 0, 0, 0, 0, high, low, level, 0],
        0x15 => [0, 0xFF, 0, 0, 0, 0, high, low, level, 0],
        0x04 => [0, 0, 0, 0, 0, 0, low, way, level, high],
        0x16 => [0, 0xFF, 0, 0, 0, 0, high, low, level, way],
        0x0B => [c.0, c.1, c.2, 0, high, low, 0, 0, 0, 0],
        _ => [c.0, c.1, c.2, 0xFF, 0, 0, high, low, 0, 0],
    }
}

struct Message {
    feature: u8,
    function: u8,
    data: [u8; 16],
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Power {
    Active,
    Idle,
    Asleep,
}

struct Packet {
    function: u8,
    payload: [u8; 16],
    zones: Vec<u8>,
    done: bool,
}

pub struct Mouse {
    hid: Box<dyn Hid>,
    info: Info,
    index: u8,
    effects: u8,
    per_light: u8,
    onboard: u8,
    profiles: u8,
    wireless: u8,
    zones: Vec<u8>,
    effect_count: u8,
    /// Its own effects, once asked for: part, number, kind.
    kinds: Vec<(u8, u8, u16)>,
    /// One of them, shown in place of pictures: a message for each of its parts.
    own: Vec<[u8; 16]>,
    template: [u8; 2],
    idle: u16,
    sleep: u16,
    claimed: bool,
    /// The claim is not finished before the mouse holds a whole picture.
    hand_over: bool,
    /// What the mouse has confirmed.
    held: Vec<Option<Rgb>>,
    wanted: Vec<Rgb>,
    cursor: usize,
    power: Power,
    sleep_at: Option<Instant>,
    activity: Option<bool>,
    reconnected: bool,
    unanswered: u8,
    deaf_until: Option<Instant>,
}

impl Mouse {
    /// `None`: nothing answered under this number, now. An error of kind `Unsupported`: it answered and is no such mouse.
    pub fn open(hid: Box<dyn Hid>, index: u8) -> io::Result<Option<Self>> {
        let hid_info = hid.info();
        let info = Info {
            maker: if hid_info.maker.is_empty() { "Logitech".into() } else { hid_info.maker },
            model: if hid_info.model.is_empty() { "Logitech mouse".into() } else { hid_info.model },
            firmware: String::new(),
            serial: hid_info.serial,
            connection: if index == WIRED { "USB".into() } else { "Wireless".into() },
        };
        let mut m = Self {
            hid,
            info,
            index,
            effects: 0,
            per_light: 0,
            onboard: 0,
            profiles: 0,
            wireless: 0,
            zones: Vec::new(),
            effect_count: 0,
            kinds: Vec::new(),
            own: Vec::new(),
            template: [0; 2],
            idle: 60,
            sleep: 300,
            claimed: false,
            hand_over: false,
            held: Vec::new(),
            wanted: Vec::new(),
            cursor: 0,
            power: Power::Active,
            sleep_at: None,
            activity: None,
            reconnected: false,
            unanswered: 0,
            deaf_until: None,
        };
        let Some(effects) = m.feature(EFFECTS)? else { return Ok(None) };
        let Some(per_light) = m.feature(PER_LIGHT)? else { return Ok(None) };
        let other = |what: &str| io::Error::new(io::ErrorKind::Unsupported, what.to_owned());
        if effects == 0 || per_light == 0 {
            return Err(other("no lights of its own"));
        }
        (m.effects, m.per_light) = (effects, per_light);
        m.onboard = m.feature(ONBOARD)?.unwrap_or(0);
        m.profiles = m.feature(PROFILES)?.unwrap_or(0);
        m.wireless = m.feature(WIRELESS)?.unwrap_or(0);
        let Some(cluster) = m.ask(effects, 0, &[0, 0xFF])? else { return Ok(None) };
        m.effect_count = cluster[4];
        let card = m.ask(effects, 0, &[0xFF, 0, 1, 0, 1])?.ok_or_else(|| other("no effect cards"))?;
        m.template = [card[10], card[11]];
        for page in 0..3u8 {
            let Some(map) = m.ask(per_light, 0, &[0, page, 0])? else { continue };
            for bit in 0..112u16 {
                let zone = u16::from(page) * 112 + bit;
                if zone != 0 && zone < 0xFE && map[2 + usize::from(bit / 8)] & (1 << (bit % 8)) != 0 {
                    m.zones.push(zone as u8);
                }
            }
        }
        if m.zones.is_empty() {
            return Err(other("no lights reported"));
        }
        if let Some(times) = m.ask(effects, POWER_TIMES, &[0])? {
            let pair = |at: usize| u16::from_be_bytes([times[at], times[at + 1]]);
            if pair(3) > 0 {
                m.idle = pair(3);
            }
            if pair(5) > 0 {
                m.sleep = pair(5);
            }
        }
        m.held = vec![None; m.zones.len()];
        Ok(Some(m))
    }

    fn send(&mut self, feature: u8, function: u8, data: &[u8]) -> io::Result<()> {
        let mut report = [0u8; REPORT];
        report[..4].copy_from_slice(&[LONG, self.index, feature, function | US]);
        report[4..4 + data.len()].copy_from_slice(data);
        self.hid.write(&report)
    }

    /// The next answer to one of our requests. What the mouse tells on its own is noted on the way.
    fn next(&mut self, wait: Duration) -> io::Result<Option<Message>> {
        let end = Instant::now() + wait;
        loop {
            let mut raw = [0u8; 64];
            let left = end.saturating_duration_since(Instant::now());
            let n = self.hid.read(&mut raw, left)?;
            if n == 0 {
                return Ok(None);
            }
            if n < 5 || !matches!(raw[0], LONG | SHORT) || raw[1] != self.index {
                continue;
            }
            let mut data = [0u8; 16];
            data.copy_from_slice(&raw[4..20]);
            let (feature, function) = (raw[2], raw[3]);
            self.deaf_until = None;
            if feature == ERROR || function & 0x0F == US {
                return Ok(Some(Message { feature, function, data }));
            }
            if feature == self.effects && self.effects != 0 && function & 0xF0 == 0x10 {
                self.activity = Some(data[0] != 0);
            } else if feature == self.wireless && self.wireless != 0 && function & 0xF0 == 0 {
                self.reconnected = true;
            }
        }
    }

    /// Waits for the answer to a request already sent. `Err(code)` inside: the mouse refused it.
    fn answer(&mut self, feature: u8, function: u8) -> io::Result<Option<Result<[u8; 16], u8>>> {
        let end = Instant::now() + ANSWER;
        while let Some(m) = self.next(end.saturating_duration_since(Instant::now()))? {
            if m.feature == ERROR && m.function == feature && m.data[0] == function | US {
                return Ok(Some(Err(m.data[1])));
            }
            if m.feature == feature && m.function == function | US {
                return Ok(Some(Ok(m.data)));
            }
        }
        Ok(None)
    }

    /// `None`: no answer to three tries, or a refusal.
    fn ask(&mut self, feature: u8, function: u8, data: &[u8]) -> io::Result<Option<[u8; 16]>> {
        for wait in &AGAIN[..3] {
            self.send(feature, function, data)?;
            match self.answer(feature, function)? {
                Some(Ok(answer)) => return Ok(Some(answer)),
                Some(Err(BUSY)) => std::thread::sleep(Duration::from_millis(*wait)),
                Some(Err(_)) => return Ok(None),
                None => {}
            }
        }
        Ok(None)
    }

    /// `Some(0)`: the mouse does not have it.
    fn feature(&mut self, page: u16) -> io::Result<Option<u8>> {
        Ok(self.ask(0, 0, &page.to_be_bytes())?.map(|a| a[0]))
    }

    /// Control of the lights goes over in two steps. With flags 6 the mouse's own effect goes on until a whole picture of
    /// ours is there; flags 5 then show it. Otherwise the factory colours flash up in between.
    fn claim(&mut self) -> io::Result<bool> {
        let mut times = [0u8; 16];
        times[0] = 1;
        times[3..5].copy_from_slice(&self.idle.to_be_bytes());
        times[5..7].copy_from_slice(&self.sleep.to_be_bytes());
        let mut steps: Vec<(u8, u8, Vec<u8>)> =
            vec![(self.effects, CONTROL, vec![1, 3, 6]), (self.effects, POWER_MODE, vec![1, 1]), (self.effects, POWER_TIMES, times.to_vec())];
        if self.profiles != 0 {
            steps.push((self.profiles, 0, vec![5]));
        } else if self.onboard != 0 {
            steps.push((self.onboard, 0x10, vec![2]));
        }
        for (feature, function, data) in &steps {
            self.send(*feature, *function, data)?;
        }
        let mut open: Vec<usize> = (0..steps.len()).collect();
        let end = Instant::now() + ANSWER;
        while !open.is_empty() {
            let Some(m) = self.next(end.saturating_duration_since(Instant::now()))? else { break };
            open.retain(|&i| !(m.feature == steps[i].0 && m.function == steps[i].1 | US));
        }
        for i in open {
            let (feature, function, data) = &steps[i];
            if self.ask(*feature, *function, data)?.is_none() && i == 0 {
                return Ok(false);
            }
        }
        // without these two the mouse goes on showing its stored effect over our colours
        let mut first = [0u8; 16];
        first[..2].copy_from_slice(&[0xFF, 2]);
        first[8..10].copy_from_slice(&self.template);
        first[12] = 1;
        let mut second = [0u8; 16];
        second[..2].copy_from_slice(&[0xFF, self.effect_count]);
        second[12] = 1;
        self.ask(self.effects, SET_EFFECT, &first)?;
        self.ask(self.effects, SET_EFFECT, &second)?;
        self.held.fill(None);
        self.cursor = 0;
        self.power = Power::Active;
        self.sleep_at = None;
        self.claimed = true;
        self.hand_over = true;
        Ok(true)
    }

    /// The lights that differ from what the mouse holds, and a few it was sent longest ago, which heals one it lost.
    fn due(&mut self) -> BTreeMap<u32, Vec<u8>> {
        let mut by_colour: BTreeMap<u32, Vec<u8>> = BTreeMap::new();
        let mut add = |zone: u8, c: Rgb| by_colour.entry(u32::from_le_bytes([c.0, c.1, c.2, 0])).or_default().push(zone);
        let changed: Vec<bool> = self.held.iter().zip(&self.wanted).map(|(h, w)| *h != Some(*w)).collect();
        let count = changed.iter().filter(|c| **c).count();
        for i in (0..self.zones.len()).filter(|i| changed[*i]) {
            add(self.zones[i], self.wanted[i]);
        }
        let mut spare = if count <= 8 { 4 } else { 1 };
        for _ in 0..self.zones.len() {
            if spare == 0 {
                break;
            }
            let i = self.cursor % self.zones.len();
            self.cursor = i + 1;
            if !changed[i] {
                add(self.zones[i], self.wanted[i]);
                spare -= 1;
            }
        }
        by_colour
    }

    /// Runs of three and more go as ranges, other lights of one colour together, single ones four to a message.
    fn packets(by_colour: BTreeMap<u32, Vec<u8>>) -> Vec<Packet> {
        let mut out = Vec::new();
        let mut put = |function: u8, bytes: &[u8], zones: Vec<u8>| {
            let mut payload = [0u8; 16];
            payload[..bytes.len()].copy_from_slice(bytes);
            out.push(Packet { function, payload, zones, done: false });
        };
        let mut single: Vec<[u8; 4]> = Vec::new();
        for (colour, mut zones) in by_colour {
            let [r, g, b, _] = colour.to_le_bytes();
            if zones.len() == 1 {
                single.push([zones[0], r, g, b]);
                continue;
            }
            zones.sort_unstable();
            let (mut ranges, mut scattered) = (Vec::new(), Vec::new());
            for run in zones.chunk_by(|a, b| *b == *a + 1) {
                if run.len() >= 3 { ranges.push(run) } else { scattered.extend_from_slice(run) }
            }
            for part in ranges.chunks(3) {
                let bytes: Vec<u8> = part.iter().flat_map(|run| [run[0], run[run.len() - 1], r, g, b]).collect();
                put(SET_RANGE, &bytes, part.concat());
            }
            for part in scattered.chunks(13) {
                put(SET_ONE_COLOUR, &[&[r, g, b], part].concat(), part.to_vec());
            }
        }
        for part in single.chunks(4) {
            put(SET_EACH, &part.concat(), part.iter().map(|p| p[0]).collect());
        }
        out
    }

    /// Notes the lights an answer confirms. A light the mouse refuses comes back as 0xFF.
    fn confirm(packets: &mut [Packet], m: &Message, confirmed: &mut Vec<u8>) {
        for p in packets.iter_mut().filter(|p| !p.done && p.function == m.function & 0xF0) {
            let good: Vec<u8> = match p.function {
                SET_EACH => {
                    let echo = &m.data[..p.zones.len()];
                    if echo.iter().zip(&p.zones).any(|(e, z)| e != z && *e != 0xFF) {
                        continue;
                    }
                    p.zones.iter().zip(echo).filter(|(z, e)| z == e).map(|(z, _)| *z).collect()
                }
                SET_RANGE => {
                    if p.payload.chunks_exact(5).zip(&m.data).any(|(run, e)| run[1] != 0 && run[0] != *e) {
                        continue;
                    }
                    p.zones.clone()
                }
                _ => {
                    if m.data[..3] != p.payload[..3] || !p.zones.contains(&m.data[3]) {
                        continue;
                    }
                    p.zones.clone()
                }
            };
            p.done = true;
            confirmed.extend(good);
            return;
        }
    }

    /// One picture. True when the mouse has confirmed that it shows it.
    fn frame(&mut self) -> io::Result<bool> {
        while self.next(Duration::ZERO)?.is_some() {} // late answers would be taken for this picture's
        let mut packets = Self::packets(self.due());
        let mut confirmed = Vec::new();
        let (mut sent, mut answered) = (0, 0);
        while answered < packets.len() {
            if sent < packets.len() && sent - answered < IN_FLIGHT {
                let (function, payload) = (packets[sent].function, packets[sent].payload);
                self.send(self.per_light, function, &payload)?;
                sent += 1;
                continue;
            }
            let Some(m) = self.next(WRITE_ANSWER)? else { break };
            if m.feature == ERROR && m.function == self.per_light {
                answered += 1;
            } else if m.feature == self.per_light && m.function & 0xF0 != FRAME_END {
                answered += 1;
                Self::confirm(&mut packets[..sent], &m, &mut confirmed);
            }
        }
        let shown = sent == packets.len() && self.commit(&mut packets, &mut confirmed)?;
        for p in &packets {
            for zone in &p.zones {
                let Some(i) = self.zones.iter().position(|z| z == zone) else { continue };
                self.held[i] = (shown && confirmed.contains(zone)).then_some(self.wanted[i]);
            }
        }
        if shown {
            self.unanswered = 0;
        } else {
            self.unanswered = self.unanswered.saturating_add(1);
            if self.unanswered >= DEAF {
                self.unanswered = 0;
                self.deaf_until = Some(Instant::now() + DEAF_FOR);
            }
        }
        Ok(shown)
    }

    /// Busy means the lights sent before are still being stored.
    fn commit(&mut self, packets: &mut [Packet], confirmed: &mut Vec<u8>) -> io::Result<bool> {
        let end = Instant::now() + COMMIT;
        self.send(self.per_light, FRAME_END, &[])?;
        while let Some(m) = self.next(end.saturating_duration_since(Instant::now()))? {
            if m.feature == ERROR && m.function == self.per_light && m.data[0] == FRAME_END | US {
                if m.data[1] != BUSY {
                    return Ok(false);
                }
                std::thread::sleep(Duration::from_millis(10));
                self.send(self.per_light, FRAME_END, &[])?;
            } else if m.feature == self.per_light {
                if m.function & 0xF0 == FRAME_END {
                    return Ok(true);
                }
                Self::confirm(packets, &m, confirmed);
            }
        }
        Ok(false)
    }

    /// The mouse takes single colours only after a new claim.
    fn end_own(&mut self) {
        if !self.own.is_empty() {
            self.own.clear();
            self.claimed = false;
        }
    }

    fn paint(&mut self) -> io::Result<()> {
        if self.wanted.is_empty() && self.own.is_empty() || self.power == Power::Asleep || self.deaf_until.is_some_and(|t| Instant::now() < t) {
            return Ok(());
        }
        if !self.claimed && !self.claim()? {
            if !self.own.is_empty() {
                return Err(io::Error::new(io::ErrorKind::TimedOut, "the mouse does not answer"));
            }
            self.deaf_until = Some(Instant::now() + DEAF_FOR);
            return Ok(());
        }
        for message in self.own.clone() {
            if self.ask(self.effects, SET_EFFECT, &message)?.is_none() {
                return Err(io::Error::new(io::ErrorKind::TimedOut, "the mouse did not take the effect"));
            }
        }
        if !self.own.is_empty() {
            if self.hand_over {
                self.hand_over = self.ask(self.effects, CONTROL, &[1, 3, 5])?.is_none();
            }
            return Ok(());
        }
        let shown = self.frame()?;
        if !self.hand_over {
            return Ok(());
        }
        let mut whole = shown && self.held.iter().all(Option::is_some);
        for wait in AGAIN {
            if whole {
                break;
            }
            std::thread::sleep(Duration::from_millis(wait));
            whole = self.frame()? && self.held.iter().all(Option::is_some);
        }
        // also without a whole picture: one light that never confirms must not keep the rest dark
        self.hand_over = self.ask(self.effects, CONTROL, &[1, 3, 5])?.is_none();
        Ok(())
    }

    /// The mouse says when it is left alone and when it is moved again. Ours is then what its firmware does by itself without us:
    /// lights out after its own sleep time, back at the first movement.
    fn react(&mut self) -> io::Result<()> {
        if std::mem::take(&mut self.reconnected) {
            self.claimed = false;
            self.activity = None;
            self.deaf_until = None;
            self.power = Power::Active;
            return self.paint();
        }
        match (self.activity.take(), self.power) {
            (Some(false), Power::Active) if self.claimed => {
                self.ask(self.effects, CONTROL, &[1, 3, 3])?;
                self.power = Power::Idle;
                self.sleep_at = Some(Instant::now() + Duration::from_secs(self.sleep.saturating_sub(self.idle).into()));
            }
            (Some(true), Power::Idle | Power::Asleep) => {
                if self.power == Power::Asleep {
                    self.ask(self.effects, POWER_MODE, &[1, 1])?;
                }
                self.ask(self.effects, CONTROL, &[1, 3, 5])?;
                self.power = Power::Active;
                self.sleep_at = None;
                self.held.fill(None);
                return self.paint();
            }
            (None, Power::Idle) if self.sleep_at.is_some_and(|t| Instant::now() >= t) => {
                self.sleep_at = None;
                self.power = Power::Asleep;
                if self.ask(self.effects, POWER_MODE, &[1, 3])?.is_none() {
                    self.power = Power::Idle;
                }
            }
            _ => {}
        }
        Ok(())
    }
}

impl Light for Mouse {
    fn led_count(&self) -> usize {
        self.zones.len()
    }

    /// Nothing is sent before there are colours: the claim and the first picture belong together.
    fn plan(&self) -> super::plan::Plan {
        super::plan::Plan::mouse(self.led_count())
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        self.claimed = false;
        Ok(())
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != self.zones.len() {
            return Err(wrong_count(colours.len(), self.zones.len()));
        }
        self.wanted = colours.to_vec();
        self.end_own();
        self.react()?;
        self.paint()
    }

    fn keep_alive(&mut self, _: &[Rgb]) -> io::Result<()> {
        self.listen()
    }

    fn listen(&mut self) -> io::Result<()> {
        while self.next(Duration::ZERO)?.is_some() {}
        self.react()
    }

    fn release(&mut self) -> io::Result<()> {
        if !std::mem::take(&mut self.claimed) {
            return Ok(());
        }
        self.ask(self.effects, CONTROL, &[1, 0, 0])?;
        if self.profiles != 0 {
            self.ask(self.profiles, 0, &[3])?;
        } else if self.onboard != 0 {
            self.ask(self.onboard, 0x10, &[1])?;
        }
        Ok(())
    }

    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        self.kinds.clear();
        let parts = self.ask(self.effects, 0, &[0xFF, 0xFF, 0])?.map_or(1, |a| a[2].clamp(1, 16));
        for part in 0..parts {
            let count = self.ask(self.effects, 0, &[part, 0xFF, 0])?.map_or(0, |a| a[4]);
            for number in 0..count {
                if let Some(answer) = self.ask(self.effects, 0, &[part, number, 0])? {
                    self.kinds.push((part, number, u16::from_be_bytes([answer[2], answer[3]])));
                }
            }
        }
        let mut all = vec![Effect::new(STORED, "As stored in the mouse"), Effect::new("off", "Off")];
        for &(kind, id, name, level, colours, directions) in &OWN_EFFECTS {
            if self.kinds.iter().any(|k| k.2 == kind) && !all.iter().any(|e| e.id == id) {
                let brightness = if level { 100 } else { 0 };
                all.push(Effect { speeds: if kind != 1 { 100 } else { 0 }, brightness, colours, random: kind == SOUND, directions, ..Effect::new(id, name) });
            }
        }
        Ok(all)
    }

    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        self.wanted.clear();
        if choice.id == STORED {
            self.own.clear();
            return self.release();
        }
        self.end_own();
        match choice.id.as_str() {
            "off" => self.wanted = vec![Rgb::default(); self.zones.len()],
            id => {
                for part in 0..=self.kinds.iter().map(|k| k.0).max().unwrap_or(0) {
                    let its = |kind: u16| self.kinds.iter().find(|k| k.0 == part && k.2 == kind);
                    let Some(&(_, number, kind)) = OWN_EFFECTS.iter().filter(|e| e.1 == id).find_map(|e| its(e.0)) else { continue };
                    let mut message = [0u8; 16];
                    message[..2].copy_from_slice(&[part, number]);
                    message[2..12].copy_from_slice(&effect_values(kind, choice));
                    message[12] = 1; // without it the mouse does not take the effect
                    self.own.push(message);
                }
                if self.own.is_empty() {
                    return Err(io::ErrorKind::Unsupported.into());
                }
            }
        }
        self.paint()
    }

    fn holds(&self) -> bool {
        true
    }
}

#[cfg(test)]
#[path = "logitech_tests.rs"]
mod tests;
