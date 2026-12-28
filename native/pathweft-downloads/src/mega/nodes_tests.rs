//! MEGA-R5 to MEGA-R7: one folder that changes while it is used.

use super::MegaError;
use super::folder;
use super::link::FolderLink;
use super::nodes::{self, Lists};
use super::tests::{Mega, a_folder, asked, file_node, folder_node, says, sealed_name, AES_KEY, then};
use serde_json::{Value, json};
use std::sync::Arc;
use std::time::Duration;

const MINUTES: Duration = Duration::from_secs(300);

fn list_of(nodes: &[Value]) -> Value {
    json!({ "f": nodes, "sn": "one00000000" })
}

fn first() -> Vec<Value> {
    vec![folder_node("top00000", "gone0000", "Shared"), folder_node("sub00000", "top00000", "Sub"), file_node("file0001", "top00000", "one.txt"), file_node("file0002", "sub00000", "two.txt"), file_node("file0003", "sub00000", "three.txt")]
}

/// Renames one file, adds one and deletes the third.
fn changes() -> String {
    json!({ "a": [
        { "a": "u", "n": "file0001", "at": sealed_name("first.txt", &AES_KEY) },
        { "a": "t", "t": { "f": [file_node("file0004", "sub00000", "four.txt")] } },
        { "a": "d", "n": "file0003" },
    ], "sn": "two00000000" }).to_string()
}

fn nothing_new() -> String {
    json!({ "a": [], "sn": "two00000000" }).to_string()
}

fn changing() -> Mega {
    then(then(says(list_of(&first())), changes()), nothing_new())
}

async fn look(lists: &Arc<Lists>, web: &Mega, link: &FolderLink, keep: Duration) -> Result<folder::Listing, MegaError> {
    folder::list(web, std::slice::from_ref(link), Some((lists, keep))).await.map(|(_, l)| l)
}

fn names(l: &folder::Listing) -> Vec<&str> {
    l.files.iter().map(|f| f.name.as_str()).collect()
}

#[tokio::test]
async fn the_list_is_the_folder_as_it_is_now() {
    let web = changing();
    let lists = Arc::default();
    // The linked file is the one that was deleted: all is shown instead, and says so.
    let listing = look(&lists, &web, &a_folder(Some("file0003")), MINUTES).await.unwrap();
    assert_eq!(names(&listing), ["first.txt", "two.txt", "four.txt"]);
    assert!(listing.newest && listing.instead.as_deref().is_some_and(|why| why.contains("no longer")));
    let sent = asked(&web);
    assert!(sent[1].0.contains("/sc?") && sent[1].0.ends_with("&n=FFFFffff&sn=one00000000") && sent[1].1.is_null() && sent[2].0.ends_with("&sn=two00000000"), "{sent:?}");
    // From memory, with the changes.
    let listing = look(&lists, &Mega::default(), &a_folder(None), MINUTES).await.unwrap();
    assert_eq!((names(&listing), &listing.instead), (vec!["first.txt", "two.txt", "four.txt"], &None));
    // "Look again", or a setting of 0 minutes, asks.
    let web = says(json!({ "f": first() }));
    assert_eq!(look(&lists, &web, &a_folder(None), Duration::ZERO).await.unwrap().files.len(), 3);
    assert_eq!(asked(&web).len(), 1);
}

#[tokio::test]
async fn unread_changes_are_said_and_not_kept() {
    for wrong in ["-3", "no json"] {
        let lists = Arc::default();
        let web = then(says(list_of(&first())), wrong.into());
        let listing = look(&lists, &web, &a_folder(None), MINUTES).await.unwrap();
        assert_eq!((listing.files.len(), listing.newest), (3, false));
        let web = changing();
        assert!(look(&lists, &web, &a_folder(None), MINUTES).await.unwrap().newest);
        assert_eq!(asked(&web).len(), 3);
    }
}

#[tokio::test]
async fn links_into_one_folder_ask_once() {
    let (web, lists) = (says(json!({ "f": first() })), Arc::default());
    let (one, two) = (a_folder(Some("file0001")), a_folder(Some("sub00000")));
    let (one, two) = tokio::join!(look(&lists, &web, &one, Duration::ZERO), look(&lists, &web, &two, Duration::ZERO));
    assert_eq!((names(&one.unwrap()), names(&two.unwrap())), (vec!["one.txt"], vec!["two.txt", "three.txt"]));
}

#[tokio::test]
async fn an_empty_place_gives_the_whole_folder() {
    let mut nodes = first();
    nodes.push(folder_node("bare0000", "top00000", "Bare"));
    let listing = look(&Arc::default(), &says(json!({ "f": nodes })), &a_folder(Some("bare0000")), MINUTES).await.unwrap();
    assert_eq!((listing.files.len(), listing.name.as_deref()), (3, Some("Shared")));
    assert!(listing.instead.is_some_and(|why| why.contains("empty")));
}

/// A folder that is moved keeps what is in it, a deleted one takes it along.
#[tokio::test]
async fn folders_move_and_go_with_their_files() {
    let moved = json!({ "a": [{ "a": "d", "n": "sub00000", "m": 1 }, { "a": "t", "t": { "f": [folder_node("sub00000", "new00000", "Moved"), folder_node("new00000", "top00000", "New")] } }], "sn": "two00000000" });
    let web = then(then(says(list_of(&first())), moved.to_string()), nothing_new());
    let listing = look(&Arc::default(), &web, &a_folder(None), MINUTES).await.unwrap();
    let places: Vec<String> = listing.files.iter().map(|f| format!("{}/{}", f.path.join("/"), f.name)).collect();
    assert_eq!(places, ["/one.txt", "New/Moved/two.txt", "New/Moved/three.txt"]);
    for gone in [json!({ "a": "d", "n": "sub00000" }), json!({ "a": "d", "n": "sub00000", "m": 1 })] {
        let web = then(then(says(list_of(&first())), json!({ "a": [gone], "sn": "two00000000" }).to_string()), nothing_new());
        assert_eq!(names(&look(&Arc::default(), &web, &a_folder(None), MINUTES).await.unwrap()), ["one.txt"]);
    }
}

#[tokio::test]
async fn a_folder_without_changes_is_asked_once_more_and_no_further() {
    // 0, as the original reads it: there is nothing.
    let web = then(says(list_of(&first())), "0".into());
    assert!(nodes::ask(&web, "FFFFffff").await.unwrap().newest);
    assert_eq!(asked(&web).len(), 2);
}

#[tokio::test]
async fn four_children_in_one_fresh_or_zero_minute_look_ask_once() {
    let body = json!({ "f": first() });
    let web = then(says(body.clone()), body.to_string());
    let lists = Arc::default();
    let scope = Arc::new(nodes::Scope::default());
    let (f1, f2, f3) = (a_folder(Some("file0001")), a_folder(Some("file0002")), a_folder(Some("file0003")));
    // Three concurrent children plus a fourth after they finish share one snapshot within one resolve.
    let (a, b, c) = tokio::join!(
        nodes::in_resolve(Arc::clone(&scope), look(&lists, &web, &f1, Duration::ZERO)),
        nodes::in_resolve(Arc::clone(&scope), look(&lists, &web, &f2, Duration::ZERO)),
        nodes::in_resolve(Arc::clone(&scope), look(&lists, &web, &f3, Duration::ZERO)),
    );
    let d = nodes::in_resolve(Arc::clone(&scope), look(&lists, &web, &a_folder(Some("sub00000")), Duration::ZERO)).await;
    assert_eq!((names(&a.unwrap()), names(&b.unwrap()), names(&c.unwrap()), names(&d.unwrap())), (vec!["one.txt"], vec!["two.txt"], vec!["three.txt"], vec!["two.txt", "three.txt"]));
    assert_eq!(asked(&web).len(), 1);
    // A separate fresh look starts a new scope and asks the site again.
    let fresh = nodes::in_resolve(Arc::new(nodes::Scope::default()), look(&lists, &web, &a_folder(Some("file0001")), Duration::ZERO)).await.unwrap();
    assert_eq!(names(&fresh), ["one.txt"]);
    assert_eq!(asked(&web).len(), 2);
}
