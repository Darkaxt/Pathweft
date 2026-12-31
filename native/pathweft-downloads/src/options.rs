//! Engine option catalogue and validation (DL-19, DL-26).

use aria2::app::cli::CliArgs;
use aria2_core::config::option::{OptionCategory, OptionDef, OptionRegistry, OptionType, OptionValue};
use aria2_core::config::runtime::{ChangeableKind, is_global_option_changeable, is_option_changeable};
use serde_json::{Map, Value, json};
use std::collections::BTreeMap;
use std::sync::LazyLock;

static REGISTRY: LazyLock<OptionRegistry> = LazyLock::new(OptionRegistry::new);

/// Options Pathweft owns or refuses in `settings.json` (DL-19).
/// Every name starting with `rpc-` or `on-` is also owned automatically; every name listed here
/// must exist in `OptionRegistry`.
pub const OWNED_OPTIONS: &[(&str, &str)] = &[
    // RPC listener (DL-02; all `rpc-*` names are also owned by prefix rule)
    ("enable-rpc", "Owned by Pathweft's local RPC server"),
    // Session and input files (DL-02)
    ("save-session", "Owned by Pathweft's session management"),
    ("save-session-interval", "Owned by Pathweft's session management"),
    ("input-file", "Owned by Pathweft's session management"),
    // Logging (DL-02)
    ("log", "Owned by Pathweft's log rotation"),
    ("log-level", "Owned by Pathweft's log rotation"),
    ("log-max-size", "Owned by Pathweft's log rotation"),
    ("log-max-files", "Owned by Pathweft's log rotation"),
    ("log-backup-count", "Owned by Pathweft's log rotation"),
    ("console-log-level", "Owned by Pathweft's log rotation"),
    ("stderr", "Owned by Pathweft's log rotation"),
    // Console, daemon and process lifecycle (DL-02)
    ("pid-file", "Owned by Pathweft's service lifecycle"),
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
    // Configuration files (DL-02)
    ("conf-path", "Owned by Pathweft's settings"),
    ("no-conf", "Owned by Pathweft's settings"),
    // Upstream self-update (DL-01)
    ("update-check", "Upstream self-update is disabled"),
    ("update-check-interval-days", "Upstream self-update is disabled"),
    // Set on the Downloads page (DL-18, DL-20)
    ("dir", "Set on the Downloads page"),
    ("max-concurrent-downloads", "Set on the Downloads page"),
    ("max-connection-per-server", "Set on the Downloads page"),
    ("max-overall-download-limit", "Set on the Downloads page"),
    ("max-overall-upload-limit", "Set on the Downloads page"),
    ("seed-time", "Set on the Downloads page"),
    ("seed-ratio", "Set on the Downloads page"),
    // Resume and global behaviour owned by Pathweft
    ("continue", "Owned by Pathweft's resume behaviour"),
    ("dry-run", "Not supported as a global setting"),
    ("hash-check-only", "Not supported as a global setting"),
    // Site sign-ins and passwords (DL-20, DL-21, DL-22)
    ("http-user", "Set in Site sign-ins"),
    ("ftp-user", "Set in Site sign-ins"),
    ("http-passwd", "Passwords are kept in Credential Manager only"),
    ("ftp-passwd", "Passwords are kept in Credential Manager only"),
    ("all-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("http-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("https-proxy-passwd", "Passwords are kept in Credential Manager only"),
    ("ftp-proxy-passwd", "Passwords are kept in Credential Manager only"),
    // Single-download options (DL-19)
    ("out", "Applies to one download only"),
    ("gid", "Applies to one download only"),
    ("select-file", "Applies to one download only"),
    ("index-out", "Applies to one download only"),
    ("checksum", "Applies to one download only"),
    ("pause", "Applies to one download only"),
    ("metalink-file", "Applies to one download only"),
    ("torrent-file", "Applies to one download only"),
    ("pathweft-encrypted", "Set by Pathweft for a site's encrypted files"),
    ("pathweft-output", "Set by the engine for each download"),
    ("pathweft-part-dir", "Owned by Pathweft: what pieces bring of files nobody chose"),
    ("pathweft-file-places", "Set by Pathweft for each download"),
    ("pathweft-file-pause", "Set by Pathweft for each download"),
    ("pathweft-file-priority", "Set by Pathweft for each download"),
    ("pathweft-size", "Set by Pathweft for each download"),
    ("pathweft-mark", "Set by Pathweft for each download"),
    ("pathweft-listed", "Set by the engine for each download"),
    ("pathweft-no-torrents", "Set by Pathweft for each download"),
    // Parsed by the engine but not used at run time (DL-19)
    ("dscp", "Accepted by the engine but has no effect"),
    ("socket-recv-buffer-size", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads-coeffA", "Accepted by the engine but has no effect"),
    ("optimize-concurrent-downloads-coeffB", "Accepted by the engine but has no effect"),
    ("max-http-pipelining", "Accepted by the engine but has no effect"),
    ("select-least-used-host", "Accepted by the engine but has no effect"),
    ("rlimit-nofile", "Accepted by the engine but has no effect"),
    ("event-poll", "Accepted by the engine but has no effect"),
    ("enable-async-dns6", "Accepted by the engine but has no effect"),
    ("deferred-input", "Accepted by the engine but has no effect"),
];

pub fn owned_reason(name: &str) -> Option<&'static str> {
    let canonical = OptionRegistry::canonical_name(name);
    if canonical.starts_with("rpc-") {
        return Some("Owned by Pathweft's local RPC server");
    }
    if canonical.starts_with("on-") {
        return Some("External hooks are disabled for security");
    }
    // http-proxy, https-proxy and ftp-proxy would go around the switch, and an address can carry a password.
    if canonical.contains("proxy") && !canonical.ends_with("-passwd") && canonical != "proxy-method" {
        return Some("Set on the Downloads page");
    }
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

fn value_as_cli_string(val: &Value) -> Option<String> {
    match val {
        Value::String(s) => Some(s.clone()),
        Value::Number(n) => Some(n.to_string()),
        Value::Bool(b) => Some(b.to_string()),
        _ => None,
    }
}

/// Why a download cannot have this option at all.
pub fn not_for_a_download(name: &str) -> Option<String> {
    let canonical = OptionRegistry::canonical_name(name);
    if matches!(canonical, "dir" | "gid" | "pause" | "http-user" | "ftp-user")
        || canonical.contains("proxy")
        || canonical.starts_with("on-")
        || canonical.starts_with("rpc-")
        || canonical.ends_with("-passwd")
    {
        return Some(owned_reason(canonical).unwrap_or("This option cannot be set on a download").to_string());
    }
    let allowed = DOWNLOAD_EXTRA_OPTIONS.contains(&canonical)
        || is_option_changeable(canonical, false) != ChangeableKind::NotChangeable;
    (!allowed).then(|| format!("Option '{name}' cannot be set on a download"))
}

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
            if let Some(why) = not_for_a_download(name) {
                errors.insert(name.clone(), why);
                continue;
            }
        } else if let Some(reason) = owned_reason(canonical) {
            errors.insert(name.clone(), reason.to_string());
            continue;
        }

        if let Err(err) = REGISTRY.parse_rpc_value(canonical, val) {
            errors.insert(name.clone(), err);
            continue;
        }

        // For engine scope, also verify CliArgs accepts `--<name>=<value>` so a bad option
        // can never prevent the service from starting.
        if !is_download {
            if let Some(wire) = value_as_cli_string(val) {
                let flag = format!("--{canonical}={wire}");
                if let Err(err) = CliArgs::try_parse_from(["aria2c", "--no-conf=true", &flag]) {
                    let first_line = err
                        .to_string()
                        .lines()
                        .next()
                        .unwrap_or("Invalid option value")
                        .trim()
                        .to_string();
                    errors.insert(name.clone(), first_line);
                }
            }
        }
    }

    errors
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_owned_option_exists_in_registry_and_no_rpc_or_on_leaks() {
        let reg = registry();
        for (name, _) in OWNED_OPTIONS {
            assert!(
                reg.contains(name),
                "OWNED_OPTIONS entry '{name}' is not in OptionRegistry"
            );
        }
        let cat = catalogue();
        let list = cat["options"].as_array().expect("options array");
        let cat_names: Vec<&str> = list.iter().filter_map(|o| o["name"].as_str()).collect();
        for name in reg.all().keys() {
            if name.starts_with("rpc-") || name.starts_with("on-") {
                assert!(!cat_names.contains(&name.as_str()), "leaked in catalogue: {name}");
                let mut m = Map::new();
                m.insert(name.clone(), json!("true"));
                assert!(
                    check_options(&m, "engine").contains_key(name),
                    "accepted by check_options: {name}"
                );
            }
        }
    }

    #[test]
    fn catalogue_defaults_pass_check_options() {
        let cat = catalogue();
        let list = cat["options"].as_array().expect("options array");
        for item in list {
            let name = item["name"].as_str().unwrap();
            let def = item["default"].as_str().unwrap_or("");
            if def.is_empty() {
                continue;
            }
            let mut m = Map::new();
            m.insert(name.to_string(), json!(def));
            let errs = check_options(&m, "engine");
            assert!(
                errs.is_empty(),
                "catalogue option '{name}' failed check_options with its default '{def}': {errs:?}"
            );
        }
    }

    #[test]
    fn check_options_download_scope_refuses_disallowed_options() {
        let mut opts = Map::new();
        opts.insert("out".into(), json!("file.bin"));
        opts.insert("select-file".into(), json!("1,3"));
        opts.insert("header".into(), json!(["X-Test: 1"]));
        opts.insert("dir".into(), json!("C:\\Temp"));
        opts.insert("gid".into(), json!("0123456789abcdef"));
        opts.insert("pause".into(), json!("true"));
        opts.insert("all-proxy".into(), json!("http://127.0.0.1:8080"));
        opts.insert("http-user".into(), json!("alice"));
        let errs = check_options(&opts, "download");
        assert!(!errs.contains_key("out"));
        assert!(!errs.contains_key("select-file"));
        assert!(!errs.contains_key("header"));
        for bad in ["dir", "gid", "pause", "all-proxy", "http-user"] {
            assert!(errs.contains_key(bad), "download scope must refuse '{bad}'");
        }
    }
}
