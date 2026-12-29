//! DL-32: which failed downloads of the engine stand on a name without a usable address. Only the name is told; whether a DNS filter
//! blocks it is for Pathweft to look up.
use super::Links;
use crate::modules::byparr::http_status;
use crate::resolver::web::unresolved_name;
use serde_json::{Map, Value, json};
use std::time::Duration;
use url::Url;

const AT_ONCE: usize = 50;

impl Links {
    /// Each download's name without an address; empty for one that failed for another reason.
    pub async fn unresolved(&self, gids: Vec<String>) -> Value {
        // A proxy resolves the names itself.
        if self.settings().proxy.enabled {
            return json!({});
        }
        let answers = gids.into_iter().take(AT_ONCE).map(|gid| async move {
            let status = self.rpc.tell_status(&gid).await.unwrap_or_default();
            let name = match failed_at(&status) {
                Some(url) => tokio::time::timeout(Duration::from_secs(5), unresolved_name(&url)).await.ok().flatten(),
                None => None,
            };
            (gid, json!(name.unwrap_or_default()))
        });
        Value::Object(futures::future::join_all(answers).await.into_iter().collect::<Map<_, _>>())
    }
}

/// The web address of a download that failed without an answer of its server.
fn failed_at(status: &Value) -> Option<Url> {
    if status["status"] != "error" || status.get("infoHash").is_some() || http_status(status["errorMessage"].as_str().unwrap_or("")).is_some() {
        return None;
    }
    Url::parse(crate::rpc_client::first_file(status)["uris"][0]["uri"].as_str()?).ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_downloads_without_an_answer_are_looked_at() {
        let row = |state: &str, message: &str| json!({ "status": state, "errorMessage": message, "files": [{ "uris": [{ "uri": "https://a.example/f" }] }] });
        assert_eq!(failed_at(&row("error", "connection failed")).unwrap().host_str(), Some("a.example"));
        assert!(failed_at(&row("active", "")).is_none() && failed_at(&json!({ "status": "error", "files": [] })).is_none());
        assert!(failed_at(&json!({ "status": "error", "infoHash": "ab", "files": [{ "uris": [{ "uri": "https://a.example/f" }] }] })).is_none());
    }
}
