//! What a download's saved options leave out (#497). The engine tells one list of headers, so once a download was there nothing says which
//! of them the user typed and which a site or Byparr gave. Those that let somebody in stay in memory, as a typed sign-in does.

use super::engine::lines;
use serde::Serializer;
use serde_json::{Map, Value, json};

/// The option that holds them. It is no option of the engine and is never written down.
pub(super) const KEPT: &str = "in-memory-headers";

fn lets_in(line: &str) -> bool {
    let name = line.split(':').next().unwrap_or("").to_ascii_lowercase();
    ["cookie", "auth", "token", "csrf", "xsrf", "session", "key"].iter().any(|part| name.contains(part))
}

/// The options as the engine tells them, ready for a list that is saved. What is apart already stays so.
pub(super) fn split(mut o: Map<String, Value>) -> Map<String, Value> {
    let (kept, open): (Vec<_>, Vec<_>) = lines(o.remove("header")).into_iter().partition(|l| lets_in(l));
    if !open.is_empty() {
        o.insert("header".into(), json!(open));
    }
    if !kept.is_empty() {
        let mut all = lines(o.remove(KEPT));
        all.extend(kept);
        o.insert(KEPT.into(), json!(all));
    }
    o
}

/// The options as the engine takes them.
pub(super) fn whole(mut o: Map<String, Value>) -> Map<String, Value> {
    if let Some(kept) = o.remove(KEPT) {
        let mut all = lines(o.remove("header"));
        all.extend(lines(Some(kept)));
        o.insert("header".into(), json!(all));
    }
    o
}

pub(super) fn written<S: Serializer>(o: &Map<String, Value>, to: S) -> Result<S::Ok, S::Error> {
    to.collect_map(o.iter().filter(|(k, _)| *k != KEPT))
}
