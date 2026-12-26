//! Nanoleaf strips with external control version 2, after OpenRGB's NanoleafController (fork Darkaxt/OpenRGB at 3b7f97cd449).
//! The pairing key is part of every address, so requests and their errors are never logged (AMB-23).
use super::{
    effect::{Choice, Effect},
    wrong_count, Datagrams, Info, Light, Rgb,
};
use serde_json::{json, Value};
use std::{
    io,
    sync::{Arc, Mutex, PoisonError},
};

pub const API_PORT: u16 = 16021;
pub const STREAM_PORT: u16 = 60222;
pub const MAGRGB: &str = "NL72S2";

/// The light's HTTP interface below its key, for example `/effects`.
pub trait Api: Send {
    fn get(&mut self, path: &str) -> io::Result<Value>;
    fn put(&mut self, path: &str, body: &Value) -> io::Result<()>;
}

/// The effect to give back. It outlives a lost connection, after which the light only says that it is under external control.
pub type Own = Arc<Mutex<Option<String>>>;

pub struct Nanoleaf {
    api: Box<dyn Api>,
    port: Box<dyn Datagrams>,
    leds: usize,
    info: Info,
    own_effect: Own,
}

impl Nanoleaf {
    /// The strip does not say how many sections it has, so the number comes from the settings.
    /// `None`: another model, or an impossible number.
    pub fn open(mut api: Box<dyn Api>, port: Box<dyn Datagrams>, sections: usize, own_effect: Own) -> io::Result<Option<Self>> {
        let about = api.get("")?;
        if about.get("model").and_then(Value::as_str) != Some(MAGRGB) || !(1..=255).contains(&sections) {
            return Ok(None);
        }
        let text = |key: &str| about.get(key).and_then(Value::as_str).unwrap_or_default().to_owned();
        let maker = text("manufacturer");
        let info = Info {
            maker: if maker.is_empty() { "Nanoleaf".into() } else { maker },
            model: text("model"),
            firmware: text("firmwareVersion"),
            serial: text("serialNo"),
            connection: "LAN".into(),
        };
        Ok(Some(Self { api, port, leds: sections, info, own_effect }))
    }

    /// The name of its own effect, when it shows one.
    fn selected(&mut self) -> io::Result<Option<String>> {
        let selected = self.api.get("/effects/select")?;
        Ok(selected.as_str().filter(|n| !n.starts_with('*')).map(str::to_owned))
    }

    fn own(&self) -> std::sync::MutexGuard<'_, Option<String>> {
        self.own_effect.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

impl Light for Nanoleaf {
    fn led_count(&self) -> usize {
        self.leds
    }

    fn plan(&self) -> super::plan::Plan {
        super::plan::Plan::strip("Nanoleaf strip", self.leds)
    }

    fn info(&self) -> Info {
        self.info.clone()
    }

    fn start(&mut self) -> io::Result<()> {
        if let Some(name) = self.selected()? {
            *self.own() = Some(name);
        }
        self.api.put("/effects", &json!({ "write": { "command": "display", "animType": "extControl", "extControlVersion": "v2" } }))
    }

    fn show(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if colours.len() != self.leds {
            return Err(wrong_count(colours.len(), self.leds));
        }
        let mut message = Vec::with_capacity(2 + colours.len() * 8);
        message.extend((colours.len() as u16).to_be_bytes());
        for (section, c) in (0u16..).zip(colours) {
            message.extend(section.to_be_bytes());
            message.extend([c.0, c.1, c.2, 0, 0, 0]); // white, then the transition time
        }
        self.port.send(&message)
    }

    /// Colours are never answered, so only a question tells that the light was without power: it then shows its own effect.
    fn keep_alive(&mut self, colours: &[Rgb]) -> io::Result<()> {
        if self.selected()?.is_some() {
            self.start()?;
        }
        self.show(colours)
    }

    fn keep_alive_always(&self) -> bool {
        true
    }

    fn release(&mut self) -> io::Result<()> {
        let own = self.own().take();
        match own {
            Some(name) => self.api.put("/effects", &json!({ "select": name })),
            None => Ok(()),
        }
    }

    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        let all = self.api.get("/effects/effectsList")?;
        let names = all.as_array().into_iter().flatten().filter_map(Value::as_str);
        Ok(names.map(|n| Effect { brightness: 100, ..Effect::new(n, n) }).collect())
    }

    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        *self.own() = None;
        self.api.put("/effects", &json!({ "select": choice.id }))?;
        self.api.put("/state", &json!({ "brightness": { "value": choice.brightness } }))
    }
}

#[cfg(test)]
mod tests {
    use super::super::fake::Fake;
    use super::*;

    #[derive(Clone, Default)]
    struct FakeApi(Arc<Mutex<Vec<Value>>>, &'static str);
    impl Api for FakeApi {
        fn get(&mut self, path: &str) -> io::Result<Value> {
            Ok(match path {
                "" => json!({ "model": MAGRGB }),
                "/effects/effectsList" => json!(["Forest", "Snowfall"]),
                _ => json!(self.1),
            })
        }
        fn put(&mut self, _: &str, body: &Value) -> io::Result<()> {
            self.0.lock().unwrap().push(body.clone());
            Ok(())
        }
    }

    #[test]
    fn it_streams_and_gives_the_effect_back() {
        let (api, port) = (FakeApi(Default::default(), "Forest"), Fake::default());
        let mut light = Nanoleaf::open(Box::new(api.clone()), Box::new(port.clone()), 3, Own::default()).unwrap().unwrap();
        light.start().unwrap();
        light.show(&[Rgb(1, 2, 3), Rgb::default(), Rgb(4, 5, 6)]).unwrap();
        let sent = port.drain();
        assert_eq!(sent[0].len(), 2 + 3 * 8);
        assert_eq!(sent[0][..10], [0, 3, 0, 0, 1, 2, 3, 0, 0, 0]);
        assert_eq!(sent[0][18..23], [0, 2, 4, 5, 6]);
        light.release().unwrap();
        assert_eq!(api.0.lock().unwrap().last(), Some(&json!({ "select": "Forest" })));
    }

    #[test]
    fn one_of_its_effects_is_chosen_by_name_and_stays() {
        let api = FakeApi(Default::default(), "Forest");
        let mut light = Nanoleaf::open(Box::new(api.clone()), Box::new(Fake::default()), 1, Own::default()).unwrap().unwrap();
        light.start().unwrap();
        let all = light.effects().unwrap();
        assert_eq!(all.iter().map(|e| e.name.as_str()).collect::<Vec<_>>(), ["Forest", "Snowfall"]);
        light.play(&Choice { id: "Snowfall".into(), brightness: 30, ..Choice::default() }).unwrap();
        light.release().unwrap();
        let sent = api.0.lock().unwrap();
        assert_eq!(sent[1..], [json!({ "select": "Snowfall" }), json!({ "brightness": { "value": 30 } })]);
    }

    #[test]
    fn external_control_is_not_taken_for_an_effect() {
        let api = FakeApi(Default::default(), "*ExtControl*");
        let mut light = Nanoleaf::open(Box::new(api.clone()), Box::new(Fake::default()), 1, Own::default()).unwrap().unwrap();
        light.start().unwrap();
        light.release().unwrap();
        assert_eq!(api.0.lock().unwrap().len(), 1);
    }

    #[test]
    fn a_strip_that_was_without_power_is_taken_over_again() {
        let (api, port) = (FakeApi(Default::default(), "Forest"), Fake::default());
        let mut light = Nanoleaf::open(Box::new(api.clone()), Box::new(port.clone()), 1, Own::default()).unwrap().unwrap();
        light.keep_alive(&[Rgb(1, 2, 3)]).unwrap();
        assert!(api.0.lock().unwrap()[0].to_string().contains("extControl"));
        assert_eq!(port.drain().len(), 1);
    }
}
