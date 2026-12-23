//! Engine option catalogue and validation (DL-19, DL-26).

use aria2_core::config::option::{OptionCategory, OptionDef, OptionRegistry, OptionType, OptionValue};
use aria2_core::config::runtime::{ChangeableKind, is_global_option_changeable, is_option_changeable};
use serde_json::{Map, Value, json};
use std::collections::BTreeMap;
use std::sync::LazyLock;

static REGISTRY: LazyLock<OptionRegistry> = LazyLock::new(OptionRegistry::new);

/// Options Pathweft owns or refuses in `settings.json` (DL-19).
/// Each entry is `(canonical_option_name, reason)`.
pub const OWNED_OPTIONS: &[(&str, &str)] = &[
    // RPC listener and secret (DL-02)
    ("enable-rpc", "Owned by Pathweft's local RPC server"),
    ("rpc-listen-port", "Owned by Pathweft's local RPC server"),
    ("rpc-listen-all", "Owned by Pathweft's local RPC server"),
    ("rpc-listen-address", "Owned by Pathweft's local RPC server"),
    ("rpc-secret", "Owned by Pathweft's local RPC server"),
    ("rpc-user", "Owned by Pathweft's local RPC server"),
    ("rpc-passwd", "Owned by Pathweft's local RPC server"),
    ("rpc-allow-origin-all", "Owned by Pathweft's local RPC server"),
    ("rpc-certificate", "Owned by Pathweft's local RPC server"),
    ("rpc-private-key", "Owned by Pathweft's local RPC server"),
    ("rpc-secure", "Owned by Pathweft's local RPC server"),
    ("rpc-max-request-size", "Owned by Pathweft's local RPC server"),
    // Session and input files (DL-02)
    ("save-session", "Owned by Pathweft's session management"),
    ("save-session-interval", "Owned by Pathweft's session management"),
    ("input-file", "Owned by Pathweft's session management"),
    // Logging (DL-02)
    ("log", "Owned by Pathweft's log rotation"),
    ("log-level", "Owned by Pathweft's log rotation"),
    ("log-max-size", "Owned by Pathweft's log rotation"),
    ("log-max-files", "Owned by Pathweft's log rotation"),
    ("console-log-level", "Owned by Pathweft's log rotation"),
    // Console, daemon and process lifecycle (DL-02)
    ("daemon", "Owned by Pathweft's service lifecycle"),
    ("quiet", "Owned by Pathweft's service lifecycle"),
    ("show-console-readout", "Owned by Pathweft's service lifecycle"),
    ("summary-interval", "Owned by Pathweft's service lifecycle"),
    ("human-readable", "Owned by Pathweft's service lifecycle"),
    ("truncate-console-readout", "Owned by Pathweft's service lifecycle"),
    ("enable-color", "Owned by Pathweft's service lifecycle"),
    ("stop", "Owned by Pathweft's service lifecycle"),
    ("stop-with-process", "Owned by Pathweft's service lifecycle"),
    ("show-files", "Owned by Pathweft's service lifecycle"),
    ("version", "Owned by Pathweft's service lifecycle"),
    ("help", "Owned by Pathweft's service lifecycle"),
    // Program-execution hooks (DL-19 ruling)
    ("on-download-start", "External hooks are disabled for security"),
    ("on-download-pause", "External hooks are disabled for security"),
    ("on-download-stop", "External hooks are disabled for security"),
    ("on-download-complete", "External hooks are disabled for security"),
    ("on-download-error", "External hooks are disabled for security"),
    ("on-bt-download-complete", "External hooks are disabled for security"),
    // Configuration files (DL-02)
    ("conf-path", "Owned by Pathweft's settings"),
    ("no-conf", "Owned by Pathweft's settings"),
    // Upstream self-update (DL-01)
    ("check-update", "Upstream self-update is disabled"),
    ("update-check-interval", "Upstream self-update is disabled"),
    ("disable-update-check", "Upstream self-update is disabled"),
    // Single-download options (DL-19)
    ("out", "Applies to one download only"),
    ("gid", "Applies to one download only"),
    ("select-file", "Applies to one download only"),
    ("index-out", "Applies to one download only"),
    ("checksum", "Applies to one download only"),
    ("pause", "Applies to one download only"),
    ("metalink-file", "Applies to one download only"),
    ("torrent-file", "Applies to one download only"),
    // Passwords (DL-20, DL-21, DL-22: Credential Manager only)
    ("http-passwd", "Passwords are kept in Credential Manager only"),
    ("ftp-passwd", "Passwords are kept in Credential Manager only"),
    ("all-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("http-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("https-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("ftp-proxy-passwd", "Passwords are kept in Credential Manager only"),
    // Parsed by the engine but not used at run time (DL-19)
    ("dscp", "Accepted by the engine but has no effect"),
    ("socket-recv-buffer-size", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads-coefa", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads-coefb", "Accepted by the engine but has no effect"),
    ("max-http-pipelining", "Accepted by the engine but has no effect"),
    ("select-least-used-host", "Accepted by the engine but has no effect"),
    ("rlimit-nofile", "Accepted by the engine but has no effect"),
    ("event-poll", "Accepted by the engine but has no effect"),
    ("enable-async-dns6", "Accepted by the engine but has no effect"),
    ("deferred-input", "Accepted by the engine but has no effect"),
];

pub fn owned_reason(name: &str) -> Option<&'static str> {
    let canonical = OptionRegistry::canonical_name(name);
    OWNED_OPTIONS
        .iter()
        .find(|(n, _)| *n == canonical)
        .map(|(_, reason)| *reason)
}

pub fn registry() -> &'static OptionRegistry {
    &REGISTRY
}

pub fn default_wire_value(name: &str) -> Option<String> {
    let def = REGISTRY.get(name)?;
    let val = def.parse_default_value()?;
    match val {
        OptionValue::None => None,
        other => Some(other.to_string()),
    }
}

fn option_type_str(t: OptionType) -> &'static str {
    match t {
        OptionType::Boolean => "bool",
        OptionType::Integer => "int",
        OptionType::Float => "float",
        OptionType::Size => "size",
        OptionType::Enum => "enum",
        OptionType::List => "list",
        OptionType::Path => "path",
        OptionType::IntegerRange => "range",
        OptionType::String
        | OptionType::Ipv4Address
        | OptionType::IndexOut
        | OptionType::PiecePriority => "text",
    }
}

fn option_group_str(def: &OptionDef) -> &'static str {
    let name = def.name();
    if name.starts_with("metalink-") || name == "follow-metalink" {
        return "metalink";
    }
    match def.get_category() {
        OptionCategory::General => "general",
        OptionCategory::HttpFtp => "http",
        OptionCategory::BitTorrent => "bittorrent",
        OptionCategory::Advanced => "performance",
        OptionCategory::Rpc => "general",
    }
}

/// Build the `pathweft.engineOptions` catalogue (DL-19).
pub fn catalogue() -> Value {
    let mut defs: Vec<&OptionDef> = REGISTRY
        .all()
        .values()
        .filter(|def| {
            def.is_supported()
                && def.get_category() != OptionCategory::Rpc
                && owned_reason(def.name()).is_none()
        })
        .collect();
    defs.sort_by(|a, b| a.name().cmp(b.name()));

    let options: Vec<Value> = defs
        .into_iter()
        .map(|def| {
            let default_val = def
                .parse_default_value()
                .map(|v| v.to_string())
                .unwrap_or_default();
            let values: Vec<&str> = def.allowed_values().to_vec();
            json!({
                "name": def.name(),
                "type": option_type_str(def.opt_type()),
                "default": default_val,
                "values": values,
                "min": def.min,
                "max": def.max,
                "description": def.description(),
                "group": option_group_str(def),
                "live": is_global_option_changeable(def.name()),
            })
        })
        .collect();

    json!({ "options": options })
}

const DOWNLOAD_EXTRA_OPTIONS: &[&str] = &[
    "out",
    "header",
    "referer",
    "user-agent",
    "checksum",
    "select-file",
];

/// Validate a map of engine options for `settings.json` or `pathweft.checkOptions` (DL-19, DL-26).
pub fn check_options(
    options: &Map<String, Value>,
    scope: &str,
) -> BTreeMap<String, String> {
    let mut errors = BTreeMap::new();
    let is_download = scope.eq_ignore_ascii_case("download");

    for (name, val) in options {
        let canonical = OptionRegistry::canonical_name(name);
        if is_download {
            let allowed = DOWNLOAD_EXTRA_OPTIONS.contains(&canonical)
                || is_option_changeable(canonical, false) != ChangeableKind::NotChangeable;
            if !allowed {
                errors.insert(
                    name.clone(),
                    format!("Option '{name}' cannot be set on a download"),
                );
                continue;
            }
            // Hooks and passwords are never accepted via generic options.
            if canonical.starts_with("on-") || canonical.ends_with("-passwd") {
                errors.insert(
                    name.clone(),
                    owned_reason(canonical)
                        .unwrap_or("This option is not allowed")
                        .to_string(),
                );
                continue;
            }
        } else if let Some(reason) = owned_reason(canonical) {
            errors.insert(name.clone(), reason.to_string());
            continue;
        }

        if let Err(err) = REGISTRY.parse_rpc_value(canonical, val) {
            errors.insert(name.clone(), err);
        }
    }

    errors
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn catalogue_excludes_owned_and_includes_standard_options() {
        let cat = catalogue();
        let list = cat["options"].as_array().expect("options array");
        assert!(!list.is_empty());
        let names: Vec<&str> = list
            .iter()
            .filter_map(|o| o["name"].as_str())
            .collect();
        assert!(names.contains(&"max-tries"));
        assert!(names.contains(&"bt-max-peers"));
        assert!(!names.contains(&"rpc-secret"));
        assert!(!names.contains(&"on-download-complete"));
        assert!(!names.contains(&"http-passwd"));
        assert!(!names.contains(&"dscp"));
    }

    #[test]
    fn check_options_rejects_owned_and_invalid_values() {
        let mut opts = Map::new();
        opts.insert("on-download-complete".into(), json!("calc.exe"));
        opts.insert("max-tries".into(), json!("not-a-number"));
        opts.insert("retry-wait".into(), json!("5"));
        let errs = check_options(&opts, "engine");
        assert!(errs.contains_key("on-download-complete"));
        assert!(errs.contains_key("max-tries"));
        assert!(!errs.contains_key("retry-wait"));
    }

    #[test]
    fn check_options_download_scope_allows_per_download_options() {
        let mut opts = Map::new();
        opts.insert("out".into(), json!("file.bin"));
        opts.insert("select-file".into(), json!("1,3"));
        opts.insert("header".into(), json!(["X-Test: 1"]));
        opts.insert("rpc-secret".into(), json!("nope"));
        let errs = check_options(&opts, "download");
        assert!(!errs.contains_key("out"));
        assert!(!errs.contains_key("select-file"));
        assert!(!errs.contains_key("header"));
        assert!(errs.contains_key("rpc-secret"));
    }
}
