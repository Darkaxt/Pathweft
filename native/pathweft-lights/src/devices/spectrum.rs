//! Lenovo Spectrum keyboards of generation 8, after OpenRGB's LenovoUSBController_Gen7_8 (fork Darkaxt/OpenRGB at 3b7f97cd449).
//! Colours are direct and temporary; the saved profiles are neither read nor written.
use super::{wrong_count, Hid, Info, Light, Rgb};
use std::io;

pub const VENDOR: u16 = 0x048D;
pub const GENERATION_8: u16 = 0xC988;
pub const USAGE_PAGE: u16 = 0xFF89;
pub const USAGE: u16 = 0x07;

const SIZE: usize = 960;
const REPORT: u8 = 0x07;
const DIRECT: u8 = 0xA1;
const LAYOUT_SIZE: u8 = 0xC4;
const LAYOUT_PAGE: u8 = 0xC5;
const ACTIVE_PROFILE: u8 = 0xCA;
const DIRECT_MODE: u8 = 0xD0;
const KEY_ROWS: usize = 7;
const COLUMNS: usize = 20;

/// The lights in the order of the light map: keys row by row, the front bar, lights elsewhere.
#[derive(Debug, Default, PartialEq, Eq)]
pub struct Layout {
    pub ids: Vec<u16>,
    pub keys: usize,
    pub front: usize,
    /// Index into `ids` for each place of the 7 by 20 grid.
    pub grid: Vec<Option<usize>>,
}

pub struct Spectrum {
    hid: Box<dyn Hid>,
    layout: Layout,
    profile: u8,
    info: Info,
}

fn id_at(page: &[u8], column: usize) -> Option<u16> {
    let at = 7 + column * 3;
    Some(u16::from_le_bytes([*page.get(at)?, *page.get(at + 1)?]))
}

impl Spectrum {
    /// `None`: the keyboard does not describe a layout this driver knows.
    pub fn open(hid: Box<dyn Hid>) -> io::Result<Option<Self>> {
        let hid_info = hid.info();
        let info = Info {
            maker: if hid_info.maker.is_empty() { "Lenovo".into() } else { hid_info.maker },
            model: if hid_info.model.is_empty() { "Legion".into() } else { hid_info.model },
            firmware: String::new(),
            serial: hid_info.serial,
            connection: if hid_info.connection.is_empty() { "USB".into() } else { hid_info.connection },
        };
        let mut light = Self { hid, layout: Layout::default(), profile: 1, info };
        let Some(layout) = light.read_layout()? else { return Ok(None) };
        light.layout = layout;
        Ok(Some(light))
    }

    pub fn layout(&self) -> &Layout {
        &self.layout
    }

    fn send(&mut self, start: &[u8]) -> io::Result<()> {
        let mut report = [0u8; SIZE];
        report[..start.len()].copy_from_slice(start);
        self.hid.send_feature(&report)
    }

    fn ask(&mut self, start: &[u8]) -> io::Result<Vec<u8>> {
        self.send(start)?;
        let mut answer = vec![0u8; SIZE];
        answer[0] = REPORT;
        let n = self.hid.get_feature(&mut answer)?;
        answer.truncate(n);
        Ok(answer)
    }

    fn page(&mut self, kind: u8, row: u8) -> io::Result<Option<Vec<u8>>> {
        let page = self.ask(&[REPORT, LAYOUT_PAGE, 0xC0, 3, kind, row])?;
        Ok((page.len() >= 7 && page[..2] == [REPORT, LAYOUT_PAGE] && page[4..6] == [kind, row]).then_some(page))
    }

    fn read_layout(&mut self) -> io::Result<Option<Layout>> {
        let size = self.ask(&[REPORT, LAYOUT_SIZE, 0xC0, 3, 7])?;
        if size.len() < 7 || size[..2] != [REPORT, LAYOUT_SIZE] || size[4..7] != [7, 8, COLUMNS as u8] {
            return Ok(None);
        }
        let mut layout = Layout::default();
        for row in 0..=KEY_ROWS {
            let Some(page) = self.page(7, row as u8)?.filter(|p| p.len() >= 66) else { return Ok(None) };
            for column in 0..COLUMNS {
                let id = id_at(&page, column).unwrap_or(0);
                let known = layout.ids.iter().position(|&i| i == id);
                let place = match known {
                    _ if id == 0 => None,
                    Some(index) => Some(index), // a wide key covers several places
                    None => {
                        layout.ids.push(id);
                        Some(layout.ids.len() - 1)
                    }
                };
                if row < KEY_ROWS {
                    layout.grid.push(place);
                }
            }
            if row + 1 == KEY_ROWS {
                layout.keys = layout.ids.len();
            }
        }
        layout.front = layout.ids.len() - layout.keys;
        // This page holds only the lights there are, so it may be short.
        let Some(extra) = self.page(8, 0)? else { return Ok(None) };
        for id in (0..COLUMNS).map_while(|c| id_at(&extra, c)) {
            if id != 0 && !layout.ids.contains(&id) {
                layout.ids.push(id);
            }
        }
        Ok(Some(layout))
    }

    fn direct(&mut self, on: bool) -> io::Result<()> {
        let profile = self.profile;
        self.send(&[REPORT, DIRECT_MODE, 0xC0, 3, if on { 1 } else { 2 }, profile])
    }

    fn read_profile(&mut self) -> io::Result<()> {
        self.profile = self.ask(&[REPORT, ACTIVE_PROFILE, 0xC0, 3])?.get(4).copied().unwrap_or(1);
        Ok(())
    }
}

impl Light for Spectrum {
    fn led_count(&self) -> usize {
        self.layout.ids.len()
    }

    fn plan(&self) -> super::plan::Plan {
        let l = &self.layout;
        super::plan::Plan::laptop(&l.ids, l.keys, l.front, &l.grid, COLUMNS)
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        self.read_profile()?;
        self.direct(true)
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != self.led_count() {
            return Err(wrong_count(colours.len(), self.led_count()));
        }
        let mut message = vec![REPORT, DIRECT, 0xC0, 3];
        for (id, c) in self.layout.ids.iter().zip(colours) {
            message.extend(id.to_le_bytes());
            message.extend([c.0, c.1, c.2]);
        }
        message.truncate(SIZE);
        self.send(&message)
    }

    fn keep_alive(&mut self, _: &[Rgb]) -> io::Result<()> {
        Ok(())
    }

    fn release(&mut self) -> io::Result<()> {
        self.read_profile()?; // it may have been switched on the keyboard meanwhile
        self.direct(false)
    }
}

#[cfg(test)]
pub(super) mod tests {
    use super::super::fake::Fake;
    use super::*;

    fn page(kind: u8, row: u8, ids: &[u16], len: usize) -> Vec<u8> {
        let mut p = vec![0u8; len];
        p[..6].copy_from_slice(&[REPORT, LAYOUT_PAGE, 0, 0, kind, row]);
        for (i, id) in ids.iter().enumerate() {
            p[7 + i * 3..9 + i * 3].copy_from_slice(&id.to_le_bytes());
        }
        p
    }

    pub fn keyboard() -> Fake {
        let fake = Fake::default();
        let mut answers = vec![vec![REPORT, LAYOUT_SIZE, 0, 0, 7, 8, 20]];
        answers.push(page(7, 0, &[1, 2, 2, 3], SIZE)); // 2 is a wide key
        answers.extend((1..7).map(|r| page(7, r, &[10 + r as u16], SIZE)));
        answers.push(page(7, 7, &[0x1F5, 0x1F6], SIZE));
        answers.push(page(8, 0, &[0x5DD], 10)); // a short page
        fake.0.lock().unwrap().feature_reads = answers.into();
        fake
    }

    #[test]
    fn the_layout_counts_a_wide_key_once() {
        let light = Spectrum::open(Box::new(keyboard())).unwrap().unwrap();
        let layout = light.layout();
        assert_eq!((layout.keys, layout.front, layout.ids.len()), (9, 2, 12));
        assert_eq!(layout.grid[..5], [Some(0), Some(1), Some(1), Some(2), None]);
        assert_eq!(layout.ids[11], 0x5DD);
    }

    #[test]
    fn an_unknown_layout_is_left_alone() {
        assert!(Spectrum::open(Box::new(Fake::default())).unwrap().is_none());
    }

    #[test]
    fn colours_carry_the_light_numbers() {
        let fake = keyboard();
        let mut light = Spectrum::open(Box::new(fake.clone())).unwrap().unwrap();
        fake.0.lock().unwrap().features.clear();
        let mut colours = vec![Rgb::default(); 12];
        colours[9] = Rgb(1, 2, 3);
        light.show(&colours).unwrap();
        let sent = &fake.0.lock().unwrap().features[0];
        assert_eq!(sent.len(), SIZE);
        assert_eq!(sent[..4], [REPORT, DIRECT, 0xC0, 3]);
        assert_eq!(sent[4 + 45..4 + 50], [0xF5, 0x01, 1, 2, 3]);
    }
}
