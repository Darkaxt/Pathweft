//! AMB-19, AMB-26: how a light describes itself to the light map: its name, the names and groups of its single lights, and where
//! they are at first. After `deviceSamples` and `defaultLayout` of Darkaxt/OpenRGB-Ambient at 2fb7f47.
use crate::config::{Place, Region};
use serde_json::{json, Value};

/// The keys of the supported keyboards.
const KEYS: &str = include_str!("keys.txt");

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Plan {
    pub name: String,
    /// One for each light.
    pub leds: Vec<String>,
    pub regions: Vec<Region>,
    pub groups: Vec<Group>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Group {
    pub id: &'static str,
    pub name: &'static str,
    pub first: usize,
    pub count: usize,
}

/// A part of the picture: left, top, width.
type Area = (f32, f32, f32);
const KEYBOARD: Area = (0.25, 0.70, 0.50);
const LAPTOP: Area = (0.0, 0.55, 0.25);
const MOUSE: Area = (0.80, 0.75, 0.20);

fn around(x: f32, y: f32, width: f32, height: f32) -> Region {
    let edge = |n: f32| n.clamp(0.0, 1.0);
    Region(edge(x - width / 2.0), edge(y - height / 2.0), edge(x + width / 2.0), edge(y + height / 2.0))
}

/// `count` lights in a row that goes from (x, y) by (dx, dy).
fn row(count: usize, (x, y): (f32, f32), (dx, dy): (f32, f32), (width, height): (f32, f32)) -> Vec<Region> {
    (0..count).map(|i| (i as f32 + 0.5) / count as f32).map(|t| around(x + t * dx, y + t * dy, width, height)).collect()
}

fn section(name: &str) -> impl Iterator<Item = &'static str> + use<> {
    let head = format!("[{name}]");
    KEYS.lines().skip_while(move |l| *l != head).skip(1).take_while(|l| !l.starts_with('[') || l.len() == 1)
}

fn numbered(count: usize, name: impl Fn(usize) -> String) -> Vec<String> {
    (1..=count).map(name).collect()
}

/// One row over the whole keyboard, for keys whose place is not known.
fn along(count: usize, (left, top, width): Area) -> Vec<Region> {
    row(count, (left, top + (1.0 - top) / 2.0), (width, 0.0), (width / count.max(1) as f32, 1.0 - top))
}

/// Puts each key where it is on the keyboard; a wide key lies in the middle of its places.
fn keys(regions: &mut [Region], grid: &[Option<usize>], columns: usize, (left, top, width): Area) {
    let (rows, height) = (grid.len() / columns, 1.0 - top);
    let mut places = vec![(0.0, 0.0, 0.0); regions.len()];
    for (i, key) in grid.iter().enumerate() {
        if let Some(p) = key.and_then(|k| places.get_mut(k)) {
            p.0 += ((i % columns) as f32 + 0.5) / columns as f32;
            p.1 += ((i / columns) as f32 + 0.5) / rows as f32;
            p.2 += 1.0;
        }
    }
    for (region, (x, y, n)) in regions.iter_mut().zip(places).filter(|(_, p)| p.2 > 0.0) {
        *region = around(left + width * x / n, top + height * y / n, width / columns as f32, height / rows as f32);
    }
}

fn grid(name: &str) -> Vec<Option<usize>> {
    section(name).flat_map(str::split_whitespace).map(|n| n.parse().ok()).collect()
}

impl Plan {
    fn new(name: &str, leds: Vec<String>, regions: Vec<Region>, groups: Vec<Group>) -> Self {
        Self { name: name.to_owned(), leds, regions, groups }
    }

    fn one_group(name: &str, leds: Vec<String>, regions: Vec<Region>) -> Self {
        let groups = vec![Group { id: "all", name: "All", first: 0, count: leds.len() }];
        Self::new(name, leds, regions, groups)
    }

    /// A light nothing more is known of: a row along the lower edge.
    pub fn strip(name: &str, count: usize) -> Self {
        let width = 1.0 / count.max(1) as f32;
        Self::one_group(name, numbered(count, |n| format!("Light {n}")), row(count, (0.0, 0.96), (1.0, 0.0), (width, 0.08)))
    }

    pub fn k95() -> Self {
        let leds: Vec<String> = section("corsair names").map(str::to_owned).collect();
        let (left, top, width) = KEYBOARD;
        let mut regions = along(120, KEYBOARD);
        keys(&mut regions, &grid("corsair grid"), 24, KEYBOARD);
        regions.extend(row(19, (left, top), (width, 0.0), (width / 19.0, 0.04)));
        let groups = vec![Group { id: "keys", name: "Keyboard", first: 0, count: 120 }, Group { id: "lightbar", name: "Light bar", first: 120, count: 19 }];
        Self::new("Corsair K95 RGB Platinum", leds, regions, groups)
    }

    pub fn q6() -> Self {
        let leds: Vec<String> = section("qmk names").map(str::to_owned).collect();
        let mut regions = along(leds.len(), KEYBOARD);
        keys(&mut regions, &grid("qmk grid"), 21, KEYBOARD);
        Self::one_group("Keychron Q6 HE ISO", leds, regions)
    }

    /// `ids`: the keyboard's own numbers of its lights, `keys_count` keys, then `front` lights at the edge, then others.
    pub fn laptop(ids: &[u16], keys_count: usize, front: usize, grid: &[Option<usize>], columns: usize) -> Self {
        let known: Vec<(u16, &str)> = section("lenovo names").filter_map(|l| l.split_once(' ')).filter_map(|(id, n)| Some((id.parse().ok()?, n))).collect();
        let name = |(i, id): (usize, &u16)| match i {
            _ if i >= keys_count + front => format!("Light {id}"),
            _ if i >= keys_count => format!("Front {}", i - keys_count + 1),
            _ => known.iter().find(|(k, _)| k == id).map_or_else(|| format!("Key {id}"), |(_, n)| (*n).to_owned()),
        };
        let (left, _, width) = LAPTOP;
        let mut regions = along(keys_count, LAPTOP);
        keys(&mut regions, grid, columns, LAPTOP);
        regions.extend(row(front, (left, 0.98), (width, 0.0), (width / front.max(1) as f32, 0.04)));
        let others = ids.len().saturating_sub(keys_count + front);
        regions.extend(vec![around(left + width / 2.0, 0.98, 0.04, 0.04); others]);
        let groups = [("keys", "Laptop keyboard", 0, keys_count), ("front", "Laptop front", keys_count, front), ("aux", "Laptop, other lights", keys_count + front, others)];
        let groups = groups.into_iter().filter(|g| g.3 > 0).map(|(id, name, first, count)| Group { id, name, first, count }).collect();
        Self::new("Lenovo Legion", ids.iter().enumerate().map(name).collect(), regions, groups)
    }

    pub fn mouse(count: usize) -> Self {
        Self::one_group("Logitech mouse", numbered(count, |n| format!("Light {n}")), along(count, MOUSE))
    }

    /// A light of `count` lights behind the display, or a pair of bars beside it.
    pub fn govee(model: &str, count: usize) -> Self {
        let name = format!("Govee {model}");
        let led = |n| format!("Light {n}");
        match (model, count) {
            ("H6609", 20) => {
                let mut regions = row(3, (0.04, 1.0), (0.0, -1.0), (0.08, 1.0 / 3.0));
                regions.extend(row(7, (0.0, 0.04), (1.0, 0.0), (1.0 / 7.0, 0.08)));
                regions.extend(row(4, (0.96, 0.0), (0.0, 1.0), (0.08, 0.25)));
                regions.extend(row(6, (1.0, 0.96), (-1.0, 0.0), (1.0 / 6.0, 0.08)));
                let groups = [("left", "Left", 0, 3), ("top", "Top", 3, 7), ("right", "Right", 10, 4), ("bottom", "Bottom", 14, 6)];
                let groups = groups.map(|(id, name, first, count)| Group { id, name, first, count });
                Self::new(&name, numbered(20, led), regions, groups.into())
            }
            ("H8048", 20) => {
                let mut regions = row(10, (0.04, 1.0), (0.0, -1.0), (0.08, 0.1));
                regions.extend(row(10, (0.96, 1.0), (0.0, -1.0), (0.08, 0.1)));
                let groups = [("left", "Left bar", 0, 10), ("right", "Right bar", 10, 10)];
                let groups = groups.map(|(id, name, first, count)| Group { id, name, first, count });
                Self::new(&name, numbered(20, |n| format!("{} bar {}", if n > 10 { "Right" } else { "Left" }, (n - 1) % 10 + 1)), regions, groups.into())
            }
            _ => Self::strip(&name, count),
        }
    }

    /// The entry in the light map a light starts with.
    pub fn json(&self, id: &str) -> Value {
        let regions: Vec<[f32; 4]> = self.regions.iter().map(|r| [r.0, r.1, r.2, r.3]).collect();
        let groups: Vec<Value> = self.groups.iter().map(|g| json!({"id": g.id, "name": g.name, "first": g.first, "count": g.count, "enabled": true})).collect();
        json!({"id": id, "name": self.name, "led_names": self.leds, "regions": regions, "groups": groups, "enabled": true})
    }

    pub fn fits(&self, place: &Place) -> bool {
        self.leds.len() == place.regions.len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::config::read_map;

    #[test]
    fn every_family_has_a_name_and_a_place_for_each_light() {
        // three keys, two lights at the front, one elsewhere; the second key is two places wide
        let laptop = Plan::laptop(&[1, 85, 999, 11, 12, 1501], 3, 2, &[Some(0), Some(1), Some(1), Some(2)], 4);
        assert_eq!(laptop.leds, ["Escape", "Caps Lock", "Key 999", "Front 1", "Front 2", "Light 1501"]);
        assert!((laptop.regions[1].centre().0 - 0.125).abs() < 1e-6);
        let all = [Plan::k95(), Plan::q6(), laptop, Plan::mouse(8), Plan::govee("H6609", 20), Plan::govee("H8048", 20), Plan::govee("H1", 5), Plan::strip("Strip", 48)];
        for (plan, count) in all.iter().zip([139, 109, 6, 8, 20, 20, 5, 48]) {
            assert_eq!((plan.leds.len(), plan.regions.len()), (count, count), "{}", plan.name);
            assert_eq!(plan.groups.iter().map(|g| g.count).sum::<usize>(), count, "{}", plan.name);
            assert!(plan.leds.iter().all(|n| !n.is_empty()), "{}", plan.name);
            // the map reads what the plan writes: every place lies in the picture
            let map = read_map(&json!([plan.json("x")])).unwrap();
            assert!(plan.fits(&map[0]) && map[0].enabled, "{}", plan.name);
        }
    }

    #[test]
    fn keys_lie_where_they_are_on_the_keyboard() {
        let q6 = Plan::q6();
        let at = |name: &str| q6.regions[q6.leds.iter().position(|n| n == name).unwrap()].centre();
        assert!(at("Esc").0 < at("F12").0 && at("Esc").1 < at("Left Ctrl").1 && at("Num Enter").0 > at("Right").0);
        assert!((at("Esc").0 - (0.25 + 0.5 / 42.0)).abs() < 1e-6 && (at("Esc").1 - 0.725).abs() < 1e-6);
        let k95 = Plan::k95();
        assert_eq!((k95.leds[0].as_str(), k95.leds[138].as_str()), ("Escape", "Light Bar 19"));
        assert!(k95.regions[120..].iter().all(|r| r.1 < 0.71));
    }

    #[test]
    fn lights_behind_the_display_go_around_it() {
        let ring = Plan::govee("H6609", 20);
        let at = |i: usize| ring.regions[i].centre();
        assert!(at(0).1 > at(2).1 && at(3).0 < at(9).0 && at(10).1 < at(13).1 && at(14).0 > at(19).0);
    }
}
