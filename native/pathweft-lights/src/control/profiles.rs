//! AMB-44, AMB-47: rescanning absent lights with progress, and named profiles of which lights follow the screen and which
//! effect the others show.
use super::{
    hardware::{Chosen, Sent},
    Answer, House, PART,
};
use crate::{
    config::{read_map, refused},
    devices::{
        effect::{Choice, LEDS, STORED},
        plan::Plan,
        Info,
    },
    engine::Engine,
    map,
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

/// What a profile makes of one light of the map.
struct Planned {
    id: String,
    follows: bool,
    choice: Option<Choice>,
}

type ProbeResult = (bool, Option<Plan>, Info);

struct Probe {
    id: String,
    name: String,
    done: Arc<AtomicBool>,
    result: Arc<Mutex<Option<ProbeResult>>>,
}

pub(super) struct Rescan {
    total: usize,
    done_static: usize,
    runners: Vec<(String, Arc<Runner>, u64)>,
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
        let names: Vec<String> = self
            .lights
            .iter()
            .map(|l| map::find(&self.map, &l.family.id).and_then(|e| e["name"].as_str()).unwrap_or(&l.family.id).to_owned())
            .collect();
        for (light, label) in self.lights.iter_mut().zip(names) {
            if let Some(runner) = light.runner.as_ref().or(light.chosen.runner.as_ref()) {
                if runner.state().online {
                    continue;
                }
                total += 1;
                let before = runner.attempts();
                runner.look();
                runners.push((label, runner.clone(), before));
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
                    probes.push(Probe { id: light.family.id.clone(), name: label, done, result });
                } else {
                    done_static += 1;
                }
            }
        }
        self.log.write("detection_started", json!({"lights": total}));
        if total > done_static {
            self.rescan = Some(Rescan { total, done_static, runners, probes, deadline: now + RESCAN_DEADLINE });
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }

    pub(super) fn poll_rescan(&mut self, now: Instant) {
        let Some(rescan) = &mut self.rescan else { return };
        let mut completed = rescan.done_static;
        for (_, runner, before) in &rescan.runners {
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

    pub(super) fn rescan_status(&self) -> (bool, u8, String) {
        let Some(rescan) = &self.rescan else { return (false, 0, String::new()) };
        if rescan.total == 0 {
            return (false, 0, String::new());
        }
        let mut completed = rescan.done_static;
        let mut current = None;
        for (label, runner, before) in &rescan.runners {
            if runner.attempts() > *before || runner.state().online || runner.has_ended() {
                completed += 1;
            } else if current.is_none() {
                current = Some(label.as_str());
            }
        }
        for probe in &rescan.probes {
            if probe.done.load(SeqCst) {
                completed += 1;
            } else if current.is_none() {
                current = Some(probe.name.as_str());
            }
        }
        (true, ((completed * 100) / rescan.total).min(100) as u8, current.unwrap_or_default().to_owned())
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

    pub(super) fn profile(&mut self, request: &Value, engine: &mut Engine) -> io::Result<Answer> {
        let name = profile_name(&request["name"])?;
        match request["action"].as_str().unwrap_or_default() {
            "profile_save" => self.profile_save(&name, request["replace"].as_bool()),
            "profile_load" if request["check"] == true => {
                let (_, planned) = self.read_profile(&name, engine)?;
                let taken = |p: &&Planned| p.follows || p.choice.as_ref().is_some_and(|c| c.id != STORED);
                Ok(Answer::Ready(json!({"lights": planned.iter().filter(taken).map(|p| &p.id).collect::<Vec<_>>()})))
            }
            "profile_load" => self.profile_load(&name, engine),
            "profile_remove" => self.profile_remove(&name),
            _ => Err(refused("this command is not known")),
        }
    }

    /// `replace`: only one that is there (true), or only a new one (false).
    fn profile_save(&mut self, name: &str, replace: Option<bool>) -> io::Result<Answer> {
        match (replace, self.profile_names().iter().any(|n| n == name)) {
            (Some(true), false) => return Err(refused("this profile is not known")),
            (Some(false), true) => return Err(refused("there is a profile of this name already")),
            _ => {}
        }
        let mut lights = serde_json::Map::new();
        for entry in &self.map {
            let Some(id) = entry["id"].as_str() else { continue };
            let mut groups = serde_json::Map::new();
            for g in entry["groups"].as_array().into_iter().flatten() {
                if let Some(gid) = g["id"].as_str() {
                    groups.insert(gid.to_owned(), json!(g["enabled"] != false));
                }
            }
            let effect = self.light(id).map_or(Value::Null, |l| l.chosen.json());
            lights.insert(id.to_owned(), json!({"enabled": entry["enabled"] != false, "groups": groups, "effect": effect}));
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

    /// The map as the profile wants it, and what becomes of each light. All of it is checked; nothing changes.
    fn read_profile(&self, name: &str, engine: &Engine) -> io::Result<(Vec<Value>, Vec<Planned>)> {
        if *engine.current_test() != Test::None {
            return Err(refused("cannot load a profile during a test"));
        }
        let broken = || refused("the profile is not readable");
        let profile = self
            .store
            .get(PART)
            .and_then(|s| s["profiles"].as_array())
            .and_then(|all| all.iter().find(|p| p["name"] == name))
            .ok_or_else(|| refused("this profile is not known"))?;
        let mut next_map = self.map.clone();
        let mut planned = Vec::new();
        for (id, spec) in profile["lights"].as_object().ok_or_else(broken)? {
            let Some(entry) = next_map.iter_mut().find(|e| e["id"] == **id) else {
                continue; // unknown light: passed over and stays in the profile
            };
            let follows = spec["enabled"].as_bool().ok_or_else(broken)?;
            let groups = spec["groups"].as_object().filter(|all| all.values().all(Value::is_boolean)).ok_or_else(broken)?;
            let choice = match spec.get("effect").ok_or_else(broken)? {
                Value::Null => None,
                effect => Some(self.read_choice(id, effect, map::count(entry))?.ok_or_else(broken)?),
            };
            entry["enabled"] = json!(follows);
            for g in entry["groups"].as_array_mut().into_iter().flatten() {
                if let Some(on) = g["id"].as_str().and_then(|gid| groups.get(gid)) {
                    g["enabled"] = on.clone();
                }
            }
            planned.push(Planned { id: id.clone(), follows, choice });
        }
        read_map(&json!(next_map))?;
        Ok((next_map, planned))
    }

    /// `None`: it is not readable. An error: the light cannot show it.
    fn read_choice(&self, id: &str, effect: &Value, leds: usize) -> io::Result<Option<Choice>> {
        let Some(choice) = Choice::read(effect).ok().filter(|c| c.id != LEDS || c.leds.len() == leds) else { return Ok(None) };
        match self.light(id).and_then(|l| l.effects.as_ref()) {
            Some(known) => choice.fitted(known).map(Some),
            None => Ok(Some(choice)),
        }
    }

    fn profile_load(&mut self, name: &str, engine: &mut Engine) -> io::Result<Answer> {
        let (next_map, planned) = self.read_profile(name, engine)?;
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["layout"] = json!(next_map);
        if !saved["effects"].is_object() {
            saved["effects"] = json!({});
        }
        for Planned { id, choice, .. } in &planned {
            match choice {
                Some(c) => {
                    let sent = self.light(id).map_or(Sent::No, |l| l.chosen.sent_after(c));
                    saved["effects"][id] = Chosen::record(c, sent);
                }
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
        for Planned { id, follows, choice } in planned {
            let Some(light) = self.lights.iter_mut().find(|l| l.family.id == id) else { continue };
            light.choose(choice);
            if follows {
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
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }
}
