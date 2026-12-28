//! AMB-28, AMB-31: the effects that the present Ambilight has given to lights that do not follow the screen, as ours.
use crate::{
    control::chosen,
    devices::{corsair::STEPS, effect::{Choice, LEDS, STORED}, Rgb},
    map,
};
use serde_json::{json, Map, Value};
use std::hash::{DefaultHasher, Hash, Hasher};

/// Its names for the effects of each kind of light, and ours.
const LOGITECH: [(&str, &str); 10] = [
    ("Off", "off"),
    ("Static", "static"),
    ("Breathing", "breathing"),
    ("Spectrum Cycle", "cycle"),
    ("Color Wave", "wave"),
    ("Ripple", "ripple"),
    ("Audio Visualizer", "sound"),
    ("Decomposition", "decomposition"),
    ("Signature 1", "signature_1"),
    ("Signature 2", "signature_2"),
];
const CORSAIR: [(&str, &str); 9] = [
    ("ColorPulse", "pulse"),
    ("ColorShift", "shift"),
    ("ColorWave", "wave"),
    ("RainbowWave", "rainbow_wave"),
    ("Rain", "rain"),
    ("Spiral", "spiral"),
    ("TypeKey", "type_key"),
    ("TypeRipple", "type_ripple"),
    ("Visor", "visor"),
];
/// Its numbers for the ways, and a mouse's names for the last two.
const WAYS: [&str; 6] = ["left", "right", "up", "down", "out", "in"];
/// Its numbers for where the colours come from.
const PER_LED: u64 = 1;
const RANDOM: u64 = 3;
/// The effects that the laptop's keyboard keeps in its own memory, where Pathweft reads them.
const KEPT: [&str; 12] = [
    "Screw Rainbow",
    "Rainbow Wave",
    "Color Change",
    "Color Pulse",
    "Color Wave",
    "Smooth",
    "Rain",
    "Ripple",
    "Audio Bounce Lighting",
    "Audio Ripple Lighting",
    "Static",
    "Type Lighting",
];

/// It keeps them with red in the lowest byte.
fn colours(of: &Value) -> Vec<Rgb> {
    let one = |n: u64| Rgb((n & 255) as u8, (n >> 8 & 255) as u8, (n >> 16 & 255) as u8);
    of.as_array().into_iter().flatten().filter_map(Value::as_u64).map(one).collect()
}

/// A value of one range in another. Equal ends: as it is.
fn moved(n: f64, (low, high): (f64, f64), (first, last): (f64, f64)) -> u8 {
    let at = if (low, high) == (first, last) { n } else { first + (n - low) / (high - low) * (last - first) };
    at.round().clamp(first, last) as u8
}

/// `kind`: of our light, which has `leds` in the light map. `None`: ours has nothing that looks the same.
fn effect(kind: &str, mode: &Value, leds: usize) -> Option<Choice> {
    let name = mode["name"].as_str()?;
    let number = |key: &str| mode[key].as_f64().unwrap_or(0.0);
    let known = |all: &[(&'static str, &'static str)]| all.iter().find(|(theirs, _)| *theirs == name).map(|(_, ours)| *ours);
    // the steps of its speed and of its brightness
    let (id, speeds, most) = match kind {
        _ if name == "Direct" => (Some(LEDS), 0, 100),
        "logitech" => (known(&LOGITECH), 100, 100),
        "corsair" => (known(&CORSAIR), STEPS, STEPS),
        "govee" => (known(&[("Static", "static")]), 0, 100),
        "nanoleaf" => (Some(name), 0, 100),
        "qmk" => (known(&[("Hardware", STORED)]), 0, 100),
        _ => (None, 0, 0),
    };
    let mut id = id?;
    let each = colours(&mode["led_colors"]);
    let mut own = if mode["color_mode"] == RANDOM { Vec::new() } else { colours(&mode["colors"]) };
    if mode["color_mode"] == PER_LED && id != LEDS {
        let first = *each.first()?; // which colours it had is not known
        if each.iter().all(|c| *c == first) {
            own = vec![first];
        } else if id == "static" {
            id = LEDS;
        } else {
            return None;
        }
    }
    if id == LEDS && (leds == 0 || each.len() != leds) {
        return None;
    }
    let (slow, fast) = (number("speed_min"), number("speed_max"));
    // 0: the middle one
    let speed = if speeds > 0 && slow != fast { moved(number("speed"), (slow, fast), (1.0, speeds.into())) } else { 0 };
    let (dark, bright) = (number("brightness_min"), number("brightness_max"));
    let least = if bright == f64::from(most) { dark } else { 0.0 };
    let brightness = if bright > dark { moved(number("brightness"), (dark, bright), (least, most.into())) } else { most };
    own.truncate(8);
    let direction = mode["direction"].as_u64().and_then(|n| WAYS.get(n as usize)).copied().unwrap_or_default().to_owned();
    Some(Choice { id: id.to_owned(), speed, brightness, colours: own, leds: if id == LEDS { each } else { Vec::new() }, direction, random: false })
}

/// What becomes of the effects.
#[derive(Debug, Default)]
pub(super) struct Taken {
    /// To be stored, by our names.
    pub effects: Map<String, Value>,
    /// Its names of the lights whose effect is not taken over, and of these effects: it has no counterpart, or, with `other`, the light
    /// it was chosen for is not there. Every one that is in the old file is either here, in `effects`, or in the keyboard's memory.
    pub left: Vec<Value>,
    /// Another one when any of the effects or what becomes of it is another. Only this program can compare it.
    pub seal: String,
}

/// A light that showed an effect no longer follows the screen in `layout`, which has our names. `same`: the lights that are still those
/// their effects were chosen for; only their old program can tell.
pub(super) fn taken_over(of: &Value, names: &[(String, String)], same: &[String], layout: &mut [Value]) -> Taken {
    let mut all = Taken::default();
    for (theirs, one) in of.as_object().into_iter().flatten().filter(|(_, one)| one["owner"] == "hardware") {
        let modes = one["modes"].as_array().map_or(&[][..], Vec::as_slice);
        let mut left = |mode: &Value, other: bool| all.left.push(json!({"light": theirs, "effect": mode["name"].as_str().unwrap_or_default(), "other": other}));
        if modes.is_empty() {
            left(&Value::Null, false);
        }
        let Some((_, ours)) = names.iter().find(|(old, _)| old == theirs) else {
            modes.iter().for_each(|mode| left(mode, false));
            continue;
        };
        let mut leds = 0;
        for light in layout.iter_mut().filter(|l| l["id"] == **ours) {
            light["enabled"] = json!(false);
            leds = map::count(light);
        }
        let kind = ours.split('-').next().unwrap_or(ours);
        for mode in modes {
            let whole = mode["zone"].as_i64().unwrap_or(-1) < 0; // none of the lights we know has effects for a zone
            if kind == "lenovo" {
                // the engine shares this keyboard and gives it no effect
                let kept = whole && KEPT.iter().any(|kept| mode["name"] == **kept);
                if !kept || !same.contains(theirs) {
                    left(mode, kept);
                }
                continue;
            }
            match effect(kind, mode, leds).filter(|_| whole) {
                Some(_) if !same.contains(theirs) => left(mode, true),
                Some(choice) => _ = all.effects.insert(ours.clone(), chosen(&choice)),
                None => left(mode, false),
            }
        }
    }
    let mut seal = DefaultHasher::new();
    let old: Vec<_> = of.as_object().into_iter().flatten().filter(|(_, one)| one["owner"] == "hardware").collect();
    json!([old, all.left]).to_string().hash(&mut seal);
    all.seal = format!("{:016x}", seal.finish());
    all
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::devices::effect::Effect;

    fn mode(name: &str) -> Value {
        json!({"index": 3, "zone": -1, "name": name, "speed": 1000, "speed_min": 20000, "speed_max": 1000, "brightness": 50,
            "brightness_min": 1, "brightness_max": 100, "direction": 1, "color_mode": 2, "colors": [0x0000FF, 0x332211]})
    }

    #[test]
    fn effects_come_with_our_names_and_ranges() {
        let wave = effect("logitech", &mode("Color Wave"), 3).unwrap();
        assert_eq!(wave.json(), json!({"id": "wave", "speed": 100, "brightness": 50, "colours": ["FF0000", "112233"], "leds": [], "direction": "right", "random": false}));
        let mut middle = mode("Color Wave");
        middle["direction"] = json!(4);
        assert_eq!(effect("logitech", &middle, 3).unwrap().direction, "out");
        assert_eq!(effect("corsair", &mode("ColorPulse"), 3).unwrap().speed, 3);
        let mut random = mode("Rain");
        random["color_mode"] = json!(3);
        assert!(effect("corsair", &random, 3).unwrap().colours.is_empty());
        assert_eq!(effect("nanoleaf", &mode("Northern Lights"), 3).unwrap().id, "Northern Lights");
        assert_eq!(effect("qmk", &mode("Hardware"), 3).unwrap().id, STORED);
        assert!(effect("corsair", &mode("Something"), 3).is_none());
    }

    /// The keyboard's memory has 0 to 3; a mouse has 1 to 100.
    #[test]
    fn a_brightness_arrives_in_the_lights_own_steps() {
        for level in 0..=3 {
            let mut pulse = mode("ColorPulse");
            (pulse["brightness"], pulse["brightness_min"], pulse["brightness_max"]) = (json!(level), json!(0), json!(3));
            let pulse = effect("corsair", &pulse, 3).unwrap();
            let kind = Effect { speeds: STEPS, brightness: STEPS, colours: 2, random: true, ..Effect::new("pulse", "") };
            assert_eq!((Choice::read(&pulse.json()).unwrap().fitted(&[kind]).unwrap().brightness, pulse.brightness), (level, level));
        }
        let mut faint = mode("Breathing");
        faint["brightness"] = json!(1);
        assert_eq!(effect("logitech", &faint, 3).unwrap().brightness, 1);
        assert_eq!([0.0, 5.0, 10.0].map(|n| moved(n, (0.0, 10.0), (0.0, 100.0))), [0, 50, 100]);
    }

    #[test]
    fn colours_of_single_leds_are_not_lost() {
        let mut each = mode("Direct");
        assert!(effect("logitech", &each, 2).is_none(), "no colours are known");
        each["led_colors"] = json!([255, 0]);
        assert_eq!(effect("logitech", &each, 2).unwrap().leds, [Rgb(255, 0, 0), Rgb(0, 0, 0)]);
        assert!(effect("logitech", &each, 3).is_none(), "the light is another one now");
        (each["color_mode"], each["name"]) = (json!(1), json!("Static"));
        assert_eq!(effect("logitech", &each, 2).unwrap().id, LEDS);
        each["name"] = json!("Breathing");
        assert!(effect("logitech", &each, 2).is_none(), "ours breathes in one colour");
        each["led_colors"] = json!([255, 255]);
        assert_eq!(effect("logitech", &each, 2).unwrap().colours, [Rgb(255, 0, 0)]);
    }

    #[test]
    fn a_light_with_an_effect_stops_following_and_what_has_no_counterpart_is_named() {
        let names = [("Logitech", "logitech"), ("Corsair", "corsair"), ("Keychron", "qmk"), ("Legion", "lenovo"), ("Strip", "nanoleaf-1")].map(|(a, b)| (a.to_owned(), b.to_owned()));
        let mut layout = ["logitech", "corsair", "qmk", "lenovo", "nanoleaf-1"].map(|id| json!({"id": id, "enabled": true, "regions": [[0, 0, 1, 1]]}));
        let old = json!({
            "Logitech": {"owner": "hardware", "modes": [{"zone": -1, "name": "Off"}]},
            "Corsair": {"owner": "ambience", "modes": [{"zone": -1, "name": "Rain"}]},
            "Keychron": {"owner": "hardware", "modes": [{"zone": -1, "name": "New one"}]},
            "Legion": {"owner": "hardware", "modes": [{"zone": -1, "name": "Rain", "brightness": 4, "speed": 2, "color_mode": 2, "colors": [255]}]},
            "Strip": {"owner": "hardware", "modes": [{"zone": 0, "name": "Fire"}, {"zone": 1, "name": "Ice"}]},
        });
        let same = ["Logitech", "Keychron", "Legion"].map(str::to_owned);
        let all = taken_over(&old, &names, &same, &mut layout);
        assert_eq!(all.effects.keys().collect::<Vec<_>>(), ["logitech"]);
        assert_eq!((&all.effects["logitech"]["choice"]["id"], &all.effects["logitech"]["sent"]), (&json!("off"), &json!("no")));
        let left = |light: &str, effect: &str| json!({"light": light, "effect": effect, "other": false});
        assert_eq!(all.left, [left("Keychron", "New one"), left("Strip", "Fire"), left("Strip", "Ice")], "the keyboard's rain is in the keyboard");
        assert_eq!(layout.each_ref().map(|l| l["enabled"].clone()), [false, true, false, false, false].map(|on| json!(on)));

        // one of another light, or of one that is not there, is not given to this one
        let all = taken_over(&old, &names, &[], &mut layout);
        assert!(all.effects.is_empty());
        let other = |light: &str, effect: &str| json!({"light": light, "effect": effect, "other": true});
        assert_eq!(all.left[1..3], [other("Legion", "Rain"), other("Logitech", "Off")], "another keyboard does not have it in its memory either");
    }

    #[test]
    fn no_effect_is_lost_without_being_named() {
        let names = [("Legion".to_owned(), "lenovo".to_owned()), ("Logitech".to_owned(), "logitech".to_owned())];
        let left = |light: &str, effect: &str| json!({"light": light, "effect": effect, "other": false});
        let each = |name: &str| json!({"Legion": {"owner": "hardware", "modes": [{"zone": -1, "name": name, "color_mode": 1, "led_colors": [255]}]}});
        // with as many colours as the keyboard has places: the engine could not show it all the same
        let mut layout = [json!({"id": "lenovo", "enabled": true, "regions": [[0, 0, 1, 1]]})];
        for name in ["Direct", "A later one"] {
            let all = taken_over(&each(name), &names, &["Legion".to_owned()], &mut layout);
            assert_eq!((all.effects.len(), all.left), (0, vec![left("Legion", name)]));
        }
        for name in KEPT {
            assert!(taken_over(&each(name), &names, &["Legion".to_owned()], &mut layout).left.is_empty());
            assert_eq!(taken_over(&each(name), &names, &[], &mut layout).left, [json!({"light": "Legion", "effect": name, "other": true})]);
        }

        let others = json!({
            "Logitech": {"owner": "hardware", "modes": []},
            "Secretlab": {"owner": "hardware"},
            "native-1f": {"owner": "hardware", "modes": [{"zone": 0, "name": "Fire"}, {"zone": 1, "name": "Ice"}]},
            "native-2f": {"owner": "ambience", "modes": [{"zone": -1, "name": "Rain"}]},
        });
        let all = taken_over(&others, &names, &[], &mut []);
        assert_eq!((all.effects.len(), all.left), (0, vec![left("Logitech", ""), left("Secretlab", ""), left("native-1f", "Fire"), left("native-1f", "Ice")]));
    }
}
