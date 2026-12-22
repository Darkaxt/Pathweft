//! Verification only (the downloads scenario). `PATHWEFT_DOWNLOADS_TEST` holds
//! `{"credential":"Pathweft/TorBox/Test/<id>","routes":{"api.torbox.app":<port>,...},"clicknload":<port>}`: the named hosts are
//! answered from this PC, and the TorBox key is read from the test entry instead of the user's. Neither can point anywhere
//! but this PC and the test entry, so the user's key never leaves for another address.

use serde_json::Value;
use std::collections::HashMap;
use std::sync::LazyLock;

pub const TORBOX_CREDENTIAL: &str = "Pathweft/TorBox/ApiKey/v1";
const TEST_CREDENTIAL: &str = "Pathweft/TorBox/Test/";
const CLICK_N_LOAD_PORT: u16 = 9666;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Overrides {
    pub credential: String,
    pub routes: HashMap<String, String>,
    pub click_n_load: u16,
}

pub static OVERRIDES: LazyLock<Overrides> = LazyLock::new(|| read(std::env::var("PATHWEFT_DOWNLOADS_TEST").ok().as_deref()));

fn read(text: Option<&str>) -> Overrides {
    let normal = Overrides { credential: TORBOX_CREDENTIAL.into(), routes: HashMap::new(), click_n_load: CLICK_N_LOAD_PORT };
    let Some(v) = text.and_then(|t| serde_json::from_str::<Value>(t).ok()) else { return normal };
    let port = |v: &Value| v.as_u64().and_then(|p| u16::try_from(p).ok()).filter(|p| *p != 0);
    let Some(credential) = v["credential"].as_str().filter(|c| c.starts_with(TEST_CREDENTIAL)) else { return normal };
    Overrides {
        credential: credential.into(),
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
        let test = read(Some(r#"{"credential":"Pathweft/TorBox/Test/x","routes":{"api.torbox.app":1234,"bad.example":"http://evil"},"clicknload":4321}"#));
        assert_eq!(test.routes.get("api.torbox.app").map(String::as_str), Some("http://127.0.0.1:1234"));
        assert_eq!((test.routes.len(), test.click_n_load), (1, 4321));
    }
}
