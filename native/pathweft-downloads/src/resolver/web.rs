//! The resolver's HTTP (DL-13): one cookie jar per resolve, redirects followed by hand, page size and
//! time limits, Byparr for challenge pages, and no way from a public page to this PC or the local network.

use crate::mega::nodes::Lists;
use crate::modules::byparr::{ByparrCookie, parse_byparr_response};
use async_trait::async_trait;
use serde_json::{Value, json};
use std::collections::HashMap;
use std::net::{IpAddr, SocketAddr};
use std::sync::{Arc, Mutex};
use std::time::Duration;
use url::Url;

pub const USER_AGENT: &str =
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";
const MAX_REDIRECTS: usize = 10;
pub const MAX_PAGE: usize = 8 * 1024 * 1024;
const REQUEST_TIMEOUT: Duration = Duration::from_secs(20);

#[derive(Debug, Clone, Default)]
pub enum Body {
    #[default]
    None,
    Form(Vec<(String, String)>),
    Json(Value),
    /// Content type and bytes.
    Raw(String, Vec<u8>),
}

/// How much of the answer is wanted.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Read {
    /// Up to the request's limit.
    Page,
    /// The headers; the body only when it is a page (text), so a file is never downloaded here.
    PageOrHeaders,
    /// The headers of a file's own address. Byparr's browser never opens it: a 403 there is a link that no longer works.
    Headers,
}

#[derive(Debug, Clone)]
pub struct Req {
    pub method: &'static str,
    pub url: String,
    pub headers: Vec<(String, String)>,
    pub body: Body,
    pub follow: bool,
    pub read: Read,
    /// The most of the body that is read, in bytes.
    pub limit: usize,
}

impl Req {
    pub fn get(url: impl Into<String>) -> Self {
        Self { method: "GET", url: url.into(), headers: Vec::new(), body: Body::None, follow: true, read: Read::Page, limit: MAX_PAGE }
    }
    pub fn post(url: impl Into<String>, body: Body) -> Self {
        Self { method: "POST", body, ..Self::get(url) }
    }
    /// The headers alone: for a link that looks like a file, so no download is started and cut off.
    pub fn head(url: impl Into<String>) -> Self {
        Self { method: "HEAD", read: Read::PageOrHeaders, ..Self::get(url) }
    }
    pub fn header(mut self, name: &str, value: impl Into<String>) -> Self {
        self.headers.push((name.to_string(), value.into()));
        self
    }
    pub fn no_follow(mut self) -> Self {
        self.follow = false;
        self
    }
    pub fn headers_only(mut self) -> Self {
        self.read = Read::PageOrHeaders;
        self
    }
    /// For an answer that may be longer than a page.
    pub fn up_to(mut self, limit: usize) -> Self {
        self.limit = limit;
        self
    }
    pub fn file_headers(mut self) -> Self {
        self.read = Read::Headers;
        self
    }
}

#[derive(Debug, Clone, Default)]
pub struct Resp {
    pub status: u16,
    /// The address after redirects.
    pub url: String,
    /// Names in lower case.
    pub headers: Vec<(String, String)>,
    pub body: Vec<u8>,
    /// The body was longer than the request's limit and is cut off.
    pub cut: bool,
}

impl Resp {
    pub fn header(&self, name: &str) -> Option<&str> {
        self.headers.iter().find(|(n, _)| n.eq_ignore_ascii_case(name)).map(|(_, v)| v.as_str())
    }
    pub fn text(&self) -> String {
        String::from_utf8_lossy(&self.body).into_owned()
    }
    pub fn json(&self) -> Result<Value, String> {
        serde_json::from_slice(&self.body).map_err(|_| format!("The site's answer could not be read (HTTP {})", self.status))
    }
    pub fn ok(&self) -> bool {
        (200..300).contains(&self.status)
    }
    pub fn gone(&self) -> bool {
        matches!(self.status, 404 | 410)
    }
    pub fn attachment(&self) -> bool {
        self.header("content-disposition").is_some_and(|d| d.split(';').next().is_some_and(|kind| kind.trim().eq_ignore_ascii_case("attachment")))
    }

    /// A file rather than something to read: by its headers, or by its first bytes when a site calls everything a page.
    pub fn is_file(&self) -> bool {
        if self.attachment() {
            return true;
        }
        let kind = self.header("content-type").unwrap_or("").to_ascii_lowercase();
        let read = ["text/", "json", "xml", "javascript", "mpegurl", "image/", "x-www-form-urlencoded"];
        !kind.is_empty() && !read.iter().any(|r| kind.contains(r)) || !kind.contains("image/") && self.body.iter().take(512).any(|b| *b == 0)
    }
}

/// What the resolvers see of the network; the unit tests answer it from recorded pages.
#[async_trait]
pub trait Web: Send + Sync {
    async fn send(&self, req: Req) -> Result<Resp, String>;
    /// The value of a cookie that would be sent to this address.
    fn cookie(&self, url: &str, name: &str) -> Option<String>;
    fn set_cookie(&self, url: &str, name: &str, value: &str);
    /// The whole Cookie header for this address, for the engine's download of a link.
    fn cookie_header(&self, url: &str) -> Option<String>;
    /// The user agent the host accepted (Byparr's after a challenge).
    fn user_agent(&self, url: &str) -> String;
    /// Mega's folder lists of the last minutes, and how old one may be (MEGA-R7).
    fn folder_lists(&self) -> Option<(&Arc<Lists>, Duration)> {
        None
    }
}

#[derive(Debug, Clone)]
struct Cookie {
    name: String,
    value: String,
    domain: String,
    /// Sent to subdomains too.
    wide: bool,
    path: String,
    secure: bool,
}

#[derive(Default)]
struct Jar {
    cookies: Vec<Cookie>,
    agents: HashMap<String, String>,
}

impl Jar {
    fn put(&mut self, cookie: Cookie) {
        self.cookies.retain(|c| !(c.name == cookie.name && c.domain == cookie.domain && c.path == cookie.path));
        if !cookie.value.is_empty() {
            self.cookies.push(cookie);
        }
    }

    /// A Set-Cookie header; one for a domain the host does not belong to is ignored.
    fn parse(&mut self, url: &Url, header: &str) {
        let mut parts = header.split(';');
        let Some((name, value)) = parts.next().and_then(|p| p.split_once('=')) else { return };
        let host = url.host_str().unwrap_or("").to_ascii_lowercase();
        let mut c = Cookie { name: name.trim().into(), value: value.trim().into(), domain: host.clone(), wide: false, path: "/".into(), secure: false };
        let mut expired = false;
        for part in parts {
            let (k, v) = part.split_once('=').unwrap_or((part, ""));
            match k.trim().to_ascii_lowercase().as_str() {
                "domain" => {
                    let d = v.trim().trim_start_matches('.').to_ascii_lowercase();
                    if d.contains('.') && (host == d || host.ends_with(&format!(".{d}"))) {
                        c.domain = d;
                        c.wide = true;
                    } else if !d.is_empty() && d != host {
                        return;
                    }
                }
                "path" if v.trim().starts_with('/') => c.path = v.trim().into(),
                "secure" => c.secure = true,
                "max-age" => expired = v.trim().parse::<i64>().is_ok_and(|n| n <= 0),
                _ => {}
            }
        }
        if expired {
            c.value.clear();
        }
        if !c.name.is_empty() {
            self.put(c);
        }
    }

    fn matching(&self, url: &Url) -> impl Iterator<Item = &Cookie> {
        let host = url.host_str().unwrap_or("").to_ascii_lowercase();
        let path = url.path().to_string();
        let https = url.scheme() == "https";
        self.cookies.iter().filter(move |c| {
            (host == c.domain || c.wide && host.ends_with(&format!(".{}", c.domain))) && path.starts_with(&c.path) && (https || !c.secure)
        })
    }

    fn header(&self, url: &Url) -> Option<String> {
        let pairs: Vec<String> = self.matching(url).map(|c| format!("{}={}", c.name, c.value)).collect();
        (!pairs.is_empty()).then(|| pairs.join("; "))
    }
}

/// An address on this PC or a local network.
pub fn is_private(ip: IpAddr) -> bool {
    match ip {
        IpAddr::V4(v) => {
            let o = v.octets();
            v.is_private() || v.is_loopback() || v.is_link_local() || v.is_unspecified() || v.is_broadcast() || v.is_multicast() || o[0] == 100 && (64..128).contains(&o[1]) || o[0] == 0
        }
        IpAddr::V6(v) => {
            v.to_ipv4_mapped().is_some_and(|m| is_private(IpAddr::V4(m))) || v.is_loopback() || v.is_unspecified() || v.is_multicast() || (v.segments()[0] & 0xfe00) == 0xfc00 || (v.segments()[0] & 0xffc0) == 0xfe80
        }
    }
}

/// A host written as a private address or a name only a local network knows. Names that resolve to one are
/// refused when connecting (PublicOnly).
pub fn is_private_host(url: &Url) -> bool {
    match url.host() {
        Some(url::Host::Ipv4(v)) => is_private(IpAddr::V4(v)),
        Some(url::Host::Ipv6(v)) => is_private(IpAddr::V6(v)),
        Some(url::Host::Domain(d)) => {
            let d = d.trim_end_matches('.').to_ascii_lowercase();
            !d.contains('.') || d.ends_with(".local") || d.ends_with(".localhost") || d.ends_with(".lan") || d.ends_with(".home.arpa") || d.ends_with(".internal")
        }
        None => true,
    }
}

/// Resolves names to public addresses only, except an optional configured proxy host (DL-20).
struct PublicOnly {
    proxy_host: Option<String>,
}

impl reqwest::dns::Resolve for PublicOnly {
    fn resolve(&self, name: reqwest::dns::Name) -> reqwest::dns::Resolving {
        let allow_private = self
            .proxy_host
            .as_deref()
            .is_some_and(|h| name.as_str().eq_ignore_ascii_case(h));
        Box::pin(async move {
            let found: Vec<SocketAddr> = tokio::net::lookup_host((name.as_str(), 0))
                .await?
                .filter(|a| allow_private || !is_private(a.ip()))
                .collect();
            if found.is_empty() {
                return Err("the name has no public address".into());
            }
            Ok(Box::new(found.into_iter()) as reqwest::dns::Addrs)
        })
    }
}

/// Proxy configuration for resolver and TorBox HTTP clients (DL-20).
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct ProxyConfig {
    pub enabled: bool,
    pub address: String,
    pub user: String,
    pub password: Option<String>,
    pub bypass: Vec<String>,
}

/// Why a proxy address cannot be used, for the engine and the resolver alike.
pub fn proxy_address_problem(address: &str) -> Option<&'static str> {
    if Url::parse(address).is_ok_and(|u| !u.username().is_empty() || u.password().is_some()) {
        // It would end up in the engine's session file.
        Some("The proxy's user name and password belong in their own fields, not in the address")
    } else if address.is_empty() || aria2_protocol::proxy::ProxyUrl::parse(address).is_err() {
        Some("The proxy address is not usable")
    } else {
        None
    }
}

/// The connections every resolve shares.
#[derive(Clone)]
pub struct Clients {
    any: reqwest::Client,
    public: reqwest::Client,
    byparr: reqwest::Client,
    /// A proxy is in use: it resolves the names, not `PublicOnly`.
    proxied: bool,
    /// When proxy is enabled but unusable, every non-loopback request is refused with this message.
    proxy_error: Option<String>,
    /// Verification only (testing.rs): host name → loopback address that answers for it.
    routes: Arc<HashMap<String, String>>,
    lists: Arc<Lists>,
}

impl Clients {
    pub fn new(routes: HashMap<String, String>) -> Result<Self, String> {
        Self::new_with_proxy(routes, None)
    }

    pub fn new_with_proxy(
        routes: HashMap<String, String>,
        proxy: Option<ProxyConfig>,
    ) -> Result<Self, String> {
        let mut proxy_error: Option<String> = None;
        let mut proxy_host: Option<String> = None;
        let reqwest_proxy = match proxy {
            Some(cfg) if cfg.enabled => {
                let addr = cfg.address.trim();
                if let Some(problem) = proxy_address_problem(addr) {
                    proxy_error = Some(problem.to_string());
                    None
                } else {
                    match reqwest::Proxy::all(addr) {
                        Ok(mut p) => {
                            proxy_host = Url::parse(addr)
                                .ok()
                                .and_then(|u| u.host_str().map(str::to_ascii_lowercase));
                            if !cfg.user.trim().is_empty() {
                                p = p.basic_auth(cfg.user.trim(), cfg.password.as_deref().unwrap_or(""));
                            }
                            let mut no_proxy_list = vec!["localhost".to_string(), "127.0.0.1".to_string(), "::1".to_string()];
                            for host in &cfg.bypass {
                                let h = host.trim();
                                if !h.is_empty() {
                                    no_proxy_list.push(h.to_string());
                                }
                            }
                            if let Some(np) = reqwest::NoProxy::from_string(&no_proxy_list.join(",")) {
                                p = p.no_proxy(Some(np));
                            }
                            Some(p)
                        }
                        Err(_) => {
                            proxy_error = Some("The proxy address is not usable".to_string());
                            None
                        }
                    }
                }
            }
            _ => None,
        };
        let base = || {
            let mut b = reqwest::Client::builder()
                .redirect(reqwest::redirect::Policy::none())
                .connect_timeout(REQUEST_TIMEOUT)
                .read_timeout(REQUEST_TIMEOUT);
            if let Some(p) = reqwest_proxy.clone() {
                b = b.proxy(p);
            }
            b
        };
        let fail = |e: reqwest::Error| format!("failed to build the resolver's HTTP client: {e}");
        Ok(Self {
            any: base().build().map_err(fail)?,
            public: base().dns_resolver(Arc::new(PublicOnly { proxy_host })).build().map_err(fail)?,
            byparr: reqwest::Client::builder().no_proxy().timeout(Duration::from_secs(70)).build().map_err(fail)?,
            proxied: reqwest_proxy.is_some(),
            proxy_error,
            routes: Arc::new(routes),
            lists: Arc::default(),
        })
    }
}

pub struct RealWeb {
    clients: Clients,
    /// Byparr's address when it is on (DL-07).
    byparr: Option<String>,
    /// Links that came from a public page: private addresses are refused.
    public_only: bool,
    jar: Arc<Mutex<Jar>>,
    /// The name of the last request, when it gave no usable address (DL-32).
    unresolved: Arc<Mutex<Option<String>>>,
    /// How old a kept folder list may be.
    keep: Duration,
}

impl RealWeb {
    pub fn new(clients: Clients, byparr: Option<String>) -> Self {
        Self { clients, byparr, public_only: false, jar: Arc::default(), unresolved: Arc::default(), keep: Duration::ZERO }
    }

    pub fn keeping(self, keep: Duration) -> Self {
        Self { keep, ..self }
    }

    /// The same session (cookies) for links found on a public page.
    pub fn public(&self) -> Self {
        Self { clients: self.clients.clone(), byparr: self.byparr.clone(), public_only: true, jar: Arc::clone(&self.jar), unresolved: Arc::clone(&self.unresolved), keep: self.keep }
    }

    /// DL-13: whether an address, by itself or by what its name stands for, is on the internet. None: the name is not known here.
    async fn is_public(&self, url: &Url) -> Option<bool> {
        if self.is_test_target(url) {
            return Some(true);
        }
        if is_private_host(url) {
            return Some(false);
        }
        let (host, port) = (url.host_str().unwrap_or(""), url.port_or_known_default().unwrap_or(443));
        let found: Vec<SocketAddr> = tokio::net::lookup_host((host.trim_matches(['[', ']']), port)).await.ok()?.collect();
        (!found.is_empty()).then(|| found.iter().all(|a| !is_private(a.ip())))
    }

    /// DL-32: the name whose last request found no usable address.
    pub fn unresolved(&self) -> Option<String> {
        self.unresolved.lock().unwrap_or_else(|e| e.into_inner()).clone()
    }

    fn note_name(&self, name: Option<String>) {
        *self.unresolved.lock().unwrap_or_else(|e| e.into_inner()) = name;
    }

    /// A name that gets no address, or only 0.0.0.0 as DNS filters answer for what they block, is noted.
    async fn note_if_unresolved(&self, url: &Url) -> bool {
        let name = unresolved_name(url).await;
        let noted = name.is_some();
        self.note_name(name);
        noted
    }

    /// DL-13: a link a host gave for a file must not reach this PC or the local network, also when the engine opens it.
    pub async fn refuse_private(&self, address: &str) -> Result<(), String> {
        let url = Url::parse(address).map_err(|_| "Not a usable address".to_string())?;
        let public = self.is_public(&url).await;
        if public != Some(true) && !is_private_host(&url) && self.note_if_unresolved(&url).await {
            return Err("The site could not be reached".into());
        }
        match public {
            Some(false) => Err("The link points at this PC or the local network".into()),
            None if self.clients.proxied => Err("The link's name has no public address".into()),
            _ => Ok(()),
        }
    }

    /// The server on this PC that answers for the made-up hosts of a check; there is none outside the checks.
    fn is_test_target(&self, url: &Url) -> bool {
        self.clients.routes.values().any(|base| Url::parse(base).is_ok_and(|b| b.origin() == url.origin()))
    }

    fn jar(&self) -> std::sync::MutexGuard<'_, Jar> {
        self.jar.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn agent(&self, url: &Url) -> String {
        url.host_str().and_then(|h| self.jar().agents.get(h).cloned()).unwrap_or_else(|| USER_AGENT.to_string())
    }

    async fn once(&self, method: &str, url: &Url, req: &Req, with_body: bool) -> Result<(reqwest::Response, bool), String> {
        self.note_name(None);
        let route = url.host_str().and_then(|h| self.clients.routes.get(h)).cloned();
        if route.is_none() {
            if let Some(err) = &self.clients.proxy_error {
                return Err(err.clone());
            }
        }
        let guarded = self.public_only && route.is_none() && !self.is_test_target(url);
        if guarded && is_private_host(url) {
            return Err("The link points at this PC or the local network".into());
        }
        if guarded && self.clients.proxied && self.is_public(url).await != Some(true) {
            // DL-13: a page's link must not reach the local network through the proxy either. A name this PC cannot resolve is not
            // opened: the proxy might know a private address for it.
            self.note_if_unresolved(url).await;
            return Err("The link's name has no public address".into());
        }
        let client = if guarded { &self.clients.public } else { &self.clients.any };
        let address = match &route {
            Some(base) => {
                let tail = &url[url::Position::BeforePath..url::Position::AfterQuery];
                format!("{base}{tail}")
            }
            None => url[..url::Position::AfterQuery].to_string(),
        };
        let verb = reqwest::Method::from_bytes(method.as_bytes()).map_err(|_| "bad method".to_string())?;
        let mut r = client.request(verb, address);
        let has = |name: &str| req.headers.iter().any(|(n, _)| n.eq_ignore_ascii_case(name));
        if !has("user-agent") {
            r = r.header("User-Agent", self.agent(url));
        }
        if !has("accept") {
            r = r.header("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        }
        if !has("accept-language") {
            r = r.header("Accept-Language", "en-US,en;q=0.8");
        }
        r = r.header("Accept-Encoding", "identity");
        if route.is_some() {
            r = r.header("X-Pathweft-Host", url.host_str().unwrap_or(""));
        }
        for (n, v) in &req.headers {
            r = r.header(n.as_str(), v.as_str());
        }
        if !has("cookie") {
            if let Some(c) = self.jar().header(url) {
                r = r.header("Cookie", c);
            }
        }
        if with_body {
            r = match &req.body {
                Body::None => r,
                Body::Form(fields) => {
                    let text = url::form_urlencoded::Serializer::new(String::new()).extend_pairs(fields).finish();
                    r.header("Content-Type", "application/x-www-form-urlencoded").body(text)
                }
                Body::Json(v) => r.header("Content-Type", "application/json").body(v.to_string()),
                // reqwest tells no length for nothing at all, and a site may refuse that (411): Mega's changes of a folder are asked so.
                Body::Raw(kind, bytes) if bytes.is_empty() => r.header("Content-Type", kind.as_str()).header("Content-Length", "0"),
                Body::Raw(kind, bytes) => r.header("Content-Type", kind.as_str()).body(bytes.clone()),
            };
        }
        let resp = match r.send().await {
            Ok(resp) => resp,
            Err(e) => {
                if e.is_connect() && route.is_none() && !self.clients.proxied {
                    self.note_if_unresolved(url).await;
                }
                return Err(describe(&e));
            }
        };
        for v in resp.headers().get_all("set-cookie") {
            if let Ok(s) = v.to_str() {
                self.jar().parse(url, s);
            }
        }
        let location = resp.status().is_redirection() && resp.headers().contains_key("location");
        Ok((resp, location))
    }

    /// DL-07 for pages: the page as Byparr's browser got it; its cookies and user agent stay for this host.
    async fn through_byparr(&self, url: &Url) -> Result<Resp, String> {
        let Some(address) = &self.byparr else { return Err("Byparr is off".into()) };
        let body = json!({ "cmd": "request.get", "url": url.as_str(), "maxTimeout": 60000 });
        let answer = self.clients.byparr.post(format!("{}/v1", address.trim_end_matches('/'))).body(body.to_string()).header("Content-Type", "application/json");
        let text = answer.send().await.map_err(|_| "Byparr unreachable".to_string())?.text().await.map_err(|_| "Byparr unreachable".to_string())?;
        let parsed = parse_byparr_response(&text)?;
        if !parsed.status.eq_ignore_ascii_case("ok") {
            return Err(if parsed.message.trim().is_empty() { "Byparr could not open the page".into() } else { parsed.message });
        }
        let raw: Value = serde_json::from_str(&text).unwrap_or_default();
        let solution = parsed.solution.ok_or("Byparr returned no solution")?;
        let host = url.host_str().unwrap_or("").to_string();
        let mut jar = self.jar();
        for ByparrCookie { name, value, domain } in solution.cookies {
            let d = domain.trim_start_matches('.').to_ascii_lowercase();
            if d.is_empty() || host == d || host.ends_with(&format!(".{d}")) {
                let domain = if d.is_empty() { host.clone() } else { d };
                jar.put(Cookie { name, value, domain, wide: true, path: "/".into(), secure: false });
            }
        }
        if !solution.user_agent.trim().is_empty() {
            jar.agents.insert(host, solution.user_agent);
        }
        let page = &raw["solution"];
        Ok(Resp {
            status: page["status"].as_u64().unwrap_or(200) as u16,
            url: page["url"].as_str().unwrap_or(url.as_str()).to_string(),
            headers: vec![("content-type".into(), "text/html".into())],
            body: page["response"].as_str().unwrap_or("").as_bytes().to_vec(),
            cut: false,
        })
    }
}

/// The address's name when it stands for no usable address here (DL-32); None for a usable one and for a bare number.
pub async fn unresolved_name(url: &Url) -> Option<String> {
    let Some(url::Host::Domain(name)) = url.host() else { return None };
    let found: Vec<SocketAddr> = match tokio::net::lookup_host((name, url.port_or_known_default().unwrap_or(443))).await {
        Ok(found) => found.collect(),
        Err(_) => Vec::new(),
    };
    found.iter().all(|a| a.ip().is_unspecified()).then(|| name.trim_end_matches('.').to_ascii_lowercase())
}

fn describe(e: &reqwest::Error) -> String {
    // The address is left out: it goes to logs and to other programs' answers (DL-09).
    if e.is_timeout() {
        "The site did not answer in time".into()
    } else if e.is_connect() {
        "The site could not be reached".into()
    } else {
        "The connection to the site failed".into()
    }
}

/// A page rather than a file: what is worth reading when only the headers were asked for.
pub fn is_page(resp: &Resp) -> bool {
    let kind = resp.header("content-type").unwrap_or("").to_ascii_lowercase();
    kind.contains("text/html") || kind.contains("application/xhtml+xml")
}

#[async_trait]
impl Web for RealWeb {
    fn folder_lists(&self) -> Option<(&Arc<Lists>, Duration)> {
        Some((&self.clients.lists, self.keep))
    }

    async fn send(&self, req: Req) -> Result<Resp, String> {
        let mut url = Url::parse(&req.url).map_err(|_| "Not a usable address".to_string())?;
        let mut method = req.method.to_string();
        let mut with_body = true;
        let from_public = !is_private_host(&url);
        for _ in 0..=MAX_REDIRECTS {
            if !matches!(url.scheme(), "http" | "https") {
                return Err("The site leads to an address that is not a web address".into());
            }
            let (mut resp, redirect) = self.once(&method, &url, &req, with_body).await?;
            if redirect && req.follow {
                let to = resp.headers().get("location").and_then(|v| v.to_str().ok()).unwrap_or("");
                let next = url.join(to).map_err(|_| "The site leads to an unusable address".to_string())?;
                if matches!(resp.status().as_u16(), 301..=303) && method != "HEAD" {
                    method = "GET".into();
                    with_body = false;
                }
                if from_public && is_private_host(&next) && !self.clients.routes.contains_key(next.host_str().unwrap_or("")) {
                    return Err("The site leads to this PC or the local network".into());
                }
                url = next;
                continue;
            }
            let mut out = Resp {
                status: resp.status().as_u16(),
                url: url.to_string(),
                headers: resp.headers().iter().map(|(n, v)| (n.as_str().to_string(), String::from_utf8_lossy(v.as_bytes()).into_owned())).collect(),
                ..Default::default()
            };
            if matches!(out.status, 403 | 429 | 503) && req.method == "GET" && req.read != Read::Headers && self.byparr.is_some() && !self.clients.routes.contains_key(url.host_str().unwrap_or("")) {
                return self.through_byparr(&url).await;
            }
            if !out.ok() && out.header("cf-mitigated") == Some("challenge") {
                return Err("The site wants to check your browser first".into());
            }
            // A form may answer with the file itself: it is the engine that downloads it.
            let file = out.is_file()
                && out.header("content-length").and_then(|n| n.parse::<usize>().ok()).is_some_and(|n| n > req.limit);
            if req.read == Read::Page && !file || req.read == Read::PageOrHeaders && is_page(&out) {
                while let Some(chunk) = resp.chunk().await.map_err(|e| describe(&e))? {
                    let room = req.limit - out.body.len();
                    out.body.extend_from_slice(&chunk[..chunk.len().min(room)]);
                    if chunk.len() > room {
                        out.cut = true;
                        break;
                    }
                }
            }
            return Ok(out);
        }
        Err("The site keeps redirecting".into())
    }

    fn cookie(&self, url: &str, name: &str) -> Option<String> {
        let url = Url::parse(url).ok()?;
        self.jar().matching(&url).find(|c| c.name == name).map(|c| c.value.clone())
    }

    fn set_cookie(&self, url: &str, name: &str, value: &str) {
        let Ok(url) = Url::parse(url) else { return };
        let domain = url.host_str().unwrap_or("").to_ascii_lowercase();
        self.jar().put(Cookie { name: name.into(), value: value.into(), domain, wide: true, path: "/".into(), secure: false });
    }

    fn cookie_header(&self, url: &str) -> Option<String> {
        self.jar().header(&Url::parse(url).ok()?)
    }

    fn user_agent(&self, url: &str) -> String {
        Url::parse(url).map(|u| self.agent(&u)).unwrap_or_else(|_| USER_AGENT.to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn private_addresses_and_names() {
        for (address, private) in [
            ("http://127.0.0.1/a", true), ("http://[::1]/a", true), ("http://192.168.1.1/", true), ("http://10.2.3.4/", true), ("http://100.64.0.9/", true),
            ("http://169.254.1.1/", true), ("http://router/", true), ("http://nas.local/", true), ("http://[::ffff:127.0.0.1]/", true), ("http://localhost:80/", true),
            ("http://example.com/", false), ("http://8.8.8.8/", false), ("http://[2606:4700::1]/", false),
        ] {
            assert_eq!(is_private_host(&Url::parse(address).unwrap()), private, "{address}");
        }
    }

    #[tokio::test]
    async fn a_hosts_link_never_points_home() {
        let _ = rustls::crypto::ring::default_provider().install_default();
        let web = |routes: &[(&str, &str)]| RealWeb::new(Clients::new(routes.iter().map(|(h, b)| (h.to_string(), b.to_string())).collect()).unwrap(), None).public();
        let real = web(&[]);
        for address in ["http://127.0.0.1:81/f", "http://192.168.1.1/f", "http://nas.local/f", "http://localhost/f", "not an address"] {
            assert!(real.refuse_private(address).await.is_err(), "{address}");
            assert!(real.send(Req::get(address)).await.is_err(), "{address}");
        }
        assert!(real.refuse_private("https://8.8.8.8/f").await.is_ok());
        let test = web(&[("host.example", "http://127.0.0.1:81")]);
        assert!(test.refuse_private("http://127.0.0.1:81/f").await.is_ok());
        assert!(test.refuse_private("http://127.0.0.1:82/f").await.is_err());
    }

    #[tokio::test]
    async fn a_name_without_an_address_is_noted_until_the_next_request() {
        let _ = rustls::crypto::ring::default_provider().install_default();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let port = listener.local_addr().unwrap().port();
        tokio::spawn(async move {
            while let Ok((mut s, _)) = listener.accept().await {
                use tokio::io::{AsyncReadExt, AsyncWriteExt};
                let mut asked = [0u8; 4096];
                let n = s.read(&mut asked).await.unwrap_or(0);
                let asked = String::from_utf8_lossy(&asked[..n]).to_ascii_lowercase();
                let status = if asked.starts_with("post") && !asked.contains("content-length: 0") { "411 Length Required" } else { "200 OK" };
                let _ = s.write_all(format!("HTTP/1.1 {status}\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok").as_bytes()).await;
            }
        });
        let web = RealWeb::new(Clients::new(HashMap::from([("there.example".to_string(), format!("http://127.0.0.1:{port}"))])).unwrap(), None);
        let page = web.public();
        let refused = page.send(Req::get("https://Files.Blocked-Fixture.invalid/f")).await.err().unwrap();
        assert_eq!(web.unresolved().as_deref(), Some("files.blocked-fixture.invalid"));
        assert!(!refused.contains("fixture"), "{refused}");
        assert!(page.send(Req::get("https://there.example/")).await.is_ok());
        // Sending nothing has a length too.
        assert_eq!(page.send(Req::post("https://there.example/", Body::Raw("text/plain".into(), Vec::new()))).await.unwrap().status, 200);
        assert_eq!(web.unresolved(), None);
        // a server that is off is not a name without an address
        assert!(web.send(Req::get("http://127.0.0.1:1/")).await.is_err() && web.unresolved().is_none());
        assert_eq!(unresolved_name(&Url::parse("http://localhost/").unwrap()).await, None);
    }

    #[test]
    fn cookies_stay_with_their_host() {
        let mut jar = Jar::default();
        let host = Url::parse("https://dl.example.com/file/1").unwrap();
        jar.parse(&host, "a=1; Domain=.example.com; Path=/");
        jar.parse(&host, "b=2");
        jar.parse(&host, "evil=3; Domain=other.org");
        jar.parse(&host, "tld=4; Domain=com");
        assert_eq!(jar.header(&host).as_deref(), Some("a=1; b=2"));
        assert_eq!(jar.header(&Url::parse("https://www.example.com/").unwrap()).as_deref(), Some("a=1"));
        assert_eq!(jar.header(&Url::parse("https://example.org/").unwrap()), None);
        jar.parse(&host, "a=x; Domain=example.com; Max-Age=0");
        assert_eq!(jar.header(&host).as_deref(), Some("b=2"));
    }
}
