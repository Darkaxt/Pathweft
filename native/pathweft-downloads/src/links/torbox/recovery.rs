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

    pub(super) fn recovery_needs_queue(&self, list: &Observation<Vec<Entry>>) -> bool {
        list.complete && self.torbox_recovery.as_ref().is_some_and(|r| {
            !r.hash.is_empty() && !list.rows.iter().any(|row| r.refers_to(row))
        })
    }

    pub(super) fn may_check_recovery(&self, at: u64) -> bool {
        self.after <= at && self.torbox_recovery.as_ref().is_some_and(|r| {
            !r.hash.is_empty() || r.id.is_some() && matches!(self.work, Work::Link { .. })
        })
    }

    pub(super) fn recovery_phase(&self) -> Option<&'static str> {
        self.torbox_on_hold().then_some(if self.remote.is_some() { "remote_recovered" } else { "remote_missing" })
    }
}

impl Store {
    pub(in crate::links) fn saved_torbox_holds(&self) -> BTreeMap<String, String> {
        self.jobs.iter().map(|j| (j, None)).chain(self.through.rows(&self.jobs))
            .filter(|(j, by)| by.unwrap_or(j).torbox_on_hold())
            .map(|(j, _)| (j.id.clone(), j.name.clone())).collect()
    }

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
        self.torbox_recovery_dirty |= changed;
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
        if relevant.next().is_some()
            || list.rows.iter().filter(|e| e.id == row.id).count() != 1
            || list.rows.iter().filter(|e| e.hash.eq_ignore_ascii_case(&row.hash)).count() != 1
            || row.error.is_some() || (row.ready && row.files.is_empty())
        {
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
    pub(super) fn cool_recovery<'a>(&self, jobs: impl IntoIterator<Item = &'a Job>, error: &TorBoxError) {
        let after = now() + error.retry.unwrap_or(if error.unreachable { 15 } else { 60 });
        for old in jobs {
            self.edit(&old.id, |j| if j.torbox_on_hold() { j.after = j.after.max(after); });
        }
    }

    pub(super) fn reconcile_saved_torbox(&self, section: Section, jobs: &[Job], list: &Observation<Vec<Entry>>, queue: Option<&Result<Observation<HashSet<String>>, TorBoxError>>) {
        if !list.complete || !list.well_formed { return; }
        let mut s = self.store();
        let mut changed = false;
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
                let pinned = Recovery { id: Some(row.id), hash: row.hash.clone() };
                if job.remote == Some(row.id) && job.torbox_recovery.as_ref() == Some(&pinned) { continue; }
                job.torbox_recovery = Some(pinned);
                job.remote = Some(row.id);
                job.step = Step::Fetching;
                job.failure_episode.clear();
                job.note = FOUND.into();
                changed = true;
            } else {
                let needs_queue = job.recovery_needs_queue(list);
                let complete_queue = queue.and_then(|q| q.as_ref().ok()).filter(|q| q.complete && q.well_formed);
                if job.remote.is_none() && needs_queue && complete_queue.is_none() { continue; }
                let queued = needs_queue && complete_queue.is_some_and(|q| q.rows.contains(&saved.hash));
                // The complete main list no longer confirms the association.
                // Keep the pinned identity; a queue result cannot restore it.
                let note = if queued { QUEUED } else { MISSING };
                if job.remote.take().is_some() || job.note != note {
                    job.fail(note);
                    changed = true;
                }
            }
        }
        s.torbox_recovery_dirty |= changed;
    }
}
