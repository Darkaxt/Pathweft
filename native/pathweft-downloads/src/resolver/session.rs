//! What a link check has found so far, and the checks that are kept (DL-13).

use super::web::Web;
use super::{Found, Kind, MAX_LINKS, Request, State, TorBoxScope, host_by_id, magnet_hash, now, run, text};
use crate::mega::link::shown;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};
use tokio::sync::watch;
use url::Url;

const KEPT: Duration = Duration::from_secs(1800);
/// One that waits for a site is kept as long as that takes, up to a day.
const WAITS: Duration = Duration::from_secs(86_400);
/// The wait goes by the clock, also when the PC slept meanwhile.
const STEP: Duration = Duration::from_secs(if cfg!(test) { 1 } else { 60 });
const MAX_SESSIONS: usize = 40;

#[derive(Default)]
pub(super) struct Progress {
    pub(super) done: bool,
    pub(super) checked: usize,
    pub(super) total: usize,
    pub(super) found: Vec<Found>,
    pub(super) notes: Vec<String>,
}

pub struct Session {
    progress: Mutex<Progress>,
    cancel: watch::Sender<bool>,
    made: Instant,
}

impl Session {
    fn new() -> (Self, watch::Receiver<bool>) {
        let (cancel, cancelled) = watch::channel(false);
        (Self { progress: Mutex::default(), cancel, made: Instant::now() }, cancelled)
    }

    /// The next link whose list can only be read later, and when.
    fn waiting(&self) -> Option<(u64, usize)> {
        self.progress().found.iter().enumerate().filter(|(_, f)| f.no_file).filter_map(|(i, f)| Some((f.again_at?, i))).min()
    }

    /// Nobody waits for the rest of this list any more.
    pub fn settled(&self) {
        let _ = self.cancel.send(true);
    }

    #[cfg(test)]
    pub fn due(&self) {
        self.progress().found.iter_mut().filter(|f| f.again_at.is_some()).for_each(|f| f.again_at = Some(0));
    }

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

    pub fn status(&self) -> Value {
        let p = self.progress();
        let mut packages: Vec<(Option<&str>, Vec<Value>)> = Vec::new();
        for (id, f) in p.found.iter().enumerate() {
            let link = json!({
                "id": id,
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
                "mirror": f.mirror,
                "nofile": f.no_file,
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

/// Asks again for each link whose list its site would only give later, when that time has come, and for nothing else. What it leads to takes its
/// place; the numbers of the other links stay as they are.
async fn look_again(session: &Session, web: Arc<dyn Web>, public: Arc<dyn Web>, request: Request, torbox: TorBoxScope, mut cancelled: watch::Receiver<bool>) {
    while session.made.elapsed() < WAITS {
        let Some((at, number)) = session.waiting() else { return };
        let left = Duration::from_secs(at.saturating_sub(now()));
        if !left.is_zero() {
            tokio::select! {
                _ = cancelled.changed() => return,
                _ = tokio::time::sleep(left.min(STEP)) => {}
            }
            continue;
        }
        let row = session.progress().found[number].clone();
        let (one, _) = Session::new();
        let request = Request { text: row.url.clone(), package: row.package.clone(), ..request.clone() };
        run(&one, Arc::clone(&web), Arc::clone(&public), request, torbox.clone(), cancelled.clone()).await;
        if *cancelled.borrow() {
            return;
        }
        let (mut found, notes) = {
            let mut p = one.progress();
            (std::mem::take(&mut p.found), std::mem::take(&mut p.notes))
        };
        for f in &mut found {
            f.folder = row.folder.iter().cloned().chain(std::mem::take(&mut f.folder)).collect();
            // Never at once.
            f.again_at = f.again_at.map(|at| at.max(now() + 60));
        }
        let mut found = found.into_iter();
        let mut p = session.progress();
        p.found[number] = found.next().unwrap_or(Found { again_at: None, ..row });
        let room = MAX_LINKS.saturating_sub(p.found.len());
        p.found.extend(found.by_ref().take(room));
        p.notes.extend(notes);
        let more = found.count();
        if more > 0 {
            p.notes.push(format!("Only the first {MAX_LINKS} links are listed ({more} more)."));
        }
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
        self.all().get(id).cloned()
    }

    pub fn cancel(&self, id: &str) -> bool {
        self.all().remove(id).map(|s| s.cancel.send(true)).is_some()
    }

    /// Starts a resolve; `cached` answers which of these magnet hashes TorBox has.
    pub fn start<S, F, R>(&self, web: Arc<dyn Web>, public: Arc<dyn Web>, request: Request, torbox: S, cached: F) -> Result<String, String>
    where
        S: Future<Output = TorBoxScope> + Send + 'static,
        F: FnOnce(Vec<String>) -> R + Send + 'static,
        R: Future<Output = HashSet<String>> + Send + 'static,
    {
        let id = {
            let mut all = self.all();
            all.retain(|_, s| s.made.elapsed() < if s.waiting().is_some() { WAITS } else { KEPT });
            if all.len() >= MAX_SESSIONS {
                let oldest = all.iter().filter(|(_, s)| s.done()).min_by_key(|(_, s)| s.made).map(|(id, _)| id.clone());
                if let Some(s) = oldest.and_then(|id| all.remove(&id)) {
                    s.settled();
                }
            }
            if all.len() >= MAX_SESSIONS {
                return Err("Too many link checks are open".into());
            }
            let id = hex::encode(rand::random::<[u8; 8]>());
            let (session, cancelled) = Session::new();
            let session = Arc::new(session);
            all.insert(id.clone(), Arc::clone(&session));
            tokio::spawn(async move {
                let torbox = torbox.await;
                let later = Request { files: Vec::new(), ..request.clone() };
                run(&session, Arc::clone(&web), Arc::clone(&public), request, torbox.clone(), cancelled.clone()).await;
                let hashes: Vec<String> = session.progress().found.iter().filter(|f| f.torbox).filter_map(magnet_hash).collect();
                if !hashes.is_empty() {
                    let have = cached(hashes).await;
                    for f in session.progress().found.iter_mut() {
                        f.cached = magnet_hash(f).is_some_and(|h| have.contains(&h));
                    }
                }
                session.progress().done = true;
                look_again(&session, web, public, later, torbox, cancelled).await;
            });
            id
        };
        Ok(id)
    }
}
