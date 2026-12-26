//! QuickJS execution engine for file-host extensions (HOST-01, HOST-04, HOST-05).
//! Each call runs in a fresh runtime and context on a blocking thread with strict memory,
//! compute-time, wall-time and request limits.

use crate::resolver::hosts::{CaptchaSpec, Direct, DirectHooks, HostFile, Listing, Refusal};
use crate::resolver::text;
use crate::resolver::web::{Body, Req, Resp, Web};
use regex::Regex;
use async_trait::async_trait;
use rquickjs::function::Async;
use rquickjs::{AsyncContext, AsyncRuntime, CatchResultExt, CaughtError, Ctx, Function, Object, Promise, Value};
use serde::Deserialize;
use serde_json::{Map, Value as Json, json};
use std::collections::HashMap;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, LazyLock, Mutex};
use std::time::{Duration, Instant};
use tokio::sync::{mpsc, oneshot};
use url::Url;

pub const MEMORY_LIMIT: usize = 64 * 1024 * 1024;
pub const MAX_REQUESTS: usize = 60;
pub const COMPUTE_LIMIT: Duration = Duration::from_secs(5);
pub const CALL_LIMIT: Duration = Duration::from_secs(180);
pub const MAX_WAIT_SECS: u32 = 600;

/// Metadata extracted when loading a host script via `host({...})`.
#[derive(Debug, Clone)]
pub struct ScriptMeta {
    pub id: String,
    pub name: String,
    pub version: u32,
    pub domains: Vec<String>,
    /// HOST-08: the name of each site by domain, when the script is for many.
    pub names: HashMap<String, String>,
    pub has_takes: bool,
    pub has_direct: bool,
}

/// Tracks script compute time (excluding I/O, waits and CAPTCHAs) and total call time
/// (excluding waits and CAPTCHAs) for the QuickJS interrupt handler.
struct ComputeClock {
    state: Mutex<ClockState>,
    compute_limit: Duration,
    call_limit: Duration,
}

struct ClockState {
    compute_used: Duration,
    compute_start: Option<Instant>,
    call_used: Duration,
    call_start: Option<Instant>,
    io_depth: usize,
    wait_depth: usize,
    interrupted: Option<&'static str>,
}

impl ComputeClock {
    fn new(compute_limit: Duration, call_limit: Duration) -> Arc<Self> {
        let now = Instant::now();
        Arc::new(Self {
            state: Mutex::new(ClockState {
                compute_used: Duration::ZERO,
                compute_start: Some(now),
                call_used: Duration::ZERO,
                call_start: Some(now),
                io_depth: 0,
                wait_depth: 0,
                interrupted: None,
            }),
            compute_limit,
            call_limit,
        })
    }

    fn pause_io(&self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        if s.io_depth == 0 {
            if let Some(start) = s.compute_start.take() {
                s.compute_used += start.elapsed();
            }
        }
        s.io_depth += 1;
    }

    fn resume_io(&self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        s.io_depth = s.io_depth.saturating_sub(1);
        if s.io_depth == 0 && s.wait_depth == 0 {
            s.compute_start = Some(Instant::now());
        }
    }

    fn pause_wait(&self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        if s.wait_depth == 0 {
            if let Some(start) = s.compute_start.take() {
                s.compute_used += start.elapsed();
            }
            if let Some(start) = s.call_start.take() {
                s.call_used += start.elapsed();
            }
        }
        s.wait_depth += 1;
    }

    fn resume_wait(&self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        s.wait_depth = s.wait_depth.saturating_sub(1);
        if s.wait_depth == 0 {
            let now = Instant::now();
            s.call_start = Some(now);
            if s.io_depth == 0 {
                s.compute_start = Some(now);
            }
        }
    }

    fn should_interrupt(&self) -> bool {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        let compute = s.compute_used + s.compute_start.map_or(Duration::ZERO, |t| t.elapsed());
        if compute > self.compute_limit {
            s.interrupted = Some("The host script computed for too long");
            return true;
        }
        let call = s.call_used + s.call_start.map_or(Duration::ZERO, |t| t.elapsed());
        if call > self.call_limit {
            s.interrupted = Some("The host script took too long");
            return true;
        }
        false
    }

    /// Ends once a limit is passed. The interrupt handler runs only while JavaScript does; a script waiting for something that
    /// never comes is found here.
    async fn run_out(&self) -> Refusal {
        while !self.should_interrupt() {
            tokio::time::sleep(Duration::from_millis(250)).await;
        }
        Refusal::Other("The host script took too long".into())
    }

    fn interrupt_reason(&self) -> Option<&'static str> {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).interrupted
    }
}

/// Which entry point is being called on the script.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CallKind {
    Meta,
    Takes,
    List,
    Direct,
}

/// Limits overrideable in tests.
#[derive(Debug, Clone, Copy)]
pub struct Limits {
    pub memory: usize,
    pub compute: Duration,
    pub call: Duration,
    pub max_requests: usize,
}

impl Default for Limits {
    fn default() -> Self {
        Self {
            memory: MEMORY_LIMIT,
            compute: COMPUTE_LIMIT,
            call: CALL_LIMIT,
            max_requests: MAX_REQUESTS,
        }
    }
}

/// Contract helper: HTML entity decoding matching `hosts/tests/run.mjs`.
pub fn unescape_html(s: &str) -> String {
    static ENTITY: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)&(#x[0-9a-f]+|#\d+|[a-z]+);").expect("valid regex"));
    if !s.contains('&') {
        return s.to_string();
    }
    ENTITY
        .replace_all(s, |c: &regex::Captures<'_>| {
            let e = &c[1];
            if let Some(rest) = e.strip_prefix('#') {
                let code = if let Some(hex) = rest.strip_prefix(['x', 'X']) {
                    u32::from_str_radix(hex, 16).ok()
                } else {
                    rest.parse::<u32>().ok()
                };
                if let Some(ch) = code.and_then(char::from_u32) {
                    return ch.to_string();
                }
                return c[0].to_string();
            }
            match e.to_ascii_lowercase().as_str() {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "nbsp" => "\u{00a0}",
                "middot" => "\u{00b7}",
                "raquo" => "\u{00bb}",
                "laquo" => "\u{00ab}",
                _ => return c[0].to_string(),
            }
            .to_string()
        })
        .into_owned()
}

/// Contract helper: `pw.url(address, base)` matching `hosts/tests/run.mjs`.
pub fn parse_url_json(address: &str, base: Option<&str>) -> Option<Json> {
    let u = match base.filter(|b| !b.is_empty()) {
        Some(b) => Url::parse(b).ok()?.join(address).ok()?,
        None => Url::parse(address).ok()?,
    };
    let parts: Vec<&str> = u.path().split('/').filter(|p| !p.is_empty()).collect();
    let mut query = Map::new();
    for (k, v) in u.query_pairs() {
        query.insert(k.into_owned(), Json::String(v.into_owned()));
    }
    Some(json!({
        "href": u.as_str(),
        "origin": u.origin().ascii_serialization(),
        "host": u.host_str().unwrap_or(""),
        "path": u.path(),
        "parts": parts,
        "query": query,
        "hash": u.fragment().unwrap_or(""),
    }))
}

fn tag_attr(tag: &str, name: &str) -> Option<String> {
    let pat = format!(r#"(?i)\s{name}\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))"#);
    let rx = Regex::new(&pat).ok()?;
    let c = rx.captures(tag)?;
    let raw = c.get(1).or(c.get(2)).or(c.get(3))?.as_str();
    Some(unescape_html(raw))
}

/// Contract helper: `pw.forms(html)` matching `hosts/tests/run.mjs`.
pub fn parse_forms_json(html: &str) -> Json {
    static FORM_RE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?is)<form\b[^>]*>[\s\S]*?(?:</form>|$)").expect("valid regex"));
    static OPEN_RE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?is)<form\b[^>]*>").expect("valid regex"));
    static FIELD_RE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?is)<(?:input|button|textarea)\b[^>]*>").expect("valid regex"));
    static DISABLED_RE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)\sdisabled\b").expect("valid regex"));

    let mut forms = Vec::new();
    for m in FORM_RE.find_iter(html) {
        let all = m.as_str();
        let open = OPEN_RE.find(all).map_or("", |x| x.as_str());
        let mut fields = Vec::new();
        for f in FIELD_RE.find_iter(all) {
            let tag = f.as_str();
            let Some(name) = tag_attr(tag, "name") else { continue };
            if name.is_empty() || DISABLED_RE.is_match(tag) {
                continue;
            }
            let kind = tag_attr(tag, "type").unwrap_or_else(|| "text".into()).to_ascii_lowercase();
            if matches!(kind.as_str(), "checkbox" | "radio" | "file" | "image" | "reset") {
                continue;
            }
            let value = tag_attr(tag, "value").unwrap_or_default();
            fields.push(json!([name, value]));
        }
        forms.push(json!({
            "action": tag_attr(open, "action"),
            "method": tag_attr(open, "method").unwrap_or_else(|| "GET".into()).to_ascii_uppercase(),
            "id": tag_attr(open, "id"),
            "name": tag_attr(open, "name"),
            "fields": fields,
            "html": all,
        }));
    }
    Json::Array(forms)
}

/// Contract helper: `pw.size(text)`. Reuses `resolver::text::parse_size`.
#[cfg(test)]
pub fn parse_size(s: &str) -> Option<u64> {
    text::parse_size(s)
}

/// Inspect a script's `host({...})` metadata synchronously without network access.
pub fn inspect_script_sync(
    filename: &str,
    source: &str,
    libs: &Arc<HashMap<String, String>>,
) -> Result<ScriptMeta, String> {
    let rt = rquickjs::Runtime::new().map_err(|e| format!("JS runtime failed: {e}"))?;
    rt.set_memory_limit(MEMORY_LIMIT);
    let clock = ComputeClock::new(COMPUTE_LIMIT, CALL_LIMIT);
    let clock_cb = Arc::clone(&clock);
    rt.set_interrupt_handler(Some(Box::new(move || clock_cb.should_interrupt())));
    let ctx = rquickjs::Context::full(&rt).map_err(|e| format!("JS context failed: {e}"))?;
    let json_str = ctx.with(|ctx| -> Result<String, String> {
        install_helpers(&ctx, None, None, CallKind::Meta, &clock, 0, "", "")?;
        install_loader(&ctx, libs)?;
        eval_host_script(&ctx, source)?;
        let code = r#"(() => {
            const h = globalThis.__pwHost;
            if (!h || typeof h !== "object") throw new Error("script did not call host()");
            if (typeof h.id !== "string" || !h.id) throw new Error("host() needs id");
            if (typeof h.name !== "string" || !h.name) throw new Error("host() needs name");
            if (!Number.isInteger(h.version) || h.version < 1) throw new Error("host() needs integer version >= 1");
            if (!Array.isArray(h.domains) || !h.domains.length) throw new Error("host() needs domains");
            if (typeof h.list !== "function") throw new Error("host() needs list()");
            return JSON.stringify({
                id: h.id,
                name: h.name,
                version: h.version,
                domains: h.domains.map(String),
                names: h.names ?? {},
                has_takes: typeof h.takes === "function",
                has_direct: typeof h.direct === "function",
            });
        })()"#;
        ctx.eval(code)
            .catch(&ctx)
            .map_err(|e| format_caught(&ctx, e, &clock))
    })?;

    #[derive(Deserialize)]
    struct RawMeta {
        id: String,
        name: String,
        version: u32,
        domains: Vec<String>,
        names: HashMap<String, String>,
        has_takes: bool,
        has_direct: bool,
    }
    let meta: RawMeta = serde_json::from_str(&json_str).map_err(|e| format!("bad host metadata: {e}"))?;
    if format!("{}.js", meta.id) != filename {
        return Err(format!("id '{}' does not match file '{filename}'", meta.id));
    }
    Ok(ScriptMeta {
        id: meta.id,
        name: meta.name,
        version: meta.version,
        domains: meta.domains,
        names: meta.names,
        has_takes: meta.has_takes,
        has_direct: meta.has_direct,
    })
}

/// Run `takes(url)` on a host script.
pub fn run_takes(
    source: &str,
    libs: Arc<HashMap<String, String>>,
    url: &Url,
) -> bool {
    let source = source.to_string();
    let url_str = url.as_str().to_string();
    let Ok(rt) = rquickjs::Runtime::new() else { return false };
    rt.set_memory_limit(MEMORY_LIMIT);
    let clock = ComputeClock::new(COMPUTE_LIMIT, CALL_LIMIT);
    let clock_cb = Arc::clone(&clock);
    rt.set_interrupt_handler(Some(Box::new(move || clock_cb.should_interrupt())));
    let Ok(ctx) = rquickjs::Context::full(&rt) else { return false };
    ctx.with(|ctx| {
        if install_helpers(&ctx, None, None, CallKind::Takes, &clock, 0, "", "").is_err() {
            return false;
        }
        if install_loader(&ctx, &libs).is_err() {
            return false;
        }
        if eval_host_script(&ctx, &source).is_err() {
            return false;
        }
        let url_json = serde_json::to_string(&parse_url_json(&url_str, None)).unwrap_or_else(|_| "null".into());
        let code = format!(
            "Boolean(globalThis.__pwHost && (!globalThis.__pwHost.takes || globalThis.__pwHost.takes({url_json})))"
        );
        ctx.eval::<bool, _>(code).unwrap_or(false)
    })
}

/// What a running script asks of the caller's `Web`.
enum Ask {
    Send(Req, oneshot::Sender<Result<Resp, String>>),
    Cookie(String, String, std::sync::mpsc::Sender<Option<String>>),
    SetCookie(String, String, String),
    CookieHeader(String, std::sync::mpsc::Sender<Option<String>>),
    UserAgent(String, std::sync::mpsc::Sender<String>),
}

impl Ask {
    async fn answer(self, web: &dyn Web) {
        // A script that is gone does not want its answer.
        match self {
            Self::Send(req, to) => drop(to.send(web.send(req).await)),
            Self::Cookie(url, name, to) => drop(to.send(web.cookie(&url, &name))),
            Self::SetCookie(url, name, value) => web.set_cookie(&url, &name, &value),
            Self::CookieHeader(url, to) => drop(to.send(web.cookie_header(&url))),
            Self::UserAgent(url, to) => drop(to.send(web.user_agent(&url))),
        }
    }
}

/// The script's side of it, on its own thread. When the caller is dropped (a cancelled resolve, a time limit) every request
/// fails, so the script ends.
struct AskWeb(mpsc::UnboundedSender<Ask>);

impl AskWeb {
    fn now<T>(&self, ask: impl FnOnce(std::sync::mpsc::Sender<T>) -> Ask) -> Option<T> {
        let (to, from) = std::sync::mpsc::channel();
        self.0.send(ask(to)).ok()?;
        from.recv().ok()
    }
}

#[async_trait]
impl Web for AskWeb {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        let (to, from) = oneshot::channel();
        self.0.send(Ask::Send(req, to)).map_err(|_| "Cancelled".to_string())?;
        from.await.map_err(|_| "Cancelled".to_string())?
    }
    fn cookie(&self, url: &str, name: &str) -> Option<String> {
        self.now(|to| Ask::Cookie(url.into(), name.into(), to)).flatten()
    }
    fn set_cookie(&self, url: &str, name: &str, value: &str) {
        let _ = self.0.send(Ask::SetCookie(url.into(), name.into(), value.into()));
    }
    fn cookie_header(&self, url: &str) -> Option<String> {
        self.now(|to| Ask::CookieHeader(url.into(), to)).flatten()
    }
    fn user_agent(&self, url: &str) -> String {
        self.now(|to| Ask::UserAgent(url.into(), to)).unwrap_or_default()
    }
}

/// Run `list(url, password)` or `direct(url, password)` on a host script.
#[allow(clippy::too_many_arguments)]
pub async fn run_call(
    host_id: &str,
    host_name: &str,
    source: &str,
    libs: Arc<HashMap<String, String>>,
    call: CallKind,
    web: &dyn Web,
    url: &Url,
    password: Option<&str>,
    hooks: Option<Arc<dyn DirectHooks>>,
    limits: Limits,
) -> Result<Json, Refusal> {
    let host_id = host_id.to_string();
    let host_name = host_name.to_string();
    let source = source.to_string();
    let url_str = url.as_str().to_string();
    let password = password.map(str::to_string);
    let handle = tokio::runtime::Handle::current();
    let (asks, mut asked) = mpsc::unbounded_channel();

    let mut script = tokio::task::spawn_blocking(move || {
        let web: Arc<dyn Web> = Arc::new(AskWeb(asks));
        handle.block_on(async move {
            let local = tokio::task::LocalSet::new();
            local
                .run_until(run_call_inner(
                    &host_id, &host_name, &source, libs, call, web, &url_str, password.as_deref(), hooks, limits,
                ))
                .await
        })
    });
    loop {
        tokio::select! {
            Some(ask) = asked.recv() => ask.answer(web).await,
            done = &mut script => return done.map_err(|_| Refusal::Other("The host script stopped".into()))?,
        }
    }
}

#[allow(clippy::too_many_arguments)]
async fn run_call_inner(
    host_id: &str,
    host_name: &str,
    source: &str,
    libs: Arc<HashMap<String, String>>,
    call: CallKind,
    web: Arc<dyn Web>,
    url_str: &str,
    password: Option<&str>,
    hooks: Option<Arc<dyn DirectHooks>>,
    limits: Limits,
) -> Result<Json, Refusal> {
    let rt = AsyncRuntime::new().map_err(|e| Refusal::Other(format!("JS runtime failed: {e}")))?;
    rt.set_memory_limit(limits.memory).await;
    let clock = ComputeClock::new(limits.compute, limits.call);
    let clock_cb = Arc::clone(&clock);
    rt.set_interrupt_handler(Some(Box::new(move || clock_cb.should_interrupt())))
        .await;
    let ctx = AsyncContext::full(&rt)
        .await
        .map_err(|e| Refusal::Other(format!("JS context failed: {e}")))?;

    let method = match call {
        CallKind::List => "list",
        CallKind::Direct => "direct",
        _ => return Err(Refusal::Other("Invalid script call".into())),
    };

    let result: Result<String, Refusal> = rquickjs::async_with!(ctx => |ctx| {
            install_helpers(
                &ctx,
                Some(web),
                hooks,
                call,
                &clock,
                limits.max_requests,
                host_id,
                host_name,
            )
            .map_err(Refusal::Other)?;
            install_loader(&ctx, &libs).map_err(Refusal::Other)?;
            eval_host_script(&ctx, source).map_err(Refusal::Other)?;

            let url_json = serde_json::to_string(&parse_url_json(url_str, None)).unwrap_or_else(|_| "null".into());
            let pw_json = serde_json::to_string(&password).unwrap_or_else(|_| "null".into());
            let invoke = format!(
                r#"(async () => {{
                    const h = globalThis.__pwHost;
                    if (!h || typeof h.{method} !== "function") throw pw.error("{host_name} does not support {method}");
                    const res = await h.{method}({url_json}, {pw_json});
                    if (res && Array.isArray(res.files)) {{
                        for (const f of res.files) {{
                            if (f && f.size && typeof f.size === "object" && f.size.__pwSizePrecision) {{
                                f.sizePrecision = f.size.__pwSizePrecision;
                                f.size = Number(f.size);
                            }}
                        }}
                    }}
                    return JSON.stringify(res ?? null);
                }})()"#
            );
            let promise: Promise = ctx
                .eval(invoke)
                .catch(&ctx)
                .map_err(|e| caught_to_refusal(&ctx, e, &clock))?;
            tokio::select! {
                out = promise.into_future::<String>() => out.catch(&ctx).map_err(|e| caught_to_refusal(&ctx, e, &clock)),
                late = clock.run_out() => Err(late),
            }
        })
        .await;

    let value = serde_json::from_str::<Json>(&result?)
        .map_err(|e| Refusal::Other(format!("{host_name} returned unreadable data: {e}")))?;
    Ok(value)
}

fn eval_host_script(ctx: &Ctx<'_>, source: &str) -> Result<(), String> {
    let wrapped = format!(
        "((host, use, pw) => {{\n{source}\n}})(h => {{ globalThis.__pwHost = h; }}, globalThis.__pwUse, globalThis.pw);"
    );
    ctx.eval::<(), _>(wrapped)
        .catch(ctx)
        .map_err(|e| format!("{e}"))
}

fn install_loader(ctx: &Ctx<'_>, libs: &Arc<HashMap<String, String>>) -> Result<(), String> {
    let libs_map = Arc::clone(libs);
    let get_lib = Function::new(ctx.clone(), move |name: String| -> rquickjs::Result<String> {
        let valid = !name.is_empty()
            && name
                .bytes()
                .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-');
        if !valid {
            return Err(rquickjs::Error::new_from_js_message("string", "lib", "bad library name"));
        }
        libs_map
            .get(&name)
            .cloned()
            .ok_or_else(|| rquickjs::Error::new_from_js_message("string", "lib", "library not found"))
    })
    .map_err(|e| e.to_string())?;
    ctx.globals()
        .set("__pwGetLib", get_lib)
        .map_err(|e| e.to_string())?;
    ctx.eval::<(), _>(
        r#"globalThis.__pwUse = function(name) {
            const src = globalThis.__pwGetLib(String(name));
            return (new Function("pw", "use", src))(globalThis.pw, globalThis.__pwUse);
        };"#,
    )
    .map_err(|e| e.to_string())
}

#[allow(clippy::too_many_arguments)]
fn install_helpers(
    ctx: &Ctx<'_>,
    web: Option<Arc<dyn Web>>,
    hooks: Option<Arc<dyn DirectHooks>>,
    call: CallKind,
    clock: &Arc<ComputeClock>,
    max_requests: usize,
    host_id: &str,
    host_name: &str,
) -> Result<(), String> {
    let globals = ctx.globals();

    let url_fn = Function::new(ctx.clone(), |addr: String, base: Option<String>| -> String {
        serde_json::to_string(&parse_url_json(&addr, base.as_deref())).unwrap_or_else(|_| "null".into())
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwUrl", url_fn).map_err(|e| e.to_string())?;

    let size_fn = Function::new(ctx.clone(), move |s: Option<String>| -> String {
        match s.as_deref().and_then(text::size_label) {
            Some((bytes, precision)) => json!({ "bytes": bytes, "precision": precision }).to_string(),
            None => "null".into(),
        }
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwSize", size_fn).map_err(|e| e.to_string())?;

    let unescape_fn = Function::new(ctx.clone(), |s: Option<String>| -> String {
        unescape_html(s.as_deref().unwrap_or(""))
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwUnescape", unescape_fn).map_err(|e| e.to_string())?;

    let forms_fn = Function::new(ctx.clone(), |html: Option<String>| -> String {
        serde_json::to_string(&parse_forms_json(html.as_deref().unwrap_or(""))).unwrap_or_else(|_| "[]".into())
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwForms", forms_fn).map_err(|e| e.to_string())?;

    let log_host = host_id.to_string();
    let log_fn = Function::new(ctx.clone(), move |text: Option<String>| {
        if let Some(t) = text {
            tracing::debug!(host = %log_host, "host script: {t}");
        }
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwLog", log_fn).map_err(|e| e.to_string())?;

    // Cookie helpers
    let web_c1 = web.clone();
    let cookie_fn = Function::new(ctx.clone(), move |addr: String, name: String| -> Option<String> {
        web_c1.as_ref().and_then(|w| w.cookie(&addr, &name))
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwCookie", cookie_fn).map_err(|e| e.to_string())?;

    let web_c2 = web.clone();
    let set_cookie_fn = Function::new(ctx.clone(), move |addr: String, name: String, value: String| {
        if let Some(w) = web_c2.as_ref() {
            w.set_cookie(&addr, &name, &value);
        }
    })
    .map_err(|e| e.to_string())?;
    globals.set("__pwSetCookie", set_cookie_fn).map_err(|e| e.to_string())?;

    install_requests(ctx, web.clone(), clock, max_requests)?;
    install_wait(ctx, hooks.clone(), call, clock, host_name)?;
    install_captcha(ctx, web, hooks, call, clock, host_id, host_name)?;

    // Assemble `globalThis.pw` in JS.
    ctx.eval::<(), _>(PW_SHIM).map_err(|e| e.to_string())
}

// The helpers below answer JSON; `{ "fail": text }` becomes a refusal with that text in PW_SHIM.

fn install_requests(ctx: &Ctx<'_>, web: Option<Arc<dyn Web>>, clock: &Arc<ComputeClock>, max_requests: usize) -> Result<(), String> {
    let req_count = Arc::new(AtomicUsize::new(0));
    let clock = Arc::clone(clock);
    let req_fn = Function::new(
        ctx.clone(),
        Async(move |method: String, addr: String, form_json: String, opts_json: String| {
            let web = web.clone();
            let clock = Arc::clone(&clock);
            let over = req_count.fetch_add(1, Ordering::Relaxed) >= max_requests;
            async move {
                let Some(web) = web else { return fail("No network here") };
                if over {
                    return fail(format!("The host script made more than {max_requests} requests"));
                }
                let req = match build_req(&method, &addr, &form_json, &opts_json) {
                    Ok(r) => r,
                    Err(e) => return fail(e),
                };
                clock.pause_io();
                let resp = web.send(req).await;
                clock.resume_io();
                match resp {
                    Ok(r) => page_json(&r),
                    Err(e) => fail(e),
                }
            }
        }),
    )
    .map_err(|e| e.to_string())?;
    ctx.globals().set("__pwReq", req_fn).map_err(|e| e.to_string())
}

fn install_wait(ctx: &Ctx<'_>, hooks: Option<Arc<dyn DirectHooks>>, call: CallKind, clock: &Arc<ComputeClock>, host_name: &str) -> Result<(), String> {
    let clock = Arc::clone(clock);
    let hname = host_name.to_string();
    let wait_fn = Function::new(
        ctx.clone(),
        Async(move |secs: f64, why: Option<String>| {
            let hooks = hooks.clone();
            let clock = Arc::clone(&clock);
            let hname = hname.clone();
            async move {
                let (CallKind::Direct, Some(hooks)) = (call, hooks) else { return fail("The host script waited outside a download") };
                if !(0.0..=f64::from(MAX_WAIT_SECS)).contains(&secs) {
                    return fail("The host asks for a wait that is too long");
                }
                clock.pause_wait();
                let res = hooks.wait(&hname, secs.ceil() as u32, why.as_deref()).await;
                clock.resume_wait();
                match res {
                    Ok(()) => "{}".to_string(),
                    Err(e) => fail(e.to_string()),
                }
            }
        }),
    )
    .map_err(|e| e.to_string())?;
    ctx.globals().set("__pwWait", wait_fn).map_err(|e| e.to_string())
}

fn install_captcha(
    ctx: &Ctx<'_>,
    web: Option<Arc<dyn Web>>,
    hooks: Option<Arc<dyn DirectHooks>>,
    call: CallKind,
    clock: &Arc<ComputeClock>,
    host_id: &str,
    host_name: &str,
) -> Result<(), String> {
    let clock = Arc::clone(clock);
    let hid = host_id.to_string();
    let hname = host_name.to_string();
    let cap_fn = Function::new(
        ctx.clone(),
        Async(move |spec_json: String| {
            let hooks = hooks.clone();
            let web = web.clone();
            let clock = Arc::clone(&clock);
            let hid = hid.clone();
            let hname = hname.clone();
            async move {
                let (CallKind::Direct, Some(hooks), Some(web)) = (call, hooks, web) else {
                    return fail("The host script asked for a CAPTCHA outside a download");
                };
                let v: Json = serde_json::from_str(&spec_json).unwrap_or_default();
                let text = |name: &str| v[name].as_str().map(str::to_string);
                let spec = CaptchaSpec {
                    kind: text("kind").unwrap_or_default(),
                    site_key: text("siteKey"),
                    page: text("page"),
                    action: text("action"),
                    invisible: v["invisible"].as_bool().unwrap_or(false),
                    image: text("image"),
                    text: text("text"),
                };
                clock.pause_wait();
                let res = hooks.captcha(&hid, &hname, spec, web.as_ref()).await;
                clock.resume_wait();
                match res {
                    Ok(token) => json!({ "token": token }).to_string(),
                    Err(e) => fail(e.to_string()),
                }
            }
        }),
    )
    .map_err(|e| e.to_string())?;
    ctx.globals().set("__pwCaptcha", cap_fn).map_err(|e| e.to_string())
}

fn fail(text: impl Into<String>) -> String {
    json!({ "fail": text.into() }).to_string()
}

/// More of a file than this is not handed to a script: as text it takes many times its size (HOST-16).
const FILE_TEXT: usize = 1024 * 1024;

pub(super) fn page_json(resp: &Resp) -> String {
    let attachment = resp.attachment();
    let short = !resp.cut && resp.body.len() <= FILE_TEXT;
    let prefix = &resp.body[..resp.body.len().min(512)];
    let html = short && !prefix.contains(&0) && String::from_utf8_lossy(prefix).trim_start_matches('\u{feff}').trim_start().starts_with('<');
    let image = resp.header("content-type").is_some_and(|kind| kind.to_ascii_lowercase().starts_with("image/"));
    let file = attachment || (image || resp.is_file()) && !html;
    if file {
        tracing::debug!(status = resp.status, kind = resp.header("content-type"), length = resp.header("content-length"), read = resp.body.len(), "a site answered its script with a file");
    }
    let text = if file { String::new() } else { resp.text() };
    let headers: Map<String, Json> = resp.headers.iter().map(|(k, v)| (k.to_ascii_lowercase(), Json::String(v.clone()))).collect();
    json!({ "status": resp.status, "ok": resp.ok(), "gone": resp.gone(), "url": resp.url, "headers": headers, "file": file, "text": text }).to_string()
}

const PW_SHIM: &str = r#"
const __refusal = (kind, text, seconds) =>
    Object.assign(new Error(text ?? kind), { refusal: { kind, text: text ?? "", seconds: seconds ?? 0 } });
const __answer = text => {
    const r = JSON.parse(text);
    if (r.fail !== undefined) throw __refusal("error", r.fail);
    return r;
};
globalThis.pw = {
    get: async (addr, opts) => __answer(await globalThis.__pwReq("GET", String(addr), "null", JSON.stringify(opts ?? {}))),
    post: async (addr, form, opts) => __answer(await globalThis.__pwReq("POST", String(addr), JSON.stringify(form ?? null), JSON.stringify(opts ?? {}))),
    cookie: (addr, name) => globalThis.__pwCookie(String(addr), String(name)) ?? null,
    setCookie: (addr, name, val) => globalThis.__pwSetCookie(String(addr), String(name), String(val)),
    url: (addr, base) => JSON.parse(globalThis.__pwUrl(String(addr), base == null ? null : String(base))),
    size: text => {
        if (text == null) return null;
        if (typeof text === "object" && text.__pwSizePrecision) return text;
        const r = JSON.parse(globalThis.__pwSize(String(text)));
        if (r == null) return null;
        if (!r.precision) return r.bytes;
        const n = new Number(r.bytes);
        Object.defineProperty(n, "__pwSizePrecision", { value: r.precision });
        return n;
    },
    unescape: text => globalThis.__pwUnescape(text == null ? "" : String(text)),
    forms: html => JSON.parse(globalThis.__pwForms(html == null ? "" : String(html))),
    wait: async (secs, why) => { __answer(await globalThis.__pwWait(Number(secs), why == null ? null : String(why))); },
    captcha: async spec => __answer(await globalThis.__pwCaptcha(JSON.stringify(spec ?? {}))).token,
    log: text => globalThis.__pwLog(text == null ? "" : String(text)),
    gone: () => __refusal("gone"),
    password: () => __refusal("password"),
    error: text => __refusal("error", String(text ?? "")),
    retry: (secs, text) => __refusal("retry", String(text ?? ""), Math.max(0, Math.round(Number(secs) || 0))),
};
"#;

fn build_req(method: &str, addr: &str, form_json: &str, opts_json: &str) -> Result<Req, String> {
    let opts: Json = serde_json::from_str(opts_json).unwrap_or_default();
    let mut req = if method == "POST" {
        let body = if !opts["json"].is_null() {
            Body::Json(opts["json"].clone())
        } else {
            let form: Json = serde_json::from_str(form_json).unwrap_or(Json::Null);
            match form {
                Json::Array(arr) => {
                    let pairs = arr
                        .into_iter()
                        .filter_map(|p| {
                            let a = p.as_array()?;
                            Some((a.first()?.as_str()?.to_string(), json_to_str(a.get(1)?)))
                        })
                        .collect();
                    Body::Form(pairs)
                }
                Json::Object(map) => {
                    let pairs = map.into_iter().map(|(k, v)| (k, json_to_str(&v))).collect();
                    Body::Form(pairs)
                }
                _ => Body::None,
            }
        };
        Req::post(addr, body)
    } else {
        Req::get(addr)
    };
    if let Some(headers) = opts["headers"].as_object() {
        for (k, v) in headers {
            req = req.header(k, json_to_str(v));
        }
    }
    if opts["follow"].as_bool() == Some(false) {
        req = req.no_follow();
    }
    if opts["headersOnly"].as_bool() == Some(true) {
        req = req.headers_only();
    }
    Ok(req)
}

fn json_to_str(v: &Json) -> String {
    match v {
        Json::String(s) => s.clone(),
        Json::Null => String::new(),
        other => other.to_string(),
    }
}

fn format_caught(ctx: &Ctx<'_>, err: CaughtError<'_>, clock: &ComputeClock) -> String {
    if let Some(reason) = clock.interrupt_reason() {
        return reason.to_string();
    }
    match err {
        CaughtError::Exception(ex) if ex.message().as_deref() == Some("out of memory") => "The site's answer was too large to read".into(),
        CaughtError::Exception(ex) => ex.message().unwrap_or_else(|| format!("{ex}")),
        CaughtError::Value(v) => value_message(ctx, &v),
        CaughtError::Error(e) => e.to_string(),
    }
}

fn caught_to_refusal(ctx: &Ctx<'_>, err: CaughtError<'_>, clock: &ComputeClock) -> Refusal {
    if let Some(reason) = clock.interrupt_reason() {
        return Refusal::Other(reason.to_string());
    }
    let val_opt: Option<Value<'_>> = match &err {
        CaughtError::Exception(ex) => Some(ex.as_value().clone()),
        CaughtError::Value(v) => Some(v.clone()),
        CaughtError::Error(_) => None,
    };
    if let Some(val) = val_opt {
        if let Some(obj) = val.as_object() {
            if let Ok(r_val) = obj.get::<_, Object<'_>>("refusal") {
                let kind: String = r_val.get("kind").unwrap_or_default();
                let text: String = r_val.get("text").unwrap_or_default();
                let secs: u32 = r_val.get("seconds").unwrap_or(0);
                return match kind.as_str() {
                    "gone" => Refusal::Gone,
                    "password" => Refusal::Password,
                    "retry" => Refusal::Retry(secs, text),
                    _ => Refusal::Other(text),
                };
            }
        }
    }
    Refusal::Other(format_caught(ctx, err, clock))
}

fn value_message(ctx: &Ctx<'_>, v: &Value<'_>) -> String {
    if let Some(obj) = v.as_object() {
        if let Ok(msg) = obj.get::<_, String>("message") {
            return msg;
        }
    }
    let _ = ctx;
    format!("{v:?}")
}

/// Convert the JSON returned by `list(url, password)` into a `Listing`.
pub fn parse_listing(v: Json) -> Result<Listing, Refusal> {
    let obj = v.as_object().ok_or_else(|| Refusal::Other("Host script returned invalid listing".into()))?;
    let package = obj.get("package").and_then(Json::as_str).map(str::to_string);
    let files = obj
        .get("files")
        .and_then(Json::as_array)
        .into_iter()
        .flatten()
        .filter_map(|f| {
            let o = f.as_object()?;
            Some(HostFile {
                page: o.get("page")?.as_str()?.to_string(),
                name: o.get("name").and_then(Json::as_str).map(str::to_string),
                size: o.get("size").and_then(Json::as_u64),
                size_precision: super::size_labels::from_json(o),
                folder: o
                    .get("folder")
                    .and_then(Json::as_array)
                    .into_iter()
                    .flatten()
                    .filter_map(|s| s.as_str().map(str::to_string))
                    .collect(),
                gone: o.get("gone").and_then(Json::as_bool).unwrap_or(false),
            })
        })
        .collect();
    let folders = obj
        .get("folders")
        .and_then(Json::as_array)
        .into_iter()
        .flatten()
        .filter_map(|f| {
            let a = f.as_array()?;
            Some((a.first()?.as_str()?.to_string(), a.get(1)?.as_str()?.to_string()))
        })
        .collect();
    let links = obj
        .get("links")
        .and_then(Json::as_array)
        .into_iter()
        .flatten()
        .filter_map(|s| s.as_str().map(str::to_string))
        .collect();
    Ok(Listing { package, files, folders, links })
}

/// Convert the JSON returned by `direct(url, password)` into a `Direct`.
pub fn parse_direct(v: Json) -> Result<Direct, Refusal> {
    let obj = v.as_object().ok_or_else(|| Refusal::Other("Host script returned invalid direct link".into()))?;
    let url = obj
        .get("url")
        .and_then(Json::as_str)
        .filter(|s| Url::parse(s).is_ok_and(|u| matches!(u.scheme(), "http" | "https")))
        .ok_or_else(|| Refusal::Other("Host script did not return a download link".into()))?
        .to_string();
    let headers = obj
        .get("headers")
        .and_then(Json::as_object)
        .into_iter()
        .flatten()
        .map(|(k, v)| (k.clone(), json_to_str(v)))
        .collect();
    let connections = obj.get("connections").and_then(Json::as_u64).map(|n| n.min(255) as u8);
    let name = obj.get("name").and_then(Json::as_str).map(str::to_string);
    Ok(Direct { url, headers, connections, name })
}
