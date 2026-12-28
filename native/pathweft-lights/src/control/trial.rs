//! AMB-22, AMB-28, AMB-40, AMB-50: identify, calibration and the standby test: which lights they may take, and when they end.
use super::{Answer, Held, House};
use crate::{
    config::refused,
    engine::Engine,
    output::Test,
    runner::Override,
    screen::Now,
};
use serde_json::{json, Value};
use std::{io, time::Instant};

/// Lights a request names; none when it does not.
fn light_ids(of: &Value) -> io::Result<Vec<String>> {
    let all = if of.is_null() { Some(Vec::new()) } else { of.as_array().and_then(|all| all.iter().map(|id| id.as_str().map(str::to_owned)).collect()) };
    all.ok_or_else(|| refused("the list of lights is not readable"))
}

/// Lights that do not follow the screen and that a test leaves alone, because an effect of Pathweft's own may have them.
#[derive(Default)]
pub(super) struct Spared {
    /// The page has said which. Without that, only a light with an effect that was chosen here is known to be ours.
    told: bool,
    pub(super) ids: Vec<String>,
}

impl Spared {
    pub(super) fn read(of: &Value) -> io::Result<Self> {
        Ok(Self { told: !of.is_null(), ids: light_ids(of)? })
    }

    fn has(&self, light: &Held) -> bool {
        self.ids.contains(&light.family.id) || !self.told && !light.chosen.has_effect()
    }
}

/// Whose a test is, and so when it ends by itself.
#[derive(Clone, Copy, Debug, PartialEq)]
pub(super) enum Keeper {
    /// It goes with the connection that asked for it.
    Connection(u64),
    /// A page has its number and says from time to time that it is still there.
    Page(Instant),
}

/// What a test shows on a light that does not follow the screen. The lights that do get it from the engine.
pub(super) fn tested(engine: &Engine, map: &[Value], light: &Held, spared: &Spared) -> Override {
    let id = &light.family.id;
    let test = engine.current_test();
    let place = map.iter().position(|entry| entry["id"] == **id);
    let (Some(place), false) = (place, engine.is_test_dark()) else { return Override::None };
    match test {
        Test::None => Override::None,
        _ if spared.has(light) => Override::None,
        Test::Identify { which: Some(one) } if one != id => Override::Dark,
        Test::Identify { .. } => Override::Identify,
        // none before the first beat
        _ => engine.shown(place).map_or(Override::Dark, |all| Override::Colours(all.into())),
    }
}

impl House {
    /// `"except"`: the lights that effects of Pathweft's own have. `"numbered"`: the page will keep the test by its number.
    pub(super) fn begin_test(&mut self, test: Test, request: &Value, engine: &mut Engine, now: Now) -> io::Result<Answer> {
        let spared = Spared::read(&request["except"])?;
        let one = if let Test::Identify { which: Some(id) } = &test { self.light(id).filter(|l| !self.follows(&l.family.id)) } else { None };
        if one.is_some_and(|l| spared.has(l)) {
            return Err(refused("Pathweft's own effect has this light"));
        }
        let looks = matches!(test, Test::Identify { .. });
        self.spared = spared;
        engine.test(test, now.at);
        self.keeper = Keeper::Connection(request["client"].as_u64().unwrap_or(0));
        if looks {
            return Ok(Answer::Ready(json!({"accepted": true})));
        }
        self.test += 1;
        if request["numbered"] == true {
            self.keeper = Keeper::Page(now.at);
        }
        Ok(Answer::Ready(json!({"accepted": true, "test": self.test})))
    }

    /// Whether the test with this number still goes on.
    pub(super) fn is_test(&self, number: &Value, engine: &Engine) -> bool {
        number.as_u64() == Some(self.test) && matches!(engine.current_test(), Test::Calibration | Test::Standby)
    }
}
