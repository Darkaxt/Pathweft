//! Settings schema (`downloads\settings.json`) and mapping to aria2-rust
//! CLI arguments and `aria2.changeGlobalOption` payloads (DL-04, DL-18..DL-28).

use crate::options;
use crate::schedule::ScheduleState;
use aria2_core::config::runtime::is_global_option_changeable;
use serde::{Deserialize, Deserializer, Serialize};
use serde_json::{Map, Value};
use std::collections::{BTreeMap, HashSet};
use std::path::{Path, PathBuf};

/// Blackhole proxy given to the engine when proxy is enabled but unusable (DL-20).
pub const BLOCKED_PROXY_URL: &str = "http://127.0.0.1:1";

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ByparrSettings {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default = "default_byparr_url")]
    pub url: String,
}

impl Default for ByparrSettings {
    fn default() -> Self {
        Self {
            enabled: false,
            url: default_byparr_url(),
        }
    }
}

fn default_byparr_url() -> String {
    "http://localhost:8191".to_string()
}

fn default_max_concurrent() -> u32 {
    5
}

fn default_connections_per_server() -> u32 {
    8
}

fn default_seeding() -> String {
    "none".to_string()
}

fn default_seed_ratio() -> f64 {
    1.0
}

fn default_seed_minutes() -> u64 {
    60
}

/// DL-14: `use` is both, torrents or hosters. The key is in Credential Manager only.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TorBoxSettings {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default = "default_torbox_use", rename = "use")]
    pub for_what: String,
}

fn default_torbox_use() -> String {
    "both".to_string()
}

impl Default for TorBoxSettings {
    fn default() -> Self {
        Self { enabled: false, for_what: default_torbox_use() }
    }
}

impl TorBoxSettings {
    pub fn torrents(&self) -> bool {
        self.enabled && self.for_what != "hosters"
    }
    pub fn hosters(&self) -> bool {
        self.enabled && self.for_what != "torrents"
    }
}

/// DL-17.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct ClickNLoadSettings {
    #[serde(default)]
    pub enabled: bool,
}

/// DL-20: proxy settings. Password is kept in Credential Manager only.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct ProxySettings {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default)]
    pub address: String,
    #[serde(default)]
    pub user: String,
    #[serde(default)]
    pub bypass: Vec<String>,
}

/// DL-21: site sign-in entry. Password is kept in Credential Manager only.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct SiteSignIn {
    #[serde(default)]
    pub host: String,
    #[serde(default)]
    pub user: String,
    /// Random GUID ("N" format) written with every save of a Mega sign-in; empty for older saves (I1).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub revision: String,
}

/// DL-27: speed limit schedule (1 = Monday .. 7 = Sunday).
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ScheduleSettings {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default = "default_schedule_days")]
    pub days: Vec<u8>,
    #[serde(default = "default_schedule_from")]
    pub from: String,
    #[serde(default = "default_schedule_to")]
    pub to: String,
    #[serde(default = "default_schedule_down")]
    pub max_download_kbps: u64,
    #[serde(default = "default_schedule_up")]
    pub max_upload_kbps: u64,
}

fn default_schedule_days() -> Vec<u8> { vec![1, 2, 3, 4, 5] }
fn default_schedule_from() -> String { "08:00".to_string() }
fn default_schedule_to() -> String { "18:00".to_string() }
fn default_schedule_down() -> u64 { 1024 }
fn default_schedule_up() -> u64 { 256 }

impl Default for ScheduleSettings {
    fn default() -> Self {
        Self {
            enabled: false,
            days: default_schedule_days(),
            from: default_schedule_from(),
            to: default_schedule_to(),
            max_download_kbps: default_schedule_down(),
            max_upload_kbps: default_schedule_up(),
        }
    }
}

/// DL-28: one folder-by-type rule.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct FolderRule {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub types: Vec<String>,
    #[serde(default)]
    pub dir: String,
}

/// DL-28: folders by type.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct FoldersSettings {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default)]
    pub rules: Vec<FolderRule>,
}

/// HOST-03: file-host extension updates.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct HostsSettings {
    #[serde(default, rename = "dailyUpdate")]
    pub daily_update: bool,
}

/// MEGA-R7 to MEGA-R9.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct MegaSettings {
    /// At the transfer limit all files of Mega wait, and not only the one that met it.
    #[serde(rename = "allWait")]
    pub all_wait: bool,
    /// Files over 5 GiB are not started without a paid account.
    #[serde(rename = "largeNeedPaid")]
    pub large_need_paid: bool,
    /// How long a folder's list is kept; 0 for not at all.
    #[serde(rename = "folderMinutes")]
    pub folder_minutes: u64,
    /// A file that does not match its key: `keep`, `delete`, or fetched again and then `again_keep`, `again_delete`.
    pub damaged: String,
}

impl Default for MegaSettings {
    fn default() -> Self {
        Self { all_wait: false, large_need_paid: false, folder_minutes: 5, damaged: "keep".into() }
    }
}

/// Leniently deserialize `engine` so numbers/booleans become strings and non-scalar values
/// do not reset the entire `settings.json` to defaults.
fn deserialize_engine_map<'de, D>(deserializer: D) -> Result<BTreeMap<String, String>, D::Error>
where
    D: Deserializer<'de>,
{
    let raw: Option<BTreeMap<String, Value>> = Option::deserialize(deserializer)?;
    let mut out = BTreeMap::new();
    for (k, v) in raw.unwrap_or_default() {
        match v {
            Value::String(s) => {
                out.insert(k, s);
            }
            Value::Number(n) => {
                out.insert(k, n.to_string());
            }
            Value::Bool(b) => {
                out.insert(k, b.to_string());
            }
            _ => {
                // Marked with a sentinel that validate_engine_options refuses cleanly.
                out.insert(k, "\0__bad_type__".to_string());
            }
        }
    }
    Ok(out)
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Settings {
    #[serde(default)]
    pub dir: String,
    #[serde(default = "default_max_concurrent")]
    pub max_concurrent: u32,
    /// DL-48: above 0 it counts instead of the number: one more starts while all together are slower.
    #[serde(default)]
    pub concurrent_below_kbps: u64,
    #[serde(default = "default_connections_per_server")]
    pub connections_per_server: u32,
    #[serde(default)]
    pub max_download_kbps: u64,
    #[serde(default)]
    pub max_upload_kbps: u64,
    #[serde(default = "default_seeding")]
    pub seeding: String,
    #[serde(default = "default_seed_ratio")]
    pub seed_ratio: f64,
    #[serde(default = "default_seed_minutes")]
    pub seed_minutes: u64,
    #[serde(default, deserialize_with = "deserialize_engine_map")]
    pub engine: BTreeMap<String, String>,
    #[serde(default)]
    pub byparr: ByparrSettings,
    #[serde(default)]
    pub torbox: TorBoxSettings,
    #[serde(default)]
    pub clicknload: ClickNLoadSettings,
    #[serde(default)]
    pub proxy: ProxySettings,
    #[serde(default)]
    pub sites: Vec<SiteSignIn>,
    #[serde(default)]
    pub schedule: ScheduleSettings,
    #[serde(default)]
    pub folders: FoldersSettings,
    #[serde(default)]
    pub hosts: HostsSettings,
    #[serde(default)]
    pub mega: MegaSettings,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            dir: default_download_dir(),
            max_concurrent: default_max_concurrent(),
            concurrent_below_kbps: 0,
            connections_per_server: default_connections_per_server(),
            max_download_kbps: 0,
            max_upload_kbps: 0,
            seeding: default_seeding(),
            seed_ratio: default_seed_ratio(),
            seed_minutes: default_seed_minutes(),
            engine: BTreeMap::new(),
            byparr: ByparrSettings::default(),
            torbox: TorBoxSettings::default(),
            clicknload: ClickNLoadSettings::default(),
            proxy: ProxySettings::default(),
            sites: Vec::new(),
            schedule: ScheduleSettings::default(),
            folders: FoldersSettings::default(),
            hosts: HostsSettings::default(),
            mega: MegaSettings::default(),
        }
    }
}

pub fn default_download_dir() -> String {
    // #238: the Downloads known folder, which follows a relocated Downloads folder.
    if let Some(known) = crate::win::known_downloads_folder() {
        return known;
    }
    if let Ok(profile) = std::env::var("USERPROFILE") {
        let candidate = PathBuf::from(profile).join("Downloads");
        return candidate.to_string_lossy().to_string();
    }
    if let Ok(home) = std::env::var("HOME") {
        let candidate = PathBuf::from(home).join("Downloads");
        return candidate.to_string_lossy().to_string();
    }
    ".".to_string()
}

impl Settings {
    /// Load `settings.json`, validating `engine` options and returning any refused ones (DL-19). Refused options are logged by
    /// name only (never their value) and removed so the service starts. Only a missing file means the defaults: one that is there
    /// but cannot be used is an error, or a proxy, a folder and limits would silently be gone.
    pub fn load(path: &Path) -> Result<(Self, BTreeMap<String, String>), String> {
        let raw = match std::fs::read_to_string(path) {
            Ok(raw) => raw,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok((Self::default(), BTreeMap::new())),
            Err(e) => return Err(format!("The settings file could not be read: {e}")),
        };
        let mut parsed: Settings = serde_json::from_str(&raw).map_err(|e| format!("The settings file is damaged (line {})", e.line()))?;
        parsed.normalize();
        let refused = parsed.validate_engine_options();
        Ok((parsed, refused))
    }

    /// What the service starts with while its settings cannot be used: nothing goes out, because nobody knows whether a proxy was on.
    pub fn closed() -> Self {
        Self { proxy: ProxySettings { enabled: true, ..Default::default() }, ..Default::default() }
    }

    /// Validate `self.engine` against the engine registry and Pathweft's owned list (DL-19).
    pub fn validate_engine_options(&mut self) -> BTreeMap<String, String> {
        if self.engine.is_empty() {
            return BTreeMap::new();
        }
        let mut refused = BTreeMap::new();
        let mut map = Map::new();
        for (k, v) in &self.engine {
            if v == "\0__bad_type__" {
                refused.insert(k.clone(), "Option value must be text, a number, or a boolean".to_string());
            } else {
                map.insert(k.clone(), Value::String(v.clone()));
            }
        }
        refused.extend(options::check_options(&map, "engine"));
        for name in refused.keys() {
            self.engine.remove(name);
            tracing::warn!("ignoring refused engine option '{name}'");
        }
        refused
    }

    /// Normalize out-of-range values and empty paths.
    pub fn normalize(&mut self) {
        if self.dir.trim().is_empty() {
            self.dir = default_download_dir();
        }
        if self.max_concurrent == 0 {
            self.max_concurrent = default_max_concurrent();
        }
        self.connections_per_server = self.connections_per_server.clamp(1, 16);
        if !self.seed_ratio.is_finite() || self.seed_ratio < 0.0 {
            self.seed_ratio = 0.0;
        }
        self.mega.folder_minutes = self.mega.folder_minutes.min(60);
        if self.byparr.url.trim().is_empty() {
            self.byparr.url = default_byparr_url();
        }
    }

    /// Format a KB/s limit for aria2 (`0` means unlimited, otherwise `<N>K`).
    pub fn format_limit_kbps(kbps: u64) -> String {
        if kbps == 0 {
            "0".to_string()
        } else {
            format!("{kbps}K")
        }
    }

    /// Map the seeding mode to `(seed-time, seed-ratio)` (#227, DL-18). Both are always set,
    /// because `aria2.changeGlobalOption` only replaces the keys it is given (a previous mode's
    /// value would otherwise stay). The engine seeds only when `seed-time` is not 0 and one of
    /// the two is positive (constructor.rs), and a ratio of 0 means no ratio limit.
    /// - `none`: seed-time 0 (no seeding after completion), ratio 0
    /// - `ratio1`: ratio 1.0, seed-time ten years (no practical time limit)
    /// - `hour1`: seed-time 60 minutes, ratio 0 (no ratio limit)
    /// - `always`: seed-time ten years, ratio 0 (no limit in either)
    /// - `until`: `seed_minutes` (0 = ten years) and `seed_ratio` (0 = no ratio limit)
    pub fn seeding_options(&self) -> (String, String) {
        match self.seeding.trim().to_ascii_lowercase().as_str() {
            "ratio1" => ("5256000".to_string(), "1.0".to_string()),
            "hour1" => ("60".to_string(), "0".to_string()),
            "always" => ("5256000".to_string(), "0".to_string()),
            "until" => {
                let time = if self.seed_minutes == 0 {
                    "5256000".to_string()
                } else {
                    self.seed_minutes.to_string()
                };
                let ratio = if self.seed_ratio <= 0.0 {
                    "0".to_string()
                } else {
                    format!("{}", self.seed_ratio)
                };
                (time, ratio)
            }
            _ => ("0".to_string(), "0".to_string()),
        }
    }

    /// Why the proxy cannot be used while it is on (DL-20).
    /// Returns `Some(message)` when proxy is enabled but unusable.
    pub fn proxy_engine_warning(&self) -> Option<String> {
        if !self.proxy.enabled {
            return None;
        }
        crate::resolver::web::proxy_address_problem(self.proxy.address.trim()).map(str::to_string)
    }

    fn no_proxy_value(&self) -> String {
        let mut hosts = vec!["localhost".to_string(), "127.0.0.1".to_string()];
        for h in &self.proxy.bypass {
            let trimmed = h.trim();
            if !trimmed.is_empty() && !hosts.iter().any(|x| x.eq_ignore_ascii_case(trimmed)) {
                hosts.push(trimmed.to_string());
            }
        }
        hosts.join(",")
    }

    pub(crate) fn effective_limits(&self, sched: &ScheduleState) -> (u64, u64) {
        if sched.on {
            (
                sched.max_download_kbps.unwrap_or(self.max_download_kbps),
                sched.max_upload_kbps.unwrap_or(self.max_upload_kbps),
            )
        } else {
            (self.max_download_kbps, self.max_upload_kbps)
        }
    }

    /// Build the argv passed to `aria2::app::cli::CliArgs::try_parse_from`.
    pub fn build_aria2_argv(
        &self,
        port: u16,
        secret: &str,
        downloads_dir: &Path,
        proxy_passwd: Option<&str>,
        sched: &ScheduleState,
        include_engine: bool,
    ) -> Vec<String> {
        let session_path = downloads_dir.join("session.txt");
        let log_path = downloads_dir.join("logs").join("service.log");
        let conn = self.connections_per_server.clamp(1, 16);
        let max_concurrent = self.max_concurrent.max(1);
        let (down_kbps, up_kbps) = self.effective_limits(sched);

        let mut argv = vec![
            "aria2c".to_string(),
            "--no-conf=true".to_string(),
            "--enable-rpc=true".to_string(),
            format!("--rpc-listen-port={port}"),
            "--rpc-listen-address=127.0.0.1".to_string(),
            "--rpc-listen-all=false".to_string(),
            format!("--rpc-secret={secret}"),
            format!("--dir={}", self.dir),
            format!("--max-concurrent-downloads={max_concurrent}"),
            format!("--max-connection-per-server={conn}"),
            format!(
                "--max-overall-download-limit={}",
                Self::format_limit_kbps(down_kbps)
            ),
            format!(
                "--max-overall-upload-limit={}",
                Self::format_limit_kbps(up_kbps)
            ),
            format!("--save-session={}", session_path.to_string_lossy()),
            format!("--pathweft-part-dir={}", downloads_dir.join(crate::links::PARTS).to_string_lossy()),
            "--save-session-interval=60".to_string(),
            "--continue=true".to_string(),
            format!("--log={}", log_path.to_string_lossy()),
            // The engine's own default is debug: it wrote 25 MB a minute and left nothing of what had happened before.
            "--log-level=info".to_string(),
            "--log-max-size=5M".to_string(),
            "--log-max-files=4".to_string(),
            "--quiet=true".to_string(),
            "--show-console-readout=false".to_string(),
            "--summary-interval=0".to_string(),
        ];

        // Keep split tied to connections_per_server unless `engine` names split (DL-18).
        if !(include_engine && self.engine.contains_key("split")) {
            argv.push(format!("--split={conn}"));
        }

        if session_path.exists() {
            argv.push(format!("--input-file={}", session_path.to_string_lossy()));
        }

        let (seed_time, seed_ratio) = self.seeding_options();
        argv.push(format!("--seed-time={seed_time}"));
        argv.push(format!("--seed-ratio={seed_ratio}"));

        // DL-20: proxy for the engine. An enabled but unusable proxy closes the way out.
        if self.proxy.enabled {
            if self.proxy_engine_warning().is_none() {
                argv.push(format!("--all-proxy={}", self.proxy.address.trim()));
                if !self.proxy.user.trim().is_empty() {
                    argv.push(format!("--all-proxy-user={}", self.proxy.user.trim()));
                }
                if let Some(pw) = proxy_passwd.filter(|p| !p.is_empty()) {
                    argv.push(format!("--all-proxy-passwd={pw}"));
                }
                argv.push(format!("--no-proxy={}", self.no_proxy_value()));
            } else {
                argv.push(format!("--all-proxy={BLOCKED_PROXY_URL}"));
                argv.push("--no-proxy=localhost,127.0.0.1".to_string());
            }
        }

        // DL-18, DL-19: user-configured engine options.
        if include_engine {
            for (k, v) in &self.engine {
                if options::owned_reason(k).is_none() {
                    argv.push(format!("--{k}={v}"));
                }
            }
        }

        argv
    }

    /// Build the option map for `aria2.changeGlobalOption` when `settings.json` changes.
    /// `seen_engine_keys` is the monotonically growing set of all engine option keys seen since start.
    /// Returns `(options_to_apply, options_requiring_restart)`.
    pub fn to_global_options(
        &self,
        proxy_passwd: Option<&str>,
        sched: &ScheduleState,
        startup_engine: &BTreeMap<String, String>,
        seen_engine_keys: &HashSet<String>,
    ) -> (BTreeMap<String, String>, Vec<String>) {
        let mut opts = BTreeMap::new();
        let mut restart = Vec::new();
        let conn = self.connections_per_server.clamp(1, 16);
        let max_concurrent = self.max_concurrent.max(1);
        let (down_kbps, up_kbps) = self.effective_limits(sched);

        opts.insert("dir".to_string(), self.dir.clone());
        opts.insert("max-concurrent-downloads".to_string(), max_concurrent.to_string());
        opts.insert("max-connection-per-server".to_string(), conn.to_string());
        if !self.engine.contains_key("split") {
            opts.insert("split".to_string(), conn.to_string());
        }
        opts.insert("max-overall-download-limit".to_string(), Self::format_limit_kbps(down_kbps));
        opts.insert("max-overall-upload-limit".to_string(), Self::format_limit_kbps(up_kbps));

        let (seed_time, seed_ratio) = self.seeding_options();
        opts.insert("seed-time".to_string(), seed_time);
        opts.insert("seed-ratio".to_string(), seed_ratio);

        // DL-20: proxy options (fail closed if enabled but unusable).
        if self.proxy.enabled {
            if self.proxy_engine_warning().is_none() {
                opts.insert("all-proxy".to_string(), self.proxy.address.trim().to_string());
                opts.insert("all-proxy-user".to_string(), self.proxy.user.trim().to_string());
                opts.insert("all-proxy-passwd".to_string(), proxy_passwd.unwrap_or("").to_string());
                opts.insert("no-proxy".to_string(), self.no_proxy_value());
            } else {
                opts.insert("all-proxy".to_string(), BLOCKED_PROXY_URL.to_string());
                opts.insert("all-proxy-user".to_string(), String::new());
                opts.insert("all-proxy-passwd".to_string(), String::new());
                opts.insert("no-proxy".to_string(), "localhost,127.0.0.1".to_string());
            }
        } else {
            opts.insert("all-proxy".to_string(), String::new());
            opts.insert("all-proxy-user".to_string(), String::new());
            opts.insert("all-proxy-passwd".to_string(), String::new());
            opts.insert("no-proxy".to_string(), "localhost,127.0.0.1".to_string());
        }

        // DL-19: evaluate every key currently set or previously seen since start.
        let mut all_keys: HashSet<&str> = seen_engine_keys.iter().map(String::as_str).collect();
        all_keys.extend(self.engine.keys().map(String::as_str));

        for k in all_keys {
            if options::owned_reason(k).is_some() {
                continue;
            }
            if is_global_option_changeable(k) {
                if let Some(v) = self.engine.get(k) {
                    opts.insert(k.to_string(), v.clone());
                } else if let Some(def) = options::default_wire_value(k) {
                    opts.insert(k.to_string(), def);
                } else {
                    restart.push(k.to_string());
                }
            } else if self.engine.get(k) != startup_engine.get(k) {
                restart.push(k.to_string());
            }
        }

        restart.sort();
        restart.dedup();
        (opts, restart)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn settings_to_argv_maps_all_fields() {
        let mut s = Settings {
            dir: r"D:\Downloads".to_string(),
            max_concurrent: 3,
            connections_per_server: 12,
            max_download_kbps: 500,
            max_upload_kbps: 0,
            seeding: "ratio1".to_string(),
            byparr: ByparrSettings {
                enabled: true,
                url: "http://127.0.0.1:8191".to_string(),
            },
            ..Default::default()
        };
        s.normalize();
        let argv = s.build_aria2_argv(45678, "deadbeef", Path::new(r"D:\Profile\downloads"), None, &ScheduleState::default(), true);
        assert!(argv.contains(&"--enable-rpc=true".to_string()));
        assert!(argv.contains(&"--rpc-listen-port=45678".to_string()));
        assert!(argv.contains(&"--rpc-listen-all=false".to_string()));
        assert!(argv.contains(&"--rpc-secret=deadbeef".to_string()));
        assert!(argv.contains(&r"--dir=D:\Downloads".to_string()));
        assert!(argv.contains(&"--max-concurrent-downloads=3".to_string()));
        assert!(argv.contains(&"--max-connection-per-server=12".to_string()));
        assert!(argv.contains(&"--split=12".to_string()));
        assert!(argv.contains(&"--max-overall-download-limit=500K".to_string()));
        assert!(argv.contains(&"--max-overall-upload-limit=0".to_string()));
        assert!(argv.contains(&"--seed-ratio=1.0".to_string()));
        assert!(argv.contains(&"--log-level=info".to_string()));
        assert!(argv.contains(&"--log-max-size=5M".to_string()));
        assert!(argv.contains(&"--log-max-files=4".to_string()));
    }

    #[test]
    fn settings_to_global_options_handles_seeding_modes_and_clamping() {
        let s = Settings {
            dir: r"D:\Downloads".to_string(),
            max_concurrent: 5,
            connections_per_server: 99,
            max_download_kbps: 0,
            max_upload_kbps: 128,
            seeding: "hour1".to_string(),
            byparr: ByparrSettings::default(),
            ..Default::default()
        };
        let empty = BTreeMap::new();
        let empty_keys = HashSet::new();
        let (opts, restart) = s.to_global_options(None, &ScheduleState::default(), &empty, &empty_keys);
        assert!(restart.is_empty());
        assert_eq!(opts.get("max-connection-per-server").map(String::as_str), Some("16"));
        assert_eq!(opts.get("split").map(String::as_str), Some("16"));
        assert_eq!(opts.get("max-overall-download-limit").map(String::as_str), Some("0"));
        assert_eq!(opts.get("max-overall-upload-limit").map(String::as_str), Some("128K"));
        assert_eq!(opts.get("seed-time").map(String::as_str), Some("60"));
        assert_eq!(opts.get("seed-ratio").map(String::as_str), Some("0"));

        let by_speed = Settings { concurrent_below_kbps: 5120, ..s.clone() };
        let told = by_speed.to_global_options(None, &ScheduleState::default(), &empty, &empty_keys).0;
        assert_eq!(opts.get("max-concurrent-downloads").map(String::as_str), Some("5"));
        assert_eq!(told.get("max-concurrent-downloads").map(String::as_str), Some("5"));

        let none = Settings { seeding: "none".into(), ..s.clone() };
        assert_eq!(none.seeding_options(), ("0".to_string(), "0".to_string()));
        let ratio = Settings { seeding: "ratio1".into(), ..s.clone() };
        assert_eq!(ratio.seeding_options(), ("5256000".to_string(), "1.0".to_string()));
        let until = Settings { seeding: "until".into(), seed_ratio: 2.5, seed_minutes: 0, ..s.clone() };
        assert_eq!(until.seeding_options(), ("5256000".to_string(), "2.5".to_string()));
        let always = Settings { seeding: "always".into(), ..s };
        assert_eq!(always.seeding_options(), ("5256000".to_string(), "0".to_string()));
    }

    #[test]
    fn restart_list_persists_until_reverted_to_startup_value() {
        let startup = BTreeMap::from([("listen-port".to_string(), "6881".to_string())]);
        let mut seen: HashSet<String> = startup.keys().cloned().collect();
        let mut s = Settings::default();
        // Change non-live option -> restart needed.
        s.engine.insert("listen-port".into(), "6999".into());
        seen.insert("listen-port".into());
        let (_, r1) = s.to_global_options(None, &ScheduleState::default(), &startup, &seen);
        assert_eq!(r1, vec!["listen-port"]);
        // Remove non-live option -> still differs from startup, so still in restart.
        s.engine.remove("listen-port");
        let (_, r2) = s.to_global_options(None, &ScheduleState::default(), &startup, &seen);
        assert_eq!(r2, vec!["listen-port"]);
        // Revert to startup value -> cleared.
        s.engine.insert("listen-port".into(), "6881".into());
        let (_, r3) = s.to_global_options(None, &ScheduleState::default(), &startup, &seen);
        assert!(r3.is_empty());
    }

    #[test]
    fn lenient_engine_deserialization_preserves_other_settings() {
        let json = r#"{"dir":"D:\\Keep","engine":{"max-tries":7,"remote-time":true,"bad":{"nested":1}}}"#;
        let mut s: Settings = serde_json::from_str(json).expect("deserializes leniently");
        assert_eq!(s.dir, r"D:\Keep");
        assert_eq!(s.engine.get("max-tries").map(String::as_str), Some("7"));
        assert_eq!(s.engine.get("remote-time").map(String::as_str), Some("true"));
        let refused = s.validate_engine_options();
        assert!(refused.contains_key("bad"));
        assert!(!s.engine.contains_key("bad"));
    }

    #[test]
    fn an_unusable_file_is_not_an_absent_one() {
        let dir = std::env::temp_dir().join(format!("pathweft-settings-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let file = dir.join("settings.json");
        assert!(Settings::load(&file).is_ok());
        std::fs::write(&file, r#"{"max_concurrent":"many"}"#).unwrap();
        assert!(Settings::load(&file).is_err());
        std::fs::write(&file, r#"{"max_concurrent":3}"#).unwrap();
        assert_eq!(Settings::load(&file).unwrap().0.max_concurrent, 3);
        std::fs::remove_dir_all(&dir).unwrap();
        let (opts, _) = Settings::closed().to_global_options(None, &ScheduleState::default(), &BTreeMap::new(), &HashSet::new());
        assert_eq!(opts.get("all-proxy").map(String::as_str), Some(BLOCKED_PROXY_URL));
    }

    /// A debug log had a line for every packet of an HTTP/2 download, about 25 MB a minute (1.1.281).
    #[test]
    fn the_log_has_no_line_per_packet() {
        let filter = aria2_core::log::level_filter(tracing::Level::DEBUG).to_string();
        assert!(["h2=warn", "hyper=warn", "aria2_core=debug"].iter().all(|p| filter.split(',').any(|f| f == *p)), "{filter}");
    }

    #[test]
    fn a_sign_in_inside_the_proxy_address_is_refused() {
        let s = Settings { proxy: ProxySettings { enabled: true, address: "http://me:secret@proxy.example:8080".into(), ..Default::default() }, ..Default::default() };
        let (opts, _) = s.to_global_options(None, &ScheduleState::default(), &BTreeMap::new(), &HashSet::new());
        assert!(s.proxy_engine_warning().is_some() && !opts.values().any(|v| v.contains("secret")));
    }

    #[test]
    fn bad_proxy_fails_closed_for_engine() {
        let s = Settings {
            proxy: ProxySettings { enabled: true, address: "not a url".into(), ..Default::default() },
            ..Default::default()
        };
        assert!(s.proxy_engine_warning().is_some());
        let (opts, _) = s.to_global_options(None, &ScheduleState::default(), &BTreeMap::new(), &HashSet::new());
        assert_eq!(opts.get("all-proxy").map(String::as_str), Some(BLOCKED_PROXY_URL));
    }
}
