//! The addresses a download fetches from at the moment, for `aria2.getServers` (Pathweft PROG-20).

use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::Instant;

use super::RequestGroup;
use crate::session::session_entry::strip_uri_userinfo;

/// The speed of one request, read when someone asks.
pub(crate) type ServerSpeed = Box<dyn Fn() -> u64 + Send + Sync>;

/// One address in use.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct StreamServer {
    /// The address as it was given.
    pub uri: String,
    /// The one that answers, after redirects.
    pub current_uri: String,
    pub download_speed: u64,
}

struct Entry {
    id: u64,
    uri: String,
    current_uri: String,
    speed: Option<ServerSpeed>,
}

#[derive(Default)]
struct Entries {
    next_id: u64,
    list: Vec<Entry>,
}

/// What the running requests of one download have registered.
#[derive(Default)]
pub(crate) struct ServerUses(Mutex<Entries>);

impl ServerUses {
    /// Register a request; it is listed until the returned value is dropped, also when its task is aborted.
    pub(crate) fn begin(
        self: &Arc<Self>,
        uri: &str,
        current_uri: &str,
        speed: Option<ServerSpeed>,
    ) -> ServerUse {
        let mut entries = self.entries();
        entries.next_id += 1;
        let id = entries.next_id;
        entries.list.push(Entry {
            id,
            uri: strip_uri_userinfo(uri),
            current_uri: strip_uri_userinfo(current_uri),
            speed,
        });
        ServerUse {
            uses: Arc::clone(self),
            id,
        }
    }

    fn entries(&self) -> MutexGuard<'_, Entries> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// One row for each address, however many requests it has. A single address has the speed of the whole download.
    fn list(&self, whole: u64) -> Vec<StreamServer> {
        let mut servers: Vec<StreamServer> = Vec::new();
        for entry in &self.entries().list {
            let speed = entry.speed.as_ref().map_or(0, |speed| speed());
            match servers
                .iter_mut()
                .find(|server| server.current_uri == entry.current_uri)
            {
                Some(server) => server.download_speed = server.download_speed.saturating_add(speed),
                None => servers.push(StreamServer {
                    uri: entry.uri.clone(),
                    current_uri: entry.current_uri.clone(),
                    download_speed: speed,
                }),
            }
        }
        if let [only] = servers.as_mut_slice() {
            only.download_speed = whole;
        }
        servers
    }
}

/// One running request; see [`ServerUses::begin`].
pub(crate) struct ServerUse {
    uses: Arc<ServerUses>,
    id: u64,
}

impl ServerUse {
    /// The request goes on at another address, after a redirect.
    pub(crate) fn now_at(&self, current_uri: &str) {
        let mut entries = self.uses.entries();
        if let Some(entry) = entries.list.iter_mut().find(|entry| entry.id == self.id) {
            entry.current_uri = strip_uri_userinfo(current_uri);
        }
    }
}

impl Drop for ServerUse {
    fn drop(&mut self) {
        self.uses.entries().list.retain(|entry| entry.id != self.id);
    }
}

impl RequestGroup {
    pub(crate) fn server_uses(&self) -> Arc<ServerUses> {
        Arc::clone(&self.server_uses)
    }

    /// The addresses this download fetches from now.
    pub fn stream_servers(&self) -> Vec<StreamServer> {
        self.server_uses
            .list(self.live_download_speed_at(Instant::now()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_address_is_listed_while_a_request_uses_it() {
        let uses = Arc::new(ServerUses::default());
        let one = uses.begin(
            "http://me:secret@a.test/f",
            "http://a.test/f",
            Some(Box::new(|| 10)),
        );
        let two = uses.begin("http://a.test/f", "http://a.test/f", Some(Box::new(|| 20)));
        let row = |uri: &str, current: &str, speed| StreamServer {
            uri: uri.into(),
            current_uri: current.into(),
            download_speed: speed,
        };
        // Two requests, one address: one row, with the speed the download has.
        assert_eq!(
            uses.list(35),
            [row("http://a.test/f", "http://a.test/f", 35)]
        );

        let three = uses.begin("http://b.test/f", "http://b.test/f", Some(Box::new(|| 7)));
        assert_eq!(
            uses.list(37),
            [
                row("http://a.test/f", "http://a.test/f", 30),
                row("http://b.test/f", "http://b.test/f", 7),
            ]
        );
        drop((one, two));
        three.now_at("http://me:secret@c.test/g");
        assert_eq!(uses.list(5), [row("http://b.test/f", "http://c.test/g", 5)]);
        drop(three);
        assert!(uses.list(5).is_empty());
    }
}
