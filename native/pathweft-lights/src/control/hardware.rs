//! AMB-28: the effects a light has in itself. They can be chosen only while the light does not follow the screen, so a light has
//! one writer (AMB-22). A light that keeps an effect by itself gets it once; one that has to be held shows it as long as we run.
use super::{Answer, Held, House, FORGOTTEN, PART};
use crate::{
    config::refused,
    devices::effect::{Choice, Effect, STORED},
    log::Log,
    runner::Runner,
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
    choice: Option<Choice>,
    /// The light shows it only as long as it is held.
    hold: bool,
    asked: Option<Instant>,
}

impl Chosen {
    /// `of`: as `House::keep_choice` has stored it.
    pub(super) fn read(of: &Value) -> Self {
        let choice = Choice::read(&of["choice"]).ok();
        Self { hold: choice.is_some() && of["hold"] == true, choice, ..Self::default() }
    }

    pub(super) fn json(&self) -> Value {
        self.choice.as_ref().map_or(Value::Null, Choice::json)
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
        let own = self.leaving.is_some() || self.chosen.runner.is_some() || self.chosen.hold;
        own || follows == Some(true) || self.runner.is_some() && (follows.is_some() || self.state.online)
    }

    /// For a light that does not follow the screen: it is open while its effects are looked at or one has to be held.
    pub(super) fn keep_own(&mut self, now: Instant, log: &Log) {
        let looked_at = self.chosen.asked.is_some_and(|at| now.saturating_duration_since(at) < FORGOTTEN);
        let busy = self.chosen.runner.as_ref().is_some_and(|r| r.own_effects().busy);
        let needed = self.family.effects && (looked_at || self.chosen.hold || busy);
        match &self.chosen.runner {
            Some(own) => {
                if own.plan().is_some() {
                    self.there = own.state().online;
                }
                if !needed {
                    own.stop();
                    self.leaving = self.chosen.runner.take();
                }
            }
            None if needed && self.leaving.is_none() => {
                let held = self.chosen.choice.clone().filter(|_| self.chosen.hold);
                match Runner::own(&self.family.id, (self.family.open)(), self.family.times.clone(), held) {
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
            (light.chosen.choice, light.chosen.hold, light.chosen.asked) = (None, false, None);
        }
        Ok(Answer::Ready(json!({"accepted": true})))
    }

    /// `{"device"}`: what the light can show by itself; asked again and again while a page shows it. With `"effect"`: shows one.
    pub(super) fn hardware(&mut self, request: &Value, now: Instant) -> io::Result<Answer> {
        let id = self.known_light(&request["device"])?;
        if self.follows(&id) {
            return Err(refused("the light follows the screen; switch it off for that first"));
        }
        let light = self.lights.iter_mut().find(|l| l.family.id == id && l.family.effects);
        let light = light.ok_or_else(|| refused("the light has no effects to choose from"))?;
        light.chosen.asked = Some(now);
        if !request["effect"].is_null() {
            let own = light.chosen.runner.clone().filter(|r| r.state().online);
            let known = own.as_ref().and_then(|r| r.own_effects().effects);
            let (Some(own), Some(known)) = (own, known) else { return Err(refused("the light is not there")) };
            let choice = Choice::read(&request["effect"])?.fitted(&known)?;
            let hold = light.family.holds && choice.id != STORED;
            let mut saved = self.store.get(PART).cloned().unwrap_or(json!({}));
            saved["effects"][&id] = json!({"choice": choice.json(), "hold": hold});
            self.store.set(PART, saved)?;
            (light.chosen.choice, light.chosen.hold) = (Some(choice.clone()), hold);
            own.play(choice);
        }
        let own = light.chosen.runner.as_ref().map(|r| (r.state(), r.own_effects()));
        let (state, own) = own.unwrap_or_default();
        Ok(Answer::Ready(json!({
            "online": state.online,
            "effects": own.effects.as_ref().map(|all| all.iter().map(Effect::json).collect::<Vec<_>>()),
            "chosen": light.chosen.json(),
            "busy": own.busy,
            "error": own.fault.or(state.fault),
        })))
    }
}
