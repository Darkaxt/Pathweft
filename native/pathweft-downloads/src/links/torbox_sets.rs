//! Stands in for the TorBox part, which answers this itself: taken out when the two are merged.

use super::{Links, Store};
use serde_json::{Value, json};

impl Links {
    pub(super) fn torbox_sets(_: &Store) -> Value {
        json!({})
    }
}
