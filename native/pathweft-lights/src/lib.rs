//! Pathweft's ambient light engine (docs/AMBILIGHT.md). S270: the lights. S271: from the picture on the display to their colours.
//! S272: warm screen, keep awake, settings, control, start and end.
use std::{fs, io, path::Path};

pub mod awake;
pub mod capture;
pub mod clock;
pub mod config;
pub mod control;
pub mod day;
pub mod devices;
pub mod displays;
pub mod engine;
pub mod events;
pub mod eyes;
pub mod gamma;
pub mod import;
pub mod inherit;
pub mod keys;
pub mod levels;
pub mod life;
pub mod lights;
pub mod log;
pub mod map;
pub mod net;
pub mod output;
pub mod outside;
pub mod pipe;
pub mod rest;
pub mod runner;
pub mod sample;
pub mod screen;
pub mod shortcuts;
pub mod source;
pub mod store;
pub mod thread;
pub mod token;
pub mod usb;
pub mod wallpaper;

/// The old file stays whole until the new one is.
pub(crate) fn replace(path: &Path, data: &[u8]) -> io::Result<()> {
    let new = path.with_extension("new");
    fs::write(&new, data)?;
    fs::rename(&new, path)
}
