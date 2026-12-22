//! Settings schema (`downloads\settings.json`) and mapping to aria2-rust
//! CLI arguments and `aria2.changeGlobalOption` payloads (DL-04).

use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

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

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Settings {
    #[serde(default)]
    pub dir: String,
    #[serde(default = "default_max_concurrent")]
    pub max_concurrent: u32,
    #[serde(default = "default_connections_per_server")]
    pub connections_per_server: u32,
    #[serde(default)]
    pub max_download_kbps: u64,
    #[serde(default)]
    pub max_upload_kbps: u64,
    #[serde(default = "default_seeding")]
    pub seeding: String,
    #[serde(default)]
    pub byparr: ByparrSettings,
    #[serde(default)]
    pub torbox: TorBoxSettings,
    #[serde(default)]
    pub clicknload: ClickNLoadSettings,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            dir: default_download_dir(),
            max_concurrent: default_max_concurrent(),
            connections_per_server: default_connections_per_server(),
            max_download_kbps: 0,
            max_upload_kbps: 0,
            seeding: default_seeding(),
            byparr: ByparrSettings::default(),
            torbox: TorBoxSettings::default(),
            clicknload: ClickNLoadSettings::default(),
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
    /// Load `settings.json`, falling back to defaults if missing or unreadable.
    pub fn load_or_default(path: &Path) -> Self {
        let Ok(raw) = std::fs::read_to_string(path) else {
            return Self::default();
        };
        let mut parsed: Settings = serde_json::from_str(&raw).unwrap_or_default();
        parsed.normalize();
        parsed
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

    /// Map the seeding mode to `(seed-time, seed-ratio)` (#227). Both are always set, because
    /// aria2.changeGlobalOption only replaces the keys it is given (a previous mode's value would
    /// otherwise stay). The engine seeds only when seed-time is not 0 and one of the two is positive
    /// (constructor.rs), and a ratio of 0 means no ratio limit.
    /// - `none`: seed-time 0 (no seeding after completion), ratio 0
    /// - `ratio1`: ratio 1.0, seed-time ten years (no practical time limit)
    /// - `hour1`: seed-time 60 minutes, ratio 0 (no ratio limit)
    pub fn seeding_options(&self) -> (&'static str, &'static str) {
        match self.seeding.trim().to_ascii_lowercase().as_str() {
            "ratio1" => ("5256000", "1.0"),
            "hour1" => ("60", "0"),
            _ => ("0", "0"),
        }
    }

    /// Build the argv passed to `aria2::app::cli::CliArgs::try_parse_from`.
    pub fn build_aria2_argv(
        &self,
        port: u16,
        secret: &str,
        downloads_dir: &Path,
    ) -> Vec<String> {
        let session_path = downloads_dir.join("session.txt");
        let log_path = downloads_dir.join("logs").join("service.log");
        let conn = self.connections_per_server.clamp(1, 16);
        let max_concurrent = self.max_concurrent.max(1);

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
            format!("--split={conn}"),
            format!(
                "--max-overall-download-limit={}",
                Self::format_limit_kbps(self.max_download_kbps)
            ),
            format!(
                "--max-overall-upload-limit={}",
                Self::format_limit_kbps(self.max_upload_kbps)
            ),
            format!("--save-session={}", session_path.to_string_lossy()),
            "--save-session-interval=60".to_string(),
            "--continue=true".to_string(),
            format!("--log={}", log_path.to_string_lossy()),
            "--log-max-size=5M".to_string(),
            "--log-max-files=4".to_string(),
            "--quiet=true".to_string(),
            "--show-console-readout=false".to_string(),
            "--summary-interval=0".to_string(),
        ];

        if session_path.exists() {
            argv.push(format!("--input-file={}", session_path.to_string_lossy()));
        }

        let (seed_time, seed_ratio) = self.seeding_options();
        argv.push(format!("--seed-time={seed_time}"));
        argv.push(format!("--seed-ratio={seed_ratio}"));

        argv
    }

    /// Build the option map for `aria2.changeGlobalOption` when `settings.json` changes.
    pub fn to_global_options(&self) -> BTreeMap<String, String> {
        let mut opts = BTreeMap::new();
        let conn = self.connections_per_server.clamp(1, 16);
        let max_concurrent = self.max_concurrent.max(1);

        opts.insert("dir".to_string(), self.dir.clone());
        opts.insert(
            "max-concurrent-downloads".to_string(),
            max_concurrent.to_string(),
        );
        opts.insert("max-connection-per-server".to_string(), conn.to_string());
        opts.insert("split".to_string(), conn.to_string());
        opts.insert(
            "max-overall-download-limit".to_string(),
            Self::format_limit_kbps(self.max_download_kbps),
        );
        opts.insert(
            "max-overall-upload-limit".to_string(),
            Self::format_limit_kbps(self.max_upload_kbps),
        );

        let (seed_time, seed_ratio) = self.seeding_options();
        opts.insert("seed-time".to_string(), seed_time.to_string());
        opts.insert("seed-ratio".to_string(), seed_ratio.to_string());

        opts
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
        let argv = s.build_aria2_argv(45678, "deadbeef", Path::new(r"D:\Profile\downloads"));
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
        let opts = s.to_global_options();
        assert_eq!(opts.get("max-connection-per-server").map(String::as_str), Some("16"));
        assert_eq!(opts.get("split").map(String::as_str), Some("16"));
        assert_eq!(opts.get("max-overall-download-limit").map(String::as_str), Some("0"));
        assert_eq!(opts.get("max-overall-upload-limit").map(String::as_str), Some("128K"));
        assert_eq!(opts.get("seed-time").map(String::as_str), Some("60"));
        assert_eq!(opts.get("seed-ratio").map(String::as_str), Some("0"));

        let none = Settings {
            seeding: "none".to_string(),
            ..s
        };
        assert_eq!(none.to_global_options().get("seed-time").map(String::as_str), Some("0"));
        assert_eq!(none.to_global_options().get("seed-ratio").map(String::as_str), Some("0"));
        let ratio = Settings {
            seeding: "ratio1".to_string(),
            ..none
        };
        let opts = ratio.to_global_options();
        assert_eq!(opts.get("seed-ratio").map(String::as_str), Some("1.0"));
        assert_eq!(opts.get("seed-time").map(String::as_str), Some("5256000"));
    }
}
