use std::sync::Arc;

use futures::StreamExt;

use crate::backend::{BackendReadSnapshot, StatusFileMode};
use crate::handlers::backend_error;
use crate::json_rpc::{JsonRpcResponse, JsonRpcWireEntry};

use super::{
    RpcEngine, rpc_method_is_read_only, rpc_method_uses_read_snapshot, snapshot_file_mode,
};

const MAX_RPC_BATCH_CONCURRENCY: usize = 64;

fn read_run_needs_snapshot(entries: &[JsonRpcWireEntry]) -> bool {
    entries
        .iter()
        .filter_map(|entry| match entry {
            JsonRpcWireEntry::Request(request) => Some(request.method.as_str()),
            JsonRpcWireEntry::Error(_) => None,
        })
        .filter(|method| rpc_method_uses_read_snapshot(method))
        .count()
        > 1
}

fn read_run_file_mode(entries: &[JsonRpcWireEntry]) -> StatusFileMode {
    entries
        .iter()
        .filter_map(|entry| match entry {
            JsonRpcWireEntry::Request(request) => {
                Some(snapshot_file_mode(&request.method, &request.params))
            }
            JsonRpcWireEntry::Error(_) => None,
        })
        .fold(StatusFileMode::default(), StatusFileMode::with)
}

async fn dispatch_wire_entry(
    engine: &RpcEngine,
    entry: JsonRpcWireEntry,
    snapshot: Option<Arc<BackendReadSnapshot>>,
) -> JsonRpcResponse {
    match entry {
        JsonRpcWireEntry::Request(request) => {
            engine
                .handle_request_owned_with_snapshot(request, snapshot)
                .await
        }
        JsonRpcWireEntry::Error(response) => response,
    }
}

async fn dispatch_read_only_run(
    engine: &RpcEngine,
    entries: Vec<JsonRpcWireEntry>,
) -> Vec<JsonRpcResponse> {
    let snapshot = if read_run_needs_snapshot(&entries) {
        let files = read_run_file_mode(&entries);
        match engine.backend.capture_read_snapshot(files).await {
            Ok(snapshot) => snapshot,
            Err(error) => {
                return entries
                    .into_iter()
                    .map(|entry| {
                        let id = match entry {
                            JsonRpcWireEntry::Request(request) => request.id,
                            JsonRpcWireEntry::Error(response) => Some(response.id),
                        };
                        backend_error(error.clone()).into_response(id)
                    })
                    .collect();
            }
        }
    } else {
        None
    };

    futures::stream::iter(entries)
        .map(|entry| dispatch_wire_entry(engine, entry, snapshot.clone()))
        .buffered(MAX_RPC_BATCH_CONCURRENCY)
        .collect()
        .await
}

pub(crate) async fn dispatch_wire_entries(
    engine: &RpcEngine,
    entries: Vec<JsonRpcWireEntry>,
) -> Vec<JsonRpcResponse> {
    let mut responses = Vec::with_capacity(entries.len());
    let mut read_only_run = Vec::new();
    for entry in entries {
        let read_only = match &entry {
            JsonRpcWireEntry::Request(request) => rpc_method_is_read_only(&request.method),
            JsonRpcWireEntry::Error(_) => true,
        };
        if read_only {
            read_only_run.push(entry);
        } else {
            if !read_only_run.is_empty() {
                responses.extend(
                    dispatch_read_only_run(engine, std::mem::take(&mut read_only_run)).await,
                );
            }
            responses.push(dispatch_wire_entry(engine, entry, None).await);
        }
    }
    if !read_only_run.is_empty() {
        responses.extend(dispatch_read_only_run(engine, read_only_run).await);
    }
    responses
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::backend::{
        BackendError, BackendMetadata, BackendRequest, BackendResponse, BackendResult, RpcBackend,
    };
    use crate::json_rpc::JsonRpcRequest;
    use serde_json::json;
    use std::sync::Mutex;

    /// Notes what each snapshot was asked for.
    #[derive(Default)]
    struct Captures(Mutex<Vec<StatusFileMode>>);

    #[async_trait::async_trait]
    impl RpcBackend for Captures {
        fn metadata(&self) -> BackendMetadata {
            BackendMetadata::base("test")
        }

        async fn execute(&self, _: BackendRequest) -> Result<BackendResult, BackendError> {
            Ok(BackendResult::response(BackendResponse::Statuses(
                Vec::new(),
            )))
        }

        async fn capture_read_snapshot(
            &self,
            files: StatusFileMode,
        ) -> Result<Option<Arc<BackendReadSnapshot>>, BackendError> {
            self.0.lock().unwrap().push(files);
            Ok(None)
        }
    }

    #[tokio::test]
    async fn a_batch_and_a_multicall_capture_only_the_file_lists_they_ask_for() {
        let backend = Arc::new(Captures::default());
        let engine = RpcEngine::with_backend(backend.clone());
        let short = json!(["gid", "pathweftFiles"]);
        let summary = StatusFileMode::from_keys(&["pathweftFiles"]);
        for (last, expected) in [
            (json!([0, 10, ["gid"]]), summary),
            (json!([0, 10]), summary.with(StatusFileMode::full())),
        ] {
            let calls = [
                ("aria2.getGlobalStat", json!([])),
                ("aria2.tellActive", json!([short])),
                ("aria2.tellStopped", last),
            ];
            let entries = calls
                .iter()
                .map(|(method, params)| {
                    JsonRpcWireEntry::Request(
                        JsonRpcRequest::new(*method, params.clone()).with_id(1),
                    )
                })
                .collect();
            assert_eq!(dispatch_wire_entries(&engine, entries).await.len(), 3);

            let calls: Vec<_> = calls
                .iter()
                .map(|(method, params)| json!({"methodName": method, "params": params}))
                .collect();
            let request =
                JsonRpcRequest::new("system.multicall", json!([calls])).with_id(1);
            assert!(engine.handle_request(&request).await.error.is_none());

            let captured = std::mem::take(&mut *backend.0.lock().unwrap());
            assert_eq!(captured, [expected, expected]);
        }
    }
}
