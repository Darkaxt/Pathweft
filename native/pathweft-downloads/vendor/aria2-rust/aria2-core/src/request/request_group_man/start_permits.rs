//! Per-group start permits for speed-based admission (DL-48).
//!
//! When disabled, `RequestGroupMan` uses `max_concurrent` as usual.
//! When enabled, only groups holding a permit are promoted from the reserved queue.

use std::collections::HashSet;
use std::sync::Mutex;

use crate::request::request_group::GroupId;

#[derive(Default)]
struct State {
    enabled: bool,
    permits: HashSet<GroupId>,
    end_at: Option<u32>,
}

/// Thread-safe permit set shared between the engine and the downloads service.
#[derive(Default)]
pub struct StartPermits {
    state: Mutex<State>,
}

impl StartPermits {
    pub fn new() -> Self {
        Self::default()
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, State> {
        self.state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    /// Switch to permit mode; cancels any pending `end_at`.
    pub fn enable(&self) {
        let mut s = self.lock();
        s.enabled = true;
        s.end_at = None;
    }

    pub fn is_enabled(&self) -> bool {
        self.lock().enabled
    }

    /// Give a start permit to `gid`.
    pub fn grant(&self, gid: GroupId) {
        self.lock().permits.insert(gid);
    }

    pub fn has(&self, gid: GroupId) -> bool {
        self.lock().permits.contains(&gid)
    }

    /// Consume and return whether `gid` held a permit.
    pub fn take(&self, gid: GroupId) -> bool {
        self.lock().permits.remove(&gid)
    }

    pub fn has_any(&self) -> bool {
        !self.lock().permits.is_empty()
    }

    pub fn list(&self) -> Vec<GroupId> {
        self.lock().permits.iter().copied().collect()
    }

    /// Leave permit mode as soon as the engine's `max_concurrent` equals `max_concurrent`.
    pub fn end_at(&self, max_concurrent: u32) {
        let mut s = self.lock();
        if s.enabled {
            s.end_at = Some(max_concurrent);
        }
    }

    /// If a pending `end_at` matches `current_max_concurrent`, disable permit mode and return true.
    pub fn settle(&self, current_max_concurrent: u32) -> bool {
        let mut s = self.lock();
        if s.enabled && s.end_at == Some(current_max_concurrent) {
            s.enabled = false;
            s.end_at = None;
            s.permits.clear();
            true
        } else {
            false
        }
    }
}
