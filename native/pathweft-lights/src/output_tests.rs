use super::*;
use crate::config::{Group, Region};
use serde_json::{json, Value};

fn settings(of: Value) -> Settings {
    Settings::read(&of).unwrap()
}

fn place(id: &str, leds: usize) -> Place {
    Place { id: id.into(), enabled: true, regions: vec![Region(0.25, 0.25, 0.75, 0.75); leds], groups: Vec::new() }
}

/// Smoothing off, everything on.
fn moment<'a>(settings: &'a Settings, map: &'a [Place], picture: &'a [Rgb]) -> Moment<'a> {
    Moment { settings, map, picture, dark: false, test: &Test::None, seconds: 0.0, gains: &[1.0, 1.0, 1.0], elapsed_ms: 1000.0 / 15.0 }
}

fn sent(all: Vec<Option<Arc<[Rgb]>>>) -> Vec<Option<Vec<Rgb>>> {
    all.into_iter().map(|c| c.map(|c| c.to_vec())).collect()
}

const C: Rgb = Rgb(200, 100, 40);

#[test]
fn only_a_changed_light_gets_data() {
    let (s, map) = (settings(json!({"smoothing_ms": 0})), [place("a", 2), place("b", 1)]);
    let mut out = Output::default();
    assert_eq!(sent(out.step(&moment(&s, &map, &[]))), [None, None], "no picture yet: nothing is sent");
    assert_eq!(sent(out.step(&moment(&s, &map, &[C, C, C]))), [Some(vec![C, C]), Some(vec![C])]);
    assert_eq!(sent(out.step(&moment(&s, &map, &[C, C, C]))), [None, None]);
    assert_eq!(sent(out.step(&moment(&s, &map, &[C, Rgb(1, 2, 3), C]))), [Some(vec![C, Rgb(1, 2, 3)]), None]);
    // without a new picture the last colours stay
    assert_eq!(sent(out.step(&moment(&s, &map, &[]))), [None, None]);
    out.forget();
    assert_eq!(sent(out.step(&moment(&s, &map, &[C, C, C]))), [Some(vec![C, C]), Some(vec![C])]);
}

#[test]
fn the_first_black_is_sent_and_dark_needs_no_picture() {
    let (s, map) = (settings(json!({})), [place("a", 1)]);
    let mut out = Output::default();
    let dark = Moment { dark: true, test: &Test::Identify { which: None }, ..moment(&s, &map, &[]) };
    assert_eq!(sent(out.step(&dark)), [Some(vec![Rgb::default()])]);
    assert_eq!(sent(out.step(&dark)), [None]);
    out.step(&moment(&s, &map, &[C]));
    assert_eq!(sent(out.step(&dark)), [Some(vec![Rgb::default()])], "at once, not smoothed");
}

#[test]
fn smoothing_by_time_arrives_and_then_is_quiet() {
    let (s, map) = (settings(json!({})), [place("a", 1)]);
    let mut out = Output::default();
    out.step(&moment(&s, &map, &[Rgb(0, 0, 0)]));
    let first = sent(out.step(&moment(&s, &map, &[Rgb(255, 0, 1)])));
    // 1 - e^(-66.7/140) = 0.379
    assert_eq!(first, [Some(vec![Rgb(97, 0, 1)])]);
    let steps = (0..256).take_while(|_| sent(out.step(&moment(&s, &map, &[Rgb(255, 0, 1)])))[0].is_some()).count();
    assert!((2..60).contains(&steps), "{steps}");
    assert_eq!(out.shown(0), Some(&[Rgb(255, 0, 1)][..]));
}

#[test]
fn smoothing_by_weight_counts_in_fifteenths_of_a_second() {
    let (s, map) = (settings(json!({"smoothing_mode": "ema", "ema_alpha": 0.5})), [place("a", 1)]);
    let mut out = Output::default();
    out.step(&moment(&s, &map, &[Rgb(0, 0, 0)]));
    assert_eq!(sent(out.step(&moment(&s, &map, &[Rgb(200, 0, 0)]))), [Some(vec![Rgb(100, 0, 0)])]);
    let longer = Moment { elapsed_ms: 2000.0 / 15.0, ..moment(&s, &map, &[Rgb(200, 0, 0)]) };
    assert_eq!(sent(out.step(&longer)), [Some(vec![Rgb(175, 0, 0)])]);
}

#[test]
fn a_scene_cut_is_not_smoothed() {
    let (s, map) = (settings(json!({"scene_cut": 100})), [place("a", 1)]);
    let mut out = Output::default();
    out.step(&moment(&s, &map, &[Rgb(0, 0, 0)]));
    assert_eq!(sent(out.step(&moment(&s, &map, &[Rgb(101, 0, 0)]))), [Some(vec![Rgb(101, 0, 0)])]);
    assert_ne!(sent(out.step(&moment(&s, &map, &[Rgb(1, 0, 0)]))), [Some(vec![Rgb(1, 0, 0)])]);
}

#[test]
fn levels_dim_with_rounding() {
    let (s, map) = (settings(json!({"smoothing_ms": 0})), [place("a", 1), place("b", 1)]);
    let mut out = Output::default();
    let half = Moment { gains: &[0.5, 0.3], ..moment(&s, &map, &[Rgb(255, 0, 1), C]) };
    assert_eq!(sent(out.step(&half)), [Some(vec![Rgb(128, 0, 1)]), Some(vec![Rgb(60, 30, 12)])]);
}

#[test]
fn a_light_or_group_switched_off_is_black() {
    let s = settings(json!({}));
    let mut map = [place("a", 3), place("b", 1)];
    map[0].groups = vec![Group { first: 0, count: 2, enabled: false }, Group { first: 2, count: 1, enabled: true }];
    map[1].enabled = false;
    let mut out = Output::default();
    let black = Rgb::default();
    assert_eq!(sent(out.step(&moment(&s, &map, &[C; 4]))), [Some(vec![black, black, C]), Some(vec![black])]);
    let with = |test: &Test, dark: bool| sent(Output::default().step(&Moment { test, dark, ..moment(&s, &map, &[C; 4]) }));
    assert_eq!(with(&Test::Standby, false), [Some(vec![black, black, C]), Some(vec![black])], "the standby effect leaves it black too");
    // but it can be found and calibrated
    let find = Test::Identify { which: None };
    assert_eq!(with(&find, false), [Some(vec![Rgb(255, 255, 255); 3]), Some(vec![Rgb(255, 255, 255)])]);
    assert!(with(&Test::Calibration, false).iter().flatten().flatten().all(|c| *c != black));
    for test in [Test::Standby, find, Test::Calibration] {
        assert_eq!(with(&test, true), [Some(vec![black; 3]), Some(vec![black])], "a pause, a rest or a level of 0: {test:?}");
    }
}

#[test]
fn identify_and_calibration_ignore_levels_and_smoothing() {
    let (s, map) = (settings(json!({})), [place("a", 2), place("b", 1)]);
    let mut out = Output::default();
    out.step(&moment(&s, &map, &[C; 3]));
    let one = Test::Identify { which: Some("b".into()) };
    let one = Moment { test: &one, gains: &[0.1, 0.1], ..moment(&s, &map, &[]) };
    assert_eq!(sent(out.step(&one)), [Some(vec![Rgb::default(); 2]), Some(vec![Rgb(255, 255, 255)])]);
    let pattern = Moment { test: &Test::Calibration, gains: &[0.1, 0.1], ..moment(&s, &map, &[]) };
    assert_eq!(sent(out.step(&pattern)), [Some(vec![Rgb(127, 127, 160), Rgb(127, 127, 40)]), Some(vec![Rgb(127, 127, 160)])]);
}

#[test]
fn the_standby_effects_keep_their_looks() {
    let look = |name: &str, seconds: f64, at: (f32, f32)| {
        standby(&settings(json!({"standby": name, "standby_brightness": 0.5})), C, seconds, at)
    };
    assert_eq!(look("hold", 9.0, (0.5, 0.5)), C);
    assert_eq!(look("off", 9.0, (0.5, 0.5)), Rgb::default());
    assert_eq!(look("dim", 9.0, (0.5, 0.5)), Rgb(100, 50, 20));
    assert_eq!(look("fade", 0.0, (0.5, 0.5)), C);
    assert_eq!(look("fade", 2.0, (0.5, 0.5)), Rgb(74, 37, 15));
    // 0.25 + 0.75 * 0.5 of half
    assert_eq!(look("pulse", 0.0, (0.5, 0.5)), Rgb(63, 31, 13));
    assert_eq!(look("rotate", 0.0, (1.0, 0.5)), Rgb(128, 0, 0));
    assert_eq!(look("rotate", 0.0, (0.0, 0.5)), Rgb(0, 128, 128));
    assert_eq!(look("aurora", 0.0, (0.0, 0.0)), Rgb(15, 83, 89));
    assert_eq!(look("ember", 0.0, (0.0, 0.0)), Rgb(64, 8, 0));
}
