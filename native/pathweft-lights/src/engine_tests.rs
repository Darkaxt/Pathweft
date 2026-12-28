use super::*;
use crate::{
    capture::{Preview, Previews},
    config::read_map,
    levels::Ramp,
    sample::Picture,
    source::{Desk, Host, Window},
};
use std::{
    io,
    sync::{
        atomic::AtomicBool,
        mpsc::{Receiver, Sender},
        Mutex,
    },
};

pub(crate) const MAIN: Rect = Rect(0, 0, 3840, 1600);
const C: Rgb = Rgb(200, 100, 40);
const D: Rgb = Rgb(20, 40, 60);
/// The Windows wallpaper.
const W: Rgb = Rgb(90, 80, 70);
const BLACK: Rgb = Rgb(0, 0, 0);

#[derive(Default)]
pub(crate) struct World {
    pub desk: Desk,
    pub windows: Vec<Window>,
    pub hosts: Vec<Host>,
    pub input: Option<u32>,
    pub dimmed: Option<f64>,
    pub looks: usize,
    /// What was opened: the window, or 0 for the wallpaper.
    pub opened: Vec<isize>,
    pub refuse: bool,
    pub no_wallpaper: bool,
    pub shots: Vec<Arc<FakeShot>>,
}

pub(crate) type Shared = Arc<Mutex<World>>;

pub(crate) struct FakeEyes(pub Shared);

impl Eyes for FakeEyes {
    fn desk(&mut self) -> Desk {
        let mut w = self.0.lock().unwrap();
        w.looks += 1;
        w.desk.clone()
    }
    fn windows(&mut self) -> Vec<Window> {
        self.0.lock().unwrap().windows.clone()
    }
    fn hosts(&mut self) -> Vec<Host> {
        self.0.lock().unwrap().hosts.clone()
    }
    fn last_input(&mut self) -> Option<u32> {
        self.0.lock().unwrap().input
    }
    fn ramp(&mut self, _: &str) -> Result<Ramp, String> {
        let factor = self.0.lock().unwrap().dimmed.ok_or("refused")?;
        Ok([std::array::from_fn(|i| (i as f64 * 257.0 * factor).round() as u16); 3])
    }
}

#[derive(Default)]
pub(crate) struct FakeShot {
    look: Mutex<Look>,
    retired: AtomicBool,
    sets: Mutex<usize>,
    previews: Previews,
    /// The next preview says that it has begun, and waits until it may go on.
    pub(crate) hold: Mutex<Option<(Sender<()>, Receiver<()>)>>,
}

impl FakeShot {
    pub(crate) fn give(&self, colour: Rgb, lights: usize) {
        let mut look = self.look.lock().unwrap();
        let now = Instant::now();
        look.frames += 1;
        look.first = look.first.or(Some(now));
        look.last = Some(now);
        look.colours = vec![colour; lights].into();
    }
}

impl Shot for FakeShot {
    fn look(&self) -> Look {
        self.look.lock().unwrap().clone()
    }
    fn set(&self, _: &Settings, _: &[Region]) -> io::Result<()> {
        *self.sets.lock().unwrap() += 1;
        Ok(())
    }
    fn preview(&self, blur: Option<f64>) -> io::Result<Option<Arc<Preview>>> {
        let number = self.look().frames;
        self.previews.get(blur, |_| {
            if let Some((begun, go_on)) = self.hold.lock().unwrap().take() {
                begun.send(()).unwrap();
                let _ = go_on.recv_timeout(Duration::from_secs(20));
            }
            Ok((number > 0).then(|| (number, Some(Picture { width: 1, height: 1, pixels: vec![0, 0, 255, 255] }))))
        })
    }
    fn preview_stats(&self) -> (u64, f64) {
        self.previews.stats()
    }
    fn grid(&self, columns: u32, rows: u32) -> io::Result<Option<Vec<u8>>> {
        let first = self.look().colours.first().copied();
        Ok(first.map(|c| [c.0, c.1, c.2].repeat((columns * rows) as usize)))
    }
    fn retire(self: Arc<Self>) {
        self.retired.store(true, SeqCst);
    }
}

pub(crate) struct FakeCamera(pub Shared);

impl Camera for FakeCamera {
    fn live(&mut self, window: isize, _: Rect, _: Rect, _: &[Region], _: &Settings, _: u64) -> io::Result<Arc<dyn Shot>> {
        let mut w = self.0.lock().unwrap();
        w.opened.push(window);
        if w.refuse {
            return Err(io::Error::other("refused"));
        }
        let shot = Arc::new(FakeShot::default());
        w.shots.push(shot.clone());
        Ok(shot)
    }
    fn still(&mut self, _: Rect, regions: &[Region], _: &Settings) -> io::Result<Arc<dyn Shot>> {
        let mut w = self.0.lock().unwrap();
        w.opened.push(0);
        if w.no_wallpaper {
            return Err(io::Error::other("none"));
        }
        let shot = Arc::new(FakeShot::default());
        shot.give(W, regions.len());
        w.shots.push(shot.clone());
        Ok(shot)
    }
}

#[derive(Clone, Default)]
struct FakeLamp(Arc<Mutex<(Vec<Rgb>, usize, usize)>>);

impl Lamp for FakeLamp {
    fn show(&self, colours: Arc<[Rgb]>) {
        let mut l = self.0.lock().unwrap();
        l.0 = colours.to_vec();
        l.1 += 1;
    }
    fn renew(&self) {
        self.0.lock().unwrap().2 += 1;
    }
}

impl FakeLamp {
    fn colour(&self) -> Rgb {
        self.0.lock().unwrap().0[0]
    }
    fn sent(&self) -> usize {
        self.0.lock().unwrap().1
    }
    fn renewed(&self) -> usize {
        self.0.lock().unwrap().2
    }
}

struct Bench {
    world: Shared,
    signals: Arc<Signals>,
    engine: Engine,
    a: FakeLamp,
    b: FakeLamp,
    now: Instant,
}

fn map() -> Vec<Place> {
    read_map(&json!([
        {"id": "a", "regions": [[0, 0, 0.5, 1], [0.5, 0, 1, 1]], "groups": []},
        {"id": "b", "regions": [[0, 0, 1, 1]], "groups": []}
    ]))
    .unwrap()
}

fn settings(mut of: Value) -> Settings {
    of["smoothing_ms"] = json!(0);
    Settings::read(&of).unwrap()
}

pub(crate) fn app(handle: isize, program: &str) -> Window {
    Window { handle, class: "App".into(), program: program.into(), bounds: MAIN, frame: MAIN, monitor: 1, ..Window::default() }
}

pub(crate) fn moving_wallpaper() -> Vec<Host> {
    vec![Host { handle: 7, bounds: MAIN, inside: vec![("wallpaper64.exe".into(), MAIN)], icons: false, ..Host::default() }]
}

impl Bench {
    /// `a` streams, `b` does not. A moving wallpaper lies behind everything.
    fn new(of: Value) -> Self {
        let monitor = Some(Monitor { handle: 1, bounds: MAIN, name: "main".into() });
        let world = World {
            desk: Desk { monitor, desktop: Some("Default".into()), saver: false },
            hosts: moving_wallpaper(),
            input: Some(1),
            dimmed: Some(1.0),
            ..World::default()
        };
        let (world, signals, now) = (Arc::new(Mutex::new(world)), Arc::new(Signals::default()), Instant::now());
        let parts = Parts {
            signals: signals.clone(),
            eyes: Box::new(FakeEyes(world.clone())),
            camera: Box::new(FakeCamera(world.clone())),
            gate: Gate::default(),
            log: Arc::new(Log::none()),
        };
        let (a, b) = (FakeLamp::default(), FakeLamp::default());
        let mut engine = Engine::new(parts, settings(of), map(), now);
        engine.add("a", Box::new(a.clone()), true);
        engine.add("b", Box::new(b.clone()), false);
        Self { world, signals, engine, a, b, now }
    }

    /// Started, and the moving wallpaper has given a picture.
    fn running(of: Value) -> Self {
        let mut bench = Self::new(of);
        bench.beats(2);
        bench.give(C);
        bench.beats(1);
        bench
    }

    fn beats(&mut self, count: usize) {
        for _ in 0..count {
            self.now += Duration::from_millis(66);
            self.engine.tick(self.now);
        }
    }

    fn world(&self, change: impl FnOnce(&mut World)) {
        change(&mut self.world.lock().unwrap());
        self.signals.look_again();
    }

    fn last_shot(&self) -> Arc<FakeShot> {
        self.world.lock().unwrap().shots.last().unwrap().clone()
    }

    fn give(&self, colour: Rgb) {
        self.last_shot().give(colour, 3);
    }

    fn looks(&self) -> usize {
        self.world.lock().unwrap().looks
    }

    fn opened(&self) -> Vec<isize> {
        std::mem::take(&mut self.world.lock().unwrap().opened)
    }

    fn is_all_retired(&self) -> bool {
        self.world.lock().unwrap().shots.iter().all(|s| s.retired.load(SeqCst))
    }
}

#[test]
fn the_wallpaper_picture_comes_first_and_then_the_moving_one() {
    let mut b = Bench::new(json!({}));
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour(), b.b.colour(), b.engine.mode()), (vec![0], W, W, "wallpaper"));
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![7], W), "the last colours stay until the new source has given a picture");
    let still = b.world.lock().unwrap().shots[0].clone();
    assert!(!still.retired.load(SeqCst));
    b.give(C);
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour()), (C, C));
    assert!(still.retired.load(SeqCst));
    // real darkness is shown
    b.give(BLACK);
    b.beats(1);
    assert_eq!(b.a.colour(), BLACK);
    // nothing new, nothing sent, nothing looked for
    let (sent, looks) = (b.a.sent(), b.looks());
    b.beats(50);
    assert_eq!((b.a.sent(), b.looks(), b.opened().len()), (sent, looks, 0));
}

#[test]
fn a_program_that_fills_the_display_takes_over_and_gives_back() {
    let mut b = Bench::running(json!({"fullscreen_intensity": 100}));
    b.opened();
    b.world(|w| w.windows = vec![app(5, "game.exe")]);
    b.beats(1);
    assert_eq!((b.opened(), b.engine.mode(), b.engine.seen().app, b.a.colour()), (vec![5], "app", true, C));
    b.give(D);
    b.beats(1);
    assert_eq!(b.a.colour(), D);
    // the same window again is no reason to begin anew, a moved one is
    b.signals.look_again();
    b.beats(1);
    assert!(b.opened().is_empty());
    b.world(|w| w.windows[0].bounds = Rect(-1, 0, 3841, 1600));
    b.beats(1);
    assert_eq!(b.opened(), [5]);
    b.world(|w| w.windows.clear());
    b.beats(1);
    assert_eq!((b.opened(), b.engine.mode(), b.a.colour()), (vec![7], "wallpaper", D));
}

#[test]
fn without_a_moving_wallpaper_the_windows_wallpaper_stays() {
    let mut b = Bench::new(json!({"fullscreen_intensity": 100}));
    b.world(|w| w.hosts.clear());
    b.beats(3);
    assert_eq!((b.opened(), b.a.colour(), b.engine.mode()), (vec![0], W, "wallpaper"));
    b.world(|w| w.windows = vec![app(5, "game.exe")]);
    b.beats(1);
    b.give(D);
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![5], D));
    // the program has ended: its colours do not stay
    b.world(|w| w.windows.clear());
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![0], W));
    // the moving wallpaper comes without a word from Windows
    b.world.lock().unwrap().hosts = moving_wallpaper();
    b.beats(20);
    assert_eq!(b.opened(), [7]);
}

#[test]
fn nothing_at_all_to_show_keeps_the_last_colours() {
    let mut b = Bench::running(json!({}));
    b.world(|w| (w.no_wallpaper, w.hosts) = (true, Vec::new()));
    b.opened();
    b.beats(100);
    assert_eq!((b.a.colour(), b.engine.mode()), (C, "waiting"));
    assert_eq!(b.opened(), [0], "not read again and again");
}

#[test]
fn a_lost_or_refused_capture_is_begun_again() {
    let mut b = Bench::running(json!({}));
    b.opened();
    b.last_shot().look.lock().unwrap().closed = true;
    b.world.lock().unwrap().refuse = true;
    b.beats(2);
    assert_eq!((b.opened(), b.a.colour()), (vec![7], C));
    // windows that move do not make it try more often
    for _ in 0..14 {
        b.signals.look_again();
        b.beats(1);
    }
    assert!(b.opened().is_empty() && b.engine.report()["error"] == "refused");
    b.world.lock().unwrap().refuse = false;
    b.beats(3);
    assert_eq!(b.opened(), [7]);
    b.give(D);
    b.beats(1);
    assert_eq!((b.a.colour(), &b.engine.report()["error"]), (D, &Value::Null));
}

#[test]
fn another_main_display_is_captured_anew() {
    let mut b = Bench::running(json!({}));
    b.opened();
    let become_main = |b: &Bench, handle, bounds| b.world(|w| w.desk.monitor = Some(Monitor { handle, bounds, name: "other".into() }));
    become_main(&b, 2, Rect(0, 0, 2560, 1600));
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![7], C), "the moving wallpaper lies on this one too");
    become_main(&b, 3, Rect(3840, 0, 6400, 1600));
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![0], W), "but not on this one");
    b.world(|w| w.hosts[0].inside[0].1 = Rect(3840, 0, 6400, 1600));
    b.beats(1);
    assert_eq!(b.opened(), [7]);
}

/// Goes to rest by `enter`, comes back by `leave`.
fn rests(reason: &str, enter: impl Fn(&Bench), leave: impl Fn(&Bench)) {
    let mut b = Bench::running(json!({}));
    b.opened();
    enter(&b);
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour(), b.engine.mode()), (BLACK, BLACK, "resting"), "{reason}");
    assert_eq!(b.engine.report()["rest_reason"], reason);
    assert!(b.is_all_retired(), "{reason}");
    b.beats(100);
    assert!(b.opened().is_empty() && b.a.colour() == BLACK, "{reason}");
    leave(&b);
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![0], W), "{reason}: fresh colours, not the old ones");
    b.beats(1);
    assert_eq!(b.opened(), [7]);
    assert!(b.a.renewed() > 0, "{reason}");
}

#[test]
fn every_rest_is_black_ends_the_capture_and_comes_back_fresh() {
    let set = |of: fn(&Signals) -> &AtomicBool, to| move |b: &Bench| {
        of(&b.signals).store(to, SeqCst);
        b.signals.start_again();
    };
    rests("session-locked", set(|s| &s.locked, true), set(|s| &s.locked, false));
    rests("power-suspended", set(|s| &s.suspended, true), set(|s| &s.suspended, false));
    rests("display-asleep", set(|s| &s.display_off, true), set(|s| &s.display_off, false));
    let desktop = |name: Option<&'static str>| move |b: &Bench| b.world(|w| w.desk.desktop = name.map(Into::into));
    rests("secure-desktop", desktop(Some("Winlogon")), desktop(Some("Default")));
    rests("secure-desktop", desktop(None), desktop(Some("Default")));
    let monitor = |there: bool| {
        move |b: &Bench| {
            let monitor = Monitor { handle: 1, bounds: MAIN, name: "main".into() };
            b.world(|w| w.desk.monitor = there.then_some(monitor));
        }
    };
    rests("monitor-disconnected", monitor(false), monitor(true));
}

#[test]
fn the_end_of_a_rest_is_found_without_a_message() {
    let mut b = Bench::running(json!({}));
    b.world(|w| w.desk.desktop = None);
    b.beats(1);
    b.world.lock().unwrap().desk.desktop = Some("Default".into());
    b.beats(20);
    assert_eq!(b.engine.report()["rest_reason"], "");
}

#[test]
fn after_the_automatic_screensaver_only_input_lights_up() {
    let mut b = Bench::running(json!({}));
    b.world(|w| w.desk.saver = true);
    b.beats(1);
    assert_eq!((b.a.colour(), &b.engine.report()["rest_reason"]), (BLACK, &json!("automatic-screensaver")));
    b.world(|w| w.desk.saver = false);
    b.beats(100);
    assert_eq!((b.a.colour(), &b.engine.report()["rest_reason"]), (BLACK, &json!("awaiting-user-input")));
    // no message says that there was input
    b.world.lock().unwrap().input = Some(2);
    b.beats(1);
    assert_eq!(b.a.colour(), W);
}

#[test]
fn a_screensaver_started_by_hand_is_watched() {
    let mut b = Bench::running(json!({}));
    b.opened();
    b.world(|w| w.windows = vec![Window { tool: true, ..app(9, "wallpaper.scr") }]);
    b.beats(1);
    assert_eq!((b.opened(), b.engine.mode(), b.engine.seen()), (vec![9], "screensaver", Seen { app: false, saver: true }));
    // it is no program with a level of its own
    b.give(C);
    b.beats(1);
    assert_eq!(b.a.colour(), C);
}

#[test]
fn lights_are_taken_over_again_when_that_does_not_show() {
    let mut b = Bench::running(json!({}));
    b.signals.locked.store(true, SeqCst);
    b.beats(1);
    b.signals.locked.store(false, SeqCst);
    b.signals.start_again();
    b.beats(1);
    assert_eq!((b.a.renewed(), b.b.renewed()), (1, 0));
}

#[test]
fn a_fullscreen_program_has_its_own_levels_and_may_have_none() {
    let of = json!({"fullscreen_intensity": 50, "fullscreen_profiles": {"player.exe": {"a": 30}, "work.exe": {"a": 0, "b": 0}}});
    let mut b = Bench::running(of);
    b.world(|w| w.windows = vec![app(5, "player.exe")]);
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour()), (Rgb(60, 30, 12), Rgb(100, 50, 20)));
    b.opened();
    b.world(|w| w.windows = vec![app(6, "work.exe")]);
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour(), b.engine.report()["capture_paused"].as_bool()), (BLACK, BLACK, Some(true)));
    assert!(b.is_all_retired() && b.opened().is_empty() && b.engine.seen().app);
    b.world(|w| w.windows.clear());
    b.beats(1);
    assert_eq!((b.opened(), b.a.colour()), (vec![0], W));
    b.beats(2);
    assert_eq!(b.opened(), [7], "begun once");
    b.give(C);
    b.beats(1);
    assert_eq!(b.a.colour(), C);
}

#[test]
fn a_pause_ends_the_capture_but_not_the_looking() {
    let mut b = Bench::running(json!({}));
    b.opened();
    b.engine.adjust.paused = true;
    b.beats(2);
    assert!(b.a.colour() == BLACK && b.is_all_retired() && b.engine.is_idle());
    b.world(|w| w.windows = vec![app(5, "game.exe")]);
    b.beats(1);
    assert!(b.engine.seen().app && b.opened().is_empty());
    b.engine.adjust.paused = false;
    b.beats(2);
    assert_eq!(b.opened(), [0, 5]);
    // switched off and at level 0 are the same
    for of in [json!({"enabled": false}), json!({"lighting_intensity": 0}), json!({"device_intensity": {"a": 0, "b": 0}})] {
        let mut b = Bench::running(json!({}));
        b.engine.configure(settings(of), map());
        b.beats(1);
        assert!(b.a.colour() == BLACK && b.is_all_retired());
    }
}

#[test]
fn pathwefts_own_effect_keeps_the_picture_coming_while_the_lights_are_dark() {
    let mut b = Bench::running(json!({}));
    b.engine.adjust.paused = true;
    assert!(b.engine.shot_for_grid(b.now).is_some());
    b.beats(2);
    assert!(b.a.colour() == BLACK && !b.is_all_retired() && !b.engine.is_idle());
    // nobody asks any more
    b.beats(60);
    assert!(b.is_all_retired());
    b.signals.locked.store(true, SeqCst);
    b.beats(1);
    assert!(b.engine.shot_for_grid(b.now).is_none());
}

#[test]
fn the_display_and_the_night_dim_the_lights() {
    let mut b = Bench::running(json!({"device_night_level": {"b": 50}}));
    b.world.lock().unwrap().dimmed = Some(0.5);
    b.beats(20);
    assert_eq!((b.a.colour(), b.b.colour()), (Rgb(100, 50, 20), Rgb(100, 50, 20)));
    // the warm screen knows better than the table
    b.engine.adjust = Adjust { paused: false, brightness: Some(1.0), night: Some(1.0) };
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour()), (C, Rgb(100, 50, 20)));
    // a table that cannot be read changes nothing
    b.engine.adjust = Adjust::default();
    b.world.lock().unwrap().dimmed = None;
    b.beats(20);
    assert_eq!(b.a.colour(), C);
}

#[test]
fn white_shows_which_light_it_is_for_two_seconds() {
    let mut b = Bench::running(json!({}));
    b.engine.test(Test::Identify { which: Some("b".into()) }, b.now);
    b.beats(1);
    assert_eq!((b.a.colour(), b.b.colour()), (BLACK, Rgb(255, 255, 255)));
    b.beats(31);
    assert_eq!((b.a.colour(), b.b.colour()), (C, C));
    // not while it has to be dark
    b.engine.test(Test::Identify { which: None }, b.now);
    b.signals.locked.store(true, SeqCst);
    b.beats(1);
    assert_eq!(b.a.colour(), BLACK);
}

#[test]
fn a_changed_map_is_used_at_once() {
    let mut b = Bench::running(json!({}));
    b.opened();
    b.engine.configure(settings(json!({"device_intensity": {"a": 50}})), map());
    b.beats(1);
    assert_eq!((b.a.colour(), b.opened().len(), *b.last_shot().sets.lock().unwrap()), (Rgb(100, 50, 20), 0, 1));
    // one light less: the picture is taken again for the new number
    b.engine.configure(settings(json!({})), map()[..1].to_vec());
    b.beats(2);
    assert_eq!(b.opened(), [0, 7]);
    assert_eq!(b.engine.shown(1), None);
}

#[test]
fn a_light_that_comes_later_gets_the_colours_that_are_there() {
    let mut b = Bench::running(json!({}));
    let late = FakeLamp::default();
    assert!(b.engine.remove("b").is_some());
    b.engine.add("b", Box::new(late.clone()), false);
    b.beats(1);
    assert_eq!(late.colour(), C);
}

#[test]
fn the_beat_goes_on_until_told_and_waits_while_dark() {
    let mut b = Bench::new(json!({"fps": 60}));
    let began = Instant::now();
    let mut count = 0;
    b.engine.run(|_| {
        count += 1;
        (count < 13).then_some(Duration::MAX)
    });
    let took = began.elapsed();
    assert!((190..1500).contains(&took.as_millis()), "{took:?}");
    b.signals.locked.store(true, SeqCst);
    let (began, mut count) = (Instant::now(), 0);
    b.engine.run(|_| {
        count += 1;
        (count < 3).then_some(Duration::MAX)
    });
    assert!(began.elapsed() >= Duration::from_millis(400));
    // whoever asks for more is called more often, and a bell ends the waiting
    let (began, mut count) = (Instant::now(), 0);
    b.engine.run(|_| {
        count += 1;
        (count < 6).then_some(Duration::from_millis(10))
    });
    assert!(began.elapsed() < Duration::from_millis(240), "{:?}", began.elapsed());
}
