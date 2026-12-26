use super::*;
use crate::{day::PLAIN, store::Scratch};
use std::{cell::RefCell, rc::Rc};

pub(crate) fn straight() -> Ramp {
    [std::array::from_fn(|i| i as u16 * 257); 3]
}

#[derive(Default)]
pub(crate) struct Room {
    pub displays: Vec<Found>,
    pub writes: usize,
    /// The displays refuse everything.
    pub refuse: bool,
    pub fixed: bool,
}

/// Displays that exist only here.
#[derive(Clone, Default)]
pub(crate) struct Fake(pub Rc<RefCell<Room>>);

impl Fake {
    pub(crate) fn with(displays: &[(&str, Option<u32>)]) -> Self {
        let displays = displays.iter().map(|(name, white)| Found { name: (*name).into(), ramp: straight(), white: *white }).collect();
        Self(Rc::new(RefCell::new(Room { displays, ..Room::default() })))
    }
    pub(crate) fn blue(&self, at: usize) -> u16 {
        self.0.borrow().displays[at].ramp[2][200]
    }
    pub(crate) fn is_plain(&self) -> bool {
        self.0.borrow().displays.iter().all(|d| d.ramp == straight())
    }
    fn on<T>(&self, name: &str, act: impl FnOnce(&mut Found) -> T) -> io::Result<T> {
        let mut room = self.0.borrow_mut();
        if room.refuse {
            return Err(io::Error::other("refused"));
        }
        room.writes += 1;
        room.displays.iter_mut().find(|d| d.name == name).map(act).ok_or_else(|| io::ErrorKind::NotFound.into())
    }
}

impl Displays for Fake {
    fn list(&mut self) -> (Vec<Found>, Option<String>) {
        (self.0.borrow().displays.clone(), None)
    }
    fn ramp(&mut self, name: &str) -> io::Result<Ramp> {
        self.0.borrow().displays.iter().find(|d| d.name == name).map(|d| d.ramp).ok_or_else(|| io::ErrorKind::NotFound.into())
    }
    fn set_ramp(&mut self, name: &str, ramp: &Ramp) -> io::Result<()> {
        self.on(name, |d| d.ramp = *ramp)
    }
    fn white(&mut self, name: &str) -> Option<u32> {
        self.0.borrow().displays.iter().find(|d| d.name == name)?.white
    }
    fn set_white(&mut self, name: &str, white: u32) -> io::Result<bool> {
        if self.0.borrow().fixed {
            return Ok(false);
        }
        self.on(name, |d| d.white = Some(white)).map(|()| true)
    }
}

const WARM: Tone = Tone { temperature: 3900.0, brightness: 0.8, night: 1.0 };

fn gamma(fake: &Fake, scratch: &Scratch) -> Gamma {
    Gamma::new(Box::new(fake.clone()), scratch.0.join("displays.json"))
}

#[test]
fn a_display_is_warmed_and_put_back() {
    let (scratch, fake) = (Scratch::new("gamma-back"), Fake::with(&[("one", None), ("two", None)]));
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    let warm = (200.0 * 257.0 * gains(WARM)[2]).round() as u16;
    assert!(warm < 30_000 && (fake.blue(0), fake.blue(1)) == (warm, warm));
    assert_eq!((gamma.shown(), gamma.brightness("one"), gamma.brightness("three"), gamma.count()), (Some(WARM), Some(0.8), None, 2));
    // the same again costs nothing
    let writes = fake.0.borrow().writes;
    gamma.apply(WARM);
    gamma.watch();
    gamma.apply(Tone { temperature: 3910.0, ..WARM });
    assert_eq!(fake.0.borrow().writes, writes);
    assert!(scratch.0.join("displays.json").exists());
    drop(gamma);
    assert!(fake.is_plain() && !scratch.0.join("displays.json").exists());
}

#[test]
fn after_a_crash_the_first_tables_count() {
    let (scratch, fake) = (Scratch::new("gamma-crash"), Fake::with(&[("one", None)]));
    let mut first = gamma(&fake, &scratch);
    first.apply(WARM);
    let warm = fake.blue(0);
    std::mem::forget(first);
    let mut second = gamma(&fake, &scratch);
    second.apply(WARM);
    assert!(fake.blue(0).abs_diff(warm) <= 5, "not warmed twice");
    std::mem::forget(second);
    // or it is not wanted any more
    gamma(&fake, &scratch).put_back();
    assert!(fake.is_plain() && !scratch.0.join("displays.json").exists());
}

#[test]
fn another_program_that_changes_the_table_is_noticed() {
    let (scratch, fake) = (Scratch::new("gamma-other"), Fake::with(&[("one", None)]));
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    fake.0.borrow_mut().displays[0].ramp = straight();
    gamma.apply(WARM);
    assert!(fake.is_plain());
    gamma.watch();
    gamma.apply(WARM);
    assert!(!fake.is_plain());
    // while another program does it, ours is not put back over it
    gamma.disown();
    let theirs = [[7; 256]; 3];
    fake.0.borrow_mut().displays[0].ramp = theirs;
    drop(gamma);
    assert!(fake.0.borrow().displays[0].ramp == theirs);
}

#[test]
fn an_hdr_display_is_only_dimmed() {
    let (scratch, fake) = (Scratch::new("gamma-hdr"), Fake::with(&[("hdr", Some(3000)), ("plain", None)]));
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    assert_eq!((fake.0.borrow().displays[0].white, gamma.hdr()), (Some(2400), (1, 0)));
    assert!(fake.0.borrow().displays[0].ramp == straight() && fake.blue(1) != straight()[2][200]);
    // the slider of Windows
    fake.0.borrow_mut().displays[0].white = Some(4000);
    gamma.watch();
    gamma.apply(WARM);
    assert_eq!(fake.0.borrow().displays[0].white, Some(4000));
    // something undoes ours
    fake.0.borrow_mut().displays[0].white = Some(5000);
    gamma.watch();
    gamma.apply(WARM);
    assert_eq!(fake.0.borrow().displays[0].white, Some(4000));
    gamma.restore();
    assert_eq!(fake.0.borrow().displays[0].white, Some(5000));
}

#[test]
fn a_panel_that_cannot_be_dimmed_is_left_alone() {
    let (scratch, fake) = (Scratch::new("gamma-fixed"), Fake::with(&[("hdr", Some(3000))]));
    fake.0.borrow_mut().fixed = true;
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    assert_eq!((gamma.hdr(), &gamma.error, gamma.brightness("hdr")), ((0, 1), &None, None));
    assert!(fake.is_plain() && fake.0.borrow().displays[0].white == Some(3000));
    // after a crash it is in the file, but shows its own brightness: nothing stays to be put back
    std::mem::forget(gamma);
    let mut next = Gamma::new(Box::new(fake.clone()), scratch.0.join("displays.json"));
    next.put_back();
    assert!(next.error.is_none() && !scratch.0.join("displays.json").exists(), "{:?}", next.error);
}

fn kept_white(scratch: &Scratch) -> Value {
    let kept: Value = serde_json::from_slice(&std::fs::read(scratch.0.join("displays.json")).unwrap()).unwrap();
    kept["hdr"]["white"].clone()
}

#[test]
fn a_brightness_that_is_refused_again_and_again_is_still_known() {
    let (scratch, fake) = (Scratch::new("gamma-refused-twice"), Fake::with(&[("hdr", Some(3000))]));
    let mut first = gamma(&fake, &scratch);
    first.apply(WARM);
    fake.0.borrow_mut().fixed = true;
    // it is listed anew while it still shows ours, takes nothing new, and the engine ends
    first.displays_changed();
    first.apply(WARM);
    assert_eq!((first.hdr(), fake.0.borrow().displays[0].white), ((0, 1), Some(2400)));
    assert_eq!(kept_white(&scratch), json!(3000));
    drop(first);
    assert_eq!(kept_white(&scratch), json!(3000));
    fake.0.borrow_mut().fixed = false;
    gamma(&fake, &scratch).put_back();
    assert_eq!(fake.0.borrow().displays[0].white, Some(3000));
    assert!(!scratch.0.join("displays.json").exists());
}

#[test]
fn a_display_that_does_not_tell_its_brightness_keeps_the_one_to_put_back() {
    let (scratch, fake) = (Scratch::new("gamma-silent"), Fake::with(&[("hdr", Some(3000))]));
    let mut first = gamma(&fake, &scratch);
    first.apply(WARM);
    std::mem::forget(first);
    (fake.0.borrow_mut().fixed, fake.0.borrow_mut().displays[0].white) = (true, None);
    let mut second = gamma(&fake, &scratch);
    second.apply(WARM);
    assert_eq!(kept_white(&scratch), json!(3000));
    drop(second);
    assert_eq!(kept_white(&scratch), json!(3000));
    (fake.0.borrow_mut().fixed, fake.0.borrow_mut().displays[0].white) = (false, Some(2400));
    gamma(&fake, &scratch).put_back();
    assert_eq!(fake.0.borrow().displays[0].white, Some(3000));
    assert!(fake.is_plain() && !scratch.0.join("displays.json").exists());
}

#[test]
fn a_change_of_displays_starts_from_their_own_tables() {
    let (scratch, fake) = (Scratch::new("gamma-dock"), Fake::with(&[("one", None)]));
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    let warm = fake.blue(0);
    fake.0.borrow_mut().displays.push(Found { name: "two".into(), ramp: straight(), white: None });
    gamma.displays_changed();
    gamma.apply(WARM);
    assert!(fake.blue(0).abs_diff(warm) <= 5 && fake.blue(1).abs_diff(warm) <= 5 && gamma.count() == 2);
    // unplugged, and back with the table it had
    let gone = fake.0.borrow_mut().displays.remove(1);
    gamma.displays_changed();
    gamma.apply(WARM);
    fake.0.borrow_mut().displays.push(gone);
    gamma.displays_changed();
    gamma.apply(PLAIN);
    assert!(fake.blue(1).abs_diff(straight()[2][200]) <= 5, "its own table was remembered");
}

#[test]
fn a_refusal_is_told_and_tried_again() {
    let (scratch, fake) = (Scratch::new("gamma-refused"), Fake::with(&[("one", None)]));
    let mut gamma = gamma(&fake, &scratch);
    fake.0.borrow_mut().refuse = true;
    gamma.apply(WARM);
    assert!(gamma.error.is_some() && gamma.shown().is_none());
    fake.0.borrow_mut().refuse = false;
    gamma.refresh();
    gamma.apply(WARM);
    assert!(gamma.error.is_none() && gamma.shown().is_some());
}

#[test]
fn no_display_is_changed_before_its_own_table_is_kept() {
    let (scratch, fake) = (Scratch::new("gamma-full"), Fake::with(&[("one", None), ("hdr", Some(3000))]));
    let file = scratch.0.join("displays.json");
    std::fs::create_dir_all(file.join("taken")).unwrap(); // it cannot be replaced
    let mut gamma = gamma(&fake, &scratch);
    gamma.apply(WARM);
    gamma.apply(WARM);
    assert_eq!((fake.0.borrow().writes, gamma.shown()), (0, None));
    assert!(gamma.error.as_ref().is_some_and(|e| e.contains("could not be kept")), "{:?}", gamma.error);
    std::fs::remove_dir_all(&file).unwrap();
    gamma.refresh();
    gamma.apply(WARM);
    assert!(gamma.error.is_none() && gamma.shown().is_some() && file.is_file() && !fake.is_plain());
}

#[test]
fn what_a_crash_has_left_outlives_a_file_that_cannot_be_written() {
    let (scratch, fake) = (Scratch::new("gamma-full-crash"), Fake::with(&[("one", None)]));
    let mut first = gamma(&fake, &scratch);
    first.apply(WARM);
    std::mem::forget(first);
    // the new file cannot be begun; the old one stays
    std::fs::create_dir(scratch.0.join("displays.new")).unwrap();
    let mut second = gamma(&fake, &scratch);
    let writes = fake.0.borrow().writes;
    second.apply(WARM);
    assert_eq!(fake.0.borrow().writes, writes);
    drop(second);
    assert!(scratch.0.join("displays.json").exists());
    gamma(&fake, &scratch).put_back();
    assert!(fake.is_plain());
}

#[test]
fn a_brightness_that_was_not_put_back_is_kept() {
    let (scratch, fake) = (Scratch::new("gamma-kept"), Fake::with(&[("hdr", Some(3000)), ("one", None)]));
    let mut first = gamma(&fake, &scratch);
    first.apply(WARM);
    fake.0.borrow_mut().fixed = true;
    first.restore();
    assert!(first.error.is_some());
    drop(first);
    assert_eq!(fake.0.borrow().displays[0].white, Some(2400));
    let kept: Value = serde_json::from_slice(&std::fs::read(scratch.0.join("displays.json")).unwrap()).unwrap();
    assert_eq!((&kept["hdr"]["white"], kept.get("one")), (&json!(3000), None), "the other one is back");
    fake.0.borrow_mut().fixed = false;
    gamma(&fake, &scratch).put_back();
    assert_eq!(fake.0.borrow().displays[0].white, Some(3000));
    assert!(!scratch.0.join("displays.json").exists());
}
