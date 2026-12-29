//! What a shared folder has now: MEGA's list, which may be an older one, with what changed since (MEGA-R5), kept for a while (MEGA-R7).
//! After JDownloader's MegaNzFolder plugin (https://svn.jdownloader.org/projects/jd).

use super::MegaError;
use super::api::{self, Http};
use serde_json::{Value, json};
use std::collections::HashMap;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

/// A folder's list has every file in one answer.
const LARGEST: usize = 256 * 1024 * 1024;
/// All kept lists together.
const KEPT: usize = 64 * 1024 * 1024;
/// So many answers with changes are read after one list.
const MOST: usize = 200;

pub struct Nodes {
    pub list: Vec<Value>,
    /// False: what changed since the list was made could not be read.
    pub newest: bool,
}

pub async fn ask(http: &dyn Http, folder: &str) -> Result<Nodes, MegaError> {
    let mut answer = api::ask(http, Some(folder), json!({ "a": "f", "c": 1, "r": 1, "ca": 1 }), LARGEST).await?;
    let place = if answer.body["f"].is_array() { "/f" } else { "/a/0/t/f" };
    let list = match answer.body.pointer_mut(place).map(Value::take) {
        Some(Value::Array(list)) => list,
        _ => return Err(answer.lacks("Mega sent no list of files")),
    };
    let mut tree = Tree::new(list);
    let mut from = next(&answer.body);
    let mut rounds = 0;
    let newest = loop {
        let Some(at) = from.take() else { break true };
        if rounds == MOST {
            break false;
        }
        rounds += 1;
        match api::changes(http, folder, &at, LARGEST).await {
            Ok(Some(mut body)) => {
                let Value::Array(changes) = body["a"].take() else { break true };
                if changes.is_empty() {
                    break true;
                }
                tree.apply(&changes);
                from = next(&body).filter(|n| *n != at);
            }
            Ok(None) => break true,
            Err(e) => {
                tracing::warn!("Mega: the changes of a folder could not be read: {e}");
                break false;
            }
        }
    };
    Ok(Nodes { list: tree.end(), newest })
}

/// Where the next changes begin.
fn next(body: &Value) -> Option<String> {
    body["sn"].as_str().filter(|n| !n.is_empty()).map(str::to_string)
}

fn id(node: &Value) -> &str {
    node["h"].as_str().unwrap_or_default()
}

fn parent(node: &Value) -> &str {
    node["p"].as_str().unwrap_or_default()
}

/// The nodes in MEGA's order while changes are applied to them. One that is taken away leaves Null.
struct Tree {
    list: Vec<Value>,
    at: HashMap<String, usize>,
    /// Everything that ever lay in a folder; whether it still does is looked up.
    within: HashMap<String, Vec<String>>,
    /// Taken from its place, and perhaps put in another one by a later change.
    moved: Vec<String>,
}

impl Tree {
    fn new(list: Vec<Value>) -> Self {
        let mut tree = Self { list: Vec::with_capacity(list.len()), at: HashMap::new(), within: HashMap::new(), moved: Vec::new() };
        list.into_iter().for_each(|node| tree.put(node));
        tree
    }

    fn put(&mut self, node: Value) {
        self.within.entry(parent(&node).into()).or_default().push(id(&node).into());
        match self.at.get(id(&node)) {
            Some(at) => self.list[*at] = node,
            None => {
                self.at.insert(id(&node).into(), self.list.len());
                self.list.push(node);
            }
        }
    }

    fn apply(&mut self, changes: &[Value]) {
        for change in changes {
            let node = change["n"].as_str().unwrap_or_default();
            match change["a"].as_str() {
                Some("t") => change["t"]["f"].as_array().into_iter().flatten().for_each(|n| self.put(n.clone())),
                Some("u") => if let (Some(at), Some(name)) = (self.at.get(node), change["at"].as_str()) {
                    self.list[*at]["a"] = json!(name);
                },
                // What lies in a moved folder may not be told again.
                Some("d") if api::number(&change["m"]) == Some(1) => if self.take(node) {
                    self.moved.push(node.into());
                },
                Some("d") => self.delete(node),
                _ => {}
            }
        }
    }

    fn take(&mut self, node: &str) -> bool {
        self.at.remove(node).map(|at| self.list[at] = Value::Null).is_some()
    }

    /// With all that lies in it.
    fn delete(&mut self, node: &str) {
        self.take(node);
        let mut left = self.within.remove(node).unwrap_or_default().into_iter().map(|n| (node.to_string(), n)).collect::<Vec<_>>();
        while let Some((folder, node)) = left.pop() {
            if self.at.get(&node).is_some_and(|at| parent(&self.list[*at]) == folder) {
                self.take(&node);
                left.extend(self.within.remove(&node).unwrap_or_default().into_iter().map(|n| (node.clone(), n)));
            }
        }
    }

    fn end(mut self) -> Vec<Value> {
        for node in std::mem::take(&mut self.moved) {
            if !self.at.contains_key(&node) {
                self.delete(&node);
            }
        }
        self.list.retain(|n| !n.is_null());
        self.list
    }
}

struct Kept {
    folder: String,
    at: Instant,
    /// As text, which takes less room than the nodes.
    nodes: Vec<u8>,
}

struct Seen {
    nodes: Vec<u8>,
    newest: bool,
}

/// One resolve's folder snapshots, shared by every link in that resolve regardless of `keep`.
#[derive(Default)]
pub struct Scope {
    seen: Mutex<HashMap<String, Seen>>,
}

impl Scope {
    fn get(&self, folder: &str) -> Option<Nodes> {
        let s = lock(&self.seen);
        let seen = s.get(folder)?;
        Some(Nodes { list: serde_json::from_slice(&seen.nodes).ok()?, newest: seen.newest })
    }

    fn put(&self, folder: &str, nodes: &Nodes) {
        if let Ok(bytes) = serde_json::to_vec(&nodes.list) {
            lock(&self.seen).insert(folder.into(), Seen { nodes: bytes, newest: nodes.newest });
        }
    }
}

tokio::task_local! {
    static SCOPE: Arc<Scope>;
}

pub async fn in_resolve<F: std::future::Future>(scope: Arc<Scope>, f: F) -> F::Output {
    SCOPE.scope(scope, f).await
}

/// The finished lists of the last minutes, in memory only.
#[derive(Default)]
pub struct Lists {
    kept: Mutex<Vec<Kept>>,
    /// One question at a time for a folder.
    asking: Mutex<HashMap<String, Arc<tokio::sync::Mutex<()>>>>,
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Lists {
    /// `keep`: how old a list may be; those who ask for a folder at the same time share one answer also with zero.
    pub async fn nodes(self: &Arc<Self>, http: &dyn Http, folder: &str, keep: Duration) -> Result<Nodes, MegaError> {
        let scope = SCOPE.try_with(Arc::clone).ok();
        if let Some(nodes) = scope.as_ref().and_then(|s| s.get(folder)) {
            return Ok(nodes);
        }
        let arrived = Instant::now();
        let turn = Arc::clone(lock(&self.asking).entry(folder.into()).or_default());
        let answer = {
            let _mine = turn.lock().await;
            if let Some(nodes) = scope.as_ref().and_then(|s| s.get(folder)) {
                Ok(nodes)
            } else if let Some(list) = lock(&self.kept).iter().find(|k| k.folder == folder && (k.at >= arrived || k.at.elapsed() < keep)).and_then(|k| serde_json::from_slice(&k.nodes).ok()) {
                let nodes = Nodes { list, newest: true };
                if let Some(s) = &scope {
                    s.put(folder, &nodes);
                }
                Ok(nodes)
            } else {
                let answer = ask(http, folder).await;
                // The map has one and this look another; more are waiting for it.
                let shared = Arc::strong_count(&turn) > 2;
                if let Ok(nodes) = &answer {
                    if let Some(s) = &scope {
                        s.put(folder, nodes);
                    }
                    lock(&self.kept).retain(|k| k.folder != folder);
                    if nodes.newest && (shared || !keep.is_zero()) {
                        self.keep(folder, &nodes.list, keep.max(Duration::from_secs(5)));
                    }
                }
                answer
            }
        };
        let mut asking = lock(&self.asking);
        if Arc::strong_count(&turn) <= 2 {
            asking.remove(folder);
        }
        answer
    }

    fn keep(self: &Arc<Self>, folder: &str, list: &[Value], time: Duration) {
        let Ok(nodes) = serde_json::to_vec(list) else { return };
        if nodes.len() > KEPT {
            return;
        }
        let at = Instant::now();
        let mut kept = lock(&self.kept);
        kept.push(Kept { folder: folder.into(), at, nodes });
        while kept.iter().map(|k| k.nodes.len()).sum::<usize>() > KEPT {
            kept.remove(0);
        }
        // Its memory is given back when the time is over, also when nobody asks again.
        let (lists, folder) = (Arc::downgrade(self), folder.to_string());
        tokio::spawn(async move {
            tokio::time::sleep(time).await;
            if let Some(lists) = lists.upgrade() {
                lock(&lists.kept).retain(|k| k.folder != folder || k.at != at);
            }
        });
    }
}
