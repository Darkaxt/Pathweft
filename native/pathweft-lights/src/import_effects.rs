//! AMB-28, AMB-31: the effects that the present Ambilight has given to lights that do not follow the screen, as ours.
use crate::devices::effect::{LEDS, STORED};
use serde_json::{json, Map, Value};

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
/// Its numbers for the ways.
const WAYS: [&str; 4] = ["left", "right", "up", "down"];
/// Its number for colours that are left to the light.
const RANDOM: u64 = 3;

/// It keeps them with red in the lowest byte.
fn colours(of: &Value) -> Vec<String> {
    let hex = |n: u64| format!("{:02X}{:02X}{:02X}", n & 255, n >> 8 & 255, n >> 16 & 255);
    of.as_array().into_iter().flatten().filter_map(Value::as_u64).map(hex).collect()
}

/// `None`: ours has nothing like it.
fn effect(light: &str, mode: &Value) -> Option<Value> {
    let name = mode["name"].as_str()?;
    let number = |key: &str| mode[key].as_f64().unwrap_or(0.0);
    let leds = colours(&mode["led_colors"]);
    let kind = light.split('-').next().unwrap_or(light);
    let known = |all: &[(&'static str, &'static str)]| all.iter().find(|(theirs, _)| *theirs == name).map(|(_, ours)| ours.to_string());
    let (id, speeds) = match kind {
        _ if name == "Direct" => (Some(LEDS.to_owned()).filter(|_| !leds.is_empty()), 0.0),
        "logitech" => (known(&LOGITECH), 100.0),
        "corsair" => (known(&CORSAIR), 3.0),
        "govee" => (known(&[("Static", "static")]), 0.0),
        "nanoleaf" => (Some(name.to_owned()), 0.0),
        "qmk" => (known(&[("Hardware", STORED)]), 0.0),
        _ => (None, 0.0),
    };
    let id = id?;
    let (slow, fast) = (number("speed_min"), number("speed_max"));
    // 0: the middle one
    let speed = if speeds > 0.0 && slow != fast { (1.0 + (number("speed") - slow) / (fast - slow) * (speeds - 1.0)).round().clamp(1.0, speeds) as u8 } else { 0 };
    let most = number("brightness_max");
    let brightness = if most > number("brightness_min") { (number("brightness") / most * 100.0).round().clamp(0.0, 100.0) as u8 } else { 100 };
    let mut own = if mode["color_mode"] == RANDOM { Vec::new() } else { colours(&mode["colors"]) };
    own.truncate(8);
    let way = mode["direction"].as_u64().and_then(|n| WAYS.get(n as usize)).copied().unwrap_or_default();
    let leds = if id == LEDS { leds } else { Vec::new() };
    Some(json!({"id": id, "speed": speed, "brightness": brightness, "colours": own, "leds": leds, "direction": way}))
}

/// What is to be stored for them. A light that showed an effect no longer follows the screen in `layout`, which has our names.
pub(super) fn taken_over(of: &Value, names: &[(String, String)], layout: &mut [Value]) -> Map<String, Value> {
    let mut all = Map::new();
    for (theirs, ours) in names {
        let Some(one) = of.get(theirs).filter(|one| one["owner"] == "hardware") else { continue };
        for light in layout.iter_mut().filter(|l| l["id"] == **ours) {
            light["enabled"] = json!(false);
        }
        // one for the whole light; the kinds we know have no other
        let mode = one["modes"].as_array().into_iter().flatten().find(|m| m["zone"].as_i64().unwrap_or(-1) < 0);
        if let Some(choice) = mode.and_then(|m| effect(ours, m)) {
            all.insert(ours.clone(), json!({"choice": choice, "hold": choice["id"] == LEDS, "v": 2, "sent": "no"}));
        }
    }
    all
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn effects_come_with_our_names_and_ranges() {
        let mode = |name: &str| {
            json!({"index": 3, "zone": -1, "name": name, "speed": 1000, "speed_min": 20000, "speed_max": 1000, "brightness": 50,
                "brightness_min": 1, "brightness_max": 100, "direction": 1, "color_mode": 2, "colors": [0x0000FF, 0x332211]})
        };
        let wave = effect("logitech", &mode("Color Wave")).unwrap();
        assert_eq!(wave, json!({"id": "wave", "speed": 100, "brightness": 50, "colours": ["FF0000", "112233"], "leds": [], "direction": "right"}));
        assert_eq!(effect("corsair", &mode("ColorPulse")).unwrap()["speed"], 3);
        let mut random = mode("Rain");
        random["color_mode"] = json!(3);
        assert_eq!(effect("corsair", &random).unwrap()["colours"], json!([]));
        assert_eq!(effect("nanoleaf-1", &mode("Northern Lights")).unwrap()["id"], "Northern Lights");
        assert_eq!(effect("qmk", &mode("Hardware")).unwrap()["id"], STORED);
        assert!(effect("corsair", &mode("Something")).is_none() && effect("lenovo", &mode("Rain")).is_none());
        let mut direct = mode("Direct");
        assert!(effect("logitech", &direct).is_none(), "no colours are known");
        direct["led_colors"] = json!([255, 0]);
        let direct = effect("logitech", &direct).unwrap();
        assert_eq!((&direct["id"], &direct["leds"]), (&json!(LEDS), &json!(["FF0000", "000000"])));
    }

    #[test]
    fn only_lights_with_an_effect_stop_following() {
        let names = [("Logitech", "logitech"), ("Corsair", "corsair"), ("Legion", "lenovo")].map(|(a, b)| (a.to_owned(), b.to_owned()));
        let mut layout = ["logitech", "corsair", "lenovo"].map(|id| json!({"id": id, "enabled": true}));
        let old = json!({
            "Logitech": {"owner": "hardware", "modes": [{"zone": -1, "name": "Off"}]},
            "Corsair": {"owner": "ambience", "modes": [{"zone": -1, "name": "Rain"}]},
            "Legion": {"owner": "hardware", "modes": [{"zone": -1, "name": "Rain"}]},
        });
        let all = taken_over(&old, &names, &mut layout);
        assert_eq!(all.keys().collect::<Vec<_>>(), ["logitech"]);
        assert_eq!((&all["logitech"]["choice"]["id"], &all["logitech"]["sent"]), (&json!("off"), &json!("no")));
        assert_eq!(layout.map(|l| l["enabled"].clone()), [json!(false), json!(true), json!(false)]);
    }
}
