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

/// HOST-18, #511: a site's refusal for the log: drops any quoted page text, scrubs the file's name
/// in any letter case, and replaces addresses, identifiers, long tokens and 4+ digit runs with "…".
/// Of a wait, whose text is often the site's own, only the site and the time are kept.
pub(super) fn for_the_log(refusal: &str, wait: Option<u64>, file: &str) -> String {
    if let Some(seconds) = wait {
        return format!("{}: asked to wait {seconds} s", refusal.split(": ").next().unwrap_or_default());
    }
    let head = refusal.split(" It says: \"").next().unwrap_or(refusal);
    let scrubbed = replace_case_insensitive(head, file, "\u{2026}");
    scrubbed
        .split_whitespace()
        .map(|w| if is_sensitive_word(w) { "\u{2026}" } else { w })
        .collect::<Vec<_>>()
        .join(" ")
}

fn is_sensitive_word(w: &str) -> bool {
    if w.contains("://") || w.contains(['@', '=']) || w.chars().count() > 20 {
        return true;
    }
    if w.trim_matches(|c| c == '.' || c == ':').contains(['.', ':']) {
        return true;
    }
    let mut digits = 0;
    for c in w.chars() {
        if c.is_ascii_digit() {
            digits += 1;
            if digits >= 4 {
                return true;
            }
        } else {
            digits = 0;
        }
    }
    false
}

fn replace_case_insensitive(text: &str, needle: &str, with: &str) -> String {
    if needle.is_empty() {
        return text.to_string();
    }
    let needle_chars: Vec<char> = needle.to_lowercase().chars().collect();
    if needle_chars.is_empty() {
        return text.to_string();
    }
    let mut out = String::with_capacity(text.len());
    let mut i = 0;
    while i < text.len() {
        let rest = &text[i..];
        let mut matched_bytes = 0;
        let mut n_idx = 0;
        let mut ok = true;
        for ch in rest.chars() {
            for lc in ch.to_lowercase() {
                if n_idx >= needle_chars.len() || lc != needle_chars[n_idx] {
                    ok = false;
                    break;
                }
                n_idx += 1;
            }
            if !ok {
                break;
            }
            matched_bytes += ch.len_utf8();
            if n_idx == needle_chars.len() {
                break;
            }
        }
        if ok && n_idx == needle_chars.len() {
            out.push_str(with);
            i += matched_bytes;
        } else if let Some(ch) = rest.chars().next() {
            out.push(ch);
            i += ch.len_utf8();
        } else {
            break;
        }
    }
    out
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
    fn the_log_gets_no_address_and_no_file_name() {
        let line = for_the_log("Site: My file.zip is not at https://a.example/x?key=1 now", None, "My file.zip");
        assert_eq!(line, "Site: \u{2026} is not at \u{2026} now");
        assert_eq!(for_the_log("Site: Gone", None, ""), "Site: Gone");
        assert_eq!(
            for_the_log("Site: answered with a page. It says: \"Private page text 192.0.2.1\"", None, ""),
            "Site: answered with a page."
        );
        assert_eq!(for_the_log("Wait 10 min for 192.0.2.1", None, ""), "Wait 10 min for \u{2026}");
        assert_eq!(for_the_log("See mirror.example.org for MY FILE.ZIP", None, "my file.zip"), "See \u{2026} for \u{2026}");
        assert_eq!(for_the_log("Wait 5 min, id=a1b2c3", None, ""), "Wait 5 min, \u{2026}");
        assert_eq!(for_the_log("Server error 403", None, ""), "Server error 403");
        assert_eq!(for_the_log("Site: You have to wait 5 minutes, ID = ABC123", Some(300), ""), "Site: asked to wait 300 s");
    }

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
