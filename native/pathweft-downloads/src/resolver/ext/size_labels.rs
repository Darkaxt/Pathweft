//! Preserve which size numbers in a script listing came from formatted labels.

use serde_json::{Value, json};
use std::collections::HashSet;

pub(super) fn mark(listing: &mut Value, rounded: &HashSet<u64>) {
    if let Some(files) = listing.get_mut("files").and_then(Value::as_array_mut) {
        for file in files.iter_mut().filter_map(Value::as_object_mut) {
            if file.get("size").and_then(Value::as_u64).is_some_and(|size| rounded.contains(&size)) {
                file.insert("about".into(), json!(true));
            } else {
                file.remove("about");
            }
        }
    }
}
