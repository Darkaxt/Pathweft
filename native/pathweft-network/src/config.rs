//! Service configuration: `%ProgramData%\Pathweft\services\network\config.json`.

use crate::store::Retention;
use serde::{Deserialize, Serialize};
use std::path::{Path, PathBuf};

#[derive(Serialize, Deserialize, Debug, Clone, Default)]
pub struct Config {
    /// SIDs allowed to read the pipe besides SYSTEM and Administrators
    /// (the installing user and the TailD reader).
    #[serde(default)]
    pub allowed_users: Vec<String>,
    #[serde(flatten)]
    pub retention: Retention,
}

fn program_data() -> PathBuf {
    std::env::var_os("ProgramData").map(PathBuf::from).unwrap_or_else(|| PathBuf::from(r"C:\ProgramData"))
}

/// Store, config and log, beside Pathweft's other services.
pub fn data_dir() -> PathBuf {
    program_data().join("Pathweft").join("services").join("network")
}

pub fn config_path(dir: &Path) -> PathBuf {
    dir.join("config.json")
}

pub fn store_path(dir: &Path) -> PathBuf {
    dir.join("network.db")
}

impl Config {
    pub fn load(path: &Path) -> Result<Config, String> {
        match std::fs::read(path) {
            Ok(bytes) => serde_json::from_slice(&bytes).map_err(|e| format!("{}: {e}", path.display())),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Config::default()),
            Err(e) => Err(format!("{}: {e}", path.display())),
        }
    }

    /// Writes through a temporary file so a crash never leaves half a file.
    pub fn save(&self, path: &Path) -> Result<(), String> {
        let json = serde_json::to_vec_pretty(self).map_err(|e| e.to_string())?;
        let tmp = path.with_extension("json.tmp");
        std::fs::write(&tmp, json).map_err(|e| format!("{}: {e}", tmp.display()))?;
        std::fs::rename(&tmp, path).map_err(|e| format!("{}: {e}", path.display()))
    }
}

/// Pipe ACL: no network logons; SYSTEM and Administrators; each allowed SID
/// read/write (requests are written, answers read).
pub fn pipe_sddl(allowed: &[String]) -> String {
    let mut s = String::from("D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;GA;;;BA)");
    for sid in allowed {
        if sid.starts_with("S-1-") && sid.chars().all(|c| c.is_ascii_alphanumeric() || c == '-') {
            s.push_str(&format!("(A;;GRGW;;;{sid})"));
        }
    }
    s
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn defaults_and_partial_config() {
        let c: Config = serde_json::from_str(r#"{"allowed_users":["S-1-5-21-1-2-3-1001"],"fine_days":7}"#).unwrap();
        assert_eq!(c.retention.fine_days, 7);
        assert_eq!(c.retention.hour_days, 90);
        assert_eq!(c.allowed_users.len(), 1);
        let d = Config::default();
        assert_eq!(d.retention.size_cap_mb, 1024);
    }

    #[test]
    fn sddl_skips_malformed_sids() {
        let s = pipe_sddl(&["S-1-5-21-1-2-3-1001".into(), "S-1-5;(A;;GA;;;WD)".into()]);
        assert_eq!(s, "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;S-1-5-21-1-2-3-1001)");
    }
}
