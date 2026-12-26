//! `pw.size`: a size as a site writes it, with how exact it is, and that precision read back from the files a script lists.

use crate::resolver::text::{self, SizePrecision};
use rquickjs::{Ctx, Function};
use serde_json::{Map, Value, json};

/// A label with a unit gives a Number that carries its precision, an exact size a plain number.
const SIZE_OF: &str = r#"
globalThis.__pwSizeOf = text => {
    if (text == null) return null;
    if (typeof text === "object" && text.__pwSizePrecision) return text;
    const r = JSON.parse(globalThis.__pwSize(String(text)));
    if (r == null) return null;
    if (!r.precision) return r.bytes;
    const n = new Number(r.bytes);
    Object.defineProperty(n, "__pwSizePrecision", { value: r.precision });
    return n;
};
"#;

pub(super) fn install(ctx: &Ctx<'_>) -> Result<(), String> {
    let size = Function::new(ctx.clone(), |s: Option<String>| -> String {
        match s.as_deref().and_then(text::size_label) {
            Some((bytes, precision)) => json!({ "bytes": bytes, "precision": precision }).to_string(),
            None => "null".into(),
        }
    })
    .map_err(|e| e.to_string())?;
    ctx.globals().set("__pwSize", size).map_err(|e| e.to_string())?;
    ctx.eval::<(), _>(SIZE_OF).map_err(|e| e.to_string())
}

pub(super) fn from_json(file: &Map<String, Value>) -> Option<SizePrecision> {
    let p = file.get("sizePrecision")?.as_object()?;
    let power = u8::try_from(p.get("power")?.as_u64()?).ok()?;
    let decimals = u8::try_from(p.get("decimals")?.as_u64()?).ok()?;
    (power > 0).then_some(SizePrecision { power, decimals })
}
