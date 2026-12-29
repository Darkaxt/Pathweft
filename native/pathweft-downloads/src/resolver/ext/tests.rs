//! Unit tests for the JavaScript file-host extension runtime, loader, updater, waits and CAPTCHAs.

use super::engine::{
    CallKind, Limits, parse_forms_json, parse_size, parse_url_json, run_call, unescape_html,
};
use super::update::{is_valid_rel_path, update_hosts};
use super::{ExtHost, HostKind, HostOrigin, HostRegistry};
use crate::resolver::hosts::{CaptchaSpec, DirectHooks, Host, Refusal};
use crate::resolver::tests::Pages;
use crate::resolver::web::{Body, Req, Resp, USER_AGENT, Web};
use async_trait::async_trait;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, VecDeque};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tokio::sync::{oneshot, watch};
use url::Url;

fn temp_dir(tag: &str) -> PathBuf {
    let dir = std::env::temp_dir().join(format!("pathweft-ext-{tag}-{}", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::create_dir_all(&dir).unwrap();
    dir
}

#[tokio::test]
async fn only_sizes_from_rounded_script_labels_are_marked() {
    let source = r#"host({ async list(url) { return {files: [
        {page: url.href, size: pw.size('1.00 MB')},
        {page: url.href, size: 1048576},
        {page: url.href, size: pw.size('1,024 bytes')}
    ]}; } });"#;
    let web = Pages::new([]);
    let url = Url::parse("https://a.example/file").unwrap();
    let result = run_call("t", "T", source, Arc::default(), CallKind::List, &web, &url, None, None, Limits::default()).await.unwrap();
    let list = super::engine::parse_listing(result).unwrap();
    assert_eq!(
        list.files.iter().map(|f| f.size_precision).collect::<Vec<_>>(),
        [Some(crate::resolver::text::SizePrecision { power: 2, decimals: 2 }), None, None]
    );
}

#[test]
fn a_small_attachment_is_not_decoded_and_mislabeled_html_stays_a_page() {
    let mut resp = Resp {
        status: 200,
        headers: vec![("content-type".into(), "application/octet-stream".into())],
        body: b"<!doctype html><form></form>".to_vec(),
        ..Resp::default()
    };
    let page = |resp: &Resp| serde_json::from_str::<Value>(&super::engine::page_json(resp)).unwrap();
    let html = page(&resp);
    assert_eq!(html["file"], false);
    assert_eq!(html["text"], "<!doctype html><form></form>");
    resp.headers.push(("content-disposition".into(), "Attachment; filename=sample.html".into()));
    let attachment = page(&resp);
    assert_eq!(attachment["file"], true);
    assert_eq!(attachment["text"], "");
    let binary = page(&Resp {
        status: 200,
        headers: vec![("content-type".into(), "application/octet-stream".into())],
        body: b"\x00\x01\x02binary".to_vec(),
        ..Resp::default()
    });
    assert_eq!(binary["file"], true);
    assert_eq!(binary["text"], "");
}

#[test]
fn contract_helpers_match_reference() {
    assert_eq!(unescape_html("a&amp;b &lt;c&gt; &nbsp;&middot;&#65;&#x42;"), "a&b <c> \u{00a0}\u{00b7}AB");
    assert_eq!(parse_size("1.5 GB"), Some(1_610_612_736));
    assert_eq!(parse_size("1,024 bytes"), Some(1024));
    assert_eq!(parse_size("nope"), None);

    let u = parse_url_json("/a/b?x=1&y=two#top", Some("https://example.com/root")).unwrap();
    assert_eq!(u["href"], "https://example.com/a/b?x=1&y=two#top");
    assert_eq!(u["host"], "example.com");
    assert_eq!(u["parts"], json!(["a", "b"]));
    assert_eq!(u["query"]["y"], "two");
    assert_eq!(u["hash"], "top");
    assert!(parse_url_json("not a url", None).is_none());

    let html = r#"<form id="f1" method="post" action="/go?a=1&amp;b=2">
        <input type="hidden" name="k" value="v&amp;1">
        <input type="text" name="skip" value="x" disabled>
        <input type="checkbox" name="cb" value="1">
        <button type="submit" name="ok" value="Go">Go</button>
    </form>"#;
    let forms = parse_forms_json(html);
    let f = &forms[0];
    assert_eq!(f["method"], "POST");
    assert_eq!(f["action"], "/go?a=1&b=2");
    assert_eq!(f["id"], "f1");
    assert_eq!(f["fields"], json!([["k", "v&1"], ["ok", "Go"]]));
}

#[tokio::test]
async fn script_limits_stop_loops_memory_and_requests() {
    let web = Pages::new([("https://a.example/1", 200, "ok")]);
    let libs = Arc::new(HashMap::new());
    let url = Url::parse("https://a.example/1").unwrap();

    // Endless loop
    let loop_src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list() { while (true) {} } });"#;
    let limits = Limits { compute: Duration::from_millis(150), ..Limits::default() };
    let err = run_call("t", "T", loop_src, Arc::clone(&libs), CallKind::List, &web, &url, None, None, limits)
        .await
        .unwrap_err();
    assert!(err.to_string().contains("computed for too long"), "got: {err}");

    // Too much memory
    let mem_src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list() { const a = []; while (true) a.push("x".repeat(1024 * 64)); } });"#;
    let limits = Limits { memory: 2 * 1024 * 1024, compute: Duration::from_secs(2), ..Limits::default() };
    let err = run_call("t", "T", mem_src, Arc::clone(&libs), CallKind::List, &web, &url, None, None, limits)
        .await
        .unwrap_err();
    assert!(matches!(err, Refusal::Other(_)));

    // Too many requests
    let req_src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list(u) { for (let i = 0; i < 65; i++) await pw.get(u.href); return { files: [] }; } });"#;
    let err = run_call("t", "T", req_src, libs, CallKind::List, &web, &url, None, None, Limits::default())
        .await
        .unwrap_err();
    assert!(err.to_string().contains("more than 60 requests"), "got: {err}");
}

/// HOST-16: a form answered with the file itself.
#[tokio::test]
async fn a_file_is_no_page_for_a_script() {
    struct Answers(&'static str, Vec<u8>);
    #[async_trait]
    impl Web for Answers {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            Ok(Resp { status: 200, url: req.url, headers: vec![("content-type".into(), self.0.into())], body: self.1.clone(), cut: true })
        }
        fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
        fn set_cookie(&self, _: &str, _: &str, _: &str) {}
        fn cookie_header(&self, _: &str) -> Option<String> { None }
        fn user_agent(&self, _: &str) -> String { USER_AGENT.into() }
    }
    let src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list(u) { const r = await pw.post(u.href, { op: "download2" }); return { package: `${r.file} ${r.text.length}`, files: [] }; } });"#;
    let url = &Url::parse("https://a.example/1").unwrap();
    let ask = |kind, body| async move { let web = Answers(kind, body); run_call("t", "T", src, Arc::default(), CallKind::List, &web, url, None, None, Limits::default()).await };
    // Mixed bytes, as in a packed file, and no NUL where the kind is read from.
    let mut seed = 0x9E37_79B9_7F4A_7C15u64;
    let mut rar: Vec<u8> = std::iter::repeat_with(|| { seed ^= seed << 13; seed ^= seed >> 7; seed ^= seed << 17; (seed >> 32) as u8 }).take(crate::resolver::web::MAX_PAGE).collect();
    rar[..512].fill(0xF1);
    // What the scripts were given before: as text it is more than they may hold.
    let err = ask("text/html", rar.clone()).await.unwrap_err();
    assert_eq!(err.to_string(), "The site's answer was too large to read");
    assert_eq!(ask("application/octet-stream", rar.clone()).await.unwrap()["package"], "true 0");
    // Called a page, but its first bytes say what it is.
    rar[..8].copy_from_slice(b"Rar!\x1a\x07\x01\x00");
    assert_eq!(ask("text/html", rar).await.unwrap()["package"], "true 0");
    assert_eq!(ask("text/html; charset=utf-8", b"<html>a page</html>".to_vec()).await.unwrap()["package"], "false 19");
}

#[test]
fn registry_replaces_builtin_respects_versions_and_skips_damaged() {
    let dir = temp_dir("registry");
    let hosts_dir = dir.join("hosts");
    let update_dir = dir.join("hosts-update");
    std::fs::create_dir_all(&hosts_dir).unwrap();
    std::fs::create_dir_all(&update_dir).unwrap();

    std::fs::write(update_dir.join("index.json"), r#"{"revision":1000000,"files":[]}"#).unwrap();
    // Update provides v2 of pixeldrain (replaces Rust built-in) and v3 of custom.
    std::fs::write(
        update_dir.join("pixeldrain.js"),
        r#"host({ id: "pixeldrain", name: "Pixeldrain JS", version: 2, domains: ["pixeldrain.com"], async list() { return { files: [] }; } });"#,
    ).unwrap();
    std::fs::write(
        update_dir.join("custom.js"),
        r#"host({ id: "custom", name: "Custom Update", version: 3, domains: ["custom.example"], async list() { return { files: [] }; } });"#,
    ).unwrap();

    // User folder provides v2 of custom (older than update v3 -> update stays), v1 of broken (syntax error -> skipped).
    std::fs::write(
        hosts_dir.join("custom.js"),
        r#"host({ id: "custom", name: "Custom Older", version: 2, domains: ["custom.example"], async list() { return { files: [] }; } });"#,
    ).unwrap();
    std::fs::write(hosts_dir.join("broken.js"), "this is not valid js (((").unwrap();

    let reg = HostRegistry::new(Some(dir.clone()));
    let info = reg.list_info();

    let pd = info.iter().find(|h| h.id == "pixeldrain").unwrap();
    assert_eq!(pd.kind, HostKind::Script);
    assert_eq!(pd.origin, HostOrigin::Update);
    assert_eq!(pd.version, 2);

    let custom = info.iter().find(|h| h.id == "custom").unwrap();
    assert_eq!(custom.origin, HostOrigin::Update);
    assert_eq!(custom.version, 3);

    let broken = info.iter().find(|h| h.id == "broken").unwrap();
    assert!(broken.problem.is_some());
    assert!(reg.host_by_id("broken").is_none());

    let _ = std::fs::remove_dir_all(&dir);
}

/// HOST-08: a table of sites names each by itself, and a host file of its own for one of them is asked first.
#[test]
fn a_family_names_its_sites_and_comes_last() {
    let dir = temp_dir("family");
    let hosts_dir = dir.join("hosts");
    std::fs::create_dir_all(&hosts_dir).unwrap();
    std::fs::write(
        hosts_dir.join("a-family.js"),
        r#"host(use("family").family({ id: "a-family", name: "Family sites", version: 1, sites: [["one.example alias.example", { old: "gone.example" }], ["two.example"]],
            create: o => ({ takes: u => u.parts.length === 1, async list() { return { files: [] }; }, async direct() { return {}; } }) }));"#,
    ).unwrap();
    std::fs::write(
        hosts_dir.join("z-own.js"),
        r#"host({ id: "z-own", name: "Own", version: 1, domains: ["two.example"], async list() { return { files: [] }; } });"#,
    ).unwrap();
    let reg = HostRegistry::new(Some(dir.clone()));
    let info = reg.list_info();
    let family = info.iter().find(|h| h.id == "a-family").unwrap();
    assert_eq!((family.sites, family.problem.as_deref()), (2, None));
    let at = |a: &str| {
        let url = Url::parse(a).unwrap();
        reg.host_for(&url).map(|h| (h.id(), h.name_at(&url)))
    };
    assert_eq!(at("https://www.alias.example/x"), Some(("a-family", "one.example")));
    assert_eq!(at("https://gone.example/x"), Some(("a-family", "one.example")));
    assert_eq!(at("https://two.example/x"), Some(("z-own", "Own")));
    assert_eq!(at("https://one.example/help/x"), None);
    let _ = std::fs::remove_dir_all(&dir);
}

/// A resolve that is cancelled or runs out of time drops its call: the script must end, not go on without its web.
#[tokio::test(flavor = "multi_thread")]
async fn a_dropped_call_ends_its_script() {
    struct Slow(Arc<std::sync::atomic::AtomicUsize>);
    #[async_trait]
    impl Web for Slow {
        async fn send(&self, _req: Req) -> Result<Resp, String> {
            self.0.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            tokio::time::sleep(Duration::from_secs(30)).await;
            Ok(Resp::default())
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { USER_AGENT.into() }
    }
    let asked = Arc::new(std::sync::atomic::AtomicUsize::new(0));
    let libs = Arc::new(HashMap::new());
    let alive = Arc::downgrade(&libs);
    let src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list(u) { for (;;) { try { await pw.get(u.href); } catch { pw.cookie(u.href, "a"); throw pw.error("ended"); } } } });"#;
    {
        let web = Slow(Arc::clone(&asked));
        let url = Url::parse("https://a.example/1").unwrap();
        let call = run_call("t", "T", src, libs, CallKind::List, &web, &url, None, None, Limits::default());
        assert!(tokio::time::timeout(Duration::from_millis(500), call).await.is_err());
    }
    for _ in 0..100 {
        if alive.upgrade().is_none() { break; }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    assert!(alive.upgrade().is_none(), "the script goes on after its call was dropped");
    assert_eq!(asked.load(std::sync::atomic::Ordering::SeqCst), 1);
}

/// HOST-01: a script that waits for something that never comes ends too, though none of its code runs meanwhile.
#[tokio::test]
async fn a_script_that_waits_for_nothing_ends() {
    let web = Pages::new([]);
    let url = Url::parse("https://a.example/1").unwrap();
    let src = r#"host({ id: "t", name: "T", version: 1, domains: ["a.example"], async list() { await new Promise(() => {}); } });"#;
    let limits = Limits { compute: Duration::from_millis(300), ..Limits::default() };
    let call = run_call("t", "T", src, Arc::new(HashMap::new()), CallKind::List, &web, &url, None, None, limits);
    let err = tokio::time::timeout(Duration::from_secs(10), call).await.expect("the call ends").unwrap_err();
    assert!(err.to_string().contains("took too long"), "got: {err}");
}

struct TestHooks {
    cancel: watch::Receiver<bool>,
    captcha_rx: Mutex<Option<oneshot::Receiver<Option<String>>>>,
    captcha_timeout: Duration,
}

#[async_trait]
impl DirectHooks for TestHooks {
    async fn wait(&self, _host_name: &str, seconds: u32, _why: Option<&str>) -> Result<(), Refusal> {
        let mut cancel = self.cancel.clone();
        for _ in 0..seconds {
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_millis(50)) => {}
                _ = cancel.changed() => if *cancel.borrow() { return Err(Refusal::Other("Cancelled".into())); },
            }
        }
        Ok(())
    }

    async fn captcha(&self, _host_id: &str, _host_name: &str, _spec: CaptchaSpec, _web: &dyn Web) -> Result<String, Refusal> {
        let rx = self.captcha_rx.lock().unwrap().take().expect("one captcha per test");
        tokio::select! {
            ans = rx => match ans {
                Ok(Some(t)) => Ok(t),
                _ => Err(Refusal::Other("The CAPTCHA was not answered".into())),
            },
            _ = tokio::time::sleep(self.captcha_timeout) => Err(Refusal::Other("The CAPTCHA was not answered".into())),
        }
    }
}

#[tokio::test]
async fn wait_paused_and_captcha_outcomes() {
    let web = Pages::new([("https://a.example/1", 200, "ok")]);
    let libs = Arc::new(HashMap::new());
    let url = Url::parse("https://a.example/1").unwrap();

    // Wait cancelled mid-countdown
    let wait_src = r#"host({ id: "w", name: "W", version: 1, domains: ["a.example"], async list() { return { files: [] }; }, async direct() { await pw.wait(20, "test"); return { url: "https://a.example/f" }; } });"#;
    let (cancel_tx, cancel_rx) = watch::channel(false);
    let hooks: Arc<dyn DirectHooks> = Arc::new(TestHooks { cancel: cancel_rx, captcha_rx: Mutex::new(None), captcha_timeout: Duration::from_secs(1) });
    tokio::spawn(async move {
        tokio::time::sleep(Duration::from_millis(80)).await;
        let _ = cancel_tx.send(true);
    });
    let err = run_call("w", "W", wait_src, Arc::clone(&libs), CallKind::Direct, &web, &url, None, Some(hooks), Limits::default())
        .await
        .unwrap_err();
    assert!(err.to_string().contains("Cancelled"), "got: {err}");

    // CAPTCHA answered
    let cap_src = r#"host({ id: "c", name: "C", version: 1, domains: ["a.example"], async list() { return { files: [] }; }, async direct() { const t = await pw.captcha({ kind: "recaptcha2", siteKey: "K" }); return { url: "https://a.example/f?t=" + t }; } });"#;
    let (_ctx, crx) = watch::channel(false);
    let (ans_tx, ans_rx) = oneshot::channel();
    let _ = ans_tx.send(Some("OK_TOKEN".into()));
    let hooks: Arc<dyn DirectHooks> = Arc::new(TestHooks { cancel: crx.clone(), captcha_rx: Mutex::new(Some(ans_rx)), captcha_timeout: Duration::from_secs(1) });
    let val = run_call("c", "C", cap_src, Arc::clone(&libs), CallKind::Direct, &web, &url, None, Some(hooks), Limits::default())
        .await
        .unwrap();
    assert_eq!(val["url"], "https://a.example/f?t=OK_TOKEN");

    // CAPTCHA cancelled
    let (ans_tx, ans_rx) = oneshot::channel();
    let _ = ans_tx.send(None);
    let hooks: Arc<dyn DirectHooks> = Arc::new(TestHooks { cancel: crx.clone(), captcha_rx: Mutex::new(Some(ans_rx)), captcha_timeout: Duration::from_secs(1) });
    let err = run_call("c", "C", cap_src, Arc::clone(&libs), CallKind::Direct, &web, &url, None, Some(hooks), Limits::default())
        .await
        .unwrap_err();
    assert!(err.to_string().contains("The CAPTCHA was not answered"));

    // CAPTCHA timed out
    let (_ans_tx, ans_rx) = oneshot::channel();
    let hooks: Arc<dyn DirectHooks> = Arc::new(TestHooks { cancel: crx, captcha_rx: Mutex::new(Some(ans_rx)), captcha_timeout: Duration::from_millis(60) });
    let err = run_call("c", "C", cap_src, libs, CallKind::Direct, &web, &url, None, Some(hooks), Limits::default())
        .await
        .unwrap_err();
    assert!(err.to_string().contains("The CAPTCHA was not answered"));
}

#[tokio::test]
async fn update_refuses_wrong_hash_and_bad_path_preserving_earlier_set() {
    assert!(is_valid_rel_path("1fichier.js"));
    assert!(is_valid_rel_path("lib/xfs.js"));
    assert!(!is_valid_rel_path("../evil.js"));
    assert!(!is_valid_rel_path("lib/../evil.js"));
    assert!(!is_valid_rel_path("BadName.js"));

    let dir = temp_dir("update");
    let target = dir.join("hosts-update");
    std::fs::create_dir_all(&target).unwrap();
    std::fs::write(target.join("keep.js"), "// earlier").unwrap();

    let bad_index = json!({
        "revision": 1000000,
        "files": [{ "path": "1fichier.js", "sha256": "0".repeat(64) }]
    }).to_string();
    let web = Pages::new([
        ("https://updates.example/index.json", 200, &bad_index),
        ("https://updates.example/1fichier.js", 200, "// real content"),
    ]);
    let err = update_hosts(&web, &dir, "https://updates.example/").await.unwrap_err();
    assert!(err.contains("Hash mismatch"), "got: {err}");
    assert_eq!(std::fs::read_to_string(target.join("keep.js")).unwrap(), "// earlier");

    // Valid update succeeds and swaps atomically.
    let body = "// good host";
    let hash = hex::encode(Sha256::digest(body.as_bytes()));
    let good_index = json!({
        "revision": 1000000,
        "files": [{ "path": "good.js", "sha256": hash }]
    }).to_string();
    let web = Pages::new([
        ("https://updates.example/index.json", 200, &good_index),
        ("https://updates.example/good.js", 200, body),
    ]);
    let summary = update_hosts(&web, &dir, "https://updates.example/").await.unwrap();
    assert_eq!(summary.updated, 1);
    assert_eq!(std::fs::read_to_string(target.join("good.js")).unwrap(), body);

    // A file built into the service is not fetched again (the page for it would answer 404 here); more files than are fetched at once arrive.
    let built_in = super::load::built_in_file("lib/xfs.js").unwrap();
    let names: Vec<String> = (0..20).map(|n| format!("new{n}.js")).collect();
    let mut files = vec![json!({ "path": "lib/xfs.js", "sha256": hex::encode(Sha256::digest(built_in)) })];
    files.extend(names.iter().map(|n| json!({ "path": n, "sha256": hex::encode(Sha256::digest(n.as_bytes())) })));
    let index = json!({ "revision": 1000001, "files": files }).to_string();
    let urls: Vec<String> = names.iter().map(|n| format!("https://updates.example/{n}")).collect();
    let mut pages = vec![("https://updates.example/index.json", 200, index.as_str())];
    pages.extend(urls.iter().zip(&names).map(|(u, n)| (u.as_str(), 200, n.as_str())));
    let summary = update_hosts(&Pages::of(pages), &dir, "https://updates.example/").await.unwrap();
    assert_eq!((summary.updated, summary.total), (20, 21));
    assert_eq!(std::fs::read(target.join("lib/xfs.js")).unwrap(), built_in);
    assert_eq!(std::fs::read_to_string(target.join("new19.js")).unwrap(), "new19.js");

    let _ = std::fs::remove_dir_all(&dir);
}

/// Recorded sequential web mock matching `hosts/tests/run.mjs`.
struct ScriptedWeb {
    queue: Mutex<VecDeque<Value>>,
    cookies: Mutex<HashMap<String, HashMap<String, String>>>,
}

#[async_trait]
impl Web for ScriptedWeb {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        let next = self
            .queue
            .lock()
            .unwrap()
            .pop_front()
            .ok_or_else(|| format!("unexpected {} {}", req.method, req.url))?;
        let exp_method = next["method"].as_str().unwrap_or("GET");
        let exp_url = next["url"].as_str().unwrap_or("");
        if exp_method != req.method || exp_url != req.url {
            return Err(format!("expected {exp_method} {exp_url}, got {} {}", req.method, req.url));
        }
        if let Some(exp_form) = next["form"].as_object() {
            let pairs = match &req.body {
                Body::Form(p) => p.as_slice(),
                _ => &[],
            };
            for (k, v) in exp_form {
                let want = v.as_str().unwrap_or("");
                if !pairs.iter().any(|(pk, pv)| pk == k && pv == want) {
                    return Err(format!("form field {k} is not {want}"));
                }
            }
        }
        if let Some(set_cookies) = next["setCookies"].as_object() {
            if let Ok(u) = Url::parse(&req.url) {
                let host = u.host_str().unwrap_or("").to_string();
                let mut jar = self.cookies.lock().unwrap();
                let entry = jar.entry(host).or_default();
                for (k, v) in set_cookies {
                    if let Some(val) = v.as_str() {
                        entry.insert(k.clone(), val.to_string());
                    }
                }
            }
        }
        let status = next["status"].as_u64().unwrap_or(200) as u16;
        let final_url = next["finalUrl"].as_str().unwrap_or(&req.url).to_string();
        let headers = next["headers"]
            .as_object()
            .into_iter()
            .flatten()
            .filter_map(|(k, v)| Some((k.to_ascii_lowercase(), v.as_str()?.to_string())))
            .collect();
        let text = next["text"].as_str().unwrap_or("");
        Ok(Resp { status, url: final_url, headers, body: text.as_bytes().to_vec(), cut: false })
    }

    fn cookie(&self, url: &str, name: &str) -> Option<String> {
        let host = Url::parse(url).ok()?.host_str()?.to_string();
        self.cookies.lock().unwrap().get(&host)?.get(name).cloned()
    }

    fn set_cookie(&self, url: &str, name: &str, value: &str) {
        if let Ok(u) = Url::parse(url) {
            if let Some(host) = u.host_str() {
                self.cookies.lock().unwrap().entry(host.to_string()).or_default().insert(name.into(), value.into());
            }
        }
    }

    fn cookie_header(&self, _url: &str) -> Option<String> { None }
    fn user_agent(&self, _url: &str) -> String { USER_AGENT.into() }
}

struct RecordingHooks {
    waits: Mutex<Vec<u32>>,
    captchas: Mutex<Vec<Value>>,
    token: String,
}

#[async_trait]
impl DirectHooks for RecordingHooks {
    async fn wait(&self, _host_name: &str, seconds: u32, _why: Option<&str>) -> Result<(), Refusal> {
        self.waits.lock().unwrap().push(seconds);
        Ok(())
    }

    async fn captcha(&self, _host_id: &str, _host_name: &str, spec: CaptchaSpec, _web: &dyn Web) -> Result<String, Refusal> {
        self.captchas.lock().unwrap().push(json!({
            "kind": spec.kind,
            "siteKey": spec.site_key,
            "page": spec.page,
            "action": spec.action,
            "invisible": spec.invisible,
            "image": spec.image,
            "text": spec.text,
        }));
        Ok(self.token.clone())
    }
}

fn within(got: &Value, want: &Value) -> bool {
    match (got, want) {
        (Value::Object(g), Value::Object(w)) => w.iter().all(|(k, v)| within(g.get(k).unwrap_or(&Value::Null), v)),
        (Value::Array(g), Value::Array(w)) => g.len() == w.len() && g.iter().zip(w).all(|(a, b)| within(a, b)),
        _ => got == want,
    }
}

/// Runs every `hosts/tests/*.json` through the real QuickJS engine like `hosts/tests/run.mjs`.
#[tokio::test]
async fn hosts_json_fixture_suite() {
    let hosts_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("hosts");
    let tests_dir = hosts_dir.join("tests");
    let Ok(entries) = std::fs::read_dir(&tests_dir) else { return };

    let mut libs = HashMap::new();
    if let Ok(lib_entries) = std::fs::read_dir(hosts_dir.join("lib")) {
        for e in lib_entries.flatten() {
            let p = e.path();
            if let Some(stem) = p.file_name().and_then(|n| n.to_str()).and_then(|n| n.strip_suffix(".js")) {
                if let Ok(src) = std::fs::read_to_string(&p) {
                    libs.insert(stem.to_string(), src);
                }
            }
        }
    }
    let libs = Arc::new(libs);

    for entry in entries.flatten() {
        let path = entry.path();
        if path.extension().and_then(|s| s.to_str()) != Some("json") {
            continue;
        }
        let stem = path.file_stem().unwrap().to_str().unwrap();
        let js_file = format!("{stem}.js");
        let source = std::fs::read_to_string(hosts_dir.join(&js_file)).expect("host js file exists");
        let meta = super::engine::inspect_script_sync(&js_file, &source, &libs).expect("valid host script");
        let host = ExtHost {
            id: super::intern(&meta.id),
            name: super::intern(&meta.name),
            version: meta.version,
            domains: meta.domains,
            names: meta.names,
            source: source.clone(),
            libs: Arc::clone(&libs),
            has_takes: meta.has_takes,
            has_direct: meta.has_direct,
        };
        let cases: Vec<Value> = serde_json::from_str(&std::fs::read_to_string(&path).unwrap()).unwrap();
        for case in cases {
            let name = case["name"].as_str().unwrap_or("");
            let call = case["call"].as_str().unwrap_or("");
            let url = Url::parse(case["url"].as_str().unwrap()).unwrap();
            if call == "takes" {
                assert_eq!(host.takes(&url), case["result"].as_bool().unwrap(), "{stem}: {name}");
                continue;
            }
            let queue: VecDeque<Value> = case["web"].as_array().cloned().unwrap_or_default().into();
            let web = Arc::new(ScriptedWeb { queue: Mutex::new(queue), cookies: Mutex::default() });
            let hooks = Arc::new(RecordingHooks {
                waits: Mutex::default(),
                captchas: Mutex::default(),
                token: case["captcha"].as_str().unwrap_or("TOKEN").to_string(),
            });
            let kind = if call == "direct" { CallKind::Direct } else { CallKind::List };
            let res = run_call(
                host.id,
                host.name,
                &source,
                Arc::clone(&libs),
                kind,
                web.as_ref(),
                &url,
                case["password"].as_str(),
                Some(hooks.clone()),
                Limits::default(),
            )
            .await;
            if let Some(exp_err) = case.get("error").filter(|v| !v.is_null()) {
                let err = res.expect_err(&format!("{stem} '{name}' expected error"));
                let got_err = match err {
                    Refusal::Gone => json!({ "kind": "gone" }),
                    Refusal::Password => json!({ "kind": "password" }),
                    Refusal::Retry(s, t) | Refusal::Limit(s, t, _) => json!({ "kind": "retry", "seconds": s, "text": t }),
                    Refusal::Unusable(t) | Refusal::Other(t) => json!({ "kind": "error", "text": t }),
                };
                assert!(within(&got_err, exp_err), "{stem} '{name}': got {got_err}, want {exp_err}");
            } else {
                let got = res.unwrap_or_else(|e| panic!("{stem} '{name}' failed: {e}"));
                assert!(within(&got, &case["result"]), "{stem} '{name}': got {got}, want {}", case["result"]);
            }
            assert!(web.queue.lock().unwrap().is_empty(), "{stem} '{name}': unconsumed web requests");
            if let Some(exp_waits) = case.get("waits").and_then(Value::as_array) {
                let got_waits: Vec<Value> = hooks.waits.lock().unwrap().iter().map(|&s| json!(s)).collect();
                assert_eq!(&got_waits, exp_waits, "{stem} '{name}': waits");
            }
            if let Some(exp_caps) = case.get("captchas").and_then(Value::as_array) {
                let got_caps = Value::Array(hooks.captchas.lock().unwrap().clone());
                assert!(within(&got_caps, &Value::Array(exp_caps.clone())), "{stem} '{name}': captchas");
            }
        }
    }
}
