//! Links in text and pages, and the names of files and packages (DL-13). After JDownloader's
//! jd/parser/html/HTMLParser.java, jd/plugins/hoster/DirectHTTP.java (ENDINGS), LinkCrawlerDeepInspector.java
//! and LinknameCleaner.java (https://jdownloader.org, revision of 2026-12-22).

use super::web::Resp;
use aria2_protocol::bittorrent::magnet::PRIVATE_MARK;
use regex::Regex;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::sync::LazyLock;
use url::Url;

fn rx(p: &str) -> Regex {
    Regex::new(p).expect("valid pattern")
}

static PLAIN: LazyLock<Regex> = LazyLock::new(|| rx(r#"(?i)(?:https?|ftp|sftp)://[^\s<>"'`\\|{}^]+|magnet:\?[^\s<>"'`\\]+|\b(?:mega:/*(?:#|f?enc\d*\?|(?:file|folder|embed)/)|chrome://mega/content/secure\.html#)[^\s<>"'`\\|{}^]+"#));
static ATTRIBUTE: LazyLock<Regex> =
    LazyLock::new(|| rx(r#"(?is)\b(?:href|src|action|data-[\w-]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'<>]+))"#));
static BASE: LazyLock<Regex> = LazyLock::new(|| rx(r#"(?is)<\s*base\b[^>]*?\bhref\s*=\s*["']?([^"'\s>]+)"#));
static BBCODE: LazyLock<Regex> = LazyLock::new(|| rx(r"(?is)\[(?:url|link)(?:=[^\]]*)?\](.*?)\[/(?:url|link)\]"));
static CODED: LazyLock<Regex> = LazyLock::new(|| rx(r"[A-Za-z0-9+/_-]{24,}={0,2}"));
static HEXED: LazyLock<Regex> = LazyLock::new(|| rx(r"\b(?:[0-9a-fA-F]{2}){14,}\b"));
static TITLE: LazyLock<Regex> = LazyLock::new(|| rx(r"(?is)<title[^>]*>(.*?)</title>"));
static ENDING: LazyLock<Regex> = LazyLock::new(|| {
    rx(r"(?i)\.(?:3gp|7zip|7z|abr|ac3|ace|aiff|aifc|aif|ai|au|avi|avif|appimage|apk|azw3|azw|adf|asc|ape|bin|ass|bat|bz2|cbr|csv|cab|cbz|chm|cr2|cso|cue|cpio|cvd|c\d{2,4}|chd|dta|deb|diz|divx|djvu|dmg|dms|doc|docx|dot|dx2|eps|epub|exe|ff|flv|flac|f4v|gsd|gpg|gpx|gz|gp|gguf|hqx|iwd|idx|iso|img|ipa|ipsw|jar|jp2|lha|lzh|m2ts|m4v|m4a|m4b|md5|midi?|mkv|mp2|mo3|mp3|mp4|mobi|mov|movie|mpeg|mpe|mpg|mpq|msi|msix|msixbundle|msu|msp|mv|mws|nfo|npk|nfs|odt|ods|odp|oga|ogg|ogm|ogv|opus|otrkey|par2|pak|pkg|pdf|pptx?|ppsx?|ppz|pdb|pot|psd|ps|qt|rmvb|rm|rar|ra|rev|rnd|rpm|run|reg|rtf|shnf|sha1|sha256|ssa|smi|sig|sub|srt|snd|sfv|sfx|sit|safetensors|tar\.(?:gz|bz2|xz|zst)|tar|tgz|txz|tiff?|torrent|metalink|meta4|vhdx?|viv|vivo|vob|vtt|webm|wav|wad|whl|wmv|wma|wpt|xapk|xla|xlsx?|xpi|xtm|xz|zeno|zipx?|zst|[r-z]\d{2}|\d{3})$")
});
static CONTAINER: LazyLock<Regex> = LazyLock::new(|| rx(r"(?i)\.(?:dlc|ccf|rsdf)$"));
static LISTING: LazyLock<Regex> =
    LazyLock::new(|| rx(r#"(?is)<title>\s*(?:Index of|Directory listing for)|<h1>\s*(?:Index of|Directory listing for)|>\s*\[?(?:To )?Parent Directory\]?\s*<|<a href="\.\./">\.\./</a>"#));

pub fn decode_entities(s: &str) -> String {
    static ENTITY: LazyLock<Regex> = LazyLock::new(|| rx(r"&(?:#(\d{1,7})|#[xX]([0-9a-fA-F]{1,6})|(amp|lt|gt|quot|apos|nbsp|auml|ouml|uuml|Auml|Ouml|Uuml|szlig));"));
    if !s.contains('&') {
        return s.to_string();
    }
    ENTITY
        .replace_all(s, |c: &regex::Captures<'_>| {
            let code = c.get(1).and_then(|m| m.as_str().parse().ok()).or_else(|| c.get(2).and_then(|m| u32::from_str_radix(m.as_str(), 16).ok()));
            if let Some(n) = code {
                return char::from_u32(n).unwrap_or('\u{FFFD}').to_string();
            }
            match &c[3] {
                "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", "apos" => "'", "nbsp" => " ", "auml" => "ä", "ouml" => "ö",
                "uuml" => "ü", "Auml" => "Ä", "Ouml" => "Ö", "Uuml" => "Ü", _ => "ß",
            }
            .to_string()
        })
        .into_owned()
}

/// `%41` and, for a query value, `+`.
pub fn percent_decode(s: &str) -> String {
    let b = s.as_bytes();
    let mut out = Vec::with_capacity(b.len());
    let mut i = 0;
    while i < b.len() {
        if b[i] == b'%' && i + 2 < b.len() {
            if let Some(v) = s.get(i + 1..i + 3).and_then(|h| u8::from_str_radix(h, 16).ok()) {
                out.push(v);
                i += 3;
                continue;
            }
        }
        out.push(b[i]);
        i += 1;
    }
    String::from_utf8(out).unwrap_or_else(|_| s.to_string())
}

pub fn base64_any(s: &str) -> Option<Vec<u8>> {
    use base64::Engine;
    let clean: String = s.chars().filter(|c| !c.is_whitespace()).map(|c| match c { '-' => '+', '_' => '/', c => c }).collect();
    base64::engine::general_purpose::STANDARD_NO_PAD.decode(clean.trim_end_matches('=')).ok()
}

/// Punctuation a sentence put after a link; a closing bracket goes only without its opening one.
fn trimmed(link: &str) -> &str {
    let mut s = link;
    while let Some(c) = s.chars().last() {
        let open = match c { ')' => '(', ']' => '[', _ => '\0' };
        let drop = matches!(c, '.' | ',' | ';' | ':' | '!' | '\'' | '*') || open != '\0' && s.matches(c).count() > s.matches(open).count();
        if !drop {
            break;
        }
        s = &s[..s.len() - c.len_utf8()];
    }
    s
}

struct Links {
    seen: HashSet<String>,
    list: Vec<String>,
}

impl Links {
    fn add(&mut self, link: &str, magnet_too: bool) {
        let link = trimmed(link.trim());
        let kept = if link.get(..8).is_some_and(|s| s.eq_ignore_ascii_case("magnet:?")) {
            if !magnet_too || !link.to_ascii_lowercase().contains("xt=urn:") { return; }
            link.to_string()
        } else {
            let web = crate::mega::link::web_form(link);
            let Ok(mut u) = Url::parse(web.as_deref().unwrap_or(link)) else { return };
            if !matches!(u.scheme(), "http" | "https" | "ftp" | "sftp") || u.host_str().is_none_or(|h| h.is_empty()) { return; }
            if u.fragment() == Some("") { u.set_fragment(None); }
            u.to_string()
        };
        if self.seen.insert(kept.clone()) {
            self.list.push(kept);
        }
    }

    fn plain(&mut self, text: &str) {
        for m in PLAIN.find_iter(text) {
            // Two links written without a space between them.
            let mut rest = m.as_str();
            while let Some(at) = next_scheme(rest) {
                self.add(&rest[..at], true);
                rest = &rest[at..];
            }
            self.add(rest, true);
        }
    }
}

/// Where a second link starts inside one found (`http://a/xhttp://b/y`), but not one passed as a parameter or path.
fn next_scheme(s: &str) -> Option<usize> {
    ["http://", "https://", "magnet:?"].iter().filter_map(|p| s.get(1..)?.find(p).map(|i| i + 1)).filter(|&i| s[..i].chars().last().is_some_and(|c| c.is_alphanumeric())).min()
}

/// Every link in pasted text: plain, escaped (`http:\/\/`, `\u002F`), percent-encoded, in tags, in Base64 or hex.
pub fn links_in_text(text: &str) -> Vec<String> {
    let mut links = Links { seen: HashSet::new(), list: Vec::new() };
    let clean = unescape(&decode_entities(text));
    links.plain(&clean);
    for c in BBCODE.captures_iter(&clean) {
        links.add(&c[1], true);
    }
    for c in ATTRIBUTE.captures_iter(&clean) {
        if let Some(v) = c.get(1).or(c.get(2)).or(c.get(3)) {
            links.add(v.as_str(), true);
        }
    }
    // `www.example.com/file.zip` on a line of its own.
    for line in clean.lines().map(str::trim) {
        if line.len() > 7 && line.get(..4).is_some_and(|w| w.eq_ignore_ascii_case("www.")) && !line.contains(char::is_whitespace) {
            links.add(&format!("https://{line}"), true);
        }
    }
    // The coded forms only when nothing was readable: a plain link's own parameters are left alone.
    if links.list.is_empty() {
        let decoded = percent_decode(&clean);
        if decoded != clean {
            links.plain(&decoded);
        }
        for m in CODED.find_iter(&clean) {
            if let Some(t) = base64_any(m.as_str()).and_then(|b| String::from_utf8(b).ok()) {
                links.plain(&t);
            }
        }
        for m in HEXED.find_iter(&clean) {
            if let Some(t) = hex::decode(m.as_str()).ok().and_then(|b| String::from_utf8(b).ok()) {
                links.plain(&t);
            }
        }
    }
    links.list
}

fn unescape(s: &str) -> String {
    if !s.contains('\\') {
        return s.to_string();
    }
    s.replace("\\/", "/").replace("\\u002F", "/").replace("\\u002f", "/").replace("\\u003A", ":").replace("\\u003a", ":").replace("\\u0026", "&").replace("\\u003D", "=").replace("\\u003d", "=").replace("\\x2F", "/").replace("\\x2f", "/").replace("\\x3A", ":").replace("\\x3a", ":")
}

/// Every link of a page, made absolute.
pub fn links_in_page(page: &str, address: &Url) -> Vec<String> {
    let page = unescape(page);
    let base = BASE.captures(&page).and_then(|c| address.join(&decode_entities(&c[1])).ok()).unwrap_or_else(|| address.clone());
    let mut links = Links { seen: HashSet::new(), list: Vec::new() };
    for c in ATTRIBUTE.captures_iter(&page) {
        let Some(v) = c.get(1).or(c.get(2)).or(c.get(3)) else { continue };
        let v = decode_entities(v.as_str().trim());
        if v.is_empty() || v.starts_with('#') || v.starts_with("javascript:") || v.starts_with("data:") || v.starts_with("mailto:") {
            continue;
        }
        if v.get(..8).is_some_and(|s| s.eq_ignore_ascii_case("magnet:?")) {
            links.add(&v, true);
        } else if let Ok(u) = base.join(&v) {
            links.add(u.as_str(), true);
        }
    }
    links.plain(&decode_entities(&page));
    links.list
}

pub fn title(page: &str) -> Option<String> {
    let t = decode_entities(&TITLE.captures(page)?[1]);
    let t = t.split_whitespace().collect::<Vec<_>>().join(" ");
    (!t.is_empty()).then_some(t)
}

pub fn is_listing(page: &str) -> bool {
    LISTING.is_match(page)
}

/// The unit and written decimal places of a size read from a page label (e.g. "1.00 MB" -> power 2, decimals 2).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct SizePrecision {
    pub power: u8,
    pub decimals: u8,
}

impl SizePrecision {
    pub fn step(self) -> f64 {
        1024f64.powi(self.power as i32) / 10f64.powi(self.decimals as i32)
    }

    pub fn thousands(self) -> f64 {
        (1000f64 / 1024f64).powi(self.power as i32)
    }
}

/// The sizes a web server's listing writes after each file: "1536" is exact, "1.5K" rounded.
pub fn listing_sizes(page: &str, base: &Url) -> std::collections::HashMap<String, (u64, Option<SizePrecision>)> {
    static ROW: LazyLock<Regex> = LazyLock::new(|| rx(r#"(?is)<a\s[^>]*?href="([^"]+)"[^>]*>.*?</a>(.*?)(?:</tr>|\n|$)"#));
    static TAG: LazyLock<Regex> = LazyLock::new(|| rx(r"<[^>]*>"));
    static LAST: LazyLock<Regex> = LazyLock::new(|| rx(r"(?i)(?:^|\s)(\d+(?:\.\d+)?)([KMGT]?)(?:i?B)?\s*$"));
    ROW.captures_iter(page)
        .filter_map(|c| {
            let rest = TAG.replace_all(&c[2], " ").replace("&nbsp;", " ");
            let n = LAST.captures(&rest)?;
            let power: u8 = match n[2].to_ascii_uppercase().as_str() { "K" => 1, "M" => 2, "G" => 3, "T" => 4, _ => 0 };
            let decimals = n[1].split_once('.').map_or(0, |(_, f)| f.len().min(6) as u8);
            let precision = (power > 0).then_some(SizePrecision { power, decimals });
            Some((base.join(&decode_entities(&c[1])).ok()?.to_string(), ((n[1].parse::<f64>().ok()? * 1024f64.powi(power as i32)).round() as u64, precision)))
        })
        .collect()
}

/// The last part of the path, decoded.
pub fn name_of(link: &str) -> Option<String> {
    // Some forms of a Mega link have the key in the path.
    let u = Url::parse(&crate::mega::link::shown(link)).ok()?;
    let last = u.path_segments()?.next_back()?;
    let n = percent_decode(last);
    (!n.trim().is_empty()).then_some(n)
}

/// A link that names a file by its ending (DirectHTTP.ENDINGS), so it is worth taking from an ordinary page.
pub fn looks_like_file(link: &str) -> bool {
    let Ok(u) = Url::parse(link) else { return false };
    // example.com/ has no file name, and a page's own script and style files are not downloads.
    u.path().len() > 1 && (ENDING.is_match(&percent_decode(u.path())) || u.query().is_some_and(|q| q.split('&').filter_map(|p| p.split_once('=')).any(|(k, v)| matches!(k, "file" | "filename" | "f" | "name") && ENDING.is_match(&percent_decode(v)))))
}

pub fn is_container(link: &str) -> bool {
    Url::parse(link).is_ok_and(|u| CONTAINER.is_match(&percent_decode(u.path())))
}

/// LinkCrawlerDeepInspector.looksLikeDownloadableContent: a file rather than a page.
pub fn is_file_answer(resp: &Resp) -> bool {
    if !matches!(resp.status, 200 | 206) {
        return false;
    }
    let kind = resp.header("content-type").unwrap_or("").to_ascii_lowercase();
    let html = kind.contains("text/html") || kind.contains("application/xhtml+xml");
    if let Some(d) = resp.header("content-disposition") {
        let inline = d.trim_start().to_ascii_lowercase().starts_with("inline");
        return !(inline && html);
    }
    let length = resp.header("content-length").and_then(|v| v.trim().parse::<u64>().ok());
    if length == Some(0) || html {
        return false;
    }
    if kind.contains("mpegurl") || kind.contains("dash+xml") {
        return false;
    }
    let text = kind.starts_with("text/") || !kind.contains("vnd") && kind.starts_with("application/") && (kind.contains("json") || kind.contains("xml"));
    if text {
        // A text file asked for by name (a .txt, .srt or .nfo) is a file; an API's answer is not.
        return looks_like_file(&resp.url) || length.is_some_and(|n| n > 2 * 1024 * 1024);
    }
    !kind.is_empty() || length.is_some()
}

/// The name a server gives: Content-Disposition's filename*, filename, then the address.
pub fn name_from_answer(resp: &Resp) -> Option<String> {
    static STAR: LazyLock<Regex> = LazyLock::new(|| rx(r#"(?i)filename\*\s*=\s*"?([\w-]*)'[^']*'([^";]+)"#));
    static PLAIN_NAME: LazyLock<Regex> = LazyLock::new(|| rx(r#"(?i)filename\s*=\s*(?:"((?:[^"\\]|\\.)*)"|([^;]+))"#));
    if let Some(d) = resp.header("content-disposition") {
        if let Some(c) = STAR.captures(d) {
            let n = percent_decode(&c[2]);
            if !n.trim().is_empty() { return Some(n.trim().to_string()); }
        }
        if let Some(c) = PLAIN_NAME.captures(d) {
            let n = c.get(1).or(c.get(2)).map_or("", |m| m.as_str()).trim().replace("\\\"", "\"");
            let n = if n.contains('%') { percent_decode(&n) } else { n };
            if !n.is_empty() { return Some(n); }
        }
    }
    name_of(&resp.url)
}

/// The whole length, also of a partial answer.
pub fn size_from_answer(resp: &Resp) -> Option<u64> {
    if let Some(all) = resp.header("content-range").and_then(|r| r.rsplit_once('/')).and_then(|(_, n)| n.trim().parse().ok()) {
        return Some(all);
    }
    resp.header("content-length").and_then(|v| v.trim().parse().ok()).filter(|_| resp.status == 200)
}

/// "1.5 GB", "734,2 MB" or "1024 bytes" in bytes, as pages write sizes.
#[cfg(test)]
pub fn parse_size(text: &str) -> Option<u64> {
    size_label(text).map(|(bytes, _)| bytes)
}

/// The byte estimate and, when read from a unit-scaled label, its unit and written decimal places.
pub fn size_label(text: &str) -> Option<(u64, Option<SizePrecision>)> {
    static SIZE: LazyLock<Regex> = LazyLock::new(|| rx(r"(?i)(\d[\d.,\s]*)\s*(bytes?|[kmgtp]i?b|[kmgtp]o|b|o)\b"));
    let trimmed = text.trim();
    if let Ok(bytes) = trimmed.parse::<u64>() { return Some((bytes, None)); }
    let c = SIZE.captures(trimmed)?;
    let mut n: String = c[1].chars().filter(|c| !c.is_whitespace()).collect();
    n = n.trim_end_matches([',', '.']).to_string();
    // The last mark is the decimal one when both are used, or when one or two digits follow it.
    let last = n.rfind([',', '.']);
    let decimals = last.is_some_and(|i| n.len() - i <= 3) || n.contains(',') && n.contains('.');
    let (digits, frac_digits): (String, u8) = match last {
        Some(i) if decimals => (
            format!("{}.{}", n[..i].replace([',', '.'], ""), &n[i + 1..]),
            (n.len() - i - 1).min(6) as u8,
        ),
        _ => (n.replace([',', '.'], ""), 0),
    };
    let unit = c[2].to_ascii_lowercase();
    let power: u8 = match unit.as_bytes()[0] { b'k' => 1, b'm' => 2, b'g' => 3, b't' => 4, b'p' => 5, _ => 0 };
    let precision = (power > 0).then_some(SizePrecision { power, decimals: frac_digits });
    Some(((digits.parse::<f64>().ok()? * 1024f64.powi(power as i32)).round() as u64, precision))
}

/// Compare two known sizes. Tolerance belongs only to a size read from a label, bounded by one unit of its last written digit.
pub fn same_size(a: (u64, Option<SizePrecision>), b: (u64, Option<SizePrecision>)) -> bool {
    let fits = |(written, precision): (u64, Option<SizePrecision>), (other, _): (u64, Option<SizePrecision>)| {
        precision.is_some_and(|p| {
            let (w, o, step, thousands) = (written as f64, other as f64, p.step(), p.thousands());
            (w - o).abs() < step || (w * thousands - o).abs() < step * thousands
        })
    };
    if a.0 == b.0 { return true; }
    // Do not mix decimal and binary interpretations of two labels with the same unit.
    if a.1.is_some() && b.1.is_some() {
        return a.1.is_some_and(|p| (a.0.abs_diff(b.0) as f64) < p.step())
            || b.1.is_some_and(|p| (b.0.abs_diff(a.0) as f64) < p.step());
    }
    fits(a, b) || fits(b, a)
}

/// During Add, only a known, matching size is enough to group links.
#[derive(Default)]
pub struct SameFiles(HashMap<String, Vec<((u64, Option<SizePrecision>), usize)>>);

impl SameFiles {
    pub fn meet(&mut self, file: String, size: Option<u64>, precision: Option<SizePrecision>, number: usize) -> Option<usize> {
        let size = (size?, precision);
        let met = self.0.entry(file).or_default();
        if let Some((known, first)) = met.iter_mut().find(|(known, _)| same_size(*known, size)) {
            if known.1.is_some() && size.1.is_none() { *known = size; }
            return Some(*first);
        }
        met.push((size, number));
        None
    }
}

/// Whether an address carries a sign-in of its own: it is nowhere written down, so such a download is neither compared with others
/// nor tried again by itself (DL-46).
pub fn signed_in(address: &str) -> bool {
    url::Url::parse(address).map_or_else(|_| address.contains('@'), |u| !u.username().is_empty() || u.password().is_some())
}

/// The address without the sign-in typed into it: this is what may be written down.
pub fn without_sign_in(address: &str) -> String {
    match url::Url::parse(address) {
        Ok(mut u) if signed_in(address) => {
            let _ = u.set_username("");
            let _ = u.set_password(None);
            u.into()
        }
        Ok(_) => address.into(),
        Err(_) => address.rsplit('@').next().unwrap_or("").into(),
    }
}

/// The address as other programs may see it: a query may hold a signature or a sign-in, so none is told; of a magnet its hash and name,
/// and that its torrent is private.
pub fn public_address(address: &str) -> String {
    let bare = address.split('#').next().unwrap_or("");
    if bare.get(..8).is_some_and(|m| m.eq_ignore_ascii_case("magnet:?")) {
        let told = |p: &&str| p.get(..3).is_some_and(|n| n.eq_ignore_ascii_case("xt=") || n.eq_ignore_ascii_case("dn=")) || *p == PRIVATE_MARK;
        return format!("magnet:?{}", bare[8..].split('&').filter(told).collect::<Vec<_>>().join("&"));
    }
    without_sign_in(bare.split('?').next().unwrap_or(""))
}

/// A name Windows takes: no reserved characters, no reserved device names, no trailing dot or space, at most 200 UTF-16
/// units, which Windows counts, with its extension kept.
pub fn safe_name(name: &str) -> String {
    let mut s: String = name
        .chars()
        .map(|c| match c {
            '/' | '\\' | '|' => '_',
            ':' => '-',
            '"' => '\'',
            '<' => '(',
            '>' => ')',
            '*' | '?' => '_',
            c if (c as u32) < 32 || matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}' | '\u{2066}'..='\u{2069}') => ' ',
            c => c,
        })
        .collect::<String>()
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    if units(&s) > LONGEST {
        let (stem, ext) = halves(&s);
        s = format!("{}{ext}", first(stem, LONGEST - units(ext)));
    }
    let s = s.trim_end_matches(['.', ' ']).trim_start().to_string();
    let stem = s.split('.').next().unwrap_or("").trim_end().to_ascii_uppercase();
    let port = stem.strip_prefix("COM").or_else(|| stem.strip_prefix("LPT"));
    let device = matches!(stem.as_str(), "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$")
        || port.is_some_and(|n| matches!(n, "¹" | "²" | "³") || n.len() == 1 && n.as_bytes()[0].is_ascii_digit());
    match s.as_str() {
        "" | "." | ".." => "download".into(),
        _ if device => format!("_{s}"),
        _ => s,
    }
}

/// The same name with a number before its extension, still short enough.
pub fn numbered(name: &str, n: usize) -> String {
    let (stem, ext) = halves(name);
    let end = format!(" ({n}){ext}");
    format!("{}{end}", first(stem, LONGEST - units(&end)).trim_end())
}

const LONGEST: usize = 200;

fn units(s: &str) -> usize {
    s.encode_utf16().count()
}

/// A name and its extension with the dot, when it has one that is short.
fn halves(name: &str) -> (&str, &str) {
    let dot = name.rfind('.').filter(|dot| *dot > 0 && units(&name[*dot..]) <= 13);
    name.split_at(dot.unwrap_or(name.len()))
}

/// As much of the beginning as has so many UTF-16 units.
fn first(s: &str, most: usize) -> &str {
    let mut have = 0;
    let end = s.char_indices().find(|(_, c)| {
        have += c.len_utf16();
        have > most
    });
    &s[..end.map_or(s.len(), |(at, _)| at)]
}

/// The archive a part belongs to: `Film.part03.rar`, `Film.r07`, `Film.z01`, `Film.7z.002` → `Film`; None for a file that is
/// no part of a split archive.
pub fn split_archive(name: &str) -> Option<String> {
    static PARTS: LazyLock<Vec<Regex>> = LazyLock::new(|| {
        [
            r"(?i)^(.+?)[._-]pa?r?t?\.?\d+\.(?:rar|rev|exe)$",
            r"(?i)^(.+)\.r\d{2,}$",
            r"(?i)^(.+)\.z\d{2,}$",
            r"(?i)^(.+)\.(?:7z|zip|rar|tar|tar\.gz)\.\d{3,}$",
            r"(?i)^(.+)\.\d{3}$",
            r"(?i)^(.+?)(?:\.vol\d+[+-]\d+)?\.par2$",
        ]
        .iter()
        .map(|p| rx(p))
        .collect()
    });
    PARTS.iter().find_map(|p| p.captures(name).map(|c| c[1].to_string()))
}

/// `Film.rar`, `Film.zip` → `Film`: the last or only volume of a set.
pub fn archive_base(name: &str) -> Option<String> {
    static WHOLE: LazyLock<Regex> = LazyLock::new(|| rx(r"(?i)^(.+)\.(?:rar|zip|7z|exe|sfv|nfo)$"));
    WHOLE.captures(name).map(|c| c[1].to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_power_of_two_sizes_and_unknowns_stay_separate_at_add() {
        let label = |s| size_label(s).unwrap();
        assert_eq!(label("1,024 bytes"), (1024, None));
        assert_eq!(label("1024"), (1024, None));
        assert_eq!(label("1.00 MB"), (1 << 20, Some(SizePrecision { power: 2, decimals: 2 })));
        assert!(!same_size((1 << 20, None), (2 << 20, None)));
        assert!(!same_size(label("1.00 MB"), label("1.90 MB")));
        assert!(same_size(label("1.00 MB"), (1_053_000, None)));
        assert!(!same_size(label("1.00 MB"), (1_060_000, None)));
        assert!(same_size(label("1.5 GB"), (1_612_345_678, None)));
        assert!(same_size(label("1.5 GB"), label("1.46 GB")));
        assert!(!same_size(label("1 MB"), label("2 MB")));
        assert!(!same_size(label("700 MB"), label("1.4 GB")));
        let mut met = SameFiles::default();
        for (number, size) in [Some(1 << 20), Some(2 << 20), None, None].into_iter().enumerate() {
            assert_eq!(met.meet("a.zip".into(), size, None, number), None);
        }
        assert_eq!(met.meet("a.zip".into(), Some(1 << 20), None, 4), Some(0));
        let rounded = label("1.5 GB");
        assert_eq!(met.meet("b.zip".into(), Some(rounded.0), rounded.1, 5), None);
        assert_eq!(met.meet("b.zip".into(), Some(1_612_345_678), None, 6), Some(5));
        assert_eq!(met.meet("b.zip".into(), Some(1_612_345_679), None, 7), None);
    }

    #[test]
    fn finds_links_however_they_are_written() {
        let t = "See https://a.example/f.zip, (http://b.example/x_(1).rar) and http://c.example/1http://c.example/2\nftp://d.example/file\nwww.e.example/g.7z\nmagnet:?xt=urn:btih:ABC&dn=n.\nhttps://a.example/f.zip";
        assert_eq!(
            links_in_text(t),
            ["https://a.example/f.zip", "http://b.example/x_(1).rar", "http://c.example/1", "http://c.example/2", "ftp://d.example/file", "magnet:?xt=urn:btih:ABC&dn=n", "https://www.e.example/g.7z"]
        );
        assert_eq!(links_in_text(r#"{"u":"https:\/\/a.example\/f.zip"}"#), ["https://a.example/f.zip"]);
        assert_eq!(links_in_text("https%3A%2F%2Fa.example%2Ff.zip"), ["https://a.example/f.zip"]);
        assert_eq!(links_in_text("aHR0cHM6Ly9hLmV4YW1wbGUvZi56aXA="), ["https://a.example/f.zip"]);
        assert_eq!(links_in_text("https://a.example/go?to=https://b.example/f"), ["https://a.example/go?to=https://b.example/f"]);
        assert!(links_in_text("nothing here, javascript:alert(1) file:///c:/x").is_empty());
    }

    #[test]
    fn finds_a_pages_links() {
        let base = Url::parse("https://a.example/dir/page.html").unwrap();
        let page = r##"<a href="one.zip">1</a><a href='/two.rar?x=1&amp;y=2'>2</a><a href=#top>t</a><script>var u="https:\/\/b.example\/three.7z"</script>"##;
        assert_eq!(links_in_page(page, &base), ["https://a.example/dir/one.zip", "https://a.example/two.rar?x=1&y=2", "https://b.example/three.7z"]);
        assert!(looks_like_file("https://a.example/two.rar?x=1") && looks_like_file("https://a.example/dl?file=x.iso") && !looks_like_file("https://a.example/page.html") && !looks_like_file("https://a.example.zip/"));
        assert!(is_listing("<html><head><title>Index of /pub</title>") && !is_listing("<title>News</title>"));
    }

    #[test]
    fn names_and_sizes() {
        assert_eq!(safe_name("a/b:c*?.txt"), "a_b-c__.txt");
        assert_eq!(safe_name("..\\..\\x.exe"), ".._.._x.exe");
        assert_eq!(safe_name(".."), "download");
        assert_eq!(safe_name("con.txt"), "_con.txt");
        assert_eq!(safe_name("photo\u{202E}gpj.exe"), "photo gpj.exe");
        assert_eq!(safe_name(&("x".repeat(300) + ".mkv")).chars().count(), 200);
        // Windows counts UTF-16 units: one of these is two.
        let long = safe_name(&("\u{1F3AC}".repeat(150) + ".mkv"));
        assert!(long.encode_utf16().count() == 200 && long.ends_with("\u{1F3AC}.mkv"), "{long}");
        for name in ["COM¹.txt", "lpt³", "conin$", "CONOUT$.log", "com7.x"] {
            assert_eq!(safe_name(name), format!("_{name}"));
        }
        assert_eq!(safe_name("com¹2.txt"), "com¹2.txt");
        assert_eq!((numbered("a.txt", 2), numbered("folder", 3), numbered(".x", 2)), ("a (2).txt".into(), "folder (3)".into(), ".x (2)".into()));
        let again = numbered(&long, 12);
        assert!(again.encode_utf16().count() <= 200 && again.ends_with(" (12).mkv"), "{again}");
        for (t, n) in [("1.5 GB", 1_610_612_736), ("734,2 MB", 769_864_499), ("1,024 bytes", 1024), ("12 KiB", 12288), ("1.234,5 KB", 1_264_128)] {
            assert_eq!(parse_size(t), Some(n), "{t}");
        }
        for (n, b) in [("Film.part03.rar", "Film"), ("Film.r07", "Film"), ("Film.7z.002", "Film"), ("Film.z01", "Film"), ("Film.vol03+04.par2", "Film")] {
            assert_eq!(split_archive(n).as_deref(), Some(b), "{n}");
        }
        assert_eq!(split_archive("Film.rar"), None);
        assert_eq!(archive_base("Film.rar").as_deref(), Some("Film"));
    }

    #[test]
    fn a_program_is_told_no_address_that_opens_something() {
        assert_eq!(public_address("https://me:secret@files.example/a/f.zip?sig=SECRET#key"), "https://files.example/a/f.zip");
        assert_eq!(public_address("magnet:?xt=urn:btih:ab&tr=https://t.example/SECRET/announce&dn=Set&x.pe=1.2.3.4:5&x.private=1"), "magnet:?xt=urn:btih:ab&dn=Set&x.private=1");
        assert_eq!(public_address("https://files.example/f.zip"), "https://files.example/f.zip");
    }

    #[test]
    fn tells_files_from_pages() {
        let resp = |headers: &[(&str, &str)], url: &str| Resp { status: 200, url: url.into(), headers: headers.iter().map(|(a, b)| (a.to_string(), b.to_string())).collect(), ..Default::default() };
        assert!(is_file_answer(&resp(&[("content-type", "application/zip"), ("content-length", "9")], "http://a.example/x")));
        assert!(!is_file_answer(&resp(&[("content-type", "text/html; charset=utf-8")], "http://a.example/x.zip")));
        assert!(!is_file_answer(&resp(&[("content-type", "application/json"), ("content-length", "20")], "http://a.example/api")));
        assert!(is_file_answer(&resp(&[("content-type", "text/plain"), ("content-length", "20")], "http://a.example/x.srt")));
        let named = resp(&[("content-disposition", "attachment; filename=\"x.zip\"; filename*=UTF-8''%C3%A4.zip")], "http://a.example/x");
        assert!(is_file_answer(&named));
        assert_eq!(name_from_answer(&named).as_deref(), Some("ä.zip"));
    }
}
