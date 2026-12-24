//! Discovery, version precedence and change detection for file-host extensions (HOST-01, HOST-02).

use super::engine::inspect_script_sync;
use super::{ExtHost, HostInfo, HostKind, HostOrigin, intern};
use crate::resolver::hosts::{self, Host};
use include_dir::{Dir, include_dir};
use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::Arc;
use std::time::SystemTime;

static EMBEDDED_HOSTS: Dir<'_> = include_dir!("$CARGO_MANIFEST_DIR/hosts");

pub type DirFingerprint = Vec<(String, Option<SystemTime>, u64)>;

/// Loaded host set: active hosts in lookup order, plus metadata (including damaged files).
pub struct LoadedHosts {
    pub hosts: Vec<Arc<dyn Host>>,
    pub info: Vec<HostInfo>,
}

/// Fingerprint of `<data_dir>/hosts` and `<data_dir>/hosts-update` (and their `lib/` subfolders).
pub fn fingerprint(data_dir: Option<&Path>) -> DirFingerprint {
    let Some(dir) = data_dir else { return Vec::new() };
    let mut out = Vec::new();
    for rel in ["hosts", "hosts/lib", "hosts-update", "hosts-update/lib"] {
        let path = dir.join(rel);
        let Ok(entries) = std::fs::read_dir(&path) else { continue };
        for entry in entries.flatten() {
            let Ok(meta) = entry.metadata() else { continue };
            if !meta.is_file() {
                continue;
            }
            let name = format!("{rel}/{}", entry.file_name().to_string_lossy());
            out.push((name, meta.modified().ok(), meta.len()));
        }
    }
    out.sort_by(|a, b| a.0.cmp(&b.0));
    out
}

/// Load built-in Rust hosts, embedded JS hosts, `<data_dir>/hosts-update`, and `<data_dir>/hosts`.
pub fn load_all(data_dir: Option<&Path>) -> LoadedHosts {
    let mut libs = HashMap::new();
    collect_embedded_libs(&mut libs);
    // An update set older than the set built into this service is left alone: the libraries belong to the scripts.
    let updated = data_dir.map(|d| d.join("hosts-update")).filter(|d| std::fs::read(d.join("index.json")).is_ok_and(|b| revision(&b) > built_in_revision()));
    if let Some(dir) = &updated {
        collect_dir_libs(&dir.join("lib"), &mut libs);
    }
    if let Some(dir) = data_dir {
        collect_dir_libs(&dir.join("hosts").join("lib"), &mut libs);
    }
    let libs = Arc::new(libs);

    let mut active: Vec<(HostInfo, Arc<dyn Host>)> = Vec::new();
    let mut problems: Vec<HostInfo> = Vec::new();

    // 1. Built-in Rust hosts.
    for h in hosts::all() {
        let h: Arc<dyn Host> = Arc::from(h);
        let info = HostInfo {
            id: h.id().to_string(),
            name: h.name().to_string(),
            version: 0,
            origin: HostOrigin::BuiltIn,
            kind: HostKind::Rust,
            sites: 1,
            problem: None,
        };
        active.push((info, h));
    }

    // 2. Embedded JS scripts (replace Rust hosts of the same id).
    for (file, source) in collect_embedded_scripts() {
        apply_script(&file, source, HostOrigin::BuiltIn, &libs, &mut active, &mut problems);
    }

    // 3. Updated JS scripts (`<data_dir>/hosts-update`).
    if let Some(dir) = &updated {
        for (file, res) in collect_dir_scripts(dir) {
            match res {
                Ok(source) => apply_script(&file, source, HostOrigin::Update, &libs, &mut active, &mut problems),
                Err(e) => problems.push(damaged_info(&file, HostOrigin::Update, e)),
            }
        }
    }
    if let Some(dir) = data_dir {
        // 4. User folder JS scripts (`<data_dir>/hosts`, wins over update and built-in).
        for (file, res) in collect_dir_scripts(&dir.join("hosts")) {
            match res {
                Ok(source) => apply_script(&file, source, HostOrigin::Folder, &libs, &mut active, &mut problems),
                Err(e) => problems.push(damaged_info(&file, HostOrigin::Folder, e)),
            }
        }
    }

    // HOST-08: a host of its own is asked before one that stands for many sites, wherever its file is.
    active.sort_by_key(|(i, _)| i.sites > 1);
    let mut info: Vec<HostInfo> = active.iter().map(|(i, _)| i.clone()).collect();
    info.extend(problems);
    let hosts: Vec<Arc<dyn Host>> = active.into_iter().map(|(_, h)| h).collect();
    LoadedHosts { hosts, info }
}

fn apply_script(
    file: &str,
    source: String,
    origin: HostOrigin,
    libs: &Arc<HashMap<String, String>>,
    active: &mut Vec<(HostInfo, Arc<dyn Host>)>,
    problems: &mut Vec<HostInfo>,
) {
    let meta = match inspect_script_sync(file, &source, libs) {
        Ok(m) => m,
        Err(reason) => {
            tracing::warn!(file, "skipping damaged host script: {reason}");
            problems.push(damaged_info(file, origin, reason));
            return;
        }
    };
    let sites = meta.names.values().collect::<HashSet<_>>().len().max(1);
    let host: Arc<dyn Host> = Arc::new(ExtHost {
        id: intern(&meta.id),
        name: intern(&meta.name),
        version: meta.version,
        domains: meta.domains,
        names: meta.names,
        source,
        libs: Arc::clone(libs),
        has_takes: meta.has_takes,
        has_direct: meta.has_direct,
    });
    let info = HostInfo {
        id: meta.id.clone(),
        name: meta.name,
        version: meta.version,
        origin,
        kind: HostKind::Script,
        sites,
        problem: None,
    };
    if let Some(pos) = active.iter().position(|(i, _)| i.id == meta.id) {
        let existing = &active[pos].0;
        // HOST-02: a script replaces a Rust host, or replaces a script when version >= existing.
        if existing.kind == HostKind::Rust || info.version >= existing.version {
            active[pos] = (info, host);
        }
    } else {
        active.push((info, host));
    }
}

fn damaged_info(file: &str, origin: HostOrigin, reason: String) -> HostInfo {
    let id = file.strip_suffix(".js").unwrap_or(file).to_string();
    HostInfo {
        id: id.clone(),
        name: id,
        version: 0,
        origin,
        kind: HostKind::Script,
        sites: 1,
        problem: Some(reason),
    }
}

/// The number of a set, raised with every change of it (hosts/index.mjs).
pub fn revision(index: &[u8]) -> u64 {
    serde_json::from_slice::<serde_json::Value>(index).ok().and_then(|v| v["revision"].as_u64()).unwrap_or(0)
}

/// The revision of the site files in use: the built-in ones or a newer update.
pub fn current_revision(data_dir: &Path) -> u64 {
    std::fs::read(data_dir.join("hosts-update").join("index.json")).map_or(0, |b| revision(&b)).max(built_in_revision())
}

pub fn built_in_revision() -> u64 {
    EMBEDDED_HOSTS.get_file("index.json").map_or(0, |f| revision(f.contents()))
}

/// A host file as built into this service.
pub(super) fn built_in_file(rel_path: &str) -> Option<&'static [u8]> {
    EMBEDDED_HOSTS.get_file(rel_path).map(|f| f.contents())
}

fn collect_embedded_libs(out: &mut HashMap<String, String>) {
    let Some(lib_dir) = EMBEDDED_HOSTS.get_dir("lib") else { return };
    for file in lib_dir.files() {
        let Some(name) = file.path().file_name().and_then(|n| n.to_str()) else { continue };
        let Some(stem) = name.strip_suffix(".js") else { continue };
        if let Some(text) = file.contents_utf8() {
            out.insert(stem.to_string(), text.to_string());
        }
    }
}

fn collect_embedded_scripts() -> Vec<(String, String)> {
    let mut out = Vec::new();
    for file in EMBEDDED_HOSTS.files() {
        let Some(name) = file.path().file_name().and_then(|n| n.to_str()) else { continue };
        if name.ends_with(".js") {
            if let Some(text) = file.contents_utf8() {
                out.push((name.to_string(), text.to_string()));
            }
        }
    }
    out.sort_by(|a, b| a.0.cmp(&b.0));
    out
}

fn collect_dir_libs(dir: &Path, out: &mut HashMap<String, String>) {
    let Ok(entries) = std::fs::read_dir(dir) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_file() {
            continue;
        }
        let Some(name) = path.file_name().and_then(|n| n.to_str()) else { continue };
        let Some(stem) = name.strip_suffix(".js") else { continue };
        if let Ok(text) = std::fs::read_to_string(&path) {
            out.insert(stem.to_string(), text);
        }
    }
}

fn collect_dir_scripts(dir: &Path) -> Vec<(String, Result<String, String>)> {
    let Ok(entries) = std::fs::read_dir(dir) else { return Vec::new() };
    let mut out = Vec::new();
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_file() {
            continue;
        }
        let Some(name) = path.file_name().and_then(|n| n.to_str()) else { continue };
        if !name.ends_with(".js") {
            continue;
        }
        let res = std::fs::read_to_string(&path).map_err(|e| format!("could not read file: {e}"));
        out.push((name.to_string(), res));
    }
    out.sort_by(|a, b| a.0.cmp(&b.0));
    out
}
