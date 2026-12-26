//! A job ID survives Resume; its individual failures do not.

use super::{Job, Links, Step, Store};
use serde_json::{Value, json};

impl Job {
    pub(super) fn fail(&mut self, note: impl Into<String>) {
        if self.step != Step::Failed || self.failure_episode.is_empty() {
            self.failure_episode = hex::encode(rand::random::<[u8; 16]>());
        }
        self.step = Step::Failed;
        self.note = note.into();
    }

    pub(super) fn with_failure_episode(&self, mut row: Value) -> Value {
        if self.step == Step::Failed {
            row["failureEpisode"] = json!(self.failure_episode);
        }
        row
    }
}

impl Store {
    pub(super) fn migrate_failure_episodes(&mut self) -> bool {
        let mut changed = false;
        for job in &mut self.jobs {
            if job.step == Step::Failed && job.failure_episode.is_empty() {
                job.fail(job.note.clone());
                changed = true;
            }
        }
        changed
    }
}

impl Links {
    pub(super) fn signal_failure(&self) {
        if let Some(event) = self.ask_event.get() {
            crate::win::signal_event(event);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn failed_jobs_keep_the_episode_on_disk_but_not_across_resume() {
        let mut store: Store = serde_json::from_value(json!({ "jobs": [{
            "id": "job-1", "work": { "kind": "file", "source": { "kind": "direct", "url": "https://a.example/file" } },
            "name": "file", "dir": "out", "step": "failed", "note": "Gone"
        }] })).unwrap();
        assert!(store.migrate_failure_episodes());
        let view = |job: &Job| job.with_failure_episode(json!({}));
        let first = view(&store.jobs[0]);
        assert!(first["failureEpisode"].as_str().is_some_and(|s| !s.is_empty()));
        store.jobs[0].fail("Still gone");
        assert_eq!(view(&store.jobs[0]), first);
        let mut restored: Store = serde_json::from_slice(&serde_json::to_vec(&store).unwrap()).unwrap();
        assert!(!restored.migrate_failure_episodes());
        let job = &mut restored.jobs[0];
        assert_eq!(view(job), first);
        job.anew();
        assert!(view(job).get("failureEpisode").is_none());
        job.fail("Gone");
        assert_ne!(view(job), first);
    }
}
