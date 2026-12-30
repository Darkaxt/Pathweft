//! Lightweight loopback JSON-RPC 2.0 client for talking to the embedded
//! aria2-rust RPC server.

use aria2_protocol::bittorrent::magnet::is_marked_private;
use serde_json::{Value, json};
use std::collections::BTreeMap;
use std::time::Duration;

#[derive(Clone)]
pub struct RpcClient {
    http: reqwest::Client,
    url: String,
    token: String,
}

impl RpcClient {
    pub fn new(port: u16, secret: &str) -> Result<Self, String> {
        let http = reqwest::Client::builder()
            .timeout(Duration::from_secs(10))
            .redirect(reqwest::redirect::Policy::none())
            .no_proxy()
            .build()
            .map_err(|e| format!("failed to build RPC HTTP client: {e}"))?;
        Ok(Self {
            http,
            url: format!("http://127.0.0.1:{port}/jsonrpc"),
            token: format!("token:{secret}"),
        })
    }

    pub async fn call(&self, method: &str, params: Vec<Value>) -> Result<Value, String> {
        self.call_checked(method, params).await.map_err(|e| e.to_string())
    }

    /// Like `call`, but tells a JSON-RPC error the engine answered for this request (the request
    /// was refused, nothing happened) from a lost or unreadable reply (the outcome is unknown).
    pub async fn call_checked(&self, method: &str, mut params: Vec<Value>) -> Result<Value, CallError> {
        params.insert(0, Value::String(self.token.clone()));
        let body = json!({
            "jsonrpc": "2.0",
            "id": "pathweft",
            "method": method,
            "params": params,
        });

        let resp = self
            .http
            .post(&self.url)
            .json(&body)
            .send()
            .await
            .map_err(|e| CallError::Uncertain(format!("RPC {method} request failed: {e}")))?;

        let status = resp.status();
        let payload: Value = resp.json().await.map_err(|e| {
            CallError::Uncertain(format!("RPC {method} invalid JSON (HTTP {status}): {e}"))
        })?;
        let Some(obj) = payload.as_object() else {
            return Err(CallError::Uncertain(format!("RPC {method} response is not a JSON object")));
        };
        // #222: a JSON-RPC 2.0 answer to this request, nothing else.
        if obj.get("jsonrpc").and_then(Value::as_str) != Some("2.0")
            || obj.get("id").and_then(Value::as_str) != Some("pathweft")
        {
            return Err(CallError::Uncertain(format!(
                "RPC {method} answer is not a JSON-RPC 2.0 reply to this request (HTTP {status})"
            )));
        }
        // The engine answers errors with HTTP 400 and a correlated error object. Only the codes it uses
        // before acting (parse, request, method, params, and its domain error 1) are refusals; an internal
        // error (-32603) can follow a queued change that was never rolled back, so its outcome is unknown.
        if let Some(err) = obj.get("error").filter(|e| e.is_object()) {
            let code = err.get("code").and_then(Value::as_i64);
            return Err(if matches!(code, Some(1 | -32700 | -32600 | -32601 | -32602)) {
                CallError::Rejected(format!("RPC {method} error: {err}"))
            } else {
                CallError::Uncertain(format!("RPC {method} error with unknown effect: {err}"))
            });
        }
        if !status.is_success() {
            return Err(CallError::Uncertain(format!("RPC {method} returned HTTP {status}")));
        }
        match obj.get("result") {
            Some(v) if !v.is_null() => Ok(v.clone()),
            _ => Err(CallError::Uncertain(format!("RPC {method} response missing result"))),
        }
    }

    pub async fn get_version(&self) -> Result<Value, String> {
        let res = self.call("aria2.getVersion", vec![]).await?;
        let has_version = res
            .get("version")
            .and_then(Value::as_str)
            .is_some_and(|v| !v.is_empty());
        if !has_version {
            return Err("aria2.getVersion did not return a version".to_string());
        }
        Ok(res)
    }

    pub async fn save_session(&self) -> Result<Value, String> {
        self.call("aria2.saveSession", vec![]).await
    }

    pub async fn get_global_stat(&self) -> Result<Value, String> {
        self.call("aria2.getGlobalStat", vec![]).await
    }

    pub async fn tell_status(&self, gid: &str) -> Result<Value, String> {
        self.call("aria2.tellStatus", vec![json!(gid)]).await
    }

    pub async fn tell_status_of(&self, gid: &str, keys: &[&str]) -> Result<Value, String> {
        self.call("aria2.tellStatus", vec![json!(gid), json!(keys)]).await
    }

    /// Resumes it, but not a torrent that waits for a choice of its files: true, that one was left as it is. The engine decides in one step (#766).
    pub async fn unpause_chosen(&self, gid: &str) -> Result<bool, CallError> {
        Ok(self.call_checked("aria2.unpauseChosen", vec![json!(gid)]).await?["left"] == true)
    }

    pub async fn shutdown(&self) -> Result<Value, String> {
        self.call("aria2.shutdown", vec![]).await
    }

    pub async fn force_shutdown(&self) -> Result<Value, String> {
        self.call("aria2.forceShutdown", vec![]).await
    }

    pub async fn change_global_option(
        &self,
        options: &BTreeMap<String, String>,
    ) -> Result<Value, String> {
        let val = serde_json::to_value(options)
            .map_err(|e| format!("failed to serialize global options: {e}"))?;
        self.call("aria2.changeGlobalOption", vec![val]).await
    }

    #[cfg(test)]
    pub async fn tell_stopped(&self, offset: i64, num: i64) -> Result<Vec<Value>, String> {
        self.tell_stopped_keys(offset, num, &[]).await
    }

    pub async fn tell_stopped_keys(
        &self,
        offset: i64,
        num: i64,
        keys: &[&str],
    ) -> Result<Vec<Value>, String> {
        let mut params = vec![json!(offset), json!(num)];
        if !keys.is_empty() {
            params.push(json!(keys));
        }
        let val = self.call("aria2.tellStopped", params).await?;
        val.as_array()
            .cloned()
            .ok_or_else(|| "aria2.tellStopped did not return a list".to_string())
    }

    /// Page through `aria2.tellStopped` until all stopped entries are retrieved (#231).
    #[cfg(test)]
    pub async fn tell_stopped_all(&self) -> Result<Vec<Value>, String> {
        self.tell_stopped_all_keys(&[]).await
    }

    pub async fn tell_stopped_all_keys(&self, keys: &[&str]) -> Result<Vec<Value>, String> {
        const PAGE_SIZE: i64 = 100;
        let mut all = Vec::new();
        let mut offset: i64 = 0;
        loop {
            let page = self.tell_stopped_keys(offset, PAGE_SIZE, keys).await?;
            let count = page.len() as i64;
            all.extend(page);
            if count < PAGE_SIZE {
                break;
            }
            offset += count;
        }
        Ok(all)
    }

    #[cfg(test)]
    pub async fn tell_active(&self) -> Result<Vec<Value>, String> {
        self.tell_active_keys(&[]).await
    }

    pub async fn tell_active_keys(&self, keys: &[&str]) -> Result<Vec<Value>, String> {
        let params = if keys.is_empty() {
            vec![]
        } else {
            vec![json!(keys)]
        };
        let val = self.call("aria2.tellActive", params).await?;
        val.as_array().cloned().ok_or_else(|| "aria2.tellActive did not return a list".to_string())
    }

    /// Waiting and paused downloads, all pages.
    #[cfg(test)]
    pub async fn tell_waiting_all(&self) -> Result<Vec<Value>, String> {
        self.tell_waiting_all_keys(&[]).await
    }

    pub async fn tell_waiting_all_keys(&self, keys: &[&str]) -> Result<Vec<Value>, String> {
        let mut all = Vec::new();
        loop {
            let mut params = vec![json!(all.len()), json!(200)];
            if !keys.is_empty() {
                params.push(json!(keys));
            }
            let val = self.call("aria2.tellWaiting", params).await?;
            let page = val.as_array().cloned().ok_or_else(|| "aria2.tellWaiting did not return a list".to_string())?;
            let count = page.len();
            all.extend(page);
            if count < 200 {
                return Ok(all);
            }
        }
    }

    /// `aria2.addTorrent` or `aria2.addMetalink` with the file's bytes in Base64; the first download's id.
    pub async fn add_file(&self, metalink: bool, base64: String, options: &serde_json::Map<String, Value>) -> Result<String, CallError> {
        let options = Value::Object(options.clone());
        let (method, params) = if metalink { ("aria2.addMetalink", vec![json!(base64), options]) } else { ("aria2.addTorrent", vec![json!(base64), json!([]), options]) };
        let val = self.call_checked(method, params).await?;
        let gid = if metalink { val.get(0).and_then(Value::as_str) } else { val.as_str() };
        gid.map(ToString::to_string).ok_or_else(|| CallError::Uncertain(format!("{method} returned no id")))
    }

    pub async fn get_option(&self, gid: &str) -> Result<BTreeMap<String, Value>, String> {
        let val = self.call("aria2.getOption", vec![json!(gid)]).await?;
        let mut map = BTreeMap::new();
        if let Some(obj) = val.as_object() {
            for (k, v) in obj {
                map.insert(k.clone(), v.clone());
            }
        }
        Ok(map)
    }

    pub async fn get_global_option(&self) -> Result<BTreeMap<String, Value>, String> {
        let val = self.call("aria2.getGlobalOption", vec![]).await?;
        let mut map = BTreeMap::new();
        if let Some(obj) = val.as_object() {
            for (k, v) in obj {
                map.insert(k.clone(), v.clone());
            }
        }
        Ok(map)
    }

    pub async fn add_uri(
        &self,
        uris: &[String],
        options: &serde_json::Map<String, Value>,
    ) -> Result<String, CallError> {
        let val = self.add_uri_by("aria2.addUri", uris, options).await?;
        val.as_str().map(ToString::to_string).ok_or_else(|| {
            CallError::Uncertain(format!("aria2.addUri returned unexpected result: {val}"))
        })
    }

    #[cfg(test)]
    pub fn url(&self) -> &str {
        &self.url
    }

    /// The same, with what a torrent joined: `{ gid, joined, added, present }`.
    pub async fn add_uri_told(&self, uris: &[String], options: &serde_json::Map<String, Value>) -> Result<Value, CallError> {
        self.add_uri_by("pathweft.addUri", uris, options).await
    }

    async fn add_uri_by(&self, method: &str, uris: &[String], options: &serde_json::Map<String, Value>) -> Result<Value, CallError> {
        let mut options = options.clone();
        // #841: the magnet of a torrent that is known to be private; its description, which says so to the engine, comes later.
        if uris.iter().any(|uri| is_marked_private(uri)) {
            for name in ["enable-dht", "enable-dht6", "enable-peer-exchange", "bt-enable-lpd"] {
                options.insert(name.into(), json!("false"));
            }
        }
        self.call_checked(method, vec![json!(uris), Value::Object(options)]).await
    }

    pub async fn remove_download_result(&self, gid: &str) -> Result<(), String> {
        self.call("aria2.removeDownloadResult", vec![json!(gid)])
            .await?;
        Ok(())
    }

    pub async fn change_position(&self, gid: &str, pos: i64, how: &str) -> Result<Value, String> {
        self.call("aria2.changePosition", vec![json!(gid), json!(pos), json!(how)])
            .await
    }
}

/// First selected file object from either `pathweftFiles.first` or `files[0]`.
pub fn first_file(row: &Value) -> &Value {
    let pf = &row["pathweftFiles"]["first"];
    if pf.is_object() { pf } else { &row["files"][0] }
}

/// Whether `row` represents a single-file download from either `pathweftFiles.count` or `files.len()`.
pub fn is_single_file(row: &Value) -> bool {
    row["pathweftFiles"]["count"].as_u64() == Some(1)
        || row["files"].as_array().is_some_and(|f| f.len() == 1)
}

/// How a call failed: refused by the engine (nothing happened) or unknown (the reply was lost).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CallError {
    Rejected(String),
    Uncertain(String),
}

impl std::fmt::Display for CallError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            CallError::Rejected(m) | CallError::Uncertain(m) => f.write_str(m),
        }
    }
}
