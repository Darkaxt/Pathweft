//! AMB-28, AMB-44 to AMB-46: the effects a light has in itself, including per-LED colours, effects while following the screen,
//! dark-together and identify. A light always has at most one writer (AMB-22).
use super::{Answer, Held, House, FORGOTTEN, PART};
use crate::{
    config::{read_map, refused, Settings},
    devices::effect::{Choice, Effect, LEDS, STORED},
    engine::Engine,
    log::Log,
    runner::{Override, Runner, State},
};
use serde_json::{json, Value};
use std::{
    io,
    sync::Arc,
    time::Instant,
};

/// What was chosen for a light that does not follow the screen.
#[derive(Default)]
pub(super) struct Chosen {
    pub runner: Option<Arc<Runner>>,
    pub(super) choice: Option<Choice>,
    /// The light shows it only as long as it is held.
    pub(super) hold: bool,
    /// A new effect was chosen (from a followed light or a profile) and waits to be sent once the light is free.
    pub(super) pending: bool,
    pub(super) asked: Option<Instant>,
}

impl Chosen {
    /// `of`: as stored under `saved["effects"][id]`. `light`: before "v": 2 a mouse had three speeds, which are 1, 63 and 100 of now.
    pub(super) fn read(of: &Value, light: &str) -> Self {
        let mut choice = Choice::read(&of["choice"]).ok();
        if let Some(c) = choice.as_mut().filter(|_| of["v"] != 2 && light == "logitech") {
            c.speed = match c.speed {
                0 | 2 => 63,
                1 => 1,
                _ => 100,
            };
        }
        let hold = choice.as_ref().is_some_and(|c| c.id == LEDS || of["hold"] == true);
        Self { hold, choice, ..Self::default() }
    }

    pub(super) fn json(&self) -> Value {
        self.choice.as_ref().map_or(Value::Null, Choice::json)
    }

    /// True when the owner chose an effect of its own (not `stored`, not cleared).
    pub(super) fn has_effect(&self) -> bool {
        self.choice.as_ref().is_some_and(|c| c.id != STORED)
    }

    #[cfg(test)]
    pub(super) fn forget(&mut self) {
        self.asked = None;
    }

    pub(super) fn fault(&self) -> Option<String> {
        self.runner.as_ref().and_then(|r| r.own_effects().fault)
    }
}

impl Held {
    /// Whether a light that is to follow the screen may be opened now. One that Pathweft drives too is given up by it first; `claim`
    /// asks for that, again and again until it is said to be free.
    pub(super) fn may_start(&mut self, claim: &dyn Fn()) -> bool {
        if let Some(own) = self.chosen.runner.take() {
            own.stop();
            self.leaving = Some(own);
        }
        self.wanted = true;
        if self.family.shared && !self.free {
            claim();
            return false;
        }
        self.leaving.is_none()
    }

    /// Whether something of ours still may write to the light, or will: another program has to wait. `follows`: as the map says;
    /// `None`: it is not in the map.
    pub(super) fn is_held(&self, follows: Option<bool>) -> bool {
        let own = self.leaving.is_some() || self.chosen.runner.is_some() || self.chosen.hold || self.chosen.pending;
        own || follows == Some(true) || self.runner.is_some() && (follows.is_some() || self.state.online)
    }

    /// For a light that does not follow the screen: it is open while its effects are looked at, one has to be held or sent,
    /// or an override (dark-together / identify) is active.
    pub(super) fn keep_own(&mut self, now: Instant, override_: Override, log: &Log) {
        let looked_at = self.chosen.asked.is_some_and(|at| now.saturating_duration_since(at) < FORGOTTEN);
        let busy = self.chosen.runner.as_ref().is_some_and(|r| r.own_effects().busy);
        let needed = !self.family.shared && (override_ != Override::None || self.family.effects && (looked_at || self.chosen.hold || self.chosen.pending || busy));
        match &self.chosen.runner {
            Some(own) => {
                own.set_override(override_);
                if std::mem::take(&mut self.chosen.pending) {
                    if let Some(choice) = self.chosen.choice.clone() {
                        own.play(choice);
                    }
                }
                if own.attempts() > 0 {
                    self.there = own.state().online;
                }
                if let Some(plan) = own.plan() {
                    self.plan = Some(plan);
                }
                let info = own.info();
                if !info.is_empty() {
                    self.info = info;
                }
                if let Some(effects) = own.own_effects().effects {
                    self.effects = Some(effects);
                }
                if !needed {
                    own.stop();
                    self.leaving = self.chosen.runner.take();
                }
            }
            None if needed && self.leaving.is_none() => {
                let held = self.chosen.choice.clone().filter(|_| self.chosen.hold || self.chosen.pending);
                self.chosen.pending = false;
                match Runner::own(&self.family.id, (self.family.open)(), self.family.times.clone(), held, override_) {
                    Ok(own) => self.chosen.runner = Some(Arc::new(own)),
                    Err(e) => log.write("light", json!({"id": self.family.id, "error": e.to_string()})),
                }
            }
            None => {}
        }
    }
}

impl House {
    /// Whether the engine drives a light that Pathweft's hardware service can drive too.
    pub(super) fn has_shared(&self) -> bool {
        self.lights.iter().any(|l| l.family.shared && (l.wanted || l.runner.is_some() || l.leaving.is_some()))
    }

    /// Pathweft's own effect takes the light: what was chosen for it here is forgotten. `is_held` tells when it has been let go of.
    pub(super) fn let_go(&mut self, device: &Value) -> io::Result<Answer> {
        let id = self.known_light(device)?;
        if self.follows(&id) {
            return Err(refused("the light follows the screen; switch it off for that first"));
        }
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        if saved["effects"].as_object_mut().is_some_and(|all| all.remove(&id).is_some()) {
            self.store.set(PART, saved)?;
        }
        if let Some(light) = self.lights.iter_mut().find(|l| l.family.id == id) {
            (light.chosen.choice, light.chosen.hold, light.chosen.pending, light.chosen.asked) = (None, false, false, None);
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }

    /// `{"device"}`: what the light can show by itself, also while it follows the screen.
    /// With `"effect"`: shows one (switching off following in the map in the same step when needed).
    pub(super) fn hardware(&mut self, request: &Value, engine: &mut Engine, now: Instant) -> io::Result<Answer> {
        let id = self.known_light(&request["device"])?;
        let follows = self.follows(&id);
        let has_effects = self.lights.iter().any(|l| l.family.id == id && l.family.effects);
        if !has_effects {
            return Err(refused("the light has no effects to choose from"));
        }
        if request["effect"].is_null() {
            return self.hardware_query(&id, follows, now);
        }
        if follows {
            return self.hardware_from_followed(&id, &request["effect"], engine, now);
        }
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        light.chosen.asked = Some(now);
        let own = light.chosen.runner.clone().filter(|r| r.state().online);
        let known = own.as_ref().and_then(|r| r.own_effects().effects);
        let (Some(own), Some(known)) = (own, known) else { return Err(refused("the light is not there")) };
        let choice = Choice::read(&request["effect"])?.fitted(&known)?;
        let hold = choice.id == LEDS || light.family.holds && choice.id != STORED;
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["effects"][&id] = json!({"choice": choice.json(), "hold": hold, "v": 2});
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        (light.chosen.choice, light.chosen.hold, light.chosen.pending) = (Some(choice.clone()), hold, false);
        own.play(choice);
        self.hardware_query(&id, false, now)
    }

    fn hardware_query(&mut self, id: &str, follows: bool, now: Instant) -> io::Result<Answer> {
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        if follows {
            let (state, own) = match &light.runner {
                Some(r) => {
                    if light.effects.is_none() {
                        r.want_effects();
                    }
                    let own = r.own_effects();
                    if let Some(eff) = own.effects.clone() {
                        light.effects = Some(eff);
                    }
                    (r.state(), own)
                }
                None => Default::default(),
            };
            let effects = light.effects.as_ref().map(|all| all.iter().map(Effect::json).collect::<Vec<_>>());
            return Ok(Answer::Ready(json!({
                "online": state.online,
                "effects": effects,
                "chosen": light.chosen.json(),
                "busy": false,
                "error": own.fault.or(state.fault),
            })));
        }
        light.chosen.asked = Some(now);
        let (state, own) = light.chosen.runner.as_ref().map(|r| (r.state(), r.own_effects())).unwrap_or_default();
        if let Some(eff) = own.effects.clone() {
            light.effects = Some(eff);
        }
        let effects = own.effects.as_ref().or(light.effects.as_ref()).map(|all| all.iter().map(Effect::json).collect::<Vec<_>>());
        Ok(Answer::Ready(json!({
            "online": state.online,
            "effects": effects,
            "chosen": light.chosen.json(),
            "busy": own.busy || light.chosen.pending,
            "error": own.fault.or(state.fault),
        })))
    }

    /// Switches a followed light off in the map and chooses its effect in one atomic step.
    fn hardware_from_followed(&mut self, id: &str, effect: &Value, engine: &mut Engine, now: Instant) -> io::Result<Answer> {
        let (online, known, holds) = {
            let light = self.lights.iter().find(|l| l.family.id == id).unwrap();
            let online = light.runner.as_ref().is_some_and(|r| r.state().online);
            let known = light.runner.as_ref().and_then(|r| r.own_effects().effects).or_else(|| light.effects.clone());
            (online, known, light.family.holds)
        };
        let Some(known) = known.filter(|_| online) else {
            return Err(refused("the light is not there"));
        };
        let choice = Choice::read(effect)?.fitted(&known)?;
        let hold = choice.id == LEDS || holds && choice.id != STORED;
        let mut next_map = self.map.clone();
        if let Some(entry) = next_map.iter_mut().find(|e| e["id"] == id) {
            entry["enabled"] = json!(false);
        }
        read_map(&json!(next_map))?;
        Settings::read(&json!(self.settings))?;
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["layout"] = json!(next_map);
        saved["effects"][id] = json!({"choice": choice.json(), "hold": hold, "v": 2});
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        self.map = next_map;
        self.revision += 1;
        let _ = self.apply(engine);
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        (light.wanted, light.free) = (false, false);
        if let Some(runner) = light.runner.take() {
            engine.remove(id);
            runner.stop();
            light.there = light.state.online;
            (light.leaving, light.state) = (Some(runner), State::default());
            self.log.write("light", json!({"id": id, "released": true}));
        }
        (light.chosen.choice, light.chosen.hold, light.chosen.pending, light.chosen.asked) = (Some(choice), hold, true, Some(now));
        let effects = light.effects.as_ref().map(|all| all.iter().map(Effect::json).collect::<Vec<_>>());
        Ok(Answer::Ready(json!({
            "online": light.there,
            "effects": effects,
            "chosen": light.chosen.json(),
            "busy": true,
            "error": Value::Null,
        })))
    }
}
