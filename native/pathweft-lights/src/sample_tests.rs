//! The pictures of the present program's capture tests (tests/office_capture_tests.cpp), calculated by the processor, with the
//! same expected colours.
use super::*;
use serde_json::{json, Value};

/// A region around a point, as the present tests give them.
fn around(x: f32, y: f32, w: f32, h: f32) -> Region {
    Region((x - w / 2.0).max(0.0), (y - h / 2.0).max(0.0), (x + w / 2.0).min(1.0), (y + h / 2.0).min(1.0))
}

const RED: Rgb = Rgb(255, 0, 0);
const GREEN: Rgb = Rgb(0, 255, 0);
const BLUE: Rgb = Rgb(0, 0, 255);
const YELLOW: Rgb = Rgb(255, 255, 0);
const BLACK: Rgb = Rgb(0, 0, 0);
const WHITE: Rgb = Rgb(255, 255, 255);

struct Bench {
    sampler: Sampler,
    picture: Picture,
    texture: ID3D11Texture2D,
}

impl Bench {
    fn new(window: Rect, display: Rect, regions: &[Region]) -> Self {
        let sampler = Sampler::new(Card::Processor, window, display, regions, &Settings::default()).unwrap();
        let (width, height) = (window.width() as u32, window.height() as u32);
        let picture = Picture { width, height, pixels: vec![0; (width * height * 4) as usize] };
        let texture = sampler.load(&picture).unwrap();
        Self { sampler, picture, texture }
    }

    fn paint(&mut self, colour: impl Fn(u32, u32) -> Rgb) {
        for y in 0..self.picture.height {
            for x in 0..self.picture.width {
                self.dot(x, y, colour(x, y));
            }
        }
    }

    fn dot(&mut self, x: u32, y: u32, Rgb(r, g, b): Rgb) {
        let at = ((y * self.picture.width + x) * 4) as usize;
        self.picture.pixels[at..at + 4].copy_from_slice(&[b, g, r, 255]);
    }

    fn show(&mut self) -> Vec<Rgb> {
        self.sampler.fill(&self.texture, &self.picture);
        self.sampler.frame(&self.texture).unwrap();
        self.sampler.colours.clone()
    }

    fn set(&mut self, settings: Value, regions: &[Region]) -> Vec<Rgb> {
        self.sampler.set(&Settings::read(&settings).unwrap(), regions).unwrap();
        self.sampler.colours.clone()
    }

    fn preview(&mut self, blur: Option<f64>) -> Picture {
        self.sampler.preview(blur).unwrap().unwrap()
    }
}

fn red_at(of: &Picture, x: u32, y: u32) -> u8 {
    of.pixels[((y * of.width + x) * 4 + 2) as usize]
}

fn quarters() -> [Region; 4] {
    [around(0.25, 0.25, 0.2, 0.2), around(0.75, 0.25, 0.2, 0.2), around(0.25, 0.75, 0.2, 0.2), around(0.75, 0.75, 0.2, 0.2)]
}

/// Two displays side by side; the left one is white, the main one has four colours.
fn two_displays() -> Bench {
    let mut bench = Bench::new(Rect(0, 0, 128, 64), Rect(64, 0, 128, 64), &quarters());
    bench.paint(|x, y| match (x < 64, y < 32, x < 96) {
        (true, ..) => WHITE,
        (_, true, true) => RED,
        (_, true, false) => GREEN,
        (_, false, true) => BLUE,
        _ => YELLOW,
    });
    bench
}

#[test]
fn each_light_gets_the_colour_of_its_region_on_the_main_display() {
    let mut bench = two_displays();
    assert_eq!(bench.show(), [RED, GREEN, BLUE, YELLOW]);
    // another map takes effect on the picture that is there
    let turned: Vec<Region> = quarters().into_iter().rev().collect();
    assert_eq!(bench.set(json!({}), &turned), [YELLOW, BLUE, GREEN, RED]);
    assert_eq!(bench.sampler.frames, 1);
    assert!(bench.sampler.set(&Settings::default(), &turned[..3]).is_err());
    // real darkness is shown
    bench.paint(|_, _| BLACK);
    assert_eq!(bench.show(), [BLACK; 4]);
}

#[test]
fn an_unchanged_picture_is_only_counted() {
    let mut bench = two_displays();
    let counts = |b: &Bench| (b.sampler.frames, b.sampler.changed, b.sampler.passes);
    bench.show();
    assert_eq!(counts(&bench), (1, 1, 1));
    bench.show();
    assert_eq!(counts(&bench), (2, 1, 1));
    // the other display does not count
    bench.dot(0, 0, Rgb(255, 255, 254));
    bench.show();
    assert_eq!(counts(&bench), (3, 1, 1));
    // the smallest difference on the main one does
    bench.dot(64, 0, Rgb(255, 0, 1));
    bench.show();
    assert_eq!(counts(&bench), (4, 2, 2));
    // and so does another size, once
    let larger = Picture { width: 256, height: 128, pixels: vec![0; 256 * 128 * 4] };
    let texture = bench.sampler.load(&larger).unwrap();
    bench.sampler.frame(&texture).unwrap();
    bench.sampler.frame(&texture).unwrap();
    assert_eq!(counts(&bench), (6, 3, 3));
    assert_eq!(bench.sampler.colours, [BLACK; 4]);
}

#[test]
fn the_main_display_is_found_in_a_picture_of_several() {
    let map = [around(0.25, 0.25, 0.2, 0.2), around(0.75, 0.75, 0.2, 0.2)];
    let both = Rect(-128, -32, 128, 96);
    let laptop = Rect(0, 0, 160, 100);
    for (window, display, colour) in
        [(both, Rect(-128, -32, 0, 96), RED), (both, Rect(0, -32, 128, 96), GREEN), (laptop, laptop, BLUE)]
    {
        let mut bench = Bench::new(window, display, &map);
        bench.paint(|x, _| if window == laptop { BLUE } else if x < 128 { RED } else { GREEN });
        assert_eq!(bench.show(), [colour; 2]);
    }
    let mut aside = Bench::new(laptop, Rect(200, 0, 400, 100), &map);
    aside.sampler.fill(&aside.texture, &aside.picture);
    assert!(aside.sampler.frame(&aside.texture).is_err());
}

#[test]
fn black_bars_are_left_out_for_every_format() {
    const W: u32 = 512;
    const H: u32 = 216;
    let map = [Region(0.0, 0.25, 0.03, 0.75), Region(0.25, 0.0, 0.75, 0.03), Region(0.97, 0.25, 1.0, 0.75), Region(0.25, 0.97, 0.75, 1.0)];
    let whole = Rect(0, 0, W as i32, H as i32);
    let mut bench = Bench::new(whole, whole, &map);
    let film = Rgb(0x28, 0xB4, 0xF0);
    let bars = json!({"black_bar_detect": true});
    bench.set(bars, &map);
    let near = |used: &[Region], want: &[Region], by: f32| {
        used.iter().zip(want).all(|(a, b)| [a.0 - b.0, a.1 - b.1, a.2 - b.2, a.3 - b.3].iter().all(|d| d.abs() <= by))
    };
    for ratio in [4.0 / 3.0, 16.0 / 9.0, 1.6, 1.85, 2.0, 2.2, 2.35, 2.39, 2.4, 2.55, 2.76] {
        let sides = ratio < f64::from(W) / f64::from(H);
        let extent = (if sides { f64::from(H) * ratio } else { f64::from(W) / ratio }).round() as u32;
        let edge = (if sides { W } else { H } - extent) / 2;
        bench.paint(|x, y| if (edge..edge + extent).contains(if sides { &x } else { &y }) { film } else { BLACK });
        let colours = bench.show();
        let size = if sides { W } else { H } as f32;
        let (from, to) = (edge as f32 / size, (edge + extent) as f32 / size);
        let inside = |v: f32| from + v * (to - from);
        let want = map.map(|r| match sides {
            true => Region(inside(r.0), r.1, inside(r.2), r.3),
            false => Region(r.0, inside(r.1), r.2, inside(r.3)),
        });
        assert!(near(&bench.sampler.used, &want, 3.0 / size), "{ratio}: {:?}", bench.sampler.used);
        assert!(colours.iter().any(|c| *c != BLACK));
    }
    // nothing is cut off a full, a dark or a black picture
    for colour in [film, Rgb(2, 2, 4), BLACK] {
        bench.paint(|_, _| colour);
        let colours = bench.show();
        assert!(near(&bench.sampler.used, &map, 0.0001));
        assert!(colour != BLACK || colours == [BLACK; 4]);
    }
    // nor where only one side is dark, or the format is none that is known
    bench.paint(|x, _| if x < 112 { BLACK } else { film });
    bench.show();
    assert!(near(&bench.sampler.used, &map, 0.0001));
    bench.paint(|x, _| if (97..415).contains(&x) { film } else { BLACK });
    bench.show();
    assert!(near(&bench.sampler.used, &map, 0.0001));
    bench.set(json!({}), &map);
    assert!(near(&bench.sampler.used, &map, 0.0001));
}

#[test]
fn the_settings_reach_the_colours() {
    let mut bench = two_displays();
    bench.paint(|x, _| if (64..96).contains(&x) { RED } else { BLACK });
    let map = [around(0.55, 0.5, 0.02, 0.02), around(0.2, 0.5, 0.02, 0.02), around(0.8, 0.5, 0.02, 0.02), around(0.2, 0.5, 0.02, 0.02)];
    bench.show();
    let plain = bench.set(json!({}), &map);
    let blurred = bench.set(json!({"blur": 10}), &map);
    assert!(blurred[0].0 > plain[0].0, "{blurred:?} {plain:?}");
    assert_eq!(bench.set(json!({"brightness": 0}), &map), [BLACK; 4]);
    let gray = bench.set(json!({"saturation": 0}), &map)[1];
    assert!(gray.0 == gray.1 && gray.1 == gray.2 && gray.0 > 0);
    assert_eq!(bench.set(json!({}), &map), plain);
    let lifted = bench.set(json!({"min_luminance": 200}), &map);
    assert!(lifted[1].0 >= plain[1].0);

    // a film with black bars above and below, and lights at the upper edge
    bench.paint(|_, y| if (16..48).contains(&y) { RED } else { BLACK });
    let top = [Region(0.1, 0.0, 0.9, 0.1); 4];
    bench.set(json!({}), &top);
    let bar = bench.show()[0].0;
    assert!(bench.set(json!({"black_bar_detect": true}), &top)[0].0 > bar + 20);
    assert!(bench.set(json!({"strategy": "fixed", "depth": 50}), &top)[0].0 > bar + 20);
    // the darker and the brighter half of the same places
    let half = [Region(0.0, 0.0, 1.0, 1.0); 4];
    let by = |bench: &mut Bench, strategy: &str| bench.set(json!({"strategy": strategy}), &half)[0].0;
    let (mean, percentile) = (by(&mut bench, "mapped"), by(&mut bench, "percentile"));
    assert!((60..200).contains(&mean) && percentile > mean, "{mean} {percentile}");
    by(&mut bench, "dominant");
    by(&mut bench, "adaptive");
}

#[test]
fn the_preview_tries_a_blur_without_touching_the_lights() {
    let mut bench = two_displays();
    assert_eq!(bench.sampler.preview(None).unwrap(), None);
    bench.paint(|x, _| if (64..96).contains(&x) { RED } else { BLACK });
    let colours = bench.show();
    let (sharp, soft) = (bench.preview(Some(0.0)), bench.preview(Some(10.0)));
    assert_eq!((sharp.width, sharp.height), (640, 640));
    assert!(red_at(&soft, 352, 320) > red_at(&sharp, 352, 320));
    assert_eq!(bench.preview(None), sharp);
    assert_eq!((&bench.sampler.colours, bench.sampler.passes), (&colours, 1));
    bench.set(json!({"blur": 10}), &quarters());
    assert_eq!(bench.preview(None), soft);
    // fine detail is mixed, not repeated
    bench.paint(|x, _| if x % 2 == 1 { WHITE } else { BLACK });
    bench.show();
    let mixed = bench.preview(Some(10.0));
    let all: Vec<u8> = (160..480).map(|x| red_at(&mixed, x, 320)).collect();
    let (low, high) = (*all.iter().min().unwrap(), *all.iter().max().unwrap());
    assert!(high - low <= 20 && low >= 100 && high <= 155, "{low} {high}");
}

#[test]
fn pathwefts_own_effect_gets_the_plain_picture() {
    let mut bench = two_displays();
    assert_eq!(bench.sampler.grid(2, 2).unwrap(), None);
    bench.show();
    bench.set(json!({"brightness": 0, "saturation": 0}), &quarters());
    assert_eq!(bench.sampler.grid(2, 2).unwrap().unwrap(), [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0]);
    assert_eq!(bench.sampler.grid(4, 1).unwrap().unwrap()[..3], [127, 0, 127]);
    for (columns, rows) in [(0, 1), (65, 1), (1, 37)] {
        assert!(bench.sampler.grid(columns, rows).is_err());
    }
}
