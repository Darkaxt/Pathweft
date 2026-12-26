//! Read per-entry size precision carried by script listing files from `pw.size`.

use crate::resolver::text::SizePrecision;
use serde_json::{Map, Value};

pub(super) fn from_json(file: &Map<String, Value>) -> Option<SizePrecision> {
    let p = file.get("sizePrecision")?.as_object()?;
    let power = u8::try_from(p.get("power")?.as_u64()?).ok()?;
    let decimals = u8::try_from(p.get("decimals")?.as_u64()?).ok()?;
    (power > 0).then_some(SizePrecision { power, decimals })
}
