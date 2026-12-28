use super::*;
use std::sync::mpsc::{channel, Receiver, Sender};

struct Fake {
    said: Sender<String>,
    always: bool,
    /// Each picture waits for one word of this.
    hold: Option<Receiver<()>>,
    fail: Arc<Mutex<bool>>,
    /// What it says when devices came or went.
    moved: Arc<Mutex<bool>>,
}

impl Fake {
    fn say(&self, what: String) -> io::Result<()> {
        if *self.fail.lock().unwrap() {
            return Err(io::ErrorKind::NotConnected.into());
        }
        let _ = self.said.send(what);
        Ok(())
    }
}

impl Light for Fake {
    fn led_count(&self) -> usize {
        2
    }
    fn start(&mut self) -> io::Result<()> {
        self.say("start".into())
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        if let Some(hold) = &self.hold {
            let _ = hold.recv();
        }
        self.say(format!("show {}", c[0].0))
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        self.say(format!("keep {}", c[0].0))
    }
    fn keep_alive_always(&self) -> bool {
        self.always
    }
    fn devices_changed(&mut self) -> io::Result<()> {
        if std::mem::take(&mut *self.moved.lock().unwrap()) {
            return Err(io::ErrorKind::NotConnected.into());
        }
        Ok(())
    }
    fn release(&mut self) -> io::Result<()> {
        self.say("release".into())
    }
}

const SOON: Duration = Duration::from_secs(5);

fn ms(n: u64) -> Duration {
    Duration::from_millis(n)
}

fn times(again: &[u64], keepalive: u64) -> Times {
    Times { again: again.iter().map(|n| ms(*n)).collect(), keepalive: ms(keepalive), listen: ms(5) }
}

fn colours(first: u8) -> Arc<[Rgb]> {
    [Rgb(first, 0, 0), Rgb::default()].into()
}

fn next(heard: &Receiver<String>) -> String {
    heard.recv_timeout(SOON).expect("the light was told nothing")
}

type Switch = Arc<Mutex<bool>>;

/// `opens`: what the opener finds, one after another; then always a light.
fn run(times: Times, always: bool, opens: Vec<io::Result<bool>>) -> (Runner, Receiver<String>, Switch) {
    let (said, heard) = channel();
    let fail = Switch::default();
    let (theirs, mut opens) = (fail.clone(), opens.into_iter());
    let opener: Opener = Box::new(move || {
        let _ = said.send("open".into());
        match opens.next() {
            Some(Err(e)) => Err(e),
            Some(Ok(false)) => Ok(None),
            _ => Ok(Some(Box::new(Fake { said: said.clone(), always, hold: None, fail: theirs.clone(), moved: Switch::default() }))),
        }
    });
    (Runner::start("test", opener, times).unwrap(), heard, fail)
}

#[test]
fn a_silent_light_joins_later_by_itself() {
    let (runner, heard, _) = run(times(&[1, 1, 1], 60_000), false, vec![Ok(false), Ok(false), Err(io::ErrorKind::TimedOut.into())]);
    runner.show(colours(7));
    let all: Vec<String> = (0..6).map(|_| next(&heard)).collect();
    assert_eq!(all, ["open", "open", "open", "open", "start", "show 7"]);
    assert_eq!(runner.state(), State { online: true, leds: 2, fault: None });
    assert!(runner.finish(SOON));
    assert_eq!(next(&heard), "release");
}

#[test]
fn a_new_device_is_looked_at_at_once() {
    for first in [Ok(false), Err(io::ErrorKind::Unsupported.into())] {
        let (runner, heard, _) = run(times(&[3_600_000], 60_000), false, vec![first]);
        assert_eq!(next(&heard), "open");
        assert!(heard.recv_timeout(ms(30)).is_err());
        runner.look();
        assert_eq!((next(&heard), next(&heard)), ("open".into(), "start".into()));
    }
}

#[test]
fn a_light_that_is_not_for_the_driver_is_not_asked_again_and_again() {
    let (runner, heard, _) = run(times(&[1], 60_000), false, vec![Err(io::ErrorKind::Unsupported.into())]);
    assert_eq!(next(&heard), "open");
    assert!(heard.recv_timeout(ms(50)).is_err());
    assert!(runner.state().fault.is_some());
}

#[test]
fn a_light_that_vanishes_is_opened_again_and_gets_the_newest_colours() {
    let (runner, heard, fail) = run(times(&[1], 60_000), false, vec![]);
    runner.show(colours(1));
    assert_eq!([next(&heard), next(&heard), next(&heard)], ["open", "start", "show 1"]);
    *fail.lock().unwrap() = true;
    runner.show(colours(2));
    assert_eq!(next(&heard), "open");
    *fail.lock().unwrap() = false;
    let rest: Vec<String> = heard.iter().take_while(|s| s != "show 2").collect();
    assert!(rest.iter().all(|s| s == "open" || s == "start"), "{rest:?}");
}

#[test]
fn a_slow_light_gets_only_the_newest_picture_and_never_holds_up_the_sender() {
    let (said, heard) = channel();
    let (go, hold) = channel();
    let mut light = Some(Fake { said, always: false, hold: Some(hold), fail: Switch::default(), moved: Switch::default() });
    let opener: Opener = Box::new(move || Ok(light.take().map(|l| Box::new(l) as Box<dyn Light>)));
    let runner = Runner::start("slow", opener, times(&[1000], 60_000)).unwrap();
    assert_eq!(next(&heard), "start");
    runner.show(colours(1));
    std::thread::sleep(ms(50)); // the light holds the first picture now
    let before = Instant::now();
    for n in 2..=200 {
        runner.show(colours(n));
    }
    assert!(before.elapsed() < Duration::from_secs(1));
    go.send(()).unwrap();
    go.send(()).unwrap();
    assert_eq!([next(&heard), next(&heard)], ["show 1", "show 200"]);
    runner.show(colours(3));
    std::thread::sleep(ms(50));
    assert!(!runner.finish(ms(30)), "it hangs, and says so instead of waiting for ever");
}

#[test]
fn the_keepalive_comes_when_still_and_for_some_lights_also_while_colours_change() {
    let (runner, heard, _) = run(times(&[1], 40), false, vec![]);
    runner.show(colours(1));
    assert_eq!([next(&heard), next(&heard), next(&heard), next(&heard)], ["open", "start", "show 1", "keep 1"]);
    drop(runner);

    let (runner, heard, _) = run(times(&[1], 40), true, vec![]);
    let end = Instant::now() + SOON;
    let mut n = 0u8;
    loop {
        n = n.wrapping_add(1);
        runner.show(colours(n));
        std::thread::sleep(ms(4));
        if heard.try_iter().any(|s| s.starts_with("keep")) {
            break;
        }
        assert!(Instant::now() < end, "no keepalive while colours change");
    }
}

#[test]
fn a_light_that_moved_is_looked_for_at_once_and_another_goes_on() {
    let (said, heard) = channel();
    let moved = Switch::default();
    let theirs = moved.clone();
    let opener: Opener = Box::new(move || {
        let _ = said.send("open".into());
        Ok(Some(Box::new(Fake { said: said.clone(), always: false, hold: None, fail: Switch::default(), moved: theirs.clone() })))
    });
    let runner = Runner::start("moved", opener, times(&[3_600_000], 60_000)).unwrap();
    assert_eq!([next(&heard), next(&heard)], ["open", "start"]);
    runner.look();
    assert!(heard.recv_timeout(ms(30)).is_err());
    *moved.lock().unwrap() = true;
    runner.look();
    assert_eq!([next(&heard), next(&heard)], ["open", "start"]);
}

#[test]
fn after_sleep_the_light_is_taken_over_again() {
    let (runner, heard, _) = run(times(&[1], 60_000), false, vec![]);
    runner.show(colours(4));
    assert_eq!([next(&heard), next(&heard), next(&heard)], ["open", "start", "show 4"]);
    runner.renew();
    assert_eq!([next(&heard), next(&heard)], ["start", "show 4"]);
}

#[test]
fn colours_for_another_number_of_lights_are_not_sent() {
    let (runner, heard, _) = run(times(&[1], 20), false, vec![]);
    runner.show(vec![Rgb::default(); 3].into());
    assert_eq!([next(&heard), next(&heard)], ["open", "start"]);
    assert!(heard.recv_timeout(ms(60)).is_err());
    assert!(runner.state().online);
}

struct Plays {
    said: Sender<String>,
    holds: bool,
    fail: Switch,
}

impl Light for Plays {
    fn led_count(&self) -> usize {
        2
    }
    fn start(&mut self) -> io::Result<()> {
        let _ = self.said.send("start".into());
        Ok(())
    }
    fn show(&mut self, c: &[Rgb]) -> io::Result<()> {
        let _ = self.said.send(format!("show {},{},{}", c[0].0, c[0].1, c[0].2));
        Ok(())
    }
    fn keep_alive(&mut self, c: &[Rgb]) -> io::Result<()> {
        let _ = self.said.send(format!("keep {},{},{}", c[0].0, c[0].1, c[0].2));
        Ok(())
    }
    fn release(&mut self) -> io::Result<()> {
        let _ = self.said.send("release".into());
        Ok(())
    }
    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(vec![Effect::new("rain", "Rain"), Effect::new("wave", "Wave")])
    }
    fn play(&mut self, choice: &Choice) -> io::Result<()> {
        // looked at first: the test may set it for the next one as soon as it hears of this one
        let fails = std::mem::take(&mut *self.fail.lock().unwrap());
        let _ = self.said.send(choice.id.clone());
        if fails { Err(io::ErrorKind::TimedOut.into()) } else { Ok(()) }
    }
    fn holds(&self) -> bool {
        self.holds
    }
}

fn own(holds: bool, held: Option<Choice>) -> (Runner, Receiver<String>, Switch) {
    let (said, heard) = channel();
    let fail = Switch::default();
    let theirs = fail.clone();
    let opener: Opener = Box::new(move || {
        let _ = said.send("open".into());
        Ok(Some(Box::new(Plays { said: said.clone(), holds, fail: theirs.clone() })))
    });
    (Runner::own("own", opener, times(&[1], 1), held, Override::None).unwrap(), heard, fail)
}

fn effect(id: &str) -> Choice {
    Choice { id: id.into(), ..Choice::default() }
}

fn settled(runner: &Runner) -> Own {
    let end = Instant::now() + SOON;
    while runner.own_effects().busy {
        assert!(Instant::now() < end, "the effect was never shown");
        std::thread::sleep(ms(1));
    }
    runner.own_effects()
}

#[test]
fn an_effect_the_light_keeps_is_sent_once_and_never_again() {
    let (runner, heard, fail) = own(false, None);
    assert_eq!(next(&heard), "open");
    runner.play(effect("rain"));
    assert_eq!(next(&heard), "rain");
    assert!(settled(&runner).fault.is_none() && runner.state().online);
    runner.renew();
    assert!(heard.recv_timeout(ms(30)).is_err(), "not started, not sent again");
    runner.play(effect("rain"));
    assert_eq!(next(&heard), "rain", "chosen once more");
    settled(&runner);
    // one that fails is not tried again by itself
    *fail.lock().unwrap() = true;
    runner.play(effect("wave"));
    assert_eq!([next(&heard), next(&heard)], ["wave", "open"]);
    assert!(settled(&runner).fault.is_some() && heard.recv_timeout(ms(30)).is_err());
    runner.play(effect("other"));
    assert!(settled(&runner).fault.is_some());
    assert!(runner.finish(SOON));
    assert!(heard.try_recv().is_err(), "nothing to let go of");
}

#[test]
fn what_a_light_that_is_away_was_not_given_is_taken_back() {
    let runner = Runner::own("away", Box::new(|| Ok(None)), times(&[1], 1), None, Override::None).unwrap();
    assert!(!runner.take_back(), "nothing waits");
    runner.play(effect("rain"));
    assert!(runner.take_back() && !runner.own_effects().busy && runner.own_effects().play.is_none());
    let (runner, heard, _) = own(false, None);
    assert_eq!(next(&heard), "open");
    runner.play(effect("rain"));
    assert_eq!(next(&heard), "rain");
    settled(&runner);
    assert!(!runner.take_back(), "it has it");
}

#[test]
fn an_effect_that_has_to_be_held_comes_back_and_ends_with_a_release() {
    let (runner, heard, fail) = own(true, Some(effect("rain")));
    assert_eq!([next(&heard), next(&heard)], ["open", "rain"]);
    settled(&runner);
    runner.renew();
    assert_eq!([next(&heard), next(&heard)], ["start", "rain"]);
    *fail.lock().unwrap() = true;
    runner.play(effect("wave"));
    assert_eq!([next(&heard), next(&heard), next(&heard)], ["wave", "open", "wave"]);
    assert!(runner.finish(SOON));
    assert_eq!(next(&heard), "release");
}

#[test]
fn per_led_effect_is_held_and_dark_override_never_calls_play() {
    let (said, heard) = channel();
    let fail = Switch::default();
    let theirs = fail.clone();
    let opener: Opener = Box::new(move || {
        let _ = said.send("open".into());
        Ok(Some(Box::new(Plays { said: said.clone(), holds: false, fail: theirs.clone() })))
    });
    let runner = Runner::own("own-dark", opener, times(&[1], 60_000), None, Override::None).unwrap();
    assert_eq!(next(&heard), "open");
    runner.play(effect("rain"));
    assert_eq!(next(&heard), "rain");
    settled(&runner);
    // dark and back on a non-holding light: start + black, then release, zero play calls
    runner.set_override(Override::Dark);
    assert_eq!([next(&heard), next(&heard)], ["start", "show 0,0,0"]);
    runner.set_override(Override::None);
    assert_eq!(next(&heard), "release");
    assert!(heard.recv_timeout(ms(30)).is_err(), "no flash write on return");
    // per-LED effect is held with start and show, then released on stop
    let leds = Choice { id: LEDS.into(), leds: vec![Rgb(10, 20, 30), Rgb(40, 50, 60)], ..Choice::default() };
    runner.play(leds);
    assert_eq!([next(&heard), next(&heard)], ["start", "show 10,20,30"]);
    settled(&runner);
    assert!(runner.finish(SOON));
    assert_eq!(next(&heard), "release");
}

#[test]
fn colours_of_a_test_have_to_fit_the_light() {
    let three = Override::Colours([Rgb(1, 2, 3); 3].into());
    assert_eq!((override_colours(&three, 3), override_colours(&three, 2)), (vec![Rgb(1, 2, 3); 3], vec![Rgb::default(); 2]));
}
