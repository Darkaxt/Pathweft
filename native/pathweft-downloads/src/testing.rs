//! Verification only (the downloads scenario). `PATHWEFT_DOWNLOADS_TEST` holds
//! `{"credential":"Pathweft/TorBox/Test/<id>","routes":{"api.torbox.app":<port>,...},"clicknload":<port>}`: the named hosts are
//! answered from this PC, and credentials are read from test entries instead of the user's. Neither can point anywhere
//! but this PC and the test entries, so the user's secrets never leave for another address.

use serde_json::Value;
use std::collections::HashMap;
use std::sync::LazyLock;

pub const TORBOX_CREDENTIAL: &str = "Pathweft/TorBox/ApiKey/v1";
pub const PROXY_CREDENTIAL: &str = "Pathweft/Downloads/Proxy/v1";
pub const SITE_CREDENTIAL_PREFIX: &str = "Pathweft/Downloads/Site/";
const TEST_CREDENTIAL: &str = "Pathweft/TorBox/Test/";
const TEST_PROXY_CREDENTIAL: &str = "Pathweft/Downloads/Proxy/Test/";
const TEST_SITE_PREFIX: &str = "Pathweft/Downloads/Site/Test/";
const CLICK_N_LOAD_PORT: u16 = 9666;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Overrides {
    pub credential: String,
    pub proxy_credential: String,
    pub site_credential_prefix: String,
    pub routes: HashMap<String, String>,
    pub click_n_load: u16,
}

impl Overrides {
    pub fn site_credential(&self, host: &str) -> String {
        format!("{}{}/v1", self.site_credential_prefix, host.trim().to_ascii_lowercase())
    }
}

pub static OVERRIDES: LazyLock<Overrides> = LazyLock::new(|| read(std::env::var("PATHWEFT_DOWNLOADS_TEST").ok().as_deref()));

fn read(text: Option<&str>) -> Overrides {
    let normal = Overrides {
        credential: TORBOX_CREDENTIAL.into(),
        proxy_credential: PROXY_CREDENTIAL.into(),
        site_credential_prefix: SITE_CREDENTIAL_PREFIX.into(),
        routes: HashMap::new(),
        click_n_load: CLICK_N_LOAD_PORT,
    };
    let Some(v) = text.and_then(|t| serde_json::from_str::<Value>(t).ok()) else { return normal };
    let port = |v: &Value| v.as_u64().and_then(|p| u16::try_from(p).ok()).filter(|p| *p != 0);
    let Some(credential) = v["credential"].as_str().filter(|c| c.starts_with(TEST_CREDENTIAL)) else { return normal };
    let proxy_credential = v["proxy_credential"]
        .as_str()
        .filter(|c| c.starts_with(TEST_PROXY_CREDENTIAL))
        .unwrap_or(PROXY_CREDENTIAL)
        .to_string();
    let site_credential_prefix = v["site_credential_prefix"]
        .as_str()
        .filter(|c| c.starts_with(TEST_SITE_PREFIX))
        .unwrap_or(SITE_CREDENTIAL_PREFIX)
        .to_string();
    Overrides {
        credential: credential.into(),
        proxy_credential,
        site_credential_prefix,
        routes: v["routes"].as_object().into_iter().flatten().filter_map(|(h, p)| Some((h.clone(), format!("http://127.0.0.1:{}", port(p)?)))).collect(),
        click_n_load: port(&v["clicknload"]).unwrap_or(CLICK_N_LOAD_PORT),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn routes_only_work_with_a_test_credential() {
        assert_eq!(read(None).credential, TORBOX_CREDENTIAL);
        let real = read(Some(r#"{"credential":"Pathweft/TorBox/ApiKey/v1","routes":{"api.torbox.app":1234}}"#));
        assert!(real.routes.is_empty() && real.credential == TORBOX_CREDENTIAL);
        let test = read(Some(r#"{"credential":"Pathweft/TorBox/Test/x","proxy_credential":"Pathweft/Downloads/Proxy/Test/p","routes":{"api.torbox.app":1234,"bad.example":"http://evil"},"clicknload":4321}"#));
        assert_eq!(test.routes.get("api.torbox.app").map(String::as_str), Some("http://127.0.0.1:1234"));
        assert_eq!(test.proxy_credential, "Pathweft/Downloads/Proxy/Test/p");
        assert_eq!((test.routes.len(), test.click_n_load), (1, 4321));
    }
}
