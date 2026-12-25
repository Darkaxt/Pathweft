//! DL-41: the engine takes changes one after another, and a caller that goes away does not hold up the rest.

use std::sync::Arc;
use std::time::Duration;

use aria2_rpc::{
    BackendError, BackendMetadata, BackendRequest, BackendResponse, BackendResult, JsonRpcRequest, RpcBackend,
    RpcEngine,
};
use futures::poll;
use tokio::sync::Semaphore;

/// Every change waits for a permit, so a test decides when it ends.
struct Held(Arc<Semaphore>);

#[async_trait::async_trait]
impl RpcBackend for Held {
    fn metadata(&self) -> BackendMetadata {
        BackendMetadata::base("test")
    }

    async fn execute(&self, _: BackendRequest) -> Result<BackendResult, BackendError> {
        self.0.acquire().await.unwrap().forget();
        Ok(BackendResult::response(BackendResponse::Text("OK".into())))
    }
}

#[tokio::test]
async fn a_caller_that_leaves_the_line_does_not_block_later_changes() {
    let permits = Arc::new(Semaphore::new(0));
    let engine = RpcEngine::with_backend(Arc::new(Held(permits.clone())));
    let change = JsonRpcRequest::new("aria2.purgeDownloadResult", serde_json::json!([])).with_id(1);

    let mut first = Box::pin(engine.handle_request(&change));
    let mut leaves = Box::pin(engine.handle_request(&change));
    let mut last = Box::pin(engine.handle_request(&change));
    assert!(poll!(&mut first).is_pending());
    assert!(poll!(&mut leaves).is_pending());
    assert!(poll!(&mut last).is_pending());

    drop(leaves);
    permits.add_permits(1);
    assert!(first.await.error.is_none());
    assert!(poll!(&mut last).is_pending(), "the change after it runs now, and ends when it may");
    permits.add_permits(1);
    let answer = tokio::time::timeout(Duration::from_secs(5), last).await.expect("a later change is stuck");
    assert!(answer.error.is_none());
}
