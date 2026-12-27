//! AMB-17, AMB-18: at the first start, what LightBulb and Awake of PowerToys have stored counts here too, as it did in the light
//! program before this one. Their files are only read.
use crate::{awake, log::Log, screen, store::Store};
use serde_json::{json, Value};
use std::{fs, io, path::PathBuf};

/// Where the settings of the two are.
#[derive(Default)]
pub struct Others {
    pub lightbulb: Option<PathBuf>,
    pub awake: Option<PathBuf>,
}

impl Others {
    pub fn of_this_user() -> Self {
        let below = |folder: &str, file: &str| std::env::var_os(folder).map(|f| PathBuf::from(f).join(file));
        Self { lightbulb: below("APPDATA", "LightBulb/Settings.json"), awake: below("LOCALAPPDATA", "Microsoft/PowerToys/Awake/settings.json") }
    }
}

/// `None`: there is no such file.
fn read(path: Option<&PathBuf>) -> io::Result<Option<Value>> {
    let Some(path) = path else { return Ok(None) };
    let data = match fs::read(path) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        other => other?,
    };
    Ok(Some(serde_json::from_slice(data.strip_prefix(b"\xef\xbb\xbf").unwrap_or(&data))?))
}

fn warm(all: &Value) -> io::Result<Value> {
    let mut ours = screen::taken_over(&json!({"settings": all}))?;
    ours["imported"] = json!(true);
    Ok(ours)
}

fn kept_awake(all: &Value) -> io::Result<Value> {
    let theirs = &all["properties"];
    let mut ours = json!({"keep_screen_on": theirs["keepDisplayOn"] == true, "imported_preferences": true});
    let fits = |(label, seconds): &(&String, &Value)| (1..=100).contains(&label.len()) && seconds.as_u64().is_some_and(|s| (1..=u64::from(u32::MAX)).contains(&s));
    let times: Vec<Value> = theirs["customTrayTimes"].as_object().into_iter().flatten().filter(fits).map(|(label, seconds)| json!({"label": label, "seconds": seconds})).collect();
    if !times.is_empty() {
        ours["intervals"] = json!(times);
    }
    awake::taken_over(&ours)
}

/// Only for a part of which nothing is stored here yet. What cannot be read is noted in the log, and the part begins as usual.
pub fn take(others: &Others, store: &mut Store, log: &Log) {
    let mut one = |part: &'static str, path: Option<&PathBuf>, ours: fn(&Value) -> io::Result<Value>| {
        if store.get(part).is_some() {
            return;
        }
        let done = read(path).and_then(|all| all.map_or(Ok(false), |all| store.set(part, ours(&all)?).map(|()| true)));
        match done {
            Ok(true) => log.write("taken_over", json!({"part": part})),
            Ok(false) => {}
            Err(e) => log.write("taken_over", json!({"part": part, "error": e.to_string()})),
        }
    };
    one("screen", others.lightbulb.as_ref(), warm);
    one("awake", others.awake.as_ref(), kept_awake);
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::Scratch;

    #[test]
    fn the_first_start_takes_over_both_and_later_ones_neither() {
        let scratch = Scratch::new("inherit");
        let others = Others { lightbulb: Some(scratch.0.join("bulb.json")), awake: Some(scratch.0.join("awake.json")) };
        let log = Log::new(scratch.0.join("logs").join("lights.jsonl"));
        let mut store = scratch.store();
        take(&others, &mut store, &log);
        assert!(store.get("screen").is_none() && store.get("awake").is_none(), "no such programs");

        fs::write(scratch.0.join("bulb.json"), b"\xef\xbb\xbf{\"NightConfiguration\": {\"Temperature\": 3400, \"Brightness\": 0.7}, \"IsAutoUpdateEnabled\": true}").unwrap();
        let times = json!({"A film": 9000, "": 5, "Never": 0, "Odd": "x"});
        fs::write(scratch.0.join("awake.json"), json!({"properties": {"keepDisplayOn": true, "mode": 1, "customTrayTimes": times}}).to_string()).unwrap();
        take(&others, &mut store, &log);
        let (screen, awake) = (store.get("screen").unwrap().clone(), store.get("awake").unwrap().clone());
        assert_eq!((&screen["settings"]["NightConfiguration"]["Temperature"], &screen["imported"], &screen["managed"]), (&json!(3400), &json!(true), &json!(false)));
        assert!(screen["settings"].get("IsAutoUpdateEnabled").is_none());
        assert_eq!(awake["intervals"], json!([{"label": "A film", "seconds": 9000}]));
        assert_eq!((&awake["keep_screen_on"], &awake["mode"], &awake["imported"]), (&json!(true), &json!("automatic"), &json!(true)));
        let status = awake::Awake::new(&store, Box::new(awake::tests::Fake::default())).unwrap().status();
        assert_eq!(status["imported"], true, "it is said");

        fs::write(scratch.0.join("bulb.json"), b"{}").unwrap();
        take(&others, &mut store, &log);
        assert_eq!(store.get("screen"), Some(&screen), "ours count from now on");
    }

    #[test]
    fn what_cannot_be_read_changes_nothing() {
        let scratch = Scratch::new("inherit-broken");
        let others = Others { lightbulb: Some(scratch.0.join("bulb.json")), awake: None };
        let log = Log::new(scratch.0.join("logs").join("lights.jsonl"));
        let mut store = scratch.store();
        for broken in ["{", r#"{"DayConfiguration": {"Temperature": 3, "Brightness": 1}}"#] {
            fs::write(scratch.0.join("bulb.json"), broken).unwrap();
            take(&others, &mut store, &log);
            assert!(store.get("screen").is_none(), "{broken}");
        }
    }
}
