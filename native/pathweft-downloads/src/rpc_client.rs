//! Lightweight loopback JSON-RPC 2.0 client for talking to the embedded
//! aria2-rust RPC server.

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
            .no_proxy()
            .build()
            .map_err(|e| format!("failed to build RPC HTTP client: {e}"))?;
        Ok(Self {
            http,
            url: format!("http://127.0.0.1:{port}/jsonrpc"),
            token: format!("token:{secret}"),
        })
    }

    pub async fn call(&self, method: &str, mut params: Vec<Value>) -> Result<Value, String> {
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
            .map_err(|e| format!("RPC {method} request failed: {e}"))?;

        let status = resp.status();
        let payload: Value = resp
            .json()
            .await
            .map_err(|e| format!("RPC {method} invalid JSON (HTTP {status}): {e}"))?;

        if let Some(err) = payload.get("error") {
            return Err(format!("RPC {method} error: {err}"));
        }
        Ok(payload.get("result").cloned().unwrap_or(Value::Null))
    }

    pub async fn get_version(&self) -> Result<Value, String> {
        self.call("aria2.getVersion", vec![]).await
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

    pub async fn tell_stopped(&self, offset: i64, num: i64) -> Result<Vec<Value>, String> {
        let val = self
            .call("aria2.tellStopped", vec![json!(offset), json!(num)])
            .await?;
        Ok(val.as_array().cloned().unwrap_or_default())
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

    pub async fn add_uri(
        &self,
        uris: &[String],
        options: &serde_json::Map<String, Value>,
    ) -> Result<String, String> {
        let val = self
            .call("aria2.addUri", vec![json!(uris), Value::Object(options.clone())])
            .await?;
        val.as_str()
            .map(ToString::to_string)
            .ok_or_else(|| format!("aria2.addUri returned unexpected result: {val}"))
    }

    pub async fn remove_download_result(&self, gid: &str) -> Result<(), String> {
        self.call("aria2.removeDownloadResult", vec![json!(gid)])
            .await?;
        Ok(())
    }
}
