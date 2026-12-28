//! What web pages sent through Click'n'Load (DL-17). Pathweft's window and other programs both see each request until one of them has
//! dealt with it (docs/DOWNLOADS-PARITY.md, Contract 9).

use crate::resolver::KEPT;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::sync::{Mutex, MutexGuard};
use std::time::Instant;

struct Asked {
    /// Of its list of links.
    id: String,
    package: Option<String>,
    at: Instant,
}

#[derive(Default)]
struct All {
    waiting: Vec<Asked>,
    /// By id: who has it.
    decided: HashMap<String, (String, Asked)>,
}

#[derive(Default)]
pub struct FromPages(Mutex<All>);

impl FromPages {
    /// Without those whose list is no longer kept.
    fn all(&self) -> MutexGuard<'_, All> {
        let mut all = self.0.lock().unwrap_or_else(|e| e.into_inner());
        all.waiting.retain(|a| a.at.elapsed() < KEPT);
        all.decided.retain(|_, (_, a)| a.at.elapsed() < KEPT);
        all
    }

    pub fn add(&self, id: String, package: Option<String>) {
        self.all().waiting.push(Asked { id, package, at: Instant::now() });
    }

    pub fn count(&self) -> usize {
        self.all().waiting.len()
    }

    pub fn waiting_ids(&self) -> HashSet<String> {
        self.all().waiting.iter().map(|a| a.id.clone()).collect()
    }

    /// Those whose list must not make room for another one: also one that a program takes in parts.
    pub fn kept_ids(&self) -> HashSet<String> {
        let all = self.all();
        all.waiting.iter().map(|a| a.id.clone()).chain(all.decided.keys().cloned()).collect()
    }

    /// A program other than `by` has begun to take this one.
    pub fn taken_by_another(&self, id: &str, by: &str) -> bool {
        self.all().decided.get(id).is_some_and(|(who, _)| who.starts_with("program/") && who != by)
    }

    pub fn list(&self) -> Value {
        json!(self.all().waiting.iter().map(|a| json!({ "id": a.id, "package": a.package, "ago": a.at.elapsed().as_secs() })).collect::<Vec<_>>())
    }

    /// `by` takes this request. Any other list of links is nobody's: that is fine too.
    pub fn claim(&self, id: &str, by: &str) -> Result<(), String> {
        let mut all = self.all();
        if all.decided.get(id).is_some_and(|(who, _)| who != by) {
            return Err("This request of a web page was answered elsewhere already".into());
        }
        if let Some(i) = all.waiting.iter().position(|a| a.id == id) {
            let asked = all.waiting.remove(i);
            all.decided.insert(id.into(), (by.into(), asked));
        }
        Ok(())
    }

    /// Nothing came of it: it waits again.
    pub fn give_back(&self, id: &str, by: &str) {
        let mut all = self.all();
        if all.decided.get(id).is_some_and(|(who, _)| who == by) && let Some((_, asked)) = all.decided.remove(id) {
            all.waiting.push(asked);
        }
    }

    /// Those of `ids` that still waited: nobody gets them now.
    pub fn drop_these(&self, ids: &[String]) -> Vec<String> {
        let mut all = self.all();
        let (gone, stay) = std::mem::take(&mut all.waiting).into_iter().partition::<Vec<_>, _>(|a| ids.contains(&a.id));
        all.waiting = stay;
        let told = gone.iter().map(|a| a.id.clone()).collect();
        all.decided.extend(gone.into_iter().map(|a| (a.id.clone(), (String::new(), a))));
        told
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_request_of_a_page_is_answered_once() {
        let p = FromPages::default();
        for id in ["a", "b", "c"] {
            p.add(id.into(), Some("Set".into()));
        }
        // Looking takes nothing.
        assert_eq!((p.list().as_array().unwrap().len(), p.count()), (3, 3));
        p.claim("a", "window").unwrap();
        assert!(p.claim("a", "window").is_ok() && p.claim("a", "program/1").is_err());
        // Refused, it waits again, also for the others.
        p.give_back("a", "program/1");
        assert_eq!(p.count(), 2);
        assert!(!p.taken_by_another("a", "program/1") && p.kept_ids().len() == 3);
        p.give_back("a", "window");
        p.claim("a", "program/1").unwrap();
        assert!(p.taken_by_another("a", "program/2") && !p.taken_by_another("a", "program/1"));
        assert_eq!(p.drop_these(&["a".into(), "b".into(), "x".into()]), ["b"]);
        assert!(p.claim("b", "window").is_err() && p.count() == 1);
        // A list of links that no page sent is not in here.
        assert!(p.claim("own", "window").is_ok() && p.claim("own", "program/1").is_ok());
    }
}
