//! AMB-44, AMB-47: rescanning absent lights with progress, and named profiles of which lights follow the screen and which
//! effect the others show.
use super::{Answer, House, PART};
use crate::{
    config::{read_map, refused},
    devices::{
        effect::{Choice, LEDS, STORED},
        plan::Plan,
        Info,
    },
    engine::Engine,
    output::Test,
    runner::{Runner, State},
};
use serde_json::{json, Value};
use std::{
    io,
    sync::{
        atomic::{AtomicBool, Ordering::SeqCst},
        Arc, Mutex, PoisonError,
    },
    time::{Duration, Instant},
};

const RESCAN_DEADLINE: Duration = Duration::from_secs(15);

type ProbeResult = (bool, Option<Plan>, Info);

struct Probe {
    id: String,
    done: Arc<AtomicBool>,
    result: Arc<Mutex<Option<ProbeResult>>>,
}

pub(super) struct Rescan {
    total: usize,
    done_static: usize,
    runners: Vec<(Arc<Runner>, u64)>,
    probes: Vec<Probe>,
    deadline: Instant,
}

fn profile_name(of: &Value) -> io::Result<String> {
    let name = of.as_str().map(str::trim).unwrap_or_default();
    let count = name.chars().count();
    if !(1..=100).contains(&count) || name.chars().any(char::is_control) {
        return Err(refused("a profile name has 1 to 100 letters without control characters"));
    }
    Ok(name.to_owned())
}

impl House {
    /// AMB-44: look for every absent light at once (USB and network); open online lights stay untouched.
    pub(super) fn rescan(&mut self, now: Instant) -> io::Result<Answer> {
        if self.rescan.is_some() {
            return Ok(Answer::Ready(json!({"accepted": true})));
        }
        let mut total = 0;
        let mut done_static = 0;
        let mut runners = Vec::new();
        let mut probes = Vec::new();
        for light in &mut self.lights {
            if let Some(runner) = light.runner.as_ref().or(light.chosen.runner.as_ref()) {
                if runner.state().online {
                    continue;
                }
                total += 1;
                let before = runner.attempts();
                runner.look();
                runners.push((runner.clone(), before));
                continue;
            }
            if light.there {
                continue;
            }
            total += 1;
            if let Some(present) = (light.family.there)() {
                light.there = present;
                done_static += 1;
            } else {
                let mut opener = (light.family.open)();
                let done = Arc::new(AtomicBool::new(false));
                let result: Arc<Mutex<Option<ProbeResult>>> = Arc::new(Mutex::new(None));
                let (d, r, signals) = (done.clone(), result.clone(), self.signals.clone());
                let name = format!("rescan-{}", light.family.id);
                let spawned = std::thread::Builder::new().name(name).spawn(move || {
                    let found = match opener() {
                        Ok(Some(dev)) => (true, Some(dev.plan()), dev.info()),
                        _ => (false, None, Info::default()),
                    };
                    *r.lock().unwrap_or_else(PoisonError::into_inner) = Some(found);
                    d.store(true, SeqCst);
                    signals.ring();
                });
                if spawned.is_ok() {
                    probes.push(Probe { id: light.family.id.clone(), done, result });
                } else {
                    done_static += 1;
                }
            }
        }
        if total > done_static {
            self.rescan = Some(Rescan { total, done_static, runners, probes, deadline: now + RESCAN_DEADLINE });
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }

    pub(super) fn poll_rescan(&mut self, now: Instant) {
        let Some(rescan) = &mut self.rescan else { return };
        let mut completed = rescan.done_static;
        for (runner, before) in &rescan.runners {
            if runner.attempts() > *before || runner.state().online || runner.has_ended() {
                completed += 1;
            }
        }
        for probe in &rescan.probes {
            if probe.done.load(SeqCst) {
                completed += 1;
                if let Some((online, plan, info)) = probe.result.lock().unwrap_or_else(PoisonError::into_inner).take() {
                    if let Some(light) = self.lights.iter_mut().find(|l| l.family.id == probe.id) {
                        light.there = online;
                        if let Some(plan) = plan {
                            light.plan = Some(Arc::new(plan));
                        }
                        if !info.is_empty() {
                            light.info = info;
                        }
                    }
                }
            }
        }
        if completed >= rescan.total || now >= rescan.deadline {
            self.rescan = None;
        }
    }

    pub(super) fn rescan_status(&self) -> (bool, u8) {
        let Some(rescan) = &self.rescan else { return (false, 0) };
        if rescan.total == 0 {
            return (false, 0);
        }
        let mut completed = rescan.done_static;
        for (runner, before) in &rescan.runners {
            if runner.attempts() > *before || runner.state().online || runner.has_ended() {
                completed += 1;
            }
        }
        for probe in &rescan.probes {
            if probe.done.load(SeqCst) {
                completed += 1;
            }
        }
        (true, ((completed * 100) / rescan.total).min(100) as u8)
    }

    pub(super) fn profile_names(&self) -> Vec<String> {
        self.store
            .get(PART)
            .and_then(|s| s["profiles"].as_array())
            .into_iter()
            .flatten()
            .filter_map(|p| p["name"].as_str().map(str::to_owned))
            .collect()
    }

    pub(super) fn profile(&mut self, request: &Value, engine: &mut Engine, now: Instant) -> io::Result<Answer> {
        let name = profile_name(&request["name"])?;
        match request["action"].as_str().unwrap_or_default() {
            "profile_save" => self.profile_save(&name),
            "profile_load" => self.profile_load(&name, engine, now),
            "profile_remove" => self.profile_remove(&name),
            _ => Err(refused("this command is not known")),
        }
    }

    fn profile_save(&mut self, name: &str) -> io::Result<Answer> {
        let mut lights = serde_json::Map::new();
        for entry in &self.map {
            let Some(id) = entry["id"].as_str() else { continue };
            let mut groups = serde_json::Map::new();
            for g in entry["groups"].as_array().into_iter().flatten() {
                if let Some(gid) = g["id"].as_str() {
                    groups.insert(gid.to_owned(), json!(g["enabled"] != false));
                }
            }
            let light = self.light(id);
            let effect = light.map_or(Value::Null, |l| l.chosen.json());
            let hold = light.is_some_and(|l| l.chosen.hold);
            lights.insert(id.to_owned(), json!({"enabled": entry["enabled"] != false, "groups": groups, "effect": effect, "hold": hold}));
        }
        let entry = json!({"name": name, "lights": lights});
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        let mut profiles = saved["profiles"].as_array().cloned().unwrap_or_default();
        if let Some(existing) = profiles.iter_mut().find(|p| p["name"] == name) {
            *existing = entry;
        } else {
            profiles.push(entry);
        }
        saved["profiles"] = json!(profiles);
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        Ok(Answer::Ready(json!({"accepted": true, "effect_profiles": self.profile_names()})))
    }

    fn profile_remove(&mut self, name: &str) -> io::Result<Answer> {
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        let mut profiles = saved["profiles"].as_array().cloned().unwrap_or_default();
        let before = profiles.len();
        profiles.retain(|p| p["name"] != name);
        if profiles.len() == before {
            return Err(refused("this profile is not known"));
        }
        saved["profiles"] = json!(profiles);
        self.store.set(PART, saved)?;
        Ok(Answer::Ready(json!({"accepted": true, "effect_profiles": self.profile_names()})))
    }

    fn profile_load(&mut self, name: &str, engine: &mut Engine, _now: Instant) -> io::Result<Answer> {
        if *engine.current_test() != Test::None {
            return Err(refused("cannot load a profile during a test"));
        }
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        let profile = saved["profiles"]
            .as_array()
            .and_then(|all| all.iter().find(|p| p["name"] == name))
            .cloned()
            .ok_or_else(|| refused("this profile is not known"))?;
        let Some(entries) = profile["lights"].as_object() else {
            return Err(refused("the profile is not readable"));
        };
        let mut next_map = self.map.clone();
        let mut planned: Vec<(String, bool, Option<Choice>, bool)> = Vec::new();
        for (id, spec) in entries {
            let Some(map_entry) = next_map.iter_mut().find(|e| e["id"] == **id) else {
                continue; // unknown light: passed over and stays in the profile
            };
            let follows = spec["enabled"].as_bool().unwrap_or(true);
            map_entry["enabled"] = json!(follows);
            if let Some(groups) = spec["groups"].as_object() {
                for g in map_entry["groups"].as_array_mut().into_iter().flatten() {
                    if let Some(on) = g["id"].as_str().and_then(|gid| groups.get(gid)).and_then(Value::as_bool) {
                        g["enabled"] = json!(on);
                    }
                }
            }
            let choice = if spec["effect"].is_null() { None } else { Some(Choice::read(&spec["effect"])?) };
            let holds_family = self.light(id).is_some_and(|l| l.family.holds);
            let hold = choice.as_ref().is_some_and(|c| c.id == LEDS || holds_family && c.id != STORED);
            planned.push((id.clone(), follows, choice, hold));
        }
        read_map(&json!(next_map))?;
        saved["layout"] = json!(next_map);
        if !saved["effects"].is_object() {
            saved["effects"] = json!({});
        }
        for (id, _, choice, hold) in &planned {
            match choice {
                Some(c) => saved["effects"][id] = json!({"choice": c.json(), "hold": hold, "v": 2}),
                None => {
                    if let Some(all) = saved["effects"].as_object_mut() {
                        all.remove(id);
                    }
                }
            }
        }
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        if next_map != self.map {
            self.map = next_map;
            self.revision += 1;
            let _ = self.apply(engine);
        }
        for (id, follows, new_choice, new_hold) in planned {
            let Some(light) = self.lights.iter_mut().find(|l| l.family.id == id) else { continue };
            let same_effect = light.chosen.choice == new_choice;
            (light.chosen.choice, light.chosen.hold) = (new_choice.clone(), new_hold);
            if follows {
                light.chosen.pending = false;
                continue;
            }
            (light.wanted, light.free) = (false, false);
            if let Some(runner) = light.runner.take() {
                engine.remove(&id);
                runner.stop();
                light.there = light.state.online;
                (light.leaving, light.state) = (Some(runner), State::default());
                self.log.write("light", json!({"id": id, "released": true}));
            }
            if let Some(choice) = new_choice {
                // never write a light's memory when the effect is the one it already has
                if !same_effect {
                    if let Some(own) = light.chosen.runner.as_ref().filter(|_| light.leaving.is_none()) {
                        own.play(choice);
                    } else {
                        light.chosen.pending = true;
                    }
                }
            } else {
                light.chosen.pending = false;
            }
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }
}
