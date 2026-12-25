//! AMB-17: shortcuts as text, like Ctrl+Alt+Up, and as the numbers Windows wants. LightBulb's own form, an object with the
//! numbers of its keys, is read too, because settings that were taken over from it still have it.
use crate::config::refused;
use serde_json::Value;
use std::io;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    HOT_KEY_MODIFIERS, MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN, VK_DOWN, VK_F1, VK_LEFT, VK_RIGHT, VK_SPACE, VK_UP,
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Shortcut {
    pub held: HOT_KEY_MODIFIERS,
    pub key: u32,
}

/// The settings' names, and what each does.
pub const NAMES: [&str; 7] = [
    "ToggleHotKey",
    "FocusWindowHotKey",
    "IncreaseTemperatureOffsetHotKey",
    "DecreaseTemperatureOffsetHotKey",
    "IncreaseBrightnessOffsetHotKey",
    "DecreaseBrightnessOffsetHotKey",
    "ResetConfigurationOffsetHotKey",
];

/// The same in words.
pub const WORDS: [&str; 7] = ["warm screen on or off", "show the page", "cooler", "warmer", "brighter", "dimmer", "back to the schedule"];

fn unknown() -> io::Error {
    refused("a shortcut needs a letter, a digit, an arrow, Space or a function key")
}

fn key(name: &str) -> Option<u32> {
    let arrows = [("Up", VK_UP), ("Down", VK_DOWN), ("Left", VK_LEFT), ("Right", VK_RIGHT), ("Space", VK_SPACE)];
    if let Some((_, key)) = arrows.iter().find(|(n, _)| n.eq_ignore_ascii_case(name)) {
        return Some(u32::from(*key));
    }
    if let [one] = name.as_bytes() {
        return one.is_ascii_alphanumeric().then(|| u32::from(one.to_ascii_uppercase()));
    }
    let number: u32 = name.strip_prefix(['F', 'f'])?.parse().ok()?;
    (1..=24).contains(&number).then(|| u32::from(VK_F1) + number - 1)
}

/// The numbers of Avalonia's PhysicalKey, which are neither those of Windows nor of USB.
fn avalonia(number: u64) -> Option<u32> {
    let number = u32::try_from(number).ok()?;
    Some(match number {
        6..=15 => u32::from(b'0') + number - 6,
        20..=45 => u32::from(b'A') + number - 20,
        107..=130 => u32::from(VK_F1) + number - 107,
        63 => VK_SPACE.into(),
        80 => VK_DOWN.into(),
        81 => VK_LEFT.into(),
        82 => VK_RIGHT.into(),
        83 => VK_UP.into(),
        _ => return None,
    })
}

fn modifier(name: &str) -> Option<HOT_KEY_MODIFIERS> {
    Some(match name.to_ascii_lowercase().as_str() {
        "ctrl" | "control" => MOD_CONTROL,
        "alt" => MOD_ALT,
        "shift" => MOD_SHIFT,
        "win" | "meta" => MOD_WIN,
        _ => return None,
    })
}

/// `None`: no shortcut is set.
pub fn read(of: Option<&Value>) -> io::Result<Option<Shortcut>> {
    match of {
        None | Some(Value::Null) => Ok(None),
        Some(Value::String(text)) if text.trim().is_empty() => Ok(None),
        Some(Value::String(text)) => {
            let mut parts: Vec<&str> = text.split('+').map(str::trim).collect();
            let key = parts.pop().and_then(key).ok_or_else(unknown)?;
            let held = parts.into_iter().map(modifier).try_fold(0, |all, one| Some(all | one?)).ok_or_else(unknown)?;
            Ok(Some(Shortcut { held, key }))
        }
        Some(of @ Value::Object(_)) => {
            let key = match &of["Key"] {
                Value::Null => return Ok(None),
                Value::Number(n) if n.as_u64() == Some(0) => return Ok(None),
                Value::Number(n) => n.as_u64().and_then(avalonia),
                Value::String(name) => key(name.trim_start_matches("Key").trim_start_matches("Digit").trim_start_matches("Arrow")),
                _ => None,
            };
            let held = match &of["Modifiers"] {
                Value::Number(n) => n.as_u64().and_then(|n| u32::try_from(n).ok()).filter(|n| *n <= 15),
                Value::String(names) => names.split([',', ' ', '|']).filter(|n| !n.is_empty() && *n != "None").map(modifier).try_fold(0, |all, one| Some(all | one?)),
                _ => Some(0),
            };
            Ok(Some(Shortcut { held: held.ok_or_else(unknown)?, key: key.ok_or_else(unknown)? }))
        }
        _ => Err(unknown()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn shortcuts_are_read_from_text_and_from_the_older_form() {
        let is = |of: Value, held, key| assert_eq!(read(Some(&of)).unwrap(), Some(Shortcut { held, key }), "{of}");
        is(json!("Ctrl+Alt+Up"), MOD_CONTROL | MOD_ALT, 0x26);
        is(json!("Meta+Shift+k"), MOD_WIN | MOD_SHIFT, 0x4B);
        is(json!("F13"), 0, 0x7C);
        is(json!("Alt+7"), MOD_ALT, 0x37);
        is(json!({"Key": 20, "Modifiers": 3}), 3, 0x41);
        is(json!({"Key": 83, "Modifiers": 1}), 1, 0x26);
        is(json!({"Key": "KeyB", "Modifiers": "Control, Shift"}), MOD_CONTROL | MOD_SHIFT, 0x42);
        for none in [json!(""), json!(null), json!({"Key": 0, "Modifiers": 0}), json!({})] {
            assert_eq!(read(Some(&none)).unwrap(), None, "{none}");
        }
        for bad in [json!("Ctrl+"), json!("Ctrl+Home"), json!("Hyper+A"), json!("F25"), json!({"Key": 5}), json!(5)] {
            assert!(read(Some(&bad)).is_err(), "{bad}");
        }
    }
}
