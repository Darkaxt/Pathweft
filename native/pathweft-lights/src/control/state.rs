//! AMB-37: last-state checkpoint file (`lights-status.json`) beside the engine's other files, written atomically when
//! something other than counters and times changes, at most once a second. Never holds the control pipe record or token.
use crate::log::Log;
use serde_json::{json, Value};
use std::{
    fs,
    path::{Path, PathBuf},
    time::{Duration, Instant},
};

pub(super) const STATUS_FILE: &str = "lights-status.json";
/// AMB-34: whole-state health log cadence, also at rest.
pub(super) const HEALTH: Duration = Duration::from_secs(10);
const CADENCE: Duration = Duration::from_secs(1);

const VOLATILE: [&str; 15] = [
    "output_frames",
    "input_frames",
    "gpu_processing_ms",
    "changed_input_frames",
    "skipped_input_frames",
    "sampling_passes",
    "device_submissions",
    "led_writes",
    "callback_to_native_submit_ms",
    "native_submit_ms",
    "frame_age_ms",
    "output_fps",
    "first_frame_after_switch_ms",
    "updated_utc",
    "display_brightness_factor",
];

const VOLATILE_SCREEN: [&str; 4] = ["temperature", "brightness", "target_temperature", "target_brightness"];

pub(super) struct Checkpoint {
    path: PathBuf,
    last_check: Option<Instant>,
    last_state: Option<Value>,
    write_error: String,
}

impl Checkpoint {
    pub(super) fn new(folder: &Path) -> Self {
        Self { path: folder.join(STATUS_FILE), last_check: None, last_state: None, write_error: String::new() }
    }

    pub(super) fn is_due(&self, now: Instant) -> bool {
        self.last_check.is_none_or(|at| now.saturating_duration_since(at) >= CADENCE)
    }

    #[cfg(test)]
    pub(super) fn forget_time(&mut self) {
        self.last_check = None;
    }

    /// Writes the status snapshot when non-volatile state changed and at least 1 s elapsed (or `force` on shutdown).
    pub(super) fn maybe_write(&mut self, value: &Value, revision: u64, preview_encodes: u64, now: Instant, force: bool, log: &Log) {
        if !force && !self.is_due(now) {
            return;
        }
        self.last_check = Some(now);
        let state = stable(value.clone(), revision, preview_encodes);
        if self.last_state.as_ref() == Some(&state) {
            return;
        }
        let result = write_atomic(&self.path, value);
        let failure = result.err().map(|e| e.to_string()).unwrap_or_default();
        if failure != self.write_error {
            let event = if failure.is_empty() { "status_write_recovered" } else { "status_write_error" };
            log.write(event, json!({"message": failure}));
            self.write_error = failure;
        }
        if self.write_error.is_empty() {
            self.last_state = Some(state);
        }
    }
}

fn stable(mut value: Value, revision: u64, preview_encodes: u64) -> Value {
    if let Some(obj) = value.as_object_mut() {
        for key in VOLATILE {
            obj.remove(key);
        }
        if let Some(screen) = obj.get_mut("screen").and_then(Value::as_object_mut) {
            for key in VOLATILE_SCREEN {
                screen.remove(key);
            }
        }
        if let Some(rest) = obj.get_mut("rest_resume").and_then(Value::as_object_mut) {
            rest.remove("last_input_tick");
        }
        obj.insert("settings_revision".into(), json!(revision));
        obj.insert("preview_encodes".into(), json!(preview_encodes));
    }
    value
}

fn write_atomic(path: &Path, value: &Value) -> std::io::Result<()> {
    if let Some(folder) = path.parent() {
        fs::create_dir_all(folder)?;
    }
    let data = serde_json::to_vec_pretty(value)?;
    crate::replace(path, &data)
}
