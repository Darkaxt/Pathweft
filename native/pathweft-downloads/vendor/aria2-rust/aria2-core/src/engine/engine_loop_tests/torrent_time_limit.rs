//! Which downloads `timeout` ends (#816). `tests/torrent_time_limit.rs` runs them in a whole engine.

use super::*;
use crate::engine::protocol_adapter::ProtocolAdapterRegistry;
use crate::request::request_group::RequestGroup;

#[tokio::test]
async fn only_what_runs_as_a_torrent_is_without_the_limit() {
    let ctx = test_ctx(true);
    let adapters = ProtocolAdapterRegistry::for_engine(&ctx);
    let limit = |uri: &str, torrent: bool, timeout: u64| {
        let options = DownloadOptions {
            timeout: Some(timeout),
            ..DownloadOptions::default()
        };
        let group = RequestGroup::new(GroupId::new(1), vec![uri.to_string()], options);
        if torrent {
            group.set_bt_metadata_data(b"any".to_vec());
        }
        adapters.inactivity_timeout(&Arc::new(std::sync::RwLock::new(group)))
    };
    // The second number is the option after a change.
    for timeout in [60, 5] {
        for uri in [
            "http://a.test/f",
            "https://a.test/f",
            "ftp://a.test/f",
            "sftp://a.test/f",
        ] {
            assert_eq!(
                limit(uri, false, timeout),
                Some(Duration::from_secs(timeout)),
                "{uri}"
            );
        }
        assert_eq!(limit("bt://1", false, timeout), None);
        assert_eq!(limit("magnet:?xt=urn:btih:00", false, timeout), None);
        // With web seeds its first address can be a web address.
        assert_eq!(limit("http://seed.test/f", true, timeout), None);
    }
}
