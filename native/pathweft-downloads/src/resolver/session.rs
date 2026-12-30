//! What a link check has found so far, and the checks that are kept (DL-13).

use super::source::Given;
use super::web::Web;
use super::{Found, Kind, Request, State, TorBoxScope, host_by_id, magnet_hash, run, text};
use crate::mega::link::shown;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tokio::sync::watch;
use tokio::time::Instant;
use url::Url;

pub const KEPT: Duration = Duration::from_secs(1800);
const MAX_SESSIONS: usize = 40;

#[derive(Default)]
pub(super) struct Progress {
    pub(super) done: bool,
    pub(super) checked: usize,
    pub(super) total: usize,
    pub(super) found: Vec<Found>,
    pub(super) notes: Vec<String>,
    /// Of each found link, once all are there.
    sources: Vec<String>,
    /// By source: linked torrents and link lists that were opened to be started.
    opened: HashMap<String, Found>,
    /// The torrents that the account was asked about and answered for.
    answered: HashSet<String>,
    /// By source: what programs took in submissions that kept the list (MEGA-R4).
    taken: HashSet<String>,
}

pub struct Session {
    progress: Mutex<Progress>,
    cancel: watch::Sender<bool>,
    made: Instant,
    /// One submission from this list at a time.
    pub turn: tokio::sync::Mutex<()>,
}

impl Session {
    pub(super) fn progress(&self) -> std::sync::MutexGuard<'_, Progress> {
        self.progress.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub fn done(&self) -> bool {
        self.progress().done
    }

    pub fn take(&self, ids: &[usize]) -> Vec<(usize, Option<Found>)> {
        let p = self.progress();
        ids.iter().map(|i| (*i, p.found.get(*i).cloned())).collect()
    }

    /// The link that has this source.
    pub fn by_source(&self, source: &str) -> Option<Found> {
        let p = self.progress();
        p.found.get(p.sources.iter().position(|s| s == source)?).cloned()
    }

    pub fn took<'a>(&self, sources: impl Iterator<Item = &'a str>) {
        self.progress().taken.extend(sources.map(str::to_string));
    }

    pub fn has_taken(&self, source: &str) -> bool {
        self.progress().taken.contains(source)
    }

    pub fn untouched(&self) -> bool {
        self.progress().taken.is_empty()
    }

    /// Nothing is left that could be taken.
    pub fn all_taken(&self) -> bool {
        let p = self.progress();
        p.found.iter().zip(&p.sources).all(|(f, s)| p.taken.contains(s) || crate::links::gone(f).is_some())
    }

    pub fn opened(&self, source: &str) -> Option<Found> {
        self.progress().opened.get(source).cloned()
    }

    pub fn keep_opened(&self, source: &str, f: Found) {
        self.progress().opened.insert(source.into(), f);
    }

    pub fn status(&self) -> Value {
        let p = self.progress();
        let mut packages: Vec<(Option<&str>, Vec<Value>)> = Vec::new();
        for (id, f) in p.found.iter().enumerate() {
            let link = json!({
                "id": id,
                "source": p.sources.get(id),
                "name": f.name.as_deref().map(text::safe_name),
                "folder": f.folder.iter().map(|p| text::safe_name(p)).collect::<Vec<_>>().join("\\"),
                "size": f.size,
                "state": match f.state { State::Online => "online", State::Offline => "offline", State::Unknown => "unknown" },
                "host": match &f.kind {
                    Kind::Host(id) => host_by_id(id).map(|h| Url::parse(&f.url).map_or(h.name(), |u| h.name_at(&u)).to_string()),
                    Kind::Magnet => Some("Magnet".into()),
                    Kind::Torrent(_) => Some("Torrent file".into()),
                    Kind::Metalink(_) => Some("Metalink file".into()),
                    _ => Url::parse(&f.url).ok().and_then(|u| u.host_str().map(str::to_string)),
                },
                "url": shown(&f.url),
                "detail": f.detail,
                "torbox": if f.cached { "cached" } else if f.torbox { "yes" } else { "no" },
                "ready": if f.cached { Some(true) } else if p.answered.is_empty() { None } else { magnet_hash(f).filter(|h| p.answered.contains(h)).map(|_| false) },
                // Which torrent it is: the window and an agent say with it that the list has that one already.
                "hash": magnet_hash(f),
                "mirror": f.mirror,
                "nofile": f.no_file,
                "chosen": !f.unchosen,
                "taken": p.sources.get(id).is_some_and(|s| p.taken.contains(s)),
                "retry_at": f.again_at,
                "kind": match &f.kind {
                    Kind::Direct => "file",
                    Kind::Torrent(_) => "torrent",
                    Kind::Magnet => "magnet",
                    Kind::Metalink(_) => "metalink",
                    Kind::Host(_) | Kind::TorBoxOnly => "host",
                },
                "files": f.files.iter().map(|lf| json!({ "index": lf.index, "path": lf.path, "size": lf.size })).collect::<Vec<_>>(),
            });
            let name = f.package.as_deref();
            match packages.iter_mut().find(|(n, _)| *n == name) {
                Some((_, l)) => l.push(link),
                None => packages.push((name, vec![link])),
            }
        }
        json!({
            "state": if p.done { "done" } else { "running" },
            "checked": p.checked,
            "total": p.total,
            "note": (!p.notes.is_empty()).then(|| p.notes.join(" ")),
            "packages": packages.into_iter().map(|(n, l)| json!({ "name": n.map(text::safe_name), "links": l })).collect::<Vec<_>>(),
        })
    }
}

/// Every resolve of the last half hour, by id.
#[derive(Default)]
pub struct Sessions {
    all: Mutex<HashMap<String, Arc<Session>>>,
}

impl Sessions {
    fn all(&self) -> std::sync::MutexGuard<'_, HashMap<String, Arc<Session>>> {
        self.all.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub fn get(&self, id: &str) -> Option<Arc<Session>> {
        let mut all = self.all();
        let s = all.get(id)?;
        if s.made.elapsed() >= KEPT {
            all.remove(id);
            return None;
        }
        Some(Arc::clone(s))
    }

    pub fn cancel(&self, id: &str) -> bool {
        self.all().remove(id).map(|s| s.cancel.send(true)).is_some()
    }

    /// Starts a resolve; `keep` ids are never evicted while waiting, and `cached` answers which of these magnet hashes TorBox has, if it was asked.
    pub fn start<S, F, R>(&self, web: Arc<dyn Web>, public: Arc<dyn Web>, request: Request, keep: &HashSet<String>, torbox: S, cached: F) -> Result<String, String>
    where
        S: Future<Output = TorBoxScope> + Send + 'static,
        F: FnOnce(Vec<String>) -> R + Send + 'static,
        R: Future<Output = Option<HashSet<String>>> + Send + 'static,
    {
        let id = {
            let mut all = self.all();
            all.retain(|_, s| s.made.elapsed() < KEPT);
            if all.len() >= MAX_SESSIONS {
                let oldest = all.iter().filter(|(id, s)| !keep.contains(*id) && s.done()).min_by_key(|(_, s)| s.made).map(|(id, _)| id.clone());
                oldest.and_then(|id| all.remove(&id));
            }
            if all.len() >= MAX_SESSIONS {
                return Err("Too many link checks are open".into());
            }
            let id = hex::encode(rand::random::<[u8; 8]>());
            let (cancel, cancelled) = watch::channel(false);
            let session = Arc::new(Session { progress: Mutex::default(), cancel, made: Instant::now(), turn: Default::default() });
            all.insert(id.clone(), Arc::clone(&session));
            tokio::spawn(async move {
                let given = Given::of(&request);
                run(&session, web, public, request, torbox.await, cancelled).await;
                {
                    let mut p = session.progress();
                    p.sources = given.sources(&p.found);
                }
                let hashes: Vec<String> = session.progress().found.iter().filter(|f| f.torbox).filter_map(magnet_hash).collect();
                if !hashes.is_empty() {
                    if let Some(have) = cached(hashes.clone()).await {
                        let mut p = session.progress();
                        for f in p.found.iter_mut() {
                            f.cached = magnet_hash(f).is_some_and(|h| have.contains(&h));
                        }
                        p.answered = hashes.into_iter().collect();
                    }
                }
                session.progress().done = true;
            });
            id
        };
        Ok(id)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::web::{Req, Resp};

    struct EmptyWeb;

    #[async_trait::async_trait]
    impl Web for EmptyWeb {
        async fn send(&self, _req: Req) -> Result<Resp, String> {
            Err("offline".into())
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { String::new() }
    }

    #[tokio::test]
    async fn a_waiting_request_survives_newer_finished_lists() {
        let sessions = Sessions::default();
        let web: Arc<dyn Web> = Arc::new(EmptyWeb);
        let kept = sessions.start(Arc::clone(&web), Arc::clone(&web), Request::default(), &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
        while !sessions.get(&kept).unwrap().done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        let keep = HashSet::from([kept.clone()]);
        for _ in 0..MAX_SESSIONS {
            let id = sessions.start(Arc::clone(&web), Arc::clone(&web), Request::default(), &keep, async { TorBoxScope::default() }, |_| async { None }).unwrap();
            while !sessions.get(&id).unwrap().done() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        }
        assert!(sessions.get(&kept).is_some());
    }

    #[tokio::test]
    async fn an_account_that_does_not_answer_says_nothing_of_a_torrent() {
        let sessions = Sessions::default();
        let web: Arc<dyn Web> = Arc::new(EmptyWeb);
        let (one, two) = ("0123456789abcdef0123456789abcdef01234567", "89abcdef0123456789abcdef0123456789abcdef");
        for (answer, ready) in [(None, [Value::Null, Value::Null]), (Some(HashSet::from([two.to_string()])), [json!(false), json!(true)])] {
            let request = Request { text: format!("magnet:?xt=urn:btih:{one}\nmagnet:?xt=urn:btih:{two}"), ..Default::default() };
            let scope = TorBoxScope { torrents: true, ..Default::default() };
            let id = sessions.start(Arc::clone(&web), Arc::clone(&web), request, &HashSet::new(), async move { scope }, move |_| async move { answer }).unwrap();
            let s = sessions.get(&id).unwrap();
            while !s.done() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
            let told = |name: &str| s.status()["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).map(|l| l[name].clone()).collect::<Vec<Value>>();
            assert_eq!(told("ready"), ready);
            assert_eq!(told("hash"), [json!(one), json!(two)]);
        }
    }

    #[tokio::test(start_paused = true)]
    async fn an_expired_session_is_gone_without_opening_another_list() {
        let sessions = Sessions::default();
        let web: Arc<dyn Web> = Arc::new(EmptyWeb);
        let id = sessions.start(Arc::clone(&web), Arc::clone(&web), Request::default(), &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
        let session = sessions.get(&id).unwrap();
        while !session.done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        let guard = session.turn.lock().await;
        tokio::time::advance(KEPT).await;
        drop(guard);
        let _turn = session.turn.lock().await;
        assert!(sessions.get(&id).is_none());
    }
}
