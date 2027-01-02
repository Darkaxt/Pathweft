//! Reconcile an accepted job whose liveness expired, without releasing any local work.

use super::*;
use crate::torbox::Observation;

const MISSING: &str = "TorBox no longer has this download";
const QUEUED: &str = "Saved TorBox download is queued; still on hold";
const FOUND: &str = "Saved TorBox download found; still on hold";

/// The section comes from the unchanged parent work. Its original URL, if any,
/// also stays there; never copy an origin into an independently mutable field.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(in crate::links) struct Recovery {
    id: Option<u64>,
    hash: String,
}

impl Job {
    pub(in crate::links) fn torbox_on_hold(&self) -> bool {
        self.torbox_recovery.is_some()
    }

    pub(super) fn retire_torbox(&mut self) {
        self.torbox_recovery = Some(Recovery { id: self.remote.take(), hash: self.hash.trim().to_ascii_lowercase() });
        self.fail(MISSING);
    }

    pub(super) fn recovery_phase(&self) -> Option<&'static str> {
        self.torbox_on_hold().then_some(if self.remote.is_some() { "remote_recovered" } else { "remote_missing" })
    }
}

impl Store {
    pub(in crate::links) fn migrate_torbox_recovery(&mut self) -> bool {
        let mut changed = false;
        for job in &mut self.jobs {
            // Old liveness retirement cleared the ID and wrote this specific
            // reason. Neither Failed, a hash, nor a saved URL alone proves acceptance.
            if job.step == Step::Failed && job.remote.is_none() && !job.torbox_on_hold()
                && !matches!(job.work, Work::File { .. }) && job.note == MISSING
            {
                job.retire_torbox();
                changed = true;
            }
        }
        changed
    }
}

impl Recovery {
    fn refers_to(&self, row: &Entry) -> bool {
        self.id == Some(row.id) || !self.hash.is_empty() && row.hash.eq_ignore_ascii_case(&self.hash)
    }

    fn matching<'a>(&self, work: &Work, list: &'a Observation<Vec<Entry>>) -> Option<&'a Entry> {
        if !list.complete || !list.well_formed { return None }
        let mut relevant = list.rows.iter().filter(|row| self.refers_to(row));
        let row = relevant.next()?;
        if relevant.next().is_some() || row.error.is_some() || (row.ready && row.files.is_empty()) {
            return None;
        }
        // Do not switch a known ID to another job, or accept a reused ID with a
        // different hash. An ID-less torrent can use the accepted content hash;
        // web work with only one remote identifier also needs the original URL.
        if self.id.is_some_and(|id| id != row.id) || (!self.hash.is_empty() && !row.hash.eq_ignore_ascii_case(&self.hash)) {
            return None;
        }
        match work {
            Work::Link { link, .. } => match row.source.as_deref() {
                Some(source) if source == link.as_str() => {}
                None if self.id.is_some() && !self.hash.is_empty() => {}
                _ => return None,
            },
            Work::Magnet { .. } | Work::Torrent { .. } if !self.hash.is_empty() => {}
            _ => return None,
        }
        Some(row)
    }
}

impl Links {
    pub(super) async fn reconcile_saved_torbox(&self, t: &TorBox, section: Section, jobs: &[Job], list: &Observation<Vec<Entry>>) {
        let needs_queue = jobs.iter().any(|j| j.torbox_recovery.as_ref().is_some_and(|saved| {
            !saved.hash.is_empty() && !list.rows.iter().any(|row| saved.refers_to(row))
        }));
        let queue = if needs_queue && list.complete { t.queued(section).await.ok() } else { None };
        let mut s = self.store();
        for old in jobs {
            let Some(saved) = &old.torbox_recovery else { continue };
            let Some(at) = s.jobs.iter().position(|j| j.id == old.id && j.torbox_recovery.as_ref() == Some(saved)) else { continue };
            let job = &s.jobs[at];
            if job.asked.as_ref().is_some_and(|a| !self.torrent_intent_agrees(a, &job.id)) { continue }
            let entry = saved.matching(&job.work, list).filter(|row| {
                !s.jobs.iter().enumerate().any(|(i, other)| i != at && match &other.work {
                    Work::File { source: Source::TorBox { section: other_section, id, .. } } => *other_section == section && *id == row.id,
                    Work::File { .. } => false,
                    work => matches!(work, Work::Link { .. }) == (section == Section::Webdl)
                        && (other.remote == Some(row.id) || other.torbox_recovery.as_ref().is_some_and(|r| r.matching(work, list).is_some_and(|e| e.id == row.id))),
                }) && !s.downloads.values().any(|h| matches!(h.source, Source::TorBox { section: other_section, id, .. } if other_section == section && id == row.id))
            });
            let job = &mut s.jobs[at];
            if let Some(row) = entry {
                job.remote = Some(row.id);
                job.step = Step::Fetching;
                job.failure_episode.clear();
                job.note = FOUND.into();
            } else if job.remote.is_none() {
                let queued = !list.rows.iter().any(|row| saved.refers_to(row))
                    && queue.as_ref().is_some_and(|q| q.complete && q.well_formed && q.rows.contains(&saved.hash));
                job.note = if queued { QUEUED } else { MISSING }.into();
            }
        }
    }
}
