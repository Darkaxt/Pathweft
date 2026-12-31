use crate::backend::StatusFileMode;

pub(crate) fn rpc_method_requires_auth(method: &str) -> bool {
    !matches!(method, "system.listMethods" | "system.listNotifications")
}

pub(crate) fn rpc_method_is_read_only(method: &str) -> bool {
    matches!(
        method,
        "aria2.tellStatus"
            | "aria2.tellActive"
            | "aria2.tellWaiting"
            | "aria2.tellStopped"
            | "aria2.getGlobalStat"
            | "aria2.getUris"
            | "aria2.getFiles"
            | "aria2.getServers"
            | "aria2.getGlobalOption"
            | "aria2.getOption"
            | "aria2.getPeers"
            | "aria2.getPeerStats"
            | "aria2.getPeerDetails"
            | "aria2.getVersion"
            | "aria2.getSessionInfo"
            | "system.listMethods"
            | "system.listNotifications"
    )
}

pub(crate) fn rpc_method_is_mutating(method: &str) -> bool {
    matches!(
        method,
        "aria2.addUri"
            | "pathweft.addUri"
            | "aria2.addTorrent"
            | "pathweft.addTorrent"
            | "aria2.addMetalink"
            | "aria2.remove"
            | "aria2.pause"
            | "aria2.forcePause"
            | "aria2.unpause"
            | "aria2.unpauseChosen"
            | "aria2.purgeDownloadResult"
            | "aria2.removeDownloadResult"
            | "aria2.removeDownloadFiles"
            | "aria2.changeGlobalOption"
            | "aria2.changeOption"
            | "aria2.pauseAll"
            | "aria2.forcePauseAll"
            | "aria2.unpauseAll"
            | "aria2.changeUri"
            | "aria2.saveSession"
            | "aria2.changePosition"
            | "aria2.forceRemove"
            | "aria2.shutdown"
            | "aria2.forceShutdown"
            | "aria2.updateBrowserContext"
            | "aria2.clearBrowserContext"
    )
}

pub(crate) fn rpc_method_uses_read_snapshot(method: &str) -> bool {
    matches!(
        method,
        "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" | "aria2.getGlobalStat"
    )
}

/// The file lists that a call reads from the snapshot of its batch, from its parameters as they came, the token included.
pub(super) fn snapshot_file_mode(method: &str, params: &serde_json::Value) -> StatusFileMode {
    let keys_at = match method {
        "aria2.tellActive" => 0,
        "aria2.tellWaiting" | "aria2.tellStopped" => 2,
        _ => return StatusFileMode::default(),
    };
    let keys = match params {
        serde_json::Value::Array(params) => {
            let token = params
                .first()
                .and_then(serde_json::Value::as_str)
                .is_some_and(|value| value.starts_with("token:"));
            params.get(keys_at + usize::from(token))
        }
        params => params.get(format!("p{keys_at}")),
    };
    let keys: Vec<&str> = keys
        .and_then(serde_json::Value::as_array)
        .map(|keys| keys.iter().filter_map(serde_json::Value::as_str).collect())
        .unwrap_or_default();
    StatusFileMode::from_keys(&keys)
}

pub(super) fn multicall_requires_mutation(params: &serde_json::Value) -> bool {
    let Some(calls) = params
        .as_array()
        .and_then(|params| params.first())
        .and_then(serde_json::Value::as_array)
    else {
        return true;
    };
    calls.iter().any(|call| {
        call.get("methodName")
            .and_then(serde_json::Value::as_str)
            .is_none_or(rpc_method_is_mutating)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn a_snapshot_has_only_the_file_lists_the_calls_ask_for() {
        let full = StatusFileMode::full();
        let none = StatusFileMode::default();
        let short = StatusFileMode {
            include_files: false,
            include_summary: true,
            ..StatusFileMode::default()
        };
        let short_keys = json!(["gid", "pathweftFiles"]);
        for (method, params, expected) in [
            ("aria2.tellActive", json!([]), full),
            ("aria2.tellActive", json!(["token:x"]), full),
            ("aria2.tellActive", json!([["gid"]]), none),
            ("aria2.tellActive", json!([short_keys]), short),
            ("aria2.tellActive", json!(["token:x", short_keys]), short),
            ("aria2.tellActive", json!({"p0": short_keys}), short),
            ("aria2.tellWaiting", json!([0, 10]), full),
            ("aria2.tellStopped", json!([0, 10, ["gid"]]), none),
            (
                "aria2.tellStopped",
                json!(["token:x", -1, 10, short_keys]),
                short,
            ),
            ("aria2.tellStopped", json!([0, 10, ["files"]]), full),
            ("aria2.tellStopped", json!({"p0": 0, "p1": 10}), full),
            ("aria2.getGlobalStat", json!([]), none),
        ] {
            assert_eq!(
                snapshot_file_mode(method, &params),
                expected,
                "{method} {params}"
            );
        }
    }
}
