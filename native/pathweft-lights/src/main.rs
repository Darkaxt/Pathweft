//! Pathweft's ambient light engine, started by Pathweft's helper: `pathweft-lights.exe --folder <settings folder>`.
#![windows_subsystem = "windows"]
use pathweft_lights::{
    awake::Requests,
    capture, clock,
    control::{network, RIVAL},
    displays,
    events::{Events, Signals},
    eyes, import,
    inherit::Others,
    life::{self, Ended, Names, World},
    lights::{present, usb_families},
    log::Log,
    outside::{self, Outside},
    thread::Com,
    token::is_elevated,
    usb::{self, Bus},
};
use serde_json::json;
use std::{
    ffi::{OsStr, OsString},
    io,
    path::{Path, PathBuf},
    process::ExitCode,
    sync::Arc,
};

fn world(signals: &Arc<Signals>, log: &Arc<Log>) -> io::Result<World> {
    let errors = log.clone();
    std::panic::set_hook(Box::new(move |what| {
        let at = what.location().map(|l| format!("{}:{}", l.file(), l.line()));
        errors.write("panic", json!({"at": at}));
    }));
    let bus: Arc<dyn Bus> = Arc::new(usb::Windows);
    let devices = signals.clone();
    // first of all this thread learns to see true pixels
    let eyes = Box::new(eyes::Real::new());
    Ok(World {
        eyes,
        camera: Box::new(capture::Real { log: log.clone() }),
        displays: Box::new(displays::Real),
        power: Box::new(Requests::default()),
        zone: Box::new(clock::Windows),
        outside: Box::new(outside::Real),
        lights: usb_families(&bus),
        network: Arc::new(network::Real),
        others: Others::of_this_user(),
        listening: vec![Box::new(Events::start(signals.clone(), log.clone())?), Box::new(usb::Watch::start(move || devices.devices_changed())?)],
    })
}

/// `--there <settings folder>`: whether one of the USB lights we know is plugged in, without opening any. Those that will follow
/// the screen or have an effect of their own are listed, so that Pathweft's own effects can let go of them first.
fn there(folder: &Path) -> bool {
    let bus: Arc<dyn Bus> = Arc::new(usb::Windows);
    let (any, follow) = present(&usb_families(&bus), folder);
    // nobody may be listening
    let _ = io::Write::write_all(&mut io::stdout(), follow.as_bytes());
    any
}

/// AMB-10: it never works with the rights of an administrator. When Windows does not say, it does not work either.
fn elevated() -> bool {
    is_elevated().unwrap_or(true)
}

/// `--import <the old program's settings folder> <settings folder> <seal> [light ...]`: AMB-31. Says how many lights were taken over and which
/// effects were not, or why nothing was. The lights are those, by their old names, that are still the ones their effects were chosen for.
/// `--import-check <the old program's settings folder> [light ...]` says the same and writes nothing;
/// its `seal` stands for what it has said, and only that is imported.
fn take_over(from: &Path, to: Option<(&Path, &OsStr)>, same: &[OsString]) -> ExitCode {
    if elevated() {
        let _ = io::Write::write_all(&mut io::stdout(), json!({"error": "the ambient lights never run as administrator"}).to_string().as_bytes());
        return ExitCode::from(5);
    }
    let same: Vec<String> = same.iter().map(|name| name.to_string_lossy().into_owned()).collect();
    let done = match to {
        Some((to, seal)) => life::alone(to, &Names::of(""), || import::take_over(from, to, &seal.to_string_lossy(), &same, &network::Real)),
        None => Ok(Some(import::check(from, &same))),
    };
    let (code, said) = match done {
        Ok(Some(Ok(taken))) => (ExitCode::SUCCESS, taken),
        Ok(None) => (ExitCode::from(3), json!({"error": "the ambient lights run already"})),
        Ok(Some(Err(e))) | Err(e) => (ExitCode::FAILURE, json!({"error": e.to_string()})),
    };
    let _ = io::Write::write_all(&mut io::stdout(), said.to_string().as_bytes());
    code
}

/// 0: ended in order, 1: an error (see the log), 2: started wrongly, 3: another copy runs, 4: none of the known lights is there,
/// 5: started as administrator.
fn main() -> ExitCode {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let folder = match &args[..] {
        [name, folder] if name == "--there" => return if there(Path::new(folder)) { ExitCode::SUCCESS } else { ExitCode::from(4) },
        [name, from, to, seal, same @ ..] if name == "--import" && Path::new(to).is_absolute() => return take_over(Path::new(from), Some((Path::new(to), seal)), same),
        [name, from, same @ ..] if name == "--import-check" => return take_over(Path::new(from), None, same),
        [name, folder] if name == "--folder" => PathBuf::from(folder),
        _ => return ExitCode::from(2),
    };
    if !folder.is_absolute() {
        return ExitCode::from(2);
    }
    let _com = Com::new();
    match life::run(&folder, &Names::of(""), elevated(), || outside::Real.runs(RIVAL), world) {
        Ok(Ended::Orderly) => ExitCode::SUCCESS,
        Ok(Ended::Second) => ExitCode::from(3),
        Ok(Ended::Elevated) => ExitCode::from(5),
        Err(_) => ExitCode::FAILURE,
    }
}
