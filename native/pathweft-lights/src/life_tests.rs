//! The whole engine in a process of its own, with pretended lights, displays and pictures. Pathweft's checks use it too
//! (`AmbientVerification`): `PATHWEFT_LIGHTS_CHILD` is its folder.
use super::*;
use crate::{
    awake::Need,
    clock::Ahead,
    control::tests::{desktop, pretend, Told},
    devices::plan::Plan,
    engine::tests::{FakeCamera, FakeEyes},
    gamma::{tests::straight, Found},
    levels::Ramp,
    pipe::{tests::Client, RECORD},
    store::Scratch,
};
use serde_json::Value;
use std::{
    fs,
    path::PathBuf,
    process::{Child, Command, Stdio},
    sync::atomic::AtomicBool,
    time::Duration,
};

const FOLDER: &str = "PATHWEFT_LIGHTS_CHILD";

/// A display whose table outlives the program, as a real one's does.
struct Lasting(PathBuf);

impl Lasting {
    fn blue(&self) -> Option<Vec<u16>> {
        serde_json::from_slice(&fs::read(&self.0).ok()?).ok()
    }
}

impl Displays for Lasting {
    fn list(&mut self) -> (Vec<Found>, Option<String>) {
        (vec![Found { name: "main".into(), ramp: self.ramp("main").unwrap(), white: None }], None)
    }
    fn ramp(&mut self, _: &str) -> io::Result<Ramp> {
        let mut ramp = straight();
        if let Some(blue) = self.blue() {
            ramp[2].copy_from_slice(&blue);
        }
        Ok(ramp)
    }
    fn set_ramp(&mut self, _: &str, ramp: &Ramp) -> io::Result<()> {
        crate::replace(&self.0, json!(ramp[2].to_vec()).to_string().as_bytes())
    }
    fn white(&mut self, _: &str) -> Option<u32> {
        None
    }
    fn set_white(&mut self, _: &str, _: u32) -> io::Result<bool> {
        Ok(false)
    }
}

/// The other light program runs while there is this file.
struct Rival(PathBuf);

impl Outside for Rival {
    fn front(&mut self) -> crate::screen::Front {
        Default::default()
    }
    fn runs(&mut self, program: &str) -> bool {
        program == RIVAL && self.0.exists()
    }
}

/// Something that takes its time at the end, while there is this file.
struct Slow(PathBuf);

impl Drop for Slow {
    fn drop(&mut self) {
        while self.0.exists() {
            std::thread::sleep(Duration::from_millis(10));
        }
    }
}

struct Asleep;

impl Power for Asleep {
    fn ask(&mut self, _: Need) -> io::Result<()> {
        Ok(())
    }
}

fn names(folder: &Path) -> Names {
    Names::of(&format!("-{}", folder.file_name().unwrap().to_string_lossy()))
}

/// Does nothing unless it is started for it.
#[test]
fn child() {
    let Some(folder) = std::env::var_os(FOLDER).map(PathBuf::from) else { return };
    let rival = folder.join("rival");
    let ended = run(&folder, &names(&folder), false, || rival.exists(), |_, _| {
        let (told, there, world) = (Told::default(), Arc::new(AtomicBool::new(true)), desktop());
        let mut lights = vec![
            pretend("ring", Plan::govee("H6609", 20), &told, &there),
            pretend("strip", Plan::strip("Strip", 48), &told, &there),
            pretend("mouse", Plan::mouse(8), &told, &there),
        ];
        if folder.join("keyboard").exists() {
            lights.push(Family { shared: true, ..pretend("keyboard", Plan::strip("Keyboard", 3), &told, &there) });
        }
        Ok(World {
            eyes: Box::new(FakeEyes(world.clone())),
            camera: Box::new(FakeCamera(world)),
            displays: Box::new(Lasting(folder.join("display"))),
            power: Box::new(Asleep),
            zone: Box::new(Ahead(1.0)),
            outside: Box::new(Rival(rival.clone())),
            lights,
            network: Arc::new(network::Nowhere),
            others: Others::default(),
            listening: vec![Box::new(Slow(folder.join("slow")))],
        })
    });
    println!("child: {ended:?}");
}

fn start(folder: &Path) -> Child {
    Command::new(std::env::current_exe().unwrap())
        .args(["life::tests::child", "--exact", "--nocapture"])
        .env(FOLDER, folder)
        .stdout(Stdio::piped())
        .spawn()
        .unwrap()
}

fn said(child: Child) -> String {
    String::from_utf8_lossy(&child.wait_with_output().unwrap().stdout).into_owned()
}

fn until<T>(what: &str, mut look: impl FnMut() -> Option<T>) -> T {
    for _ in 0..2000 {
        if let Some(found) = look() {
            return found;
        }
        std::thread::sleep(Duration::from_millis(10));
    }
    panic!("never came: {what}");
}

#[test]
fn one_copy_runs_a_crash_is_put_right_and_the_end_leaves_nothing() {
    let scratch = Scratch::new("life");
    let folder = &scratch.0;
    let warm = json!({"Temperature": 3500, "Brightness": 0.8});
    fs::write(folder.join("lights.json"), json!({"screen": {"managed": true, "settings": {"DayConfiguration": warm, "NightConfiguration": warm}}}).to_string()).unwrap();
    let display = Lasting(folder.join("display"));
    let is_warm = || display.blue().is_some_and(|b| b[200] < 30_000);
    let record = |pid: u32| {
        let record: Value = serde_json::from_slice(&fs::read(folder.join(RECORD)).ok()?).ok()?;
        (record["pid"] == pid).then_some(record)
    };

    let mut first = start(folder);
    let known = until("the first copy", || record(first.id()));
    until("the warm screen", || is_warm().then_some(()));
    let mut client = Client::new(&known);
    let mut lights = || client.ask(json!({"id": 1, "command": "snapshot"})).map(|a| a["result"]["online"].clone());
    until("the lights", || (lights()? == json!([true, true, true])).then_some(()));

    let second = said(start(folder));
    assert!(second.contains("child: Ok(Second)"), "{second}");
    assert!(record(first.id()).is_some() && first.try_wait().unwrap().is_none(), "the first one goes on");

    first.kill().unwrap();
    first.wait().unwrap();
    assert!(is_warm() && folder.join("displays.json").exists(), "what a crash leaves");

    let third = start(folder);
    until("the third copy", || record(third.id()));
    signal(&names(folder).end).unwrap().set();
    let third = said(third);
    assert!(third.contains("child: Ok(Orderly)"), "{third}");
    let blue = display.blue().unwrap();
    assert!(blue.iter().zip(straight()[2]).all(|(a, b)| a.abs_diff(b) <= 5), "the display is as it was");
    assert!(!folder.join(RECORD).exists() && !folder.join("displays.json").exists());
}

#[test]
fn a_test_ends_with_the_connection_that_began_it() {
    let scratch = Scratch::new("life-tester");
    let folder = &scratch.0;
    let child = start(folder);
    let known = until("the record", || serde_json::from_slice::<Value>(&fs::read(folder.join(RECORD)).ok()?).ok());
    let ask = |client: &mut Client, mut request: Value| {
        request["id"] = json!(1);
        client.ask(request).unwrap()
    };
    let mut page = Client::new(&known);
    let mut mode = || ask(&mut page, json!({"command": "snapshot"}))["result"]["test_mode"].as_str().unwrap().to_owned();
    // long enough for the engine to hear of a client that has gone
    let mut stays = |test: &str| (0..30).for_each(|_| {
        assert_eq!(mode(), test);
        std::thread::sleep(Duration::from_millis(10));
    });

    let (mut first, mut second) = (Client::new(&known), Client::new(&known));
    let test = ask(&mut first, json!({"command": "calibrate"}))["result"]["test"].clone();
    assert!(test.is_u64());
    assert_eq!(ask(&mut second, json!({"command": "identify", "device": "nobody"}))["ok"], false);
    assert_eq!(ask(&mut second, json!({"command": "keep_test", "test": test}))["result"]["accepted"], false);
    drop(second);
    stays("calibration"); // one that was refused does not own it
    drop(first);
    let mut page = Client::new(&known);
    let mut ends = || until("its end", || (ask(&mut page, json!({"command": "snapshot"}))["result"]["test_mode"] == "none").then_some(()));
    ends();

    let (mut first, mut second) = (Client::new(&known), Client::new(&known));
    ask(&mut first, json!({"command": "calibrate"}));
    assert_eq!(ask(&mut second, json!({"command": "preview_standby"}))["ok"], true);
    drop(first);
    stays("standby"); // the newer one's
    drop(second);
    ends();
    signal(&names(folder).end).unwrap().set();
    assert!(said(child).contains("child: Ok(Orderly)"));
}

#[test]
fn it_touches_nothing_while_the_other_light_program_runs() {
    let scratch = Scratch::new("life-rival");
    let folder = &scratch.0;
    let warm = json!({"Temperature": 3500, "Brightness": 0.8});
    fs::write(folder.join("lights.json"), json!({"screen": {"managed": true, "settings": {"DayConfiguration": warm, "NightConfiguration": warm}}}).to_string()).unwrap();
    let (rival, record, display) = (folder.join("rival"), folder.join(RECORD), Lasting(folder.join("display")));
    let log = || fs::read_to_string(folder.join("logs").join("lights.jsonl")).unwrap_or_default();
    let is_warm = || display.blue().is_some_and(|b| b[200] < 30_000);
    let is_straight = || display.blue().is_none_or(|b| b.iter().zip(straight()[2]).all(|(a, b)| a.abs_diff(b) <= 5));

    fs::write(&rival, b"").unwrap();
    let child = start(folder);
    until("that it waits", || log().contains("engine_waits").then_some(()));
    assert!(!record.exists() && display.blue().is_none(), "no page is answered and no display is changed");
    assert!(said(start(folder)).contains("Ok(Second)"));
    assert!(alone(folder, &names(folder), || ()).unwrap().is_none(), "nothing is taken over meanwhile");

    fs::remove_file(&rival).unwrap();
    until("its turn", || (record.exists() && is_warm()).then_some(()));
    fs::write(&rival, b"").unwrap();
    until("that it gives way", || (!record.exists() && log().matches("engine_waits").count() == 2).then_some(()));
    assert!(is_straight() && log().contains("lights_released"), "the display and the lights are as they were");

    signal(&names(folder).end).unwrap().set();
    let child = said(child);
    assert!(child.contains("child: Ok(Orderly)"), "{child}");
    assert_eq!(alone(folder, &names(folder), || 7).unwrap(), Some(7));
}

#[test]
fn of_two_sessions_of_the_user_only_one_has_the_lights() {
    let scratch = Scratch::new("life-session");
    let folder = &scratch.0;
    let log = || fs::read_to_string(folder.join("logs").join("lights.jsonl")).unwrap_or_default();
    // the other session's names are its own, so only the file tells
    let other = take(folder).unwrap();
    assert!(other.is_some() && take(folder).unwrap().is_none());
    assert!(alone(folder, &names(folder), || ()).unwrap().is_none());
    let child = start(folder);
    until("that it waits", || log().contains("another session").then_some(()));
    assert!(!folder.join(RECORD).exists() && !folder.join("display").exists());
    drop(other);
    until("its turn", || folder.join(RECORD).exists().then_some(()));
    assert!(take(folder).unwrap().is_none());
    signal(&names(folder).end).unwrap().set();
    let child = said(child);
    assert!(child.contains("child: Ok(Orderly)") && take(folder).unwrap().is_some(), "{child}");
}

#[test]
fn as_administrator_it_reaches_nothing() {
    let scratch = Scratch::new("life-elevated");
    let ended = run(&scratch.0, &names(&scratch.0), true, || panic!("it looks for the other program"), |_, _| panic!("it touches the PC"));
    assert_eq!(ended.unwrap(), Ended::Elevated);
    assert_eq!(fs::read_dir(&scratch.0).unwrap().count(), 0);
    crate::token::is_elevated().unwrap();
}

#[test]
fn broken_settings_end_it_with_a_word_in_the_log() {
    let scratch = Scratch::new("life-broken");
    fs::write(scratch.0.join("lights.json"), b"{broken").unwrap();
    let child = said(start(&scratch.0));
    assert!(child.contains("child: Err("), "{child}");
    assert_eq!(fs::read(scratch.0.join("lights.json")).unwrap(), b"{broken");
    let log = fs::read_to_string(scratch.0.join("logs").join("lights.jsonl")).unwrap();
    assert!(log.contains("engine_end") && log.contains("not readable"), "{log}");
}
