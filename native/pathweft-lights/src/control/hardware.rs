//! AMB-28, AMB-44 to AMB-46: the effects a light has in itself, including per-LED colours, effects while following the screen,
//! dark-together and identify. A light always has at most one writer (AMB-22).
use super::{Answer, Held, House, FORGOTTEN, PART};
use crate::{
    config::{read_map, refused, Settings},
    devices::effect::{Choice, Effect, STORED},
    engine::Engine,
    lights::Family,
    log::Log,
    runner::{Override, Runner, State},
    store::Store,
};
use serde_json::{json, Value};
use std::{
    hash::{DefaultHasher, Hash, Hasher},
    io,
    sync::Arc,
    time::Instant,
};

/// Whether the light was given its effect. One that it stores is written once and never blindly again.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(super) enum Sent {
    #[default]
    No,
    /// Handed over. When this is found at the start, nobody knows whether the light has it.
    Begun,
    Yes,
}

/// What was chosen for a light that does not follow the screen.
#[derive(Default)]
pub(super) struct Chosen {
    pub runner: Option<Arc<Runner>>,
    pub(super) choice: Option<Choice>,
    /// The light shows it only as long as it is held.
    pub(super) hold: bool,
    /// A new effect waits to be sent: until the light is there, may be lit and does not follow the screen.
    pub(super) pending: bool,
    /// Only for what the light stores; it is in the settings too.
    pub(super) sent: Sent,
    /// The runner has it and has not said yet how it went.
    underway: bool,
    /// Why it was not sent, or could not be noted.
    error: Option<String>,
    pub(super) asked: Option<Instant>,
}

impl Chosen {
    /// `of`: as stored under `saved["effects"][id]`. `light`: before "v": 2 a mouse had three speeds, which are 1, 63 and 100 of now.
    pub(super) fn read(of: &Value, family: &Family) -> Self {
        let mut choice = Choice::read(&of["choice"]).ok();
        if let Some(c) = choice.as_mut().filter(|_| of["v"] != 2 && family.id == "logitech") {
            c.speed = match c.speed {
                0 | 2 => 63,
                1 => 1,
                _ => 100,
            };
        }
        let hold = choice.as_ref().is_some_and(|c| family.is_held(c));
        let sent = match of["sent"].as_str() {
            Some("no") => Sent::No,
            Some("begun") => Sent::Begun,
            // before this was noted, it was sent at once
            _ => Sent::Yes,
        };
        Self { hold, pending: choice.is_some() && sent == Sent::No, sent, choice, ..Self::default() }
    }

    /// As `read` finds it again.
    pub(super) fn record(choice: &Choice, sent: Sent) -> Value {
        let sent = match sent {
            Sent::No => "no",
            Sent::Begun => "begun",
            Sent::Yes => "yes",
        };
        json!({"choice": choice.json(), "v": 2, "sent": sent})
    }

    /// Whether the light has this already, or is being given it.
    fn has(&self, choice: &Choice) -> bool {
        // `random` follows from the rest, and was not stored before
        let same = self.choice.as_ref().is_some_and(|c| Choice { random: choice.random, ..c.clone() } == *choice);
        same && (self.hold || self.underway || self.sent == Sent::Yes)
    }

    /// What `Held::choose` will make of it, to be stored before.
    pub(super) fn sent_after(&self, choice: &Choice) -> Sent {
        if self.has(choice) { self.sent } else { Sent::No }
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
        let unknown = !self.hold && !self.underway && self.sent == Sent::Begun;
        self.error
            .clone()
            .or_else(|| self.runner.as_ref().and_then(|r| r.own_effects().fault))
            .or_else(|| unknown.then(|| "It is not known whether the light has this effect. Choose it again to send it.".to_owned()))
    }
}

impl Held {
    pub(super) fn is_online(&self) -> bool {
        match &self.chosen.runner {
            _ if self.runner.is_some() => self.state.online,
            Some(own) if own.attempts() > 0 => own.state().online,
            _ => self.there,
        }
    }

    /// How many LEDs the light has said it has, while it is open.
    pub(super) fn open_leds(&self) -> Option<usize> {
        if self.runner.is_some() && self.state.online {
            return Some(self.state.leds);
        }
        self.chosen.runner.as_ref().map(|r| r.state()).filter(|s| s.online).map(|s| s.leds)
    }

    /// AMB-62: another one when another light is at this place. `None`: the light is not open, so nobody knows. Its firmware may change.
    pub(super) fn identity(&self) -> Option<String> {
        let leds = self.open_leds()?;
        if self.info.is_empty() {
            return None;
        }
        let mut hash = DefaultHasher::new();
        (&self.info.maker, &self.info.model, &self.info.serial, &self.info.connection, leds).hash(&mut hash);
        Some(format!("{:016x}", hash.finish()))
    }

    /// Whether a light that is to follow the screen may be opened now. One that Pathweft drives too is given up by it first; `claim`
    /// asks for that, again and again until it is said to be free.
    pub(super) fn may_start(&mut self, claim: &dyn Fn()) -> bool {
        self.close_own();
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

    fn close_own(&mut self) {
        if let Some(own) = self.chosen.runner.take() {
            own.stop();
            self.leaving = Some(own);
        }
        self.chosen.underway = false;
    }

    /// Another effect, or none. The one the light has already is not sent again.
    pub(super) fn choose(&mut self, choice: Option<Choice>) {
        if !choice.as_ref().is_some_and(|c| self.chosen.has(c)) {
            self.choose_again(choice);
        }
    }

    /// As `choose`, but it is sent in any case. Nothing older that still waits is shown any more.
    pub(super) fn choose_again(&mut self, choice: Option<Choice>) {
        match &self.chosen.runner {
            Some(own) if choice.is_some() => own.retire(),
            // a light that was held is released by this
            _ => self.close_own(),
        }
        let c = &mut self.chosen;
        (c.hold, c.pending) = (choice.as_ref().is_some_and(|c| self.family.is_held(c)), choice.is_some());
        (c.choice, c.sent, c.underway, c.error) = (choice, Sent::No, false, None);
    }

    /// False: it could not be stored, and `fault` says why.
    fn note(&mut self, sent: Sent, store: &mut Store) -> bool {
        let Some(choice) = &self.chosen.choice else { return false };
        let mut saved = store.get(PART).cloned().unwrap_or(json!({}));
        saved["effects"][&self.family.id] = Chosen::record(choice, sent);
        self.chosen.sent = sent;
        self.chosen.error = store.set(PART, saved).err().map(|e| e.to_string());
        self.chosen.error.is_none()
    }

    /// Gives the runner what waits, and notes what became of it.
    fn hand_over(&mut self, own: &Runner, override_: &Override, store: &mut Store) {
        let now = own.own_effects();
        if self.chosen.underway && !now.busy {
            self.chosen.underway = false;
            match now.fault {
                None => _ = self.note(Sent::Yes, store),
                fault => self.chosen.error = fault,
            }
        } else if self.chosen.underway && own.take_back() {
            (self.chosen.underway, self.chosen.pending) = (false, true);
            self.note(Sent::No, store);
        }
        let Some(choice) = self.chosen.choice.clone().filter(|_| self.chosen.pending) else { return };
        if self.chosen.hold {
            self.chosen.pending = false;
            own.play(choice);
        } else if *override_ == Override::None && now.effects.is_some() && own.state().online {
            self.chosen.pending = false;
            // noted first: if we end in the middle of it, it is not written a second time
            if self.note(Sent::Begun, store) {
                self.chosen.underway = true;
                own.play(choice);
            } else {
                self.chosen.sent = Sent::No;
            }
        }
    }

    /// For a light that does not follow the screen: it is open while its effects are looked at, one has to be held or sent,
    /// or an override (dark-together / identify) is active.
    pub(super) fn keep_own(&mut self, now: Instant, override_: Override, store: &mut Store, log: &Log) {
        let own = self.chosen.runner.clone();
        if let Some(own) = &own {
            own.set_override(override_.clone());
            self.hand_over(own, &override_, store);
        }
        let c = &self.chosen;
        let looked_at = c.asked.is_some_and(|at| now.saturating_duration_since(at) < FORGOTTEN);
        // one that Pathweft drives too is given an override only when it is free, and has its effects from there
        let needed = override_ != Override::None || !self.family.shared && self.family.effects && (looked_at || c.hold || c.pending || c.underway);
        match own {
            Some(own) => {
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
                    self.close_own();
                }
            }
            None if needed && self.leaving.is_none() => {
                // what the light stores waits until it is known to be there
                let held = self.chosen.choice.clone().filter(|_| self.chosen.hold);
                self.chosen.pending &= !self.chosen.hold;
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
        self.lights.iter().any(|l| l.family.shared && (l.wanted || l.runner.is_some() || l.leaving.is_some() || l.chosen.runner.is_some()))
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
            light.choose(None);
            light.chosen.asked = None;
        }
        // also from a test that goes on
        self.spared.ids.push(id);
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
        let light = self.lights.iter().find(|l| l.family.id == id).unwrap();
        // an app from before this names none
        if request["identity"].as_str().is_some_and(|meant| light.identity().is_some_and(|there| there != meant)) {
            return Err(refused("another light is there now than the one this was chosen for"));
        }
        if follows {
            return self.hardware_from_followed(&id, &request["effect"], engine, now);
        }
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        light.chosen.asked = Some(now);
        let known = light.chosen.runner.as_ref().filter(|r| r.state().online).and_then(|r| r.own_effects().effects);
        let Some(known) = known else { return Err(refused("the light is not there")) };
        let choice = Choice::read(&request["effect"])?.fitted(&known)?;
        let record = Chosen::record(&choice, Sent::No);
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["effects"][&id] = record;
        self.save_plans_into(&mut saved);
        self.store.set(PART, saved)?;
        let light = self.lights.iter_mut().find(|l| l.family.id == id).unwrap();
        light.choose_again(Some(choice));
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
            "error": light.chosen.fault().or(state.fault),
        })))
    }

    /// Switches a followed light off in the map and chooses its effect in one atomic step.
    fn hardware_from_followed(&mut self, id: &str, effect: &Value, engine: &mut Engine, now: Instant) -> io::Result<Answer> {
        let (online, known) = {
            let light = self.lights.iter().find(|l| l.family.id == id).unwrap();
            let online = light.runner.as_ref().is_some_and(|r| r.state().online);
            let known = light.runner.as_ref().and_then(|r| r.own_effects().effects).or_else(|| light.effects.clone());
            (online, known)
        };
        let Some(known) = known.filter(|_| online) else {
            return Err(refused("the light is not there"));
        };
        let choice = Choice::read(effect)?.fitted(&known)?;
        let record = Chosen::record(&choice, Sent::No);
        let mut next_map = self.map.clone();
        if let Some(entry) = next_map.iter_mut().find(|e| e["id"] == id) {
            entry["enabled"] = json!(false);
        }
        read_map(&json!(next_map))?;
        Settings::read(&json!(self.settings))?;
        let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
        saved["layout"] = json!(next_map);
        saved["effects"][id] = record;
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
        light.choose_again(Some(choice));
        light.chosen.asked = Some(now);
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
