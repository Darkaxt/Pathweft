//! Verification only (the downloads scenario). `PATHWEFT_DOWNLOADS_TEST` holds
//! `{"credential":"Pathweft/TorBox/Test/<id>","secrets":"Pathweft/Downloads/Test/<id>/","routes":{"api.torbox.app":<port>,...},"clicknload":<port>}`:
//! the named hosts are answered from this PC, and credentials are read from test entries instead of the user's.
//! Neither can point anywhere but this PC and the test entries, so the user's secrets never leave for another address.

use serde_json::Value;
use std::collections::HashMap;
use std::sync::LazyLock;

pub const TORBOX_CREDENTIAL: &str = "Pathweft/TorBox/ApiKey/v1";
pub const NORMAL_SECRETS_PREFIX: &str = "Pathweft/Downloads/";
const TEST_CREDENTIAL: &str = "Pathweft/TorBox/Test/";
const TEST_SECRETS_PREFIX: &str = "Pathweft/Downloads/Test/";
const CLICK_N_LOAD_PORT: u16 = 9666;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Overrides {
    pub credential: String,
    /// `None` when `"secrets"` was supplied in `PATHWEFT_DOWNLOADS_TEST` with a disallowed prefix
    /// (must never fall back to real Credential Manager targets).
    pub secrets_prefix: Option<String>,
    pub routes: HashMap<String, String>,
    pub click_n_load: u16,
    /// Seconds before a busy site is asked again (DL-46).
    pub busy_wait: Option<u64>,
    /// A file with the names that count as having an address, one in a line (DL-32).
    pub names: Option<std::path::PathBuf>,
}

impl Overrides {
    pub fn proxy_credential(&self) -> Option<String> {
        self.secrets_prefix.as_ref().map(|p| format!("{p}Proxy/v1"))
    }

    pub fn site_credential(&self, host: &str) -> Option<String> {
        self.secrets_prefix
            .as_ref()
            .map(|p| format!("{p}Site/{}/v1", host.trim().to_ascii_lowercase()))
    }
}

pub static OVERRIDES: LazyLock<Overrides> = LazyLock::new(|| read(std::env::var("PATHWEFT_DOWNLOADS_TEST").ok().as_deref()));

fn read(text: Option<&str>) -> Overrides {
    let normal = Overrides {
        credential: TORBOX_CREDENTIAL.into(),
        secrets_prefix: Some(NORMAL_SECRETS_PREFIX.into()),
        routes: HashMap::new(),
        click_n_load: CLICK_N_LOAD_PORT,
        busy_wait: None,
        names: None,
    };
    let Some(v) = text.and_then(|t| serde_json::from_str::<Value>(t).ok()) else { return normal };
    let port = |v: &Value| v.as_u64().and_then(|p| u16::try_from(p).ok()).filter(|p| *p != 0);

    // "secrets" works independently of TorBox's "credential"; if given but not allowed, refuse
    // instead of falling back to the real targets.
    let secrets_prefix = match v.get("secrets") {
        None | Some(Value::Null) => Some(NORMAL_SECRETS_PREFIX.into()),
        Some(Value::String(s)) if s.starts_with(TEST_SECRETS_PREFIX) => {
            let mut prefix = s.clone();
            if !prefix.ends_with('/') {
                prefix.push('/');
            }
            Some(prefix)
        }
        Some(_) => None,
    };

    let valid_torbox_test = v["credential"].as_str().filter(|c| c.starts_with(TEST_CREDENTIAL));
    let (credential, routes, click_n_load) = match valid_torbox_test {
        Some(cred) => (
            cred.to_string(),
            v["routes"]
                .as_object()
                .into_iter()
                .flatten()
                .filter_map(|(h, p)| Some((h.clone(), format!("http://127.0.0.1:{}", port(p)?))))
                .collect(),
            port(&v["clicknload"]).unwrap_or(CLICK_N_LOAD_PORT),
        ),
        None => (
            TORBOX_CREDENTIAL.into(),
            HashMap::new(),
            port(&v["clicknload"]).unwrap_or(CLICK_N_LOAD_PORT),
        ),
    };

    Overrides {
        credential,
        secrets_prefix,
        routes,
        click_n_load,
        busy_wait: valid_torbox_test.and_then(|_| v["busywait"].as_u64()),
        names: valid_torbox_test.and_then(|_| v["names"].as_str()).map(Into::into),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn routes_only_work_with_a_test_credential() {
        let def = read(None);
        assert_eq!(def.credential, TORBOX_CREDENTIAL);
        assert_eq!(def.proxy_credential().as_deref(), Some("Pathweft/Downloads/Proxy/v1"));
        assert_eq!(def.site_credential("Example.COM").as_deref(), Some("Pathweft/Downloads/Site/example.com/v1"));

        let real = read(Some(r#"{"credential":"Pathweft/TorBox/ApiKey/v1","routes":{"api.torbox.app":1234}}"#));
        assert!(real.routes.is_empty() && real.credential == TORBOX_CREDENTIAL);

        let test = read(Some(r#"{"credential":"Pathweft/TorBox/Test/x","secrets":"Pathweft/Downloads/Test/run1/","routes":{"api.torbox.app":1234,"bad.example":"http://evil"},"clicknload":4321,"names":"D:/x"}"#));
        assert_eq!(test.routes.get("api.torbox.app").map(String::as_str), Some("http://127.0.0.1:1234"));
        assert_eq!(test.proxy_credential().as_deref(), Some("Pathweft/Downloads/Test/run1/Proxy/v1"));
        assert_eq!(test.site_credential("a.test").as_deref(), Some("Pathweft/Downloads/Test/run1/Site/a.test/v1"));
        assert_eq!((test.routes.len(), test.click_n_load, test.names.is_some()), (1, 4321, true));
        assert!(read(Some(r#"{"names":"D:/x"}"#)).names.is_none());
    }

    #[test]
    fn secrets_works_without_torbox_credential_and_never_falls_back_when_disallowed() {
        let ok = read(Some(r#"{"secrets":"Pathweft/Downloads/Test/abc"}"#));
        assert_eq!(ok.proxy_credential().as_deref(), Some("Pathweft/Downloads/Test/abc/Proxy/v1"));
        assert_eq!(ok.site_credential("h.test").as_deref(), Some("Pathweft/Downloads/Test/abc/Site/h.test/v1"));

        let bad = read(Some(r#"{"secrets":"Pathweft/Downloads/"}"#));
        assert_eq!(bad.proxy_credential(), None);
        assert_eq!(bad.site_credential("h.test"), None);
    }
}
