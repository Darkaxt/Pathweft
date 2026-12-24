//! Query language (the subset of Everything's syntax Pathweft uses), matching,
//! sorting, paging, folder sizes and the caller-visibility rule.
//!
//! Locking: a store is read in chunks of `CHUNK` records under its read lock,
//! which is released between chunks, so an indexer waiting to apply a batch
//! never waits for a whole query.

use crate::magic;
use crate::protocol::{ArchiveMode, ArchiveSum, Hit, QueryRequest, SortKey, MAX_COUNT, MAX_OFFSET};
use crate::store::{Rec, Store, ATTR_DIRECTORY};
use std::cmp::Ordering;
use std::collections::{BinaryHeap, HashMap, HashSet};
use std::sync::atomic::{AtomicUsize, Ordering as AtomicOrdering};
use std::sync::{Arc, RwLock};

pub const CHUNK: usize = 65_536;

#[derive(Clone)]
pub struct StoreRef {
    pub slot: usize,
    pub store: Arc<RwLock<Store>>,
}

/// Decides what the caller may see. A directory's children are visible only
/// if the caller may list that directory.
pub trait Access: Sync {
    /// Identifies the caller for caches.
    fn principal(&self) -> &str;
    /// Whether the caller may list directories of store `slot` that carry
    /// security ID `sec`. `None` while unknown.
    fn listable(&self, slot: usize, sec: u32) -> Option<bool>;
    /// Decides the given unknown security IDs now, one verdict each, in
    /// order. A query asks this only for the few verdicts its page still
    /// needs, so it does not scan the stores again for them (I5.5). `None`
    /// (the default) makes the query report them as `NeedAccess` instead.
    fn decide(&self, _unknown: &[Unknown]) -> Option<Vec<bool>> {
        None
    }
}

/// The content index (SPEC IDX-18), provided by the service.
pub trait Content: Sync {
    /// Paths of files whose published terms match an FTS5 expression.
    fn matching(&self, expr: &str) -> Result<Vec<String>, String>;
    /// Up to `limit` stored locations of `path`'s chunks matching any of `exprs`.
    fn locations(&self, path: &str, exprs: &[String], limit: u32) -> Vec<serde_json::Value>;
}

/// Slot number of the archive store, which is no volume or folder root.
pub const ARCHIVE_SLOT: usize = u32::MAX as usize;

/// How an archive entry uses its record (SPEC IDX-24): `sec` is the archive's
/// position in `ArchiveView::list`, `ctime` holds the entry's number in the
/// listing (low half) and its CRC32 (high half), and these bits are in `attrs`.
pub mod entry {
    pub const ENCRYPTED: u32 = 1 << 16;
    pub const LINK: u32 = 1 << 17;
    pub const UNSAFE: u32 = 1 << 18;
    pub const DUPLICATE: u32 = 1 << 19;
    /// The stored time had no zone; `mtime` is converted from local time.
    pub const LOCAL: u32 = 1 << 20;
    pub const CRC: u32 = 1 << 21;
    /// A folder the archive does not list itself.
    pub const IMPLIED: u32 = 1 << 22;
    pub const FLAGS: [(u32, &str); 4] = [(ENCRYPTED, "encrypted"), (LINK, "link"), (UNSAFE, "unsafe"), (DUPLICATE, "duplicate")];
}

#[derive(Debug, Clone)]
pub struct ArchiveInfo {
    pub id: i64,
    pub path: String,
    /// The archive's own record, parent of its top entries; never a hit.
    pub rec: u32,
}

/// What an archive stores for one entry.
#[derive(Debug, Clone, Default)]
pub struct ArchiveDetail {
    pub path: String,
    pub stored: String,
    pub sum: Option<ArchiveSum>,
}

pub trait ArchiveDetails: Sync {
    /// Details of entries given as (archive id, entry number).
    fn details(&self, wanted: &[(i64, u32)]) -> Vec<Option<ArchiveDetail>>;
    /// Entries with this BLAKE2sp checksum, as (archive id, entry number).
    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String>;
}

/// The archive store as one caller sees it.
pub struct ArchiveView<'a> {
    pub store: StoreRef,
    pub list: &'a [Option<ArchiveInfo>],
    /// Per position in `list`: whether the caller may read the archive.
    pub allowed: Vec<bool>,
    pub details: &'a dyn ArchiveDetails,
}

/// A security ID the caller's access has not been evaluated for yet, with a
/// directory that carries it.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct Unknown {
    pub slot: usize,
    pub sec: u32,
    pub dir: u32,
}

#[derive(Debug)]
pub enum Outcome<T> {
    Done(T),
    NeedAccess(Vec<Unknown>),
}

#[derive(Debug, Clone, Default, PartialEq)]
pub struct QueryResult {
    pub total: u64,
    pub hits: Vec<Hit>,
}

// ---------------------------------------------------------------- parsing

#[derive(Clone, Copy, Default, Debug)]
struct Mods {
    case: bool,
    path: bool,
    ww: bool,
    wfn: bool,
    regex: bool,
    files: bool,
    folders: bool,
}

#[derive(Debug)]
pub enum Matcher {
    Sub(Vec<u8>),
    Glob(Vec<u8>),
    Exact(Vec<u8>),
    Word(Vec<u8>),
    Regex(regex::Regex),
}

#[derive(Debug)]
pub struct Text {
    pub on_path: bool,
    pub case: bool,
    pub m: Matcher,
    /// The term as written (after unquoting), for path resolution.
    pub raw: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SizeRange {
    pub lo: u64,
    pub hi: u64,
}

#[derive(Debug)]
pub enum Node {
    All,
    Never,
    And(Vec<Node>),
    Or(Vec<Node>),
    Not(Box<Node>),
    Files,
    Folders,
    Text(Text),
    Ext(Vec<String>),
    Size(SizeRange),
    Subtree { slot: usize, rec: u32 },
    Exact { slot: usize, rec: u32 },
    /// Modified (`created: false`) or created time in `lo..hi` (UTC FILETIME).
    Date { created: bool, lo: u64, hi: u64 },
    /// `parent:` before resolution: the folder's path.
    Parent(String),
    /// Direct children of an indexed folder.
    Children { slot: usize, rec: u32 },
    /// `content:` before resolution: an FTS5 expression.
    Content(String),
    /// Records found by a content lookup.
    InSet(HashSet<(usize, u32)>),
    /// COLS-07: files whose content kind (`magic`) is one of these.
    Magic(Vec<u8>),
    /// COLS-07: files whose extension names another kind than their content.
    Mismatch,
    /// Archive entries with this stored CRC32.
    Crc(u32),
    /// `blake2sp:` before resolution.
    Blake(String),
    /// Entries of these archives (positions in the list).
    InArchives(HashSet<u32>),
    /// Archive entries by (position in the list, entry number).
    Entries(HashSet<(u32, u32)>),
}

const FUNCTIONS: &str = "path:, nopath:, case:, nocase:, ww:, noww:, wfn:, nowfn:, regex:, noregex:, file:, folder:, ext:, size:, dm:, dc:, parent:, content:, magic:, mismatch:, crc32:, blake2sp:";

struct Parser {
    s: Vec<char>,
    i: usize,
    depth: usize,
    /// Today's local date (days since 1970-01-01), for relative dates.
    today: i64,
}

impl Parser {
    fn peek(&self) -> Option<char> {
        self.s.get(self.i).copied()
    }
    fn skip_ws(&mut self) {
        while matches!(self.peek(), Some(c) if c.is_whitespace()) {
            self.i += 1;
        }
    }

    fn parse_and(&mut self, m: Mods) -> Result<Node, String> {
        let mut items = Vec::new();
        loop {
            self.skip_ws();
            match self.peek() {
                None | Some('>') => break,
                _ => items.push(self.parse_or(m)?),
            }
        }
        Ok(match items.len() {
            0 => Node::All,
            1 => items.pop().unwrap(),
            _ => Node::And(items),
        })
    }

    fn parse_or(&mut self, m: Mods) -> Result<Node, String> {
        let mut items = vec![self.parse_unary(m)?];
        loop {
            let save = self.i;
            self.skip_ws();
            if self.peek() == Some('|') {
                self.i += 1;
                self.skip_ws();
                if matches!(self.peek(), None | Some('>')) {
                    break;
                }
                items.push(self.parse_unary(m)?);
            } else {
                self.i = save;
                break;
            }
        }
        Ok(if items.len() == 1 { items.pop().unwrap() } else { Node::Or(items) })
    }

    fn parse_unary(&mut self, m: Mods) -> Result<Node, String> {
        if self.peek() == Some('!') {
            self.i += 1;
            return Ok(Node::Not(Box::new(self.negated(m)?)));
        }
        self.primary(m)
    }

    /// The term after a `!`. A `!` with nothing after it (`foo !`, `file:!`)
    /// is refused rather than read as "not everything".
    fn negated(&mut self, m: Mods) -> Result<Node, String> {
        if self.at_term_end() {
            return Err("A '!' must be followed directly by the term it excludes, for example !temp.".into());
        }
        self.parse_unary(m)
    }

    /// A function name: two or more ASCII letters followed by ':'.
    fn function_name(&self) -> Option<(String, usize)> {
        let mut j = self.i;
        while j < self.s.len() && self.s[j].is_ascii_alphabetic() {
            j += 1;
        }
        // The checksum functions are the only ones with digits in their names.
        for f in ["crc32", "blake2sp"] {
            let end = self.i + f.len();
            if self.s.get(end) == Some(&':') && self.s[self.i..end].iter().collect::<String>().eq_ignore_ascii_case(f) {
                return Some((f.to_string(), end + 1));
            }
        }
        if j - self.i >= 2 && self.s.get(j) == Some(&':') {
            Some((self.s[self.i..j].iter().collect::<String>().to_ascii_lowercase(), j + 1))
        } else {
            None
        }
    }

    fn at_term_end(&self) -> bool {
        matches!(self.peek(), None | Some('|') | Some('>')) || matches!(self.peek(), Some(c) if c.is_whitespace())
    }

    fn primary(&mut self, mut m: Mods) -> Result<Node, String> {
        if self.peek() == Some('<') {
            self.i += 1;
            self.depth += 1;
            if self.depth > 64 {
                return Err("Search groups are nested too deeply.".into());
            }
            let node = self.parse_and(m)?;
            if self.peek() != Some('>') {
                return Err("Close the search quotes and groups.".into());
            }
            self.i += 1;
            self.depth -= 1;
            return Ok(node);
        }
        if let Some((name, after)) = self.function_name() {
            match name.as_str() {
                "case" => m.case = true,
                "nocase" => m.case = false,
                "path" => m.path = true,
                "nopath" => m.path = false,
                "ww" | "wholeword" | "wholewords" => m.ww = true,
                "noww" | "nowholeword" | "nowholewords" => m.ww = false,
                "wfn" | "wholefilename" => m.wfn = true,
                "nowfn" | "nowholefilename" => m.wfn = false,
                "regex" => m.regex = true,
                "noregex" => m.regex = false,
                "file" | "files" => m.files = true,
                "folder" | "folders" => m.folders = true,
                "ext" => {
                    self.i = after;
                    let arg = self.read_text(true)?;
                    let list: Vec<String> = arg
                        .split(';')
                        .map(|e| e.trim().trim_start_matches('.').to_lowercase())
                        .filter(|e| !e.is_empty())
                        .collect();
                    if list.is_empty() {
                        return Err("ext: needs an extension, for example ext:pdf or ext:jpg;png.".into());
                    }
                    return Ok(wrap(Node::Ext(list), m));
                }
                "size" => {
                    self.i = after;
                    let arg = self.read_comparison()?;
                    return Ok(wrap(Node::Size(parse_size(&arg)?), m));
                }
                "dm" | "datemodified" | "dc" | "datecreated" => {
                    self.i = after;
                    let arg = self.read_comparison()?;
                    let (lo, hi) = parse_date(&arg, self.today)?;
                    let created = name.starts_with("dc") || name == "datecreated";
                    return Ok(wrap(Node::Date { created, lo: local_midnight(lo), hi: local_midnight(hi) }, m));
                }
                "parent" => {
                    self.i = after;
                    let arg = self.read_text(true)?;
                    if arg.is_empty() {
                        return Err("parent: needs a folder, for example parent:\"C:\\Users\".".into());
                    }
                    return Ok(wrap(Node::Parent(arg), m));
                }
                "content" => {
                    self.i = after;
                    let arg = self.read_text(true)?;
                    return Ok(wrap(Node::Content(fts_expr(&arg)?), m));
                }
                "magic" => {
                    self.i = after;
                    let arg = self.read_text(true)?;
                    let mut kinds = Vec::new();
                    for a in arg.split(';').map(str::trim).filter(|a| !a.is_empty()) {
                        kinds.extend(magic::matching(a).ok_or_else(|| format!("magic: knows no kind '{a}'. Kinds: {}.", magic::names()))?);
                    }
                    if kinds.is_empty() {
                        return Err(format!("magic: needs a kind, for example magic:html. Kinds: {}.", magic::names()));
                    }
                    return Ok(wrap(Node::Magic(kinds), m));
                }
                "crc32" | "blake2sp" => {
                    self.i = after;
                    let arg = self.read_text(true)?;
                    let digits = if name == "crc32" { 8 } else { 64 };
                    if arg.len() != digits || !arg.bytes().all(|b| b.is_ascii_hexdigit()) {
                        return Err(format!("{name}: needs {digits} hexadecimal digits."));
                    }
                    let node = if digits == 8 { Node::Crc(u32::from_str_radix(&arg, 16).unwrap_or(0)) } else { Node::Blake(arg.to_ascii_lowercase()) };
                    return Ok(wrap(node, m));
                }
                "mismatch" => {
                    self.i = after;
                    return Ok(wrap(Node::Mismatch, m));
                }
                other => {
                    return Err(format!(
                        "The index service does not support the search function '{other}:'. Supported: {FUNCTIONS}."
                    ))
                }
            }
            self.i = after;
            if self.at_term_end() {
                return Ok(wrap(Node::All, m));
            }
            if self.peek() == Some('!') {
                // `file:!x` is a file not matching x (the negation applies to
                // the term, the file:/folder: filter stays outside it).
                self.i += 1;
                let inner = self.negated(Mods { files: false, folders: false, ..m })?;
                return Ok(wrap(Node::Not(Box::new(inner)), m));
            }
            return self.primary(m);
        }
        let text = self.read_text(true)?;
        build_term(text, m)
    }

    /// Reads a function argument that may start with a comparison (`>`, `>=`,
    /// `<`, `<=`, `=`); a later `>` still closes a group.
    fn read_comparison(&mut self) -> Result<String, String> {
        let mut out = String::new();
        while let Some(c @ ('<' | '>' | '=')) = self.peek() {
            out.push(c);
            self.i += 1;
        }
        out.push_str(&self.read_text(true)?);
        Ok(out)
    }

    /// Reads a term; quotes may appear anywhere and `""` inside quotes is a
    /// literal quote. `stop_at_angle` ends the term at `<` and `>`.
    fn read_text(&mut self, stop_at_angle: bool) -> Result<String, String> {
        let mut out = String::new();
        let mut quoted = false;
        while let Some(c) = self.peek() {
            if quoted {
                if c == '"' {
                    if self.s.get(self.i + 1) == Some(&'"') {
                        out.push('"');
                        self.i += 2;
                        continue;
                    }
                    quoted = false;
                    self.i += 1;
                    continue;
                }
                out.push(c);
                self.i += 1;
                continue;
            }
            if c == '"' {
                quoted = true;
                self.i += 1;
                continue;
            }
            if c.is_whitespace() || c == '|' || (stop_at_angle && (c == '<' || c == '>')) {
                break;
            }
            out.push(c);
            self.i += 1;
        }
        if quoted {
            return Err("Close the search quotes and groups.".into());
        }
        Ok(out)
    }
}

/// Translates a `content:` argument into an FTS5 expression: one quoted
/// string (a word, or a phrase when the argument has several words), with a
/// trailing `*` as a prefix match. Quoting keeps FTS5 operators literal.
pub fn fts_expr(arg: &str) -> Result<String, String> {
    let arg = arg.trim();
    let prefix = arg.ends_with('*');
    let core = arg.trim_end_matches('*');
    if !core.chars().any(char::is_alphanumeric) {
        return Err("content: needs a word, prefix* or \"phrase\", for example content:invoice.".into());
    }
    Ok(format!("\"{}\"{}", core.replace('"', "\"\""), if prefix { "*" } else { "" }))
}

fn wrap(node: Node, m: Mods) -> Node {
    let mut parts = Vec::new();
    if m.files {
        parts.push(Node::Files);
    }
    if m.folders {
        parts.push(Node::Folders);
    }
    if parts.is_empty() {
        return node;
    }
    if !matches!(node, Node::All) {
        parts.push(node);
    }
    if parts.len() == 1 {
        parts.pop().unwrap()
    } else {
        Node::And(parts)
    }
}

fn build_term(text: String, m: Mods) -> Result<Node, String> {
    if text.is_empty() {
        return Ok(wrap(Node::All, m));
    }
    // A backslash in a regex is an escape; only an escaped literal one (`\\`)
    // names a path separator.
    let on_path = m.path || if m.regex { text.contains(r"\\") } else { text.contains('\\') };
    let matcher = if m.regex {
        let re = regex::RegexBuilder::new(&text)
            .case_insensitive(!m.case)
            .build()
            .map_err(|e| format!("Invalid regular expression: {e}"))?;
        Matcher::Regex(re)
    } else {
        let needle = if m.case { text.clone() } else { text.to_lowercase() }.into_bytes();
        if text.contains('*') || text.contains('?') {
            Matcher::Glob(needle)
        } else if m.wfn {
            Matcher::Exact(needle)
        } else if m.ww {
            Matcher::Word(needle)
        } else {
            Matcher::Sub(needle)
        }
    };
    Ok(wrap(Node::Text(Text { on_path, case: m.case, m: matcher, raw: text }), m))
}

fn parse_size(arg: &str) -> Result<SizeRange, String> {
    let bad = || format!("Unsupported size '{arg}'. Use size:>10mb, size:<=1gb, size:1kb..2mb or size:empty.");
    let a = arg.trim().to_ascii_lowercase();
    if a == "empty" {
        return Ok(SizeRange { lo: 0, hi: 0 });
    }
    fn value(v: &str) -> Option<u64> {
        let v = v.trim();
        let split = v.find(|c: char| !(c.is_ascii_digit() || c == '.')).unwrap_or(v.len());
        let (num, unit) = v.split_at(split);
        let num: f64 = num.parse().ok()?;
        let mult: f64 = match unit.trim() {
            "" | "b" => 1.0,
            "k" | "kb" => 1024.0,
            "m" | "mb" => 1024.0 * 1024.0,
            "g" | "gb" => 1024.0 * 1024.0 * 1024.0,
            "t" | "tb" => 1024.0f64.powi(4),
            _ => return None,
        };
        Some((num * mult) as u64)
    }
    if let Some((lo, hi)) = a.split_once("..") {
        return Ok(SizeRange { lo: value(lo).ok_or_else(bad)?, hi: value(hi).ok_or_else(bad)? });
    }
    let (op, rest) = if let Some(r) = a.strip_prefix(">=") {
        (">=", r)
    } else if let Some(r) = a.strip_prefix("<=") {
        ("<=", r)
    } else if let Some(r) = a.strip_prefix('>') {
        (">", r)
    } else if let Some(r) = a.strip_prefix('<') {
        ("<", r)
    } else if let Some(r) = a.strip_prefix('=') {
        ("=", r)
    } else {
        ("=", a.as_str())
    };
    let v = value(rest).ok_or_else(bad)?;
    Ok(match op {
        ">=" => SizeRange { lo: v, hi: u64::MAX },
        ">" => SizeRange { lo: v.saturating_add(1), hi: u64::MAX },
        "<=" => SizeRange { lo: 0, hi: v },
        // size:<0 matches nothing (not the empty files)
        "<" if v == 0 => SizeRange { lo: 1, hi: 0 },
        "<" => SizeRange { lo: 0, hi: v - 1 },
        _ => SizeRange { lo: v, hi: v },
    })
}

/// Compiles a request into a query tree (before path resolution).
pub fn compile(req: &QueryRequest) -> Result<Node, String> {
    let base = Mods { case: req.match_case, path: req.match_path, ww: req.whole_word, ..Default::default() };
    if req.regex {
        let q = req.query.trim();
        let q = match q.get(..6) {
            Some(p) if p.eq_ignore_ascii_case("regex:") => &q[6..],
            _ => q,
        };
        let q = q.strip_prefix('"').and_then(|x| x.strip_suffix('"')).map(|x| x.replace("\"\"", "\"")).unwrap_or(q.to_string());
        return build_term(q, Mods { regex: true, ..base });
    }
    let mut p = Parser { s: req.query.chars().collect(), i: 0, depth: 0, today: local_today() };
    let node = p.parse_and(base)?;
    if p.i < p.s.len() {
        return Err("Unbalanced Everything search groups.".into());
    }
    Ok(node)
}

// ---------------------------------------------------------------- dates

/// Days since 1970-01-01 of a proleptic Gregorian date.
pub fn days_from_civil(y: i64, m: i64, d: i64) -> i64 {
    let y = if m <= 2 { y - 1 } else { y };
    let era = y.div_euclid(400);
    let yoe = y - era * 400;
    let mp = (m + 9) % 12;
    let doy = (153 * mp + 2) / 5 + d - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146_097 + doe - 719_468
}

pub fn civil_from_days(z: i64) -> (i64, i64, i64) {
    let z = z + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    (if m <= 2 { yoe + era * 400 + 1 } else { yoe + era * 400 }, m, d)
}

/// The local days `lo..hi` that one date word covers.
fn date_period(w: &str, today: i64) -> Option<(i64, i64)> {
    let (y, m, _) = civil_from_days(today);
    let monday = today - (today + 3).rem_euclid(7); // 1970-01-01 was a Thursday
    let month = |y: i64, m: i64| {
        let (ny, nm) = if m == 12 { (y + 1, 1) } else { (y, m + 1) };
        (days_from_civil(y, m, 1), days_from_civil(ny, nm, 1))
    };
    Some(match w {
        "today" => (today, today + 1),
        "yesterday" => (today - 1, today),
        "thisweek" => (monday, monday + 7),
        "lastweek" => (monday - 7, monday),
        "thismonth" => month(y, m),
        "lastmonth" => if m == 1 { month(y - 1, 12) } else { month(y, m - 1) },
        "thisyear" => (days_from_civil(y, 1, 1), days_from_civil(y + 1, 1, 1)),
        "lastyear" => (days_from_civil(y - 1, 1, 1), days_from_civil(y, 1, 1)),
        _ => {
            let parts: Vec<&str> = w.split(['-', '/']).collect();
            let num = |s: &str, len: std::ops::RangeInclusive<usize>| (len.contains(&s.len()) && s.bytes().all(|b| b.is_ascii_digit())).then(|| s.parse::<i64>().ok()).flatten();
            match parts.as_slice() {
                [ys] => {
                    let y = num(ys, 4..=4)?;
                    (days_from_civil(y, 1, 1), days_from_civil(y + 1, 1, 1))
                }
                [ys, ms] => {
                    let (y, m) = (num(ys, 4..=4)?, num(ms, 1..=2)?);
                    if !(1..=12).contains(&m) {
                        return None;
                    }
                    month(y, m)
                }
                [ys, ms, ds] => {
                    let (y, m, d) = (num(ys, 4..=4)?, num(ms, 1..=2)?, num(ds, 1..=2)?);
                    let day = days_from_civil(y, m, d);
                    if !(1..=12).contains(&m) || civil_from_days(day) != (y, m, d) {
                        return None;
                    }
                    (day, day + 1)
                }
                _ => return None,
            }
        }
    })
}

/// Parses a `dm:`/`dc:` argument into local days `lo..hi` (`i64::MIN`/`MAX`
/// for open ends): a date word, `a..b`, or `>`, `>=`, `<`, `<=`, `=` a date.
fn parse_date(arg: &str, today: i64) -> Result<(i64, i64), String> {
    let bad = || {
        format!(
            "Unsupported date '{arg}'. Use dm:today, yesterday, thisweek, lastweek, thismonth, lastmonth, thisyear, lastyear, \
             YYYY, YYYY-MM or YYYY-MM-DD, a range a..b, or >, >=, <, <= a date."
        )
    };
    let a = arg.trim().to_ascii_lowercase();
    let period = |w: &str| date_period(w.trim(), today).ok_or_else(bad);
    if let Some((x, y)) = a.split_once("..") {
        let (lo, _) = period(x)?;
        let (_, hi) = period(y)?;
        return Ok((lo, hi));
    }
    for (op, rest) in [(">=", a.strip_prefix(">=")), ("<=", a.strip_prefix("<=")), (">", a.strip_prefix('>')), ("<", a.strip_prefix('<')), ("=", a.strip_prefix('='))] {
        if let Some(r) = rest {
            let (lo, hi) = period(r)?;
            return Ok(match op {
                ">=" => (lo, i64::MAX),
                ">" => (hi, i64::MAX),
                "<=" => (i64::MIN, hi),
                "<" => (i64::MIN, lo),
                _ => (lo, hi),
            });
        }
    }
    period(&a)
}

/// UTC FILETIME of local midnight starting `day`; open ends map to 1 (so an
/// unknown time, 0, never matches) and `u64::MAX`.
fn local_midnight(day: i64) -> u64 {
    if day == i64::MIN {
        return 1;
    }
    if day == i64::MAX {
        return u64::MAX;
    }
    local_midnight_impl(day)
}

#[cfg(windows)]
fn local_midnight_impl(day: i64) -> u64 {
    use crate::ffi::{SystemTimeToFileTime, TzSpecificLocalTimeToSystemTime, FILETIME, SYSTEMTIME};
    let (y, m, d) = civil_from_days(day);
    let y = y.clamp(1601, 30_000);
    let local = SYSTEMTIME { year: y as u16, month: m as u16, day: d as u16, ..Default::default() };
    let mut utc = SYSTEMTIME::default();
    let mut ft = FILETIME::default();
    unsafe {
        if TzSpecificLocalTimeToSystemTime(std::ptr::null(), &local, &mut utc) == 0 || SystemTimeToFileTime(&utc, &mut ft) == 0 {
            return utc_midnight(day);
        }
    }
    ft.value()
}

#[cfg(not(windows))]
fn local_midnight_impl(day: i64) -> u64 {
    utc_midnight(day)
}

/// A wall-clock time without a zone, given as a FILETIME, as UTC by this
/// PC's rules for that date. Unchanged if Windows cannot convert it.
#[cfg(windows)]
pub fn local_to_utc(local: u64) -> u64 {
    use crate::ffi::{SystemTimeToFileTime, TzSpecificLocalTimeToSystemTime, FILETIME, SYSTEMTIME};
    const DAY: u64 = 86_400 * 10_000_000;
    if local == 0 {
        return 0;
    }
    let (y, m, d) = civil_from_days((local / DAY) as i64 - 134_774);
    if !(1602..=30_000).contains(&y) {
        return local;
    }
    let s = local % DAY / 10_000_000;
    let st = SYSTEMTIME { year: y as u16, month: m as u16, day: d as u16, hour: (s / 3600) as u16, minute: (s / 60 % 60) as u16, second: (s % 60) as u16, ..Default::default() };
    let (mut utc, mut ft) = (SYSTEMTIME::default(), FILETIME::default());
    if unsafe { TzSpecificLocalTimeToSystemTime(std::ptr::null(), &st, &mut utc) == 0 || SystemTimeToFileTime(&utc, &mut ft) == 0 } {
        return local;
    }
    ft.value() + local % 10_000_000
}

#[cfg(not(windows))]
pub fn local_to_utc(local: u64) -> u64 {
    local
}

fn utc_midnight(day: i64) -> u64 {
    ((day + 134_774).max(0) as u64) * 86_400 * 10_000_000 // 1601-01-01 is day -134774
}

#[cfg(windows)]
fn local_today() -> i64 {
    let mut st = crate::ffi::SYSTEMTIME::default();
    unsafe { crate::ffi::GetLocalTime(&mut st) };
    days_from_civil(st.year as i64, st.month as i64, st.day as i64)
}

#[cfg(not(windows))]
fn local_today() -> i64 {
    (std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_secs()) / 86_400) as i64
}

// ---------------------------------------------------------------- matching

#[inline]
fn fold_eq(a: u8, b_lower: u8) -> bool {
    a.to_ascii_lowercase() == b_lower
}

fn contains(hay: &[u8], needle: &[u8], fold: bool) -> bool {
    find_from(hay, needle, fold, 0).is_some()
}

fn find_from(hay: &[u8], needle: &[u8], fold: bool, from: usize) -> Option<usize> {
    if needle.is_empty() {
        return Some(from);
    }
    if hay.len() < needle.len() + from {
        return None;
    }
    let first = needle[0];
    let last_start = hay.len() - needle.len();
    let mut i = from;
    while i <= last_start {
        let rel = if fold && first.is_ascii_alphabetic() {
            memchr::memchr2(first, first.to_ascii_uppercase(), &hay[i..=last_start])
        } else {
            memchr::memchr(first, &hay[i..=last_start])
        }?;
        let at = i + rel;
        let window = &hay[at..at + needle.len()];
        let equal = if fold { window.iter().zip(needle).all(|(&a, &b)| fold_eq(a, b)) } else { window == needle };
        if equal {
            return Some(at);
        }
        i = at + 1;
    }
    None
}

fn is_word_char(c: char) -> bool {
    c.is_alphanumeric()
}

/// Whether the character ending just before byte `at` is a word character.
fn word_before(hay: &[u8], at: usize) -> bool {
    let mut start = at.saturating_sub(1);
    while start > 0 && at - start < 4 && (hay[start] & 0xC0) == 0x80 {
        start -= 1;
    }
    std::str::from_utf8(&hay[start..at]).ok().and_then(|s| s.chars().next_back()).is_some_and(is_word_char)
}

/// Whether the character starting at byte `at` is a word character.
fn word_at(hay: &[u8], at: usize) -> bool {
    let end = (at + utf8_len(hay[at])).min(hay.len());
    std::str::from_utf8(&hay[at..end]).ok().and_then(|s| s.chars().next()).is_some_and(is_word_char)
}

fn word(hay: &[u8], needle: &[u8], fold: bool) -> bool {
    let mut from = 0;
    while let Some(at) = find_from(hay, needle, fold, from) {
        let before = at == 0 || !word_before(hay, at);
        let end = at + needle.len();
        let after = end >= hay.len() || !word_at(hay, end);
        if before && after {
            return true;
        }
        from = at + 1;
    }
    false
}

#[inline]
fn utf8_len(b: u8) -> usize {
    match b {
        0x00..=0x7F => 1,
        0xC0..=0xDF => 2,
        0xE0..=0xEF => 3,
        0xF0..=0xF7 => 4,
        _ => 1,
    }
}

fn glob(p: &[u8], s: &[u8], fold: bool) -> bool {
    let (mut pi, mut si) = (0usize, 0usize);
    let mut star: Option<usize> = None;
    let mut mark = 0usize;
    let eq = |a: u8, b: u8| if fold { fold_eq(a, b) } else { a == b };
    while si < s.len() {
        if pi < p.len() && p[pi] == b'?' {
            si += utf8_len(s[si]);
            pi += 1;
            // Skip the continuation bytes of a multi-byte '?' in the pattern.
        } else if pi < p.len() && p[pi] == b'*' {
            star = Some(pi);
            pi += 1;
            mark = si;
        } else if pi < p.len() && eq(s[si], p[pi]) {
            pi += 1;
            si += 1;
        } else if let Some(st) = star {
            pi = st + 1;
            mark += utf8_len(s[mark]);
            si = mark;
        } else {
            return false;
        }
    }
    while pi < p.len() && p[pi] == b'*' {
        pi += 1;
    }
    pi == p.len() && si >= s.len()
}

fn match_bytes(m: &Matcher, hay: &[u8], fold: bool) -> bool {
    match m {
        Matcher::Sub(n) => contains(hay, n, fold),
        Matcher::Exact(n) => hay.len() == n.len() && hay.iter().zip(n).all(|(&a, &b)| if fold { fold_eq(a, b) } else { a == b }),
        Matcher::Word(n) => word(hay, n, fold),
        Matcher::Glob(p) => glob(p, hay, fold),
        Matcher::Regex(_) => false,
    }
}

fn text_matches(t: &Text, s: &str) -> bool {
    if let Matcher::Regex(re) = &t.m {
        return re.is_match(s);
    }
    if t.case {
        match_bytes(&t.m, s.as_bytes(), false)
    } else if s.is_ascii() {
        match_bytes(&t.m, s.as_bytes(), true)
    } else {
        match_bytes(&t.m, s.to_lowercase().as_bytes(), false)
    }
}

fn extension(name: &str) -> &str {
    match name.rfind('.') {
        Some(i) => &name[i + 1..],
        None => "",
    }
}

struct Cand<'a> {
    st: &'a Store,
    slot: usize,
    r: u32,
    rec: &'a Rec,
    name: &'a str,
    path: Option<String>,
}

impl<'a> Cand<'a> {
    fn path(&mut self) -> &str {
        if self.path.is_none() {
            let mut p = String::with_capacity(96);
            if !self.st.full_path(self.r, &mut p) {
                p.clear();
            }
            self.path = Some(p);
        }
        self.path.as_deref().unwrap()
    }
}

fn eval(n: &Node, c: &mut Cand) -> bool {
    match n {
        Node::All => true,
        Node::Never => false,
        Node::And(items) => items.iter().all(|x| eval(x, c)),
        Node::Or(items) => items.iter().any(|x| eval(x, c)),
        Node::Not(x) => !eval(x, c),
        Node::Files => !c.rec.is_dir(),
        Node::Folders => c.rec.is_dir(),
        Node::Ext(list) => {
            // Extensions name files only (as in Everything); `list` is lowercase.
            if c.rec.is_dir() {
                return false;
            }
            let e = extension(c.name);
            if e.is_ascii() {
                list.iter().any(|x| x.as_bytes().eq_ignore_ascii_case(e.as_bytes()))
            } else {
                let e = e.to_lowercase();
                list.iter().any(|x| *x == e)
            }
        }
        Node::Size(range) => !c.rec.is_dir() && c.rec.size >= range.lo && c.rec.size <= range.hi,
        Node::Magic(kinds) => !c.rec.is_dir() && kinds.contains(&c.st.kind(c.r)),
        Node::Mismatch => !c.rec.is_dir() && magic::mismatch(c.name, c.st.kind(c.r)).is_some(),
        Node::Subtree { slot, rec } => c.slot == *slot && c.st.is_below(c.r, *rec),
        Node::Exact { slot, rec } => c.slot == *slot && c.r == *rec,
        Node::Date { created, lo, hi } => {
            let t = if *created { c.rec.ctime } else { c.rec.mtime };
            t != 0 && t >= *lo && t < *hi
        }
        Node::Children { slot, rec } => c.slot == *slot && c.rec.parent == *rec && c.r != *rec,
        Node::Parent(_) | Node::Content(_) | Node::Blake(_) => false, // replaced during resolution
        // Files outside archives have no stored checksum.
        Node::Crc(v) => c.slot == ARCHIVE_SLOT && c.rec.attrs & entry::CRC != 0 && (c.rec.ctime >> 32) as u32 == *v,
        Node::InArchives(set) => c.slot == ARCHIVE_SLOT && set.contains(&c.rec.sec),
        Node::Entries(set) => c.slot == ARCHIVE_SLOT && c.rec.attrs & entry::IMPLIED == 0 && set.contains(&(c.rec.sec, c.rec.ctime as u32)),
        Node::InSet(set) => set.contains(&(c.slot, c.r)),
        Node::Text(t) => {
            if t.on_path {
                let p = c.path();
                text_matches(t, p)
            } else {
                text_matches(t, c.name)
            }
        }
    }
}

// ---------------------------------------------------------------- resolution

fn fold_path(p: &str) -> String {
    p.trim_end_matches('\\').to_lowercase()
}

/// Resolves exact paths to records. Paths are compared case-insensitively,
/// without trailing separators.
pub fn resolve_paths(stores: &[StoreRef], paths: &[String], dirs_only: bool) -> Vec<Option<(usize, u32)>> {
    let mut out = vec![None; paths.len()];
    let targets: Vec<String> = paths.iter().map(|p| fold_path(p)).collect();
    for sr in stores {
        let (root_name, len) = {
            let st = sr.store.read().unwrap();
            (fold_path(st.name(st.root)), st.recs.len())
        };
        let mine: Vec<usize> = (0..targets.len())
            .filter(|&i| out[i].is_none())
            .filter(|&i| targets[i] == root_name || targets[i].starts_with(&format!("{root_name}\\")))
            .collect();
        if mine.is_empty() {
            continue;
        }
        let mut wanted: HashMap<String, Vec<usize>> = HashMap::new();
        let mut lengths = [false; 1024];
        for &i in &mine {
            if targets[i] == root_name {
                out[i] = Some((sr.slot, sr.store.read().unwrap().root));
                continue;
            }
            let last = targets[i].rsplit('\\').next().unwrap_or("").to_string();
            if last.len() < lengths.len() {
                lengths[last.len()] = true;
            }
            wanted.entry(last).or_default().push(i);
        }
        if wanted.is_empty() {
            continue;
        }
        let mut path = String::new();
        let mut folded = String::new();
        let mut start = 0;
        while start < len {
            let st = sr.store.read().unwrap();
            let end = (start + CHUNK).min(st.recs.len());
            for r in start as u32..end as u32 {
                let rec = &st.recs[r as usize];
                if !rec.live() || (dirs_only && !rec.is_dir()) {
                    continue;
                }
                let name = st.name(r);
                if name.is_ascii() && (name.len() >= lengths.len() || !lengths[name.len()]) {
                    continue;
                }
                fold_into(&mut folded, name);
                let Some(list) = wanted.get(folded.as_str()) else { continue };
                if !st.full_path(r, &mut path) {
                    continue;
                }
                let full = fold_path(&path);
                for &i in list {
                    if out[i].is_none() && targets[i] == full {
                        out[i] = Some((sr.slot, r));
                    }
                }
            }
            start = end;
        }
    }
    out
}

fn uses_kinds(n: &Node) -> bool {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().any(uses_kinds),
        Node::Not(x) => uses_kinds(x),
        Node::Magic(_) | Node::Mismatch => true,
        _ => false,
    }
}

fn content_exprs(n: &Node, out: &mut Vec<String>) {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().for_each(|x| content_exprs(x, out)),
        Node::Not(x) => content_exprs(x, out),
        Node::Content(e) if !out.contains(e) => out.push(e.clone()),
        _ => {}
    }
}

/// Replaces `content:` terms with the records of the matching files.
fn resolve_content(node: &mut Node, stores: &[StoreRef], exprs: &[String], content: Option<&dyn Content>) -> Result<(), String> {
    fn put(n: &mut Node, map: &HashMap<String, HashSet<(usize, u32)>>) {
        match n {
            Node::And(v) | Node::Or(v) => v.iter_mut().for_each(|x| put(x, map)),
            Node::Not(x) => put(x, map),
            Node::Content(e) => *n = Node::InSet(map.get(e).cloned().unwrap_or_default()),
            _ => {}
        }
    }
    if exprs.is_empty() {
        return Ok(());
    }
    let content = content.ok_or("This index service instance has no content index; content: is unavailable.")?;
    let mut map = HashMap::new();
    for e in exprs {
        let paths = content.matching(e)?;
        let set: HashSet<(usize, u32)> = resolve_paths(stores, &paths, false).into_iter().flatten().collect();
        map.insert(e.clone(), set);
    }
    put(node, &map);
    Ok(())
}

/// Every live file below folder `rec` of a store, with size and modified time.
pub fn subtree_files(sr: &StoreRef, rec: u32) -> Vec<(String, u64, u64)> {
    let mut out = Vec::new();
    let mut path = String::new();
    let len = sr.store.read().unwrap().recs.len();
    let mut start = 0;
    while start < len {
        let st = sr.store.read().unwrap();
        let end = (start + CHUNK).min(st.recs.len());
        for r in start as u32..end as u32 {
            let x = &st.recs[r as usize];
            if x.live() && !x.is_dir() && st.is_below(r, rec) && st.full_path(r, &mut path) {
                out.push((path.clone(), x.size, x.mtime));
            }
        }
        start = end;
    }
    out
}

/// Replaces path terms that name a folder by drive-letter or UNC prefix
/// (`path:"D:\x\"`, `path:"\\server\share\x\"`) or exactly (`path:wfn:"D:\x"`)
/// with record checks.
fn resolve(node: &mut Node, stores: &[StoreRef]) {
    resolve_parents(node, stores);
    let mut wanted: Vec<(String, bool)> = Vec::new();
    collect(node, &mut wanted);
    if wanted.is_empty() {
        return;
    }
    let mut prefix: Vec<String> = Vec::new();
    let mut exact: Vec<String> = Vec::new();
    for (p, is_prefix) in &wanted {
        if *is_prefix { prefix.push(p.clone()) } else { exact.push(p.clone()) }
    }
    let rp = resolve_paths(stores, &prefix, true);
    let re = resolve_paths(stores, &exact, false);
    let map: HashMap<(String, bool), Option<(usize, u32)>> = prefix
        .iter()
        .zip(rp)
        .map(|(p, r)| ((fold_path(p), true), r))
        .chain(exact.iter().zip(re).map(|(p, r)| ((fold_path(p), false), r)))
        .collect();
    replace(node, &map);
}

/// Replaces `parent:` folders with record checks (`Never` if not indexed).
fn resolve_parents(node: &mut Node, stores: &[StoreRef]) {
    fn gather(n: &Node, out: &mut Vec<String>) {
        match n {
            Node::And(v) | Node::Or(v) => v.iter().for_each(|x| gather(x, out)),
            Node::Not(x) => gather(x, out),
            Node::Parent(p) => out.push(p.clone()),
            _ => {}
        }
    }
    fn put(n: &mut Node, map: &HashMap<String, Option<(usize, u32)>>) {
        match n {
            Node::And(v) | Node::Or(v) => v.iter_mut().for_each(|x| put(x, map)),
            Node::Not(x) => put(x, map),
            Node::Parent(p) => {
                *n = match map.get(&fold_path(p)) {
                    Some(Some((slot, rec))) => Node::Children { slot: *slot, rec: *rec },
                    _ => Node::Never,
                }
            }
            _ => {}
        }
    }
    let mut paths = Vec::new();
    gather(node, &mut paths);
    if paths.is_empty() {
        return;
    }
    let found = resolve_paths(stores, &paths, true);
    let map: HashMap<String, Option<(usize, u32)>> = paths.iter().map(|p| fold_path(p)).zip(found).collect();
    put(node, &map);
}

fn uses_sums(n: &Node) -> bool {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().any(uses_sums),
        Node::Not(x) => uses_sums(x),
        Node::Crc(_) | Node::Blake(_) => true,
        _ => false,
    }
}

/// Resolves a query for the archive store: folder paths may lie above an
/// archive, name it, or lie inside it, and terms about what a file holds or
/// when it was created never match an entry.
fn resolve_archives(node: &mut Node, v: &ArchiveView) -> Result<(), String> {
    match node {
        Node::And(items) | Node::Or(items) => return items.iter_mut().try_for_each(|x| resolve_archives(x, v)),
        Node::Not(x) => return resolve_archives(x, v),
        _ => {}
    }
    let resolved = match &*node {
        Node::Content(_) | Node::Magic(_) | Node::Mismatch | Node::Date { created: true, .. } => Node::Never,
        Node::Blake(value) => {
            let at: HashMap<i64, u32> = v.list.iter().enumerate().filter_map(|(i, a)| Some((a.as_ref()?.id, i as u32))).collect();
            Node::Entries(v.details.blake2sp(value)?.into_iter().filter_map(|(id, i)| Some((*at.get(&id)?, i))).collect())
        }
        Node::Parent(p) => {
            let (_, own, inside) = archives_at(v, p, true);
            let parents: Vec<Node> = own.into_iter().chain(inside).map(|rec| Node::Children { slot: ARCHIVE_SLOT, rec }).collect();
            if parents.is_empty() { Node::Never } else { Node::Or(parents) }
        }
        Node::Text(t) => match path_term(t) {
            Some((p, true)) => {
                let (below, own, inside) = archives_at(v, &p, true);
                let mut any: Vec<Node> = own.into_iter().chain(inside).map(|rec| Node::Subtree { slot: ARCHIVE_SLOT, rec }).collect();
                if !below.is_empty() {
                    any.push(Node::InArchives(below));
                }
                if any.is_empty() { Node::Never } else { Node::Or(any) }
            }
            Some((p, false)) => Node::InSet(archives_at(v, &p, false).2.into_iter().map(|r| (ARCHIVE_SLOT, r)).collect()),
            None => return Ok(()),
        },
        _ => return Ok(()),
    };
    *node = resolved;
    Ok(())
}

/// Archives below folder `path` (positions in the list), the record of the
/// archive that is `path`, and the entries at `path` inside an archive.
fn archives_at(v: &ArchiveView, path: &str, dirs_only: bool) -> (HashSet<u32>, Option<u32>, Vec<u32>) {
    let target = fold_path(path);
    let (mut below, mut own, mut holder) = (HashSet::new(), None, None);
    for (i, a) in v.list.iter().enumerate() {
        let Some(a) = a else { continue };
        let p = fold_path(&a.path);
        let under = |p: &str, dir: &str| p.len() > dir.len() && p.starts_with(dir) && p.as_bytes()[dir.len()] == b'\\';
        if p == target {
            own = Some(a.rec);
        } else if under(&p, &target) {
            below.insert(i as u32);
        } else if under(&target, &p) {
            holder = Some((i as u32, a.rec));
        }
    }
    let mut inside = Vec::new();
    if let Some((i, rec)) = holder {
        let st = v.store.store.read().unwrap();
        let mut full = String::new();
        for (r, x) in st.recs.iter().enumerate() {
            let r = r as u32;
            if x.live() && x.sec == i && r != rec && r != st.root && (x.is_dir() || !dirs_only) && st.full_path(r, &mut full) && fold_path(&full) == target {
                inside.push(r);
            }
        }
    }
    (below, own, inside)
}

/// `X:\...`
fn is_drive_path(p: &str) -> bool {
    let b = p.as_bytes();
    b.len() >= 3 && b[0].is_ascii_alphabetic() && b[1] == b':' && b[2] == b'\\'
}

/// `\\server\share` or `\\server\share\...` (both names non-empty).
fn is_unc_path(p: &str) -> bool {
    let Some(rest) = p.strip_prefix(r"\\") else { return false };
    let mut parts = rest.split('\\');
    matches!((parts.next(), parts.next()), (Some(server), Some(share)) if !server.is_empty() && !share.is_empty())
}

fn path_term(t: &Text) -> Option<(String, bool)> {
    if !t.on_path || t.case {
        return None;
    }
    let raw = &t.raw;
    if !(is_drive_path(raw) || is_unc_path(raw)) || raw.contains('*') || raw.contains('?') {
        return None;
    }
    match t.m {
        Matcher::Sub(_) if raw.ends_with('\\') => Some((raw.trim_end_matches('\\').to_string(), true)),
        Matcher::Exact(_) => Some((raw.clone(), false)),
        _ => None,
    }
}

fn collect(node: &Node, out: &mut Vec<(String, bool)>) {
    match node {
        Node::And(v) | Node::Or(v) => v.iter().for_each(|x| collect(x, out)),
        Node::Not(x) => collect(x, out),
        Node::Text(t) => {
            if let Some(p) = path_term(t) {
                out.push(p);
            }
        }
        _ => {}
    }
}

fn replace(node: &mut Node, map: &HashMap<(String, bool), Option<(usize, u32)>>) {
    match node {
        Node::And(v) | Node::Or(v) => v.iter_mut().for_each(|x| replace(x, map)),
        Node::Not(x) => replace(x, map),
        Node::Text(t) => {
            if let Some((p, is_prefix)) = path_term(t) {
                if let Some(found) = map.get(&(fold_path(&p), is_prefix)) {
                    *node = match (found, is_prefix) {
                        (Some((slot, rec)), true) => Node::Subtree { slot: *slot, rec: *rec },
                        (Some((slot, rec)), false) => Node::Exact { slot: *slot, rec: *rec },
                        // No such indexed folder or entry: nothing can match.
                        (None, _) => Node::Never,
                    };
                }
            }
        }
        _ => {}
    }
}

// ---------------------------------------------------------------- execution

struct Top {
    num: u64,
    text: String,
    slot: u32,
    r: u32,
    desc: bool,
}

impl Top {
    fn key_cmp(&self, num: u64, text: &str, slot: u32, r: u32) -> Ordering {
        let c = (self.num, self.text.as_str(), self.slot, self.r).cmp(&(num, text, slot, r));
        if self.desc { c.reverse() } else { c }
    }
}
impl PartialEq for Top {
    fn eq(&self, o: &Self) -> bool {
        self.cmp(o) == Ordering::Equal
    }
}
impl Eq for Top {}
impl PartialOrd for Top {
    fn partial_cmp(&self, o: &Self) -> Option<Ordering> {
        Some(self.cmp(o))
    }
}
impl Ord for Top {
    /// "Greater" is worse, so the max-heap keeps the worst kept entry on top.
    fn cmp(&self, o: &Self) -> Ordering {
        self.key_cmp(o.num, &o.text, o.slot, o.r)
    }
}

struct Worker {
    total: u64,
    heap: BinaryHeap<Top>,
    unknown: HashMap<(usize, u32), u32>,
}

fn fold_into(out: &mut String, s: &str) {
    out.clear();
    push_folded(out, s);
}

/// Appends `s` lowercased, without allocating for ASCII.
fn push_folded(out: &mut String, s: &str) {
    if s.is_ascii() {
        let start = out.len();
        out.push_str(s);
        out[start..].make_ascii_lowercase();
    } else {
        out.push_str(&s.to_lowercase());
    }
}

fn worker_threads(jobs: usize) -> usize {
    let cores = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4);
    cores.min(8).min(jobs).max(1)
}

/// Simplifies a resolved tree: an empty record set matches nothing, and
/// `Never`/`All` fold through `And`, `Or` and `Not`.
fn simplify(node: Node) -> Node {
    match node {
        Node::InSet(set) if set.is_empty() => Node::Never,
        Node::Not(x) => match simplify(*x) {
            Node::All => Node::Never,
            Node::Never => Node::All,
            x => Node::Not(Box::new(x)),
        },
        Node::And(v) => {
            let mut out = Vec::with_capacity(v.len());
            for x in v {
                match simplify(x) {
                    Node::Never => return Node::Never,
                    Node::All => {}
                    x => out.push(x),
                }
            }
            match out.len() {
                0 => Node::All,
                1 => out.pop().unwrap(),
                _ => Node::And(out),
            }
        }
        Node::Or(v) => {
            let mut out = Vec::with_capacity(v.len());
            for x in v {
                match simplify(x) {
                    Node::All => return Node::All,
                    Node::Never => {}
                    x => out.push(x),
                }
            }
            match out.len() {
                0 => Node::Never,
                1 => out.pop().unwrap(),
                _ => Node::Or(out),
            }
        }
        other => other,
    }
}

/// The records a resolved query can match at most.
#[derive(Debug, PartialEq)]
enum Scope {
    Any,
    /// Only records of these store slots.
    Slots(HashSet<usize>),
    /// Only these records (evaluated directly, without a scan). A store's
    /// root is a possible hit only when named this way (`path:wfn:"C:\"`).
    Records(HashSet<(usize, u32)>),
}

fn intersect(a: Scope, b: Scope) -> Scope {
    match (a, b) {
        (Scope::Any, x) | (x, Scope::Any) => x,
        (Scope::Slots(a), Scope::Slots(b)) => Scope::Slots(a.intersection(&b).copied().collect()),
        (Scope::Slots(s), Scope::Records(r)) | (Scope::Records(r), Scope::Slots(s)) => {
            Scope::Records(r.into_iter().filter(|(slot, _)| s.contains(slot)).collect())
        }
        (Scope::Records(a), Scope::Records(b)) => {
            let (small, large) = if a.len() <= b.len() { (a, b) } else { (b, a) };
            Scope::Records(small.into_iter().filter(|x| large.contains(x)).collect())
        }
    }
}

fn union(a: Scope, b: Scope) -> Scope {
    match (a, b) {
        (Scope::Any, _) | (_, Scope::Any) => Scope::Any,
        (Scope::Records(mut a), Scope::Records(b)) => {
            a.extend(b);
            Scope::Records(a)
        }
        (Scope::Slots(mut a), Scope::Slots(b)) => {
            a.extend(b);
            Scope::Slots(a)
        }
        (Scope::Slots(mut s), Scope::Records(r)) | (Scope::Records(r), Scope::Slots(mut s)) => {
            s.extend(r.into_iter().map(|(slot, _)| slot));
            Scope::Slots(s)
        }
    }
}

fn scope(n: &Node) -> Scope {
    match n {
        Node::Never => Scope::Records(HashSet::new()),
        Node::Exact { slot, rec } => Scope::Records(HashSet::from([(*slot, *rec)])),
        Node::InSet(set) => Scope::Records(set.clone()),
        Node::Subtree { slot, .. } | Node::Children { slot, .. } => Scope::Slots(HashSet::from([*slot])),
        Node::And(v) => v.iter().map(scope).fold(Scope::Any, intersect),
        Node::Or(v) => v.iter().map(scope).fold(Scope::Records(HashSet::new()), union),
        _ => Scope::Any,
    }
}

/// What one query does with each candidate record.
struct Exec<'a> {
    node: &'a Node,
    access: &'a dyn Access,
    readable_only: bool,
    visible_only: bool,
    /// For the archive store: which archives the caller may read.
    archives: Option<&'a [bool]>,
    keep: usize,
    sort: SortKey,
    desc: bool,
}

impl Exec<'_> {
    /// Checks record `r` of store `st` (slot `slot`) and keeps it in `w`
    /// when it is live, matches and the caller may see it.
    fn consider(&self, w: &mut Worker, scratch: &mut String, st: &Store, slot: usize, r: u32) {
        let Some(rec) = st.get(r) else { return };
        if let Some(allowed) = self.archives {
            // An archive itself is a hit of the file stores, not of this one.
            if rec.parent == st.root || !allowed.get(rec.sec as usize).copied().unwrap_or(false) {
                return;
            }
        }
        let mut c = Cand { st, slot, r, rec, name: st.name(r), path: None };
        if !eval(self.node, &mut c) {
            return;
        }
        if self.readable_only {
            match self.access.listable(slot, rec.sec) {
                Some(true) => {}
                Some(false) => return,
                None => {
                    w.unknown.entry((slot, rec.sec)).or_insert(r);
                    return;
                }
            }
        }
        if self.visible_only {
            let psec = st.recs.get(rec.parent as usize).map(|p| p.sec).unwrap_or(0);
            match self.access.listable(slot, psec) {
                Some(true) => {}
                Some(false) => return,
                None => {
                    w.unknown.entry((slot, psec)).or_insert(rec.parent);
                    return;
                }
            }
        }
        w.total += 1;
        if self.keep == 0 {
            return;
        }
        let (num, text): (u64, &str) = match self.sort {
            SortKey::Name => {
                fold_into(scratch, c.name);
                (0, scratch.as_str())
            }
            SortKey::Path => {
                fold_into(scratch, c.path());
                (0, scratch.as_str())
            }
            SortKey::Extension => {
                fold_into(scratch, extension(c.name));
                scratch.push('\u{0}');
                push_folded(scratch, c.name);
                (0, scratch.as_str())
            }
            SortKey::Size => (rec.size, ""),
            SortKey::Created => (if self.archives.is_some() { 0 } else { rec.ctime }, ""),
            SortKey::Modified => (rec.mtime, ""),
        };
        let slot = slot as u32;
        if w.heap.len() < self.keep {
            w.heap.push(Top { num, text: text.to_string(), slot, r, desc: self.desc });
        } else if w.heap.peek().unwrap().key_cmp(num, text, slot, r) == Ordering::Greater {
            w.heap.pop();
            w.heap.push(Top { num, text: text.to_string(), slot, r, desc: self.desc });
        }
    }

    /// Scans whole stores (those in `slots`, or all) in parallel chunks; a
    /// store's root is never a hit here.
    fn scan(&self, stores: &[StoreRef], slots: Option<&HashSet<usize>>) -> Vec<Worker> {
        let mut jobs: Vec<(usize, usize)> = Vec::new();
        for (i, sr) in stores.iter().enumerate() {
            if slots.is_some_and(|s| !s.contains(&sr.slot)) {
                continue;
            }
            let len = sr.store.read().unwrap().recs.len();
            let mut start = 0;
            while start < len {
                jobs.push((i, start));
                start += CHUNK;
            }
        }
        if jobs.is_empty() {
            return Vec::new();
        }
        let next = AtomicUsize::new(0);
        let threads = worker_threads(jobs.len());
        let jobs = &jobs;
        let next = &next;
        std::thread::scope(|scope| {
            let handles: Vec<_> = (0..threads)
                .map(|_| {
                    scope.spawn(move || {
                        let mut w = Worker { total: 0, heap: BinaryHeap::new(), unknown: HashMap::new() };
                        let mut scratch = String::new();
                        loop {
                            let j = next.fetch_add(1, AtomicOrdering::Relaxed);
                            let Some(&(si, start)) = jobs.get(j) else { break };
                            let sr = &stores[si];
                            let st = sr.store.read().unwrap();
                            let end = (start + CHUNK).min(st.recs.len());
                            for r in start as u32..end as u32 {
                                if r != st.root {
                                    self.consider(&mut w, &mut scratch, &st, sr.slot, r);
                                }
                            }
                        }
                        w
                    })
                })
                .collect();
            handles.into_iter().map(|h| h.join().unwrap()).collect()
        })
    }

    /// Checks only the given records, `CHUNK` of them per read lock.
    fn records(&self, stores: &[StoreRef], set: &HashSet<(usize, u32)>) -> Vec<Worker> {
        let mut by_slot: HashMap<usize, Vec<u32>> = HashMap::new();
        for &(slot, r) in set {
            by_slot.entry(slot).or_default().push(r);
        }
        let mut w = Worker { total: 0, heap: BinaryHeap::new(), unknown: HashMap::new() };
        let mut scratch = String::new();
        for sr in stores {
            let Some(list) = by_slot.get_mut(&sr.slot) else { continue };
            list.sort_unstable();
            for part in list.chunks(CHUNK) {
                let st = sr.store.read().unwrap();
                for &r in part {
                    self.consider(&mut w, &mut scratch, &st, sr.slot, r);
                }
            }
        }
        vec![w]
    }
}

/// Runs a query. Every match is returned with `visible` telling whether the
/// caller may list its parent folder; `visible_only` drops the others before
/// counting and paging. Security IDs not yet evaluated for the caller make the
/// outcome `NeedAccess`; evaluate them and run the query again.
///
/// With `content:` terms, only records the caller may read themselves (their
/// own security ID, not the parent's) are returned at all (SPEC IDX-18).
///
/// Only the stores a query can match are scanned; a query limited to named
/// records (`path:wfn:`, `content:`) checks just those.
pub fn query(stores: &[StoreRef], req: &QueryRequest, access: &dyn Access, content: Option<&dyn Content>) -> Result<Outcome<QueryResult>, String> {
    query_with(stores, req, access, content, None)
}

/// `query`, also looking inside archives when the request asks for it (SPEC
/// IDX-24). With `archives: hide` the archive store is not touched.
pub fn query_with(
    stores: &[StoreRef],
    req: &QueryRequest,
    access: &dyn Access,
    content: Option<&dyn Content>,
    archives: Option<&ArchiveView>,
) -> Result<Outcome<QueryResult>, String> {
    let mut node = compile(req)?;
    let archives = match req.archives {
        ArchiveMode::Hide => None,
        _ => Some(archives.ok_or("This index service instance has no archive index; archives cannot be searched.")?),
    };
    if archives.is_none() && uses_sums(&node) {
        return Err("Only files inside archives have stored checksums; include archive contents to use crc32: or blake2sp:.".into());
    }
    let inside = match archives {
        Some(v) => {
            let mut n = compile(req)?;
            resolve_archives(&mut n, v)?;
            simplify(n)
        }
        None => Node::Never,
    };
    if req.archives == ArchiveMode::Only {
        node = Node::Never;
    }
    let mut exprs = Vec::new();
    content_exprs(&node, &mut exprs);
    // Content terms, and content kinds (`magic:`, `mismatch:`), tell what a
    // file holds: only files the caller may read are returned.
    let readable_only = !exprs.is_empty() || uses_kinds(&node);
    resolve_content(&mut node, stores, &exprs, content)?;
    resolve(&mut node, stores);
    let node = simplify(node);
    if matches!(node, Node::Never) && matches!(inside, Node::Never) {
        return Ok(Outcome::Done(QueryResult::default()));
    }
    let count = req.count.min(MAX_COUNT) as usize;
    // Paging deeper than MAX_OFFSET is refused rather than holding a heap of
    // that size; a count of 0 asks for the total only.
    if req.offset > MAX_OFFSET {
        return Err(format!("offset is limited to {MAX_OFFSET}"));
    }
    let keep = if count == 0 { 0 } else { req.offset as usize + count };
    let exec = Exec { node: &node, access, readable_only, visible_only: req.visible_only, archives: None, keep, sort: req.sort, desc: req.descending };
    let mut workers = match scope(&node) {
        Scope::Any => exec.scan(stores, None),
        Scope::Slots(slots) => exec.scan(stores, Some(&slots)),
        Scope::Records(set) => exec.records(stores, &set),
    };
    if let (Some(v), false) = (archives, matches!(inside, Node::Never)) {
        let exec = Exec { node: &inside, access, readable_only: false, visible_only: false, archives: Some(&v.allowed), keep, sort: req.sort, desc: req.descending };
        let store = std::slice::from_ref(&v.store);
        workers.extend(match scope(&inside) {
            Scope::Records(set) => exec.records(store, &set),
            _ => exec.scan(store, None),
        });
    }
    let node = &node;

    let mut unknown: HashMap<(usize, u32), u32> = HashMap::new();
    let mut total = 0;
    let mut all: Vec<Top> = Vec::new();
    for w in workers {
        total += w.total;
        for (k, v) in w.unknown {
            unknown.entry(k).or_insert(v);
        }
        all.extend(w.heap.into_vec());
    }
    if !unknown.is_empty() {
        return Ok(Outcome::NeedAccess(unknown.into_iter().map(|((slot, sec), dir)| Unknown { slot, sec, dir }).collect()));
    }
    all.sort();
    let page: Vec<&Top> = all.iter().skip(req.offset as usize).take(count).collect();

    // Build the page under one short read lock per store. Verdicts the page
    // still lacks (a parent folder's security ID the scan did not need) are
    // decided for just these hits and the page is built again, rather than
    // scanning every store again (I5.5).
    let by_slot: HashMap<usize, &StoreRef> = stores.iter().map(|s| (s.slot, s)).collect();
    let mut decided: HashMap<(usize, u32), bool> = HashMap::new();
    let mut hits: Vec<Option<Hit>>;
    let mut round = 0;
    loop {
        let listable = |slot: usize, sec: u32| access.listable(slot, sec).or_else(|| decided.get(&(slot, sec)).copied());
        let (built, unknown) = build_page(&page, &by_slot, node, readable_only, &listable);
        hits = built;
        if unknown.is_empty() {
            break;
        }
        let unknown: Vec<Unknown> = unknown.into_iter().map(|((slot, sec), dir)| Unknown { slot, sec, dir }).collect();
        round += 1;
        match access.decide(&unknown) {
            Some(v) if round == 1 && v.len() == unknown.len() => {
                decided.extend(unknown.iter().zip(v).map(|(u, d)| ((u.slot, u.sec), d)));
            }
            _ => return Ok(Outcome::NeedAccess(unknown)),
        }
    }
    if let Some(v) = archives {
        archive_page(&page, v, &inside, &mut hits);
    }
    let mut hits: Vec<Hit> = hits.into_iter().flatten().collect();
    if let (Some(c), true) = (content, readable_only && req.locations > 0) {
        for h in hits.iter_mut().filter(|h| !h.folder && h.archive.is_none()) {
            h.locations = Some(c.locations(&h.path, &exprs, req.locations));
        }
    }
    Ok(Outcome::Done(QueryResult { total, hits }))
}

/// One page of hits for `page`, and the verdicts `listable` does not have yet
/// (with a directory that carries each).
fn build_page(
    page: &[&Top],
    by_slot: &HashMap<usize, &StoreRef>,
    node: &Node,
    readable_only: bool,
    listable: &dyn Fn(usize, u32) -> Option<bool>,
) -> (Vec<Option<Hit>>, HashMap<(usize, u32), u32>) {
    let mut hits: Vec<Option<Hit>> = vec![None; page.len()];
    let mut path = String::new();
    let mut unknown: HashMap<(usize, u32), u32> = HashMap::new();
    for slot in page.iter().map(|t| t.slot as usize).collect::<HashSet<_>>() {
        let Some(sr) = by_slot.get(&slot) else { continue };
        let st = sr.store.read().unwrap();
        for (i, t) in page.iter().enumerate().filter(|(_, t)| t.slot as usize == slot) {
            let Some(rec) = st.get(t.r) else { continue };
            // The record may have changed since the scan (deleted, its record
            // number or slot reused): it must still match, and with content
            // terms still be readable by the caller.
            let mut c = Cand { st: &st, slot, r: t.r, rec, name: st.name(t.r), path: None };
            if !eval(node, &mut c) || (readable_only && listable(slot, rec.sec) != Some(true)) {
                continue;
            }
            if !st.full_path(t.r, &mut path) {
                continue;
            }
            let visible = if t.r == st.root {
                true
            } else {
                let psec = st.recs.get(rec.parent as usize).map(|p| p.sec).unwrap_or(0);
                listable(slot, psec).unwrap_or_else(|| {
                    unknown.entry((slot, psec)).or_insert(rec.parent);
                    false
                })
            };
            hits[i] = Some(Hit {
                visible,
                path: path.clone(),
                folder: rec.is_dir(),
                size: rec.size as i64,
                modified: rec.mtime,
                created: rec.ctime,
                attributes: rec.attrs | if rec.is_dir() { ATTR_DIRECTORY } else { 0 },
                locations: None,
                archive: None,
            });
        }
    }
    (hits, unknown)
}

/// Fills in the hits of `page` that are archive entries.
fn archive_page(page: &[&Top], v: &ArchiveView, node: &Node, hits: &mut [Option<Hit>]) {
    let mut wanted: Vec<(usize, (i64, u32))> = Vec::new();
    {
        let st = v.store.store.read().unwrap();
        let mut path = String::new();
        for (i, t) in page.iter().enumerate().filter(|(_, t)| t.slot as usize == ARCHIVE_SLOT) {
            let Some(rec) = st.get(t.r) else { continue };
            let Some(Some(a)) = v.list.get(rec.sec as usize) else { continue };
            let mut c = Cand { st: &st, slot: ARCHIVE_SLOT, r: t.r, rec, name: st.name(t.r), path: None };
            if !eval(node, &mut c) || !st.full_path(t.r, &mut path) {
                continue;
            }
            let flags: Vec<&str> = entry::FLAGS.iter().filter(|(bit, _)| rec.attrs & bit != 0).map(|(_, name)| *name).collect();
            let mut about = serde_json::json!({"id": a.id, "path": a.path, "zone": if rec.attrs & entry::LOCAL != 0 { "local" } else { "utc" }, "flags": flags});
            if rec.attrs & entry::IMPLIED == 0 {
                about["index"] = (rec.ctime as u32).into();
                wanted.push((i, (a.id, rec.ctime as u32)));
            }
            hits[i] = Some(Hit {
                visible: true,
                path: path.clone(),
                folder: rec.is_dir(),
                size: rec.size as i64,
                modified: rec.mtime,
                created: 0,
                attributes: rec.attrs & ATTR_DIRECTORY,
                locations: None,
                archive: Some(about),
            });
        }
    }
    let keys: Vec<(i64, u32)> = wanted.iter().map(|w| w.1).collect();
    for ((i, _), d) in wanted.into_iter().zip(v.details.details(&keys)) {
        let (Some(Hit { path, archive: Some(about), .. }), Some(d)) = (&mut hits[i], d) else { continue };
        // Only when it still is the same entry: a new listing may have been
        // committed since the search.
        if about["path"].as_str().is_some_and(|a| path.len() == a.len() + 1 + d.path.len() && path.ends_with(&d.path)) {
            about["stored"] = d.stored.into();
            if let Some(s) = d.sum {
                about["sum"] = serde_json::json!({"algo": s.algo, "value": s.value});
            }
        }
    }
}

// ---------------------------------------------------------------- folder sizes

/// Recursive sizes of exact folder paths, counting everything indexed (the
/// administrator view, for disk analysis), with each folder's newest change
/// (COLS-06, a FILETIME, 0 unknown). `None` for a path that is not an indexed
/// folder.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FolderInfo {
    pub size: u64,
    pub newest: u64,
    /// COLS-07: files and folders below it at any depth (everything indexed).
    pub files: u32,
    pub dirs: u32,
    /// COLS-07: how many of those are inside folders the caller cannot list.
    pub hidden_files: u32,
    pub hidden_dirs: u32,
}

/// Hidden contents follow the caller's access: a folder the caller cannot list
/// hides everything below it from the caller's own view, so its counts are
/// reported as hidden in every requested folder above it. A requested folder
/// the caller cannot list hides all of its contents.
pub fn folder_sizes(stores: &[StoreRef], paths: &[String], access: &dyn Access) -> Outcome<Vec<Option<FolderInfo>>> {
    let found = resolve_paths(stores, paths, true);
    let mut out: Vec<Option<FolderInfo>> = vec![None; paths.len()];
    let mut unknown: HashMap<(usize, u32), u32> = HashMap::new();
    for sr in stores {
        let mut wanted: HashMap<u32, Vec<usize>> = HashMap::new();
        for (i, f) in found.iter().enumerate() {
            if let Some((slot, r)) = *f {
                if slot == sr.slot {
                    wanted.entry(r).or_default().push(i);
                }
            }
        }
        if wanted.is_empty() {
            continue;
        }
        let mut verdicts: HashMap<u32, Option<bool>> = HashMap::new();
        let mut listable = |sec: u32| *verdicts.entry(sec).or_insert_with(|| access.listable(sr.slot, sec));
        let mut hidden: HashMap<u32, (u32, u32)> = HashMap::new();
        // Only folders below a requested folder the caller may list (or is
        // not decided for) can hide anything from it; a requested folder
        // without subfolders needs no scan.
        let mut scan = false;
        {
            let st = sr.store.read().unwrap();
            for &w in wanted.keys() {
                let Some(rec) = st.get(w).filter(|r| r.is_dir()) else { continue };
                let verdict = listable(rec.sec);
                match verdict {
                    Some(true) => {}
                    Some(false) => {
                        hidden.insert(w, st.counts(w));
                    }
                    None => {
                        unknown.entry((sr.slot, rec.sec)).or_insert(w);
                    }
                }
                if verdict != Some(false) && st.counts(w).1 > 0 {
                    scan = true;
                }
            }
        }
        // Folders the caller cannot list, in chunks of `CHUNK` records per
        // read lock like a query scan. Between chunks the store may change,
        // so the hidden counts can mix two states of a changing tree; sizes
        // and totals are read under one lock at the end.
        let mut below = Requested { wanted: &wanted, memo: Vec::new(), chain: Vec::new(), gen: 0 };
        let len = if scan { sr.store.read().unwrap().recs.len() } else { 0 };
        let mut start = 0;
        while start < len {
            let st = sr.store.read().unwrap();
            below.sync(&st);
            let end = (start + CHUNK).min(st.recs.len());
            for r in start as u32..end as u32 {
                let rec = &st.recs[r as usize];
                if !rec.live() || !rec.is_dir() || r == st.root {
                    continue;
                }
                let verdict = listable(rec.sec);
                if verdict == Some(true) || !below.contains(&st, rec.parent) {
                    continue;
                }
                let (files, dirs) = st.counts(r);
                let mut p = rec.parent;
                for _ in 0..1024 {
                    let Some(prec) = st.get(p) else { break };
                    // nothing above p was requested
                    if !below.contains(&st, p) {
                        break;
                    }
                    if verdict.is_none() {
                        // only an undecided folder below a requested one matters
                        if wanted.contains_key(&p) {
                            unknown.entry((sr.slot, rec.sec)).or_insert(r);
                            break;
                        }
                    } else {
                        if listable(prec.sec) == Some(false) {
                            break;
                        }
                        if wanted.contains_key(&p) {
                            let h = hidden.entry(p).or_insert((0, 0));
                            h.0 = h.0.saturating_add(files);
                            h.1 = h.1.saturating_add(dirs);
                        }
                    }
                    if p == st.root || prec.parent == p {
                        break;
                    }
                    p = prec.parent;
                }
            }
            start = end;
        }
        let st = sr.store.read().unwrap();
        for (&w, idx) in &wanted {
            let Some(rec) = st.get(w).filter(|r| r.is_dir()) else { continue };
            let (files, dirs) = st.counts(w);
            let (hidden_files, hidden_dirs) = hidden.get(&w).copied().unwrap_or((0, 0));
            let info = FolderInfo { size: rec.size, newest: st.newest(w), files, dirs, hidden_files, hidden_dirs };
            for &i in idx {
                out[i] = Some(info);
            }
        }
    }
    if !unknown.is_empty() {
        return Outcome::NeedAccess(unknown.into_iter().map(|((slot, sec), dir)| Unknown { slot, sec, dir }).collect());
    }
    Outcome::Done(out)
}

/// Which folders of one store are requested folders or below one, memoized
/// per record (0 not known yet, 1 no, 2 yes) while the folder tree is
/// unchanged (`Store::dir_gen`).
struct Requested<'a> {
    wanted: &'a HashMap<u32, Vec<usize>>,
    memo: Vec<u8>,
    chain: Vec<u32>,
    gen: u64,
}

impl Requested<'_> {
    /// Call after taking the store's lock: forgets what a folder move made stale.
    fn sync(&mut self, st: &Store) {
        if st.dir_gen != self.gen {
            self.memo.clear();
            self.gen = st.dir_gen;
        }
        if self.memo.len() < st.recs.len() {
            self.memo.resize(st.recs.len(), 0);
        }
        for &w in self.wanted.keys() {
            if let Some(m) = self.memo.get_mut(w as usize) {
                *m = 2;
            }
        }
    }

    /// Whether folder `x` is a requested folder or below one.
    fn contains(&mut self, st: &Store, x: u32) -> bool {
        self.chain.clear();
        let mut cur = x;
        let value = loop {
            match self.memo.get(cur as usize) {
                None => break 1,
                Some(&m) if m != 0 => break m,
                _ => {}
            }
            self.chain.push(cur);
            let Some(rec) = st.get(cur) else { break 1 };
            if cur == st.root || rec.parent == cur || self.chain.len() > 1024 {
                break 1;
            }
            cur = rec.parent;
        };
        for &c in &self.chain {
            self.memo[c as usize] = value;
        }
        value == 2
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::Entry;

    struct Fake {
        denied: Vec<u32>,
        known: bool,
    }
    impl Access for Fake {
        fn principal(&self) -> &str {
            "S-1-5-21-test"
        }
        fn listable(&self, _slot: usize, sec: u32) -> Option<bool> {
            if !self.known && sec == 99 {
                return None;
            }
            Some(!self.denied.contains(&sec))
        }
    }
    fn open() -> Fake {
        Fake { denied: vec![], known: true }
    }

    fn e(parent: u32, name: &str, size: u64, dir: bool, mtime: u64) -> Entry {
        Entry { parent, name: name.into(), size, mtime, ctime: mtime / 2, attrs: if dir { 0x10 } else { 0x20 }, sec: 1 }
    }

    /// C:\Projects\Pathweft\{Search\EverythingSearchClient.cs, PaneSearch.cs, notes.TXT},
    /// C:\Projects\Other\readme.md, C:\Windows\notepad.exe, C:\Data Ä\Ölfile.txt
    fn sample() -> Vec<StoreRef> {
        let mut s = Store::new(5, "C:", 64);
        s.set(20, Some(&e(5, "Projects", 0, true, 10)));
        s.set(21, Some(&e(20, "Pathweft", 0, true, 11)));
        s.set(22, Some(&e(21, "Search", 0, true, 12)));
        s.set(30, Some(&e(22, "EverythingSearchClient.cs", 300, false, 30)));
        s.set(31, Some(&e(21, "PaneSearch.cs", 200, false, 31)));
        s.set(32, Some(&e(21, "notes.TXT", 50, false, 32)));
        s.set(23, Some(&e(20, "Other", 0, true, 13)));
        s.set(33, Some(&e(23, "readme.md", 10, false, 33)));
        s.set(24, Some(&e(5, "Windows", 0, true, 14)));
        s.set(34, Some(&e(24, "notepad.exe", 4000, false, 34)));
        s.set(25, Some(&e(5, "Data Ä", 0, true, 15)));
        s.set(35, Some(&e(25, "Ölfile.txt", 1, false, 35)));
        vec![StoreRef { slot: 0, store: Arc::new(RwLock::new(s)) }]
    }

    fn run(stores: &[StoreRef], q: &str) -> Vec<String> {
        run_req(stores, QueryRequest { query: q.into(), count: 100, sort: SortKey::Path, ..Default::default() })
    }
    fn run_req(stores: &[StoreRef], req: QueryRequest) -> Vec<String> {
        match query(stores, &req, &open(), None).unwrap() {
            Outcome::Done(r) => r.hits.into_iter().map(|h| h.path).collect(),
            Outcome::NeedAccess(_) => panic!("need access"),
        }
    }

    #[test]
    fn substrings_wildcards_and_case() {
        let s = sample();
        assert_eq!(run(&s, "search"), vec![
            r"C:\Projects\Pathweft\PaneSearch.cs",
            r"C:\Projects\Pathweft\Search",
            r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs",
        ]);
        assert_eq!(run(&s, "*.cs").len(), 2);
        assert_eq!(run(&s, "*.txt").len(), 2);
        assert_eq!(run(&s, "case:*.txt"), vec![r"C:\Data Ä\Ölfile.txt"]);
        assert_eq!(run(&s, "öl"), vec![r"C:\Data Ä\Ölfile.txt"]);
        assert_eq!(run(&s, "pane?earch.cs"), vec![r"C:\Projects\Pathweft\PaneSearch.cs"]);
        assert_eq!(run(&s, "*Ä*"), vec![r"C:\Data Ä"]);
    }

    #[test]
    fn operators_groups_and_functions() {
        let s = sample();
        assert_eq!(run(&s, "file: <*.md | *.exe>"), vec![r"C:\Projects\Other\readme.md", r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "*.cs !pane"), vec![r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs"]);
        assert_eq!(run(&s, "folder: p"), vec![r"C:\Projects", r"C:\Projects\Pathweft"]);
        assert_eq!(run(&s, "ext:md;exe"), vec![r"C:\Projects\Other\readme.md", r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "size:>1kb"), vec![r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "<size:>1kb>"), vec![r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "size:10..60"), vec![r"C:\Projects\Other\readme.md", r"C:\Projects\Pathweft\notes.TXT"]);
        assert_eq!(run(&s, "ww:search"), vec![r"C:\Projects\Pathweft\Search"]);
        assert_eq!(run(&s, "wfn:readme.md"), vec![r"C:\Projects\Other\readme.md"]);
        assert_eq!(run(&s, r#"regex:"^note.*\.(exe|txt)$""#),vec![r"C:\Projects\Pathweft\notes.TXT", r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "a|"), run(&s, "a"));
        assert!(compile(&QueryRequest { query: "dupe:".into(), ..Default::default() }).unwrap_err().contains("dupe:"));
        assert!(compile(&QueryRequest { query: "dm:someday".into(), ..Default::default() }).unwrap_err().contains("someday"));
        assert!(compile(&QueryRequest { query: "<abc".into(), ..Default::default() }).is_err());
        assert!(compile(&QueryRequest { query: "\"abc".into(), ..Default::default() }).is_err());
    }

    #[test]
    fn date_words_ranges_and_operators() {
        let d = |y, m, dd| days_from_civil(y, m, dd);
        let today = d(2026, 11, 19); // a Thursday
        for day in [d(1970, 1, 1), d(2000, 2, 29), today, d(2100, 3, 1)] {
            let (y, m, dd) = civil_from_days(day);
            assert_eq!(days_from_civil(y, m, dd), day);
        }
        assert_eq!(d(1970, 1, 1), 0);
        let p = |a: &str| parse_date(a, today);
        assert_eq!(p("today"), Ok((today, today + 1)));
        assert_eq!(p("Yesterday"), Ok((today - 1, today)));
        assert_eq!(p("thisweek"), Ok((d(2026, 11, 16), d(2026, 11, 23))), "weeks start on Monday");
        assert_eq!(p("lastweek"), Ok((d(2026, 11, 9), d(2026, 11, 16))));
        assert_eq!(p("thismonth"), Ok((d(2026, 11, 1), d(2026, 12, 1))));
        assert_eq!(p("lastmonth"), Ok((d(2026, 10, 1), d(2026, 11, 1))));
        assert_eq!(parse_date("lastmonth", d(2026, 1, 5)), Ok((d(2025, 12, 1), d(2026, 1, 1))));
        assert_eq!(parse_date("thismonth", d(2026, 12, 31)), Ok((d(2026, 12, 1), d(2027, 1, 1))));
        assert_eq!(p("thisyear"), Ok((d(2026, 1, 1), d(2027, 1, 1))));
        assert_eq!(p("lastyear"), Ok((d(2025, 1, 1), d(2026, 1, 1))));
        assert_eq!(p("2024"), Ok((d(2024, 1, 1), d(2025, 1, 1))));
        assert_eq!(p("2024-02"), Ok((d(2024, 2, 1), d(2024, 3, 1))));
        assert_eq!(p("2024-2-29"), Ok((d(2024, 2, 29), d(2024, 3, 1))));
        assert_eq!(p("2024/02/29"), p("2024-02-29"));
        assert_eq!(p("2024-01-10..2024-01-12"), Ok((d(2024, 1, 10), d(2024, 1, 13))), "both ends inclusive");
        assert_eq!(p("2023..lastmonth"), Ok((d(2023, 1, 1), d(2026, 11, 1))));
        assert_eq!(p(">2026-11-01"), Ok((d(2026, 11, 2), i64::MAX)));
        assert_eq!(p(">=2026-11"), Ok((d(2026, 11, 1), i64::MAX)));
        assert_eq!(p("<2026"), Ok((i64::MIN, d(2026, 1, 1))));
        assert_eq!(p("<=yesterday"), Ok((i64::MIN, today)));
        assert_eq!(p("=today"), p("today"));
        for bad in ["", "someday", "2025-02-29", "2026-13", "2026-00-10", "26-01-01", "2026-1-1-1", ">", "..2026", "2026-11-19x"] {
            assert!(p(bad).is_err(), "{bad}");
        }
        assert_eq!(local_midnight(i64::MIN), 1);
        assert_eq!(local_midnight(i64::MAX), u64::MAX);
        assert!(local_midnight(d(2026, 11, 20)) > local_midnight(d(2026, 11, 19)));
    }

    #[test]
    fn date_filters_on_modified_and_created_times() {
        let d = |y, m, dd| days_from_civil(y, m, dd);
        let at = |day: i64, hours: u64| local_midnight(day) + hours * 3600 * 10_000_000;
        let mut s = Store::new(5, "C:", 64);
        let mut f = |r: u32, name: &str, mtime: u64, ctime: u64| {
            s.set(r, Some(&Entry { parent: 5, name: name.into(), size: 1, mtime, ctime, attrs: 0x20, sec: 1 }));
        };
        f(20, "early.txt", at(d(2026, 11, 18), 0), at(d(2024, 3, 1), 12));
        f(21, "late.txt", at(d(2026, 11, 18), 23), at(d(2026, 11, 18), 1));
        f(22, "next.txt", at(d(2026, 11, 19), 0), at(d(2026, 11, 19), 0));
        f(23, "unknown.txt", 0, 0);
        let s = vec![StoreRef { slot: 0, store: Arc::new(RwLock::new(s)) }];
        assert_eq!(run(&s, "dm:2026-11-18"), vec![r"C:\early.txt", r"C:\late.txt"]);
        assert_eq!(run(&s, "datemodified:>=2026-11-19"), vec![r"C:\next.txt"]);
        assert_eq!(run(&s, "dm:<2026-11-19"), vec![r"C:\early.txt", r"C:\late.txt"], "unknown times never match");
        assert_eq!(run(&s, "dm:2026-11-18..2026-11-19 !late"), vec![r"C:\early.txt", r"C:\next.txt"]);
        assert_eq!(run(&s, "dc:2024"), vec![r"C:\early.txt"]);
        assert_eq!(run(&s, "datecreated:2026-11"), vec![r"C:\late.txt", r"C:\next.txt"]);
        assert_eq!(run(&s, "<dc:2024 | dm:2026-11-19> *.txt"), vec![r"C:\early.txt", r"C:\next.txt"]);
        assert_eq!(run(&s, "!dm:2026"), vec![r"C:\unknown.txt"]);
    }

    #[test]
    fn parent_matches_direct_children_only() {
        let s = sample();
        assert_eq!(run(&s, r"parent:C:\Projects"), vec![r"C:\Projects\Other", r"C:\Projects\Pathweft"]);
        assert_eq!(run(&s, r#"parent:"c:\projects\pathweft\" *.cs"#), vec![r"C:\Projects\Pathweft\PaneSearch.cs"]);
        assert_eq!(run(&s, r"folder: parent:C:\"), vec![r"C:\Data Ä", r"C:\Projects", r"C:\Windows"]);
        assert_eq!(run(&s, r"parent:C:"), run(&s, r"parent:C:\"));
        assert_eq!(run(&s, r"parent:C:\Missing"), Vec::<String>::new());
        assert_eq!(run(&s, r"parent:C:\Projects\Pathweft\notes.TXT"), Vec::<String>::new(), "a file has no children");
        assert_eq!(run(&s, r"<parent:C:\Windows | parent:C:\Projects\Other> file:"), vec![r"C:\Projects\Other\readme.md", r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, r"file: *.cs !parent:C:\Projects\Pathweft"), vec![r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs"]);
        assert!(compile(&QueryRequest { query: "parent:".into(), ..Default::default() }).is_err());
    }

    #[test]
    fn pathweft_compositions() {
        let s = sample();
        // IndexedQuery.Compose(query, folder) with Path, Case and WholeWord modifiers.
        assert_eq!(run(&s, r#"<*.cs> path:"C:\Projects\Pathweft\""#).len(), 2);
        assert_eq!(run(&s, r#"<*.cs> path:"c:\projects\pathweft\search\""#), vec![r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs"]);
        assert_eq!(run(&s, r#"<readme> path:"C:\Projects\Pathweft\""#), Vec::<String>::new());
        assert_eq!(run(&s, r#"path:<other\readme>"#), vec![r"C:\Projects\Other\readme.md"]);
        assert_eq!(run(&s, r#"case:ww:path:<Search>"#), vec![
            r"C:\Projects\Pathweft\Search",
            r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs",
        ]);
        assert_eq!(run(&s, r#"regex:"^Pane.*""#), vec![r"C:\Projects\Pathweft\PaneSearch.cs"]);
        // EverythingSearchClient.FolderExpression.
        assert_eq!(run(&s, r#"folder: <path:wfn:"C:\Projects\Pathweft" | path:wfn:"C:\Windows">"#), vec![
            r"C:\Projects\Pathweft",
            r"C:\Windows",
        ]);
        // MCP cleanup: file: path:"root\" pattern
        assert_eq!(run(&s, r#"file: path:"C:\Projects\" *.md"#), vec![r"C:\Projects\Other\readme.md"]);
        // Request switches.
        let req = QueryRequest { query: "pathweft".into(), count: 10, match_path: true, sort: SortKey::Path, ..Default::default() };
        assert_eq!(run_req(&s, req).len(), 5);
        let req = QueryRequest { query: "regex:\"^n.*e$\"".into(), count: 10, regex: true, ..Default::default() };
        assert_eq!(run_req(&s, req), vec![r"C:\Windows\notepad.exe"]);
        let req = QueryRequest { query: "^n.*d\\.exe$".into(), count: 10, regex: true, ..Default::default() };
        assert_eq!(run_req(&s, req), vec![r"C:\Windows\notepad.exe"]);
    }

    #[test]
    fn review_findings_on_queries() {
        let s = sample();
        // A multibyte regex query shorter than "regex:" in bytes does not panic.
        let req = QueryRequest { query: "aäöü".into(), count: 10, regex: true, ..Default::default() };
        assert!(run_req(&s, req).is_empty());
        let req = QueryRequest { query: "äö".into(), count: 10, regex: true, ..Default::default() };
        assert!(run_req(&s, req).is_empty());
        // size:<0 matches nothing, size:<1 the empty files.
        assert!(run(&s, "size:<0").is_empty());
        assert_eq!(run(&s, "size:<1"), run(&s, "size:0"));
        // A page deeper than MAX_OFFSET is refused.
        let req = QueryRequest { query: "file:".into(), offset: MAX_OFFSET + 1, count: 1, ..Default::default() };
        assert!(query(&s, &req, &open(), None).is_err());
        let req = QueryRequest { query: "file:".into(), offset: 5, count: 0, ..Default::default() };
        match query(&s, &req, &open(), None).unwrap() {
            Outcome::Done(r) => assert!(r.total == 6 && r.hits.is_empty()),
            _ => panic!("no access questions expected"),
        }
    }

    #[test]
    fn sorting_paging_and_totals() {
        let s = sample();
        let req = |sort, descending, offset, count| QueryRequest { query: "file:".into(), sort, descending, offset, count, ..Default::default() };
        let names = |r: QueryRequest| -> Vec<String> {
            run_req(&s, r).into_iter().map(|p| p.rsplit('\\').next().unwrap().to_string()).collect()
        };
        assert_eq!(names(req(SortKey::Size, true, 0, 2)), vec!["notepad.exe", "EverythingSearchClient.cs"]);
        assert_eq!(names(req(SortKey::Size, false, 0, 2)), vec!["Ölfile.txt", "readme.md"]);
        assert_eq!(names(req(SortKey::Name, false, 0, 3)), vec!["EverythingSearchClient.cs", "notepad.exe", "notes.TXT"]);
        assert_eq!(names(req(SortKey::Name, false, 2, 2)), vec!["notes.TXT", "PaneSearch.cs"]);
        assert_eq!(names(req(SortKey::Modified, true, 0, 1)), vec!["Ölfile.txt"]);
        assert_eq!(names(req(SortKey::Extension, false, 0, 2)), vec!["EverythingSearchClient.cs", "PaneSearch.cs"]);
        match query(&s, &req(SortKey::Name, false, 0, 0), &open(), None).unwrap() {
            Outcome::Done(r) => {
                assert_eq!(r.total, 6);
                assert!(r.hits.is_empty());
            }
            _ => panic!(),
        }
    }

    #[test]
    fn hits_carry_metadata_and_folder_sizes() {
        let s = sample();
        let req = QueryRequest { query: r#"path:wfn:"C:\Projects""#.into(), count: 5, ..Default::default() };
        let Outcome::Done(r) = query(&s, &req, &open(), None).unwrap() else { panic!() };
        assert_eq!(r.hits.len(), 1);
        let h = &r.hits[0];
        assert!(h.folder);
        assert_eq!(h.size, 560);
        assert_eq!(h.modified, 10);
        assert_eq!(h.created, 5);
        assert_eq!(h.attributes & 0x10, 0x10);
        let paths = vec![r"C:\Projects".to_string(), r"c:\projects\pathweft\".to_string(), r"C:\Nope".into(), r"C:\".into(), r"C:\Windows\notepad.exe".into()];
        let Outcome::Done(infos) = folder_sizes(&s, &paths, &open()) else { panic!() };
        let sizes: Vec<Option<u64>> = infos.iter().map(|f| f.map(|f| f.size)).collect();
        assert_eq!(sizes, vec![Some(560), Some(550), None, Some(4561), None]);
        let counts: Vec<Option<(u32, u32, u32, u32)>> =
            infos.iter().map(|f| f.map(|f| (f.files, f.dirs, f.hidden_files, f.hidden_dirs))).collect();
        assert_eq!(counts, vec![Some((4, 3, 0, 0)), Some((3, 1, 0, 0)), None, Some((6, 6, 0, 0)), None]);
        assert!(h.visible);
    }

    #[test]
    fn visibility_flags_unlistable_children_and_sizes_stay_full() {
        let s = sample();
        {
            let mut st = s[0].store.write().unwrap();
            // C:\Projects\Pathweft gets security ID 2, which the caller cannot list.
            let mut x = e(20, "Pathweft", 0, true, 11);
            x.sec = 2;
            st.set(21, Some(&x));
        }
        let fake = Fake { denied: vec![2], known: true };
        // Default: both matches; PaneSearch.cs (parent Pathweft) is flagged not visible,
        // Search\EverythingSearchClient.cs is visible (its parent Search is listable).
        let req = QueryRequest { query: "*.cs".into(), count: 10, sort: SortKey::Path, ..Default::default() };
        let Outcome::Done(r) = query(&s, &req, &fake, None).unwrap() else { panic!() };
        assert_eq!(r.total, 2);
        let flags: Vec<(&str, bool)> = r.hits.iter().map(|h| (h.path.as_str(), h.visible)).collect();
        assert_eq!(
            flags,
            vec![(r"C:\Projects\Pathweft\PaneSearch.cs", false), (r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs", true)]
        );
        // visible_only filters before counting.
        let req = QueryRequest { visible_only: true, ..req };
        let Outcome::Done(r) = query(&s, &req, &fake, None).unwrap() else { panic!() };
        assert_eq!(r.total, 1);
        assert_eq!(r.hits[0].path, r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs");
        // Folder sizes are the full (administrator) view.
        let paths = vec![r"C:\Projects".to_string(), r"C:\Projects\Pathweft".into()];
        let Outcome::Done(infos) = folder_sizes(&s, &paths, &fake) else { panic!() };
        assert_eq!(infos.iter().map(|f| f.map(|f| f.size)).collect::<Vec<_>>(), vec![Some(560), Some(550)]);
        // COLS-07: what the caller cannot list is counted, and reported as hidden.
        let hidden: Vec<Option<(u32, u32, u32, u32)>> =
            infos.iter().map(|f| f.map(|f| (f.files, f.dirs, f.hidden_files, f.hidden_dirs))).collect();
        assert_eq!(hidden, vec![Some((4, 3, 3, 1)), Some((3, 1, 3, 1))]);
        // Unknown security IDs are reported with a sample directory.
        {
            let mut st = s[0].store.write().unwrap();
            let mut x = e(20, "Other", 0, true, 13);
            x.sec = 99;
            st.set(23, Some(&x));
        }
        let fake = Fake { denied: vec![], known: false };
        let req = QueryRequest { query: "readme".into(), count: 10, ..Default::default() };
        let other = s[0].store.read().unwrap().index_of(23).unwrap();
        match query(&s, &req, &fake, None).unwrap() {
            Outcome::NeedAccess(u) => assert_eq!(u, vec![Unknown { slot: 0, sec: 99, dir: other }]),
            _ => panic!("expected NeedAccess"),
        }
    }

    /// Decides unknown security IDs on request (denying sec 99), counting calls.
    struct Deciding(std::sync::atomic::AtomicUsize);
    impl Access for Deciding {
        fn principal(&self) -> &str {
            "S-1-5-21-test"
        }
        fn listable(&self, _slot: usize, sec: u32) -> Option<bool> {
            (sec != 99).then_some(true)
        }
        fn decide(&self, unknown: &[Unknown]) -> Option<Vec<bool>> {
            self.0.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
            Some(unknown.iter().map(|u| u.sec != 99).collect())
        }
    }

    #[test]
    fn a_page_decides_its_missing_verdicts_without_a_new_scan() {
        let s = sample();
        {
            let mut st = s[0].store.write().unwrap();
            let mut x = e(20, "Other", 0, true, 13);
            x.sec = 99;
            st.set(23, Some(&x));
        }
        let access = Deciding(Default::default());
        let req = QueryRequest { query: "readme".into(), count: 10, ..Default::default() };
        let Outcome::Done(r) = query(&s, &req, &access, None).unwrap() else { panic!("expected the page to be decided") };
        assert_eq!(access.0.load(std::sync::atomic::Ordering::Relaxed), 1, "one decision round for the page");
        assert!(!r.hits.is_empty());
        for h in &r.hits {
            assert_eq!(h.visible, !h.path.contains(r"\Other\"), "{} under the undecided Other is not visible", h.path);
        }
        // `visible_only` needs the verdicts while scanning: that still asks.
        let req = QueryRequest { visible_only: true, ..req };
        assert!(matches!(query(&s, &req, &access, None).unwrap(), Outcome::NeedAccess(_)));
    }

    struct FakeContent;
    impl Content for FakeContent {
        fn matching(&self, expr: &str) -> Result<Vec<String>, String> {
            Ok(match expr {
                "\"invoice\"" => vec![r"C:\Projects\Pathweft\notes.TXT".into(), r"c:\projects\other\README.md".into(), r"C:\Gone\x.txt".into()],
                "\"draft\"" => vec![r"C:\Projects\Pathweft\notes.TXT".into()],
                _ => vec![],
            })
        }
        fn locations(&self, path: &str, exprs: &[String], limit: u32) -> Vec<serde_json::Value> {
            vec![serde_json::json!({"path": path, "exprs": exprs, "limit": limit})]
        }
    }

    #[test]
    fn content_terms_translate_safely() {
        assert_eq!(fts_expr("invoice").unwrap(), "\"invoice\"");
        assert_eq!(fts_expr("inv*").unwrap(), "\"inv\"*");
        assert_eq!(fts_expr("two words").unwrap(), "\"two words\"");
        // FTS5 operators and quotes stay literal text inside one string.
        assert_eq!(fts_expr("a\" OR \"b").unwrap(), "\"a\"\" OR \"\"b\"");
        assert_eq!(fts_expr("NEAR(x y)").unwrap(), "\"NEAR(x y)\"");
        assert!(fts_expr("*").is_err());
        assert!(fts_expr("").is_err());
        let n = compile(&QueryRequest { query: r#"content:"two words" ext:md content:inv*"#.into(), ..Default::default() }).unwrap();
        let mut e = Vec::new();
        content_exprs(&n, &mut e);
        assert_eq!(e, vec!["\"two words\"".to_string(), "\"inv\"*".to_string()]);
    }

    #[test]
    fn content_matches_resolve_combine_and_need_read_access() {
        let s = sample();
        let q = |query: &str, locations: u32| QueryRequest { query: query.into(), count: 10, sort: SortKey::Path, locations, ..Default::default() };
        let paths = |r: QueryResult| r.hits.into_iter().map(|h| h.path).collect::<Vec<_>>();
        let Outcome::Done(r) = query(&s, &q("content:invoice", 0), &open(), Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(paths(r), vec![r"C:\Projects\Other\readme.md", r"C:\Projects\Pathweft\notes.TXT"], "paths fold case; unknown ones drop");
        let Outcome::Done(r) = query(&s, &q("content:invoice !content:draft", 0), &open(), Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(paths(r), vec![r"C:\Projects\Other\readme.md"]);
        let Outcome::Done(r) = query(&s, &q("content:invoice ext:txt", 2), &open(), Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(r.hits[0].locations.as_ref().unwrap()[0]["limit"], 2);
        assert!(query(&s, &q("content:invoice", 0), &open(), None).unwrap_err().contains("no content index"));
        // readme.md's own security ID 7 is unreadable: dropped before counting,
        // although its parent stays listable.
        {
            let mut st = s[0].store.write().unwrap();
            let mut x = e(23, "readme.md", 10, false, 33);
            x.sec = 7;
            st.set(33, Some(&x));
        }
        let fake = Fake { denied: vec![7], known: true };
        let Outcome::Done(r) = query(&s, &q("content:invoice", 0), &fake, Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(r.total, 1);
        assert_eq!(paths(r), vec![r"C:\Projects\Pathweft\notes.TXT".to_string()]);
        // Plain name queries keep the parent-listing rule.
        let Outcome::Done(r) = query(&s, &q("readme", 0), &fake, None).unwrap() else { panic!() };
        assert_eq!(r.total, 1);
        // Unknown file security IDs are reported with the file itself.
        {
            let mut st = s[0].store.write().unwrap();
            let mut x = e(21, "notes.TXT", 50, false, 32);
            x.sec = 99;
            st.set(32, Some(&x));
        }
        let notes = s[0].store.read().unwrap().index_of(32).unwrap();
        match query(&s, &q("content:draft", 0), &Fake { denied: vec![], known: false }, Some(&FakeContent)).unwrap() {
            Outcome::NeedAccess(u) => assert_eq!(u, vec![Unknown { slot: 0, sec: 99, dir: notes }]),
            _ => panic!("expected NeedAccess"),
        }
    }

    #[test]
    fn subtree_files_lists_files_below_a_folder() {
        let s = sample();
        let projects = s[0].store.read().unwrap().index_of(20).unwrap();
        let mut f = subtree_files(&s[0], projects);
        f.sort();
        assert_eq!(f, vec![
            (r"C:\Projects\Other\readme.md".to_string(), 10, 33),
            (r"C:\Projects\Pathweft\PaneSearch.cs".to_string(), 200, 31),
            (r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs".to_string(), 300, 30),
            (r"C:\Projects\Pathweft\notes.TXT".to_string(), 50, 32),
        ]);
    }

    #[test]
    fn glob_and_find_edge_cases() {
        assert!(glob(b"*", b"", true));
        assert!(glob(b"a*b*c", b"axxbyyc", true));
        assert!(!glob(b"a*b*c", b"axxbyy", true));
        assert!(glob(b"?", "ä".as_bytes(), false));
        assert!(!glob(b"??", "ä".as_bytes(), false));
        assert!(contains(b"HelloWorld", b"oworld", true));
        assert!(!contains(b"Hello", b"hellox", true));
        assert!(word(b"my search.cs", b"search", true));
        assert!(!word(b"PaneSearch.cs", b"search", true));
        // Unicode punctuation is a word boundary, Unicode letters are not.
        assert!(word("a—search—b".as_bytes(), b"search", false));
        assert!(word("«search»".as_bytes(), b"search", false));
        assert!(word("search©".as_bytes(), b"search", false));
        assert!(!word("ésearch".as_bytes(), b"search", false));
        assert!(!word("searchñ".as_bytes(), b"search", false));
        assert!(!word("search日本".as_bytes(), b"search", false));
    }

    fn compile_err(q: &str) -> String {
        compile(&QueryRequest { query: q.into(), ..Default::default() }).unwrap_err()
    }

    #[test]
    fn ext_names_files_and_skips_empty_segments() {
        let s = sample();
        {
            let mut st = s[0].store.write().unwrap();
            st.set(26, Some(&e(5, "illus.d", 0, true, 16)));
            st.set(36, Some(&e(26, "x.d", 1, false, 36)));
            st.set(37, Some(&e(26, "y.ÄB", 1, false, 37)));
        }
        assert_eq!(run(&s, "ext:d"), vec![r"C:\illus.d\x.d"], "a folder named *.d is no .d file");
        assert_eq!(run(&s, "folder: ext:d"), Vec::<String>::new());
        assert_eq!(run(&s, "ext:md;"), vec![r"C:\Projects\Other\readme.md"]);
        assert_eq!(run(&s, "ext:;.MD;;"), run(&s, "ext:md"));
        assert_eq!(run(&s, "ext:TXT"), vec![r"C:\Data Ä\Ölfile.txt", r"C:\Projects\Pathweft\notes.TXT"]);
        assert_eq!(run(&s, "ext:äb"), vec![r"C:\illus.d\y.ÄB"]);
        for bad in ["ext:", "ext:;", "ext:;;", "ext:."] {
            assert!(compile_err(bad).contains("ext:"), "{bad}");
        }
    }

    #[test]
    fn modifiers_negate_and_a_lone_bang_is_refused() {
        let s = sample();
        let files = run(&s, "file:!notepad.exe");
        assert_eq!(files.len(), 5);
        assert!(!files.iter().any(|p| p.ends_with("notepad.exe") || p == r"C:\Projects"), "{files:?}");
        assert_eq!(run(&s, "path:!projects"), vec![r"C:\Data Ä", r"C:\Data Ä\Ölfile.txt", r"C:\Windows", r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, "folder:!p"), vec![r"C:\Data Ä", r"C:\Projects\Other", r"C:\Projects\Pathweft\Search", r"C:\Windows"]);
        assert_eq!(run(&s, "case:!Pane *.cs"), vec![r"C:\Projects\Pathweft\Search\EverythingSearchClient.cs"]);
        assert_eq!(run(&s, "case:!pane *.cs").len(), 2, "case-sensitive: no name holds 'pane'");
        assert_eq!(run(&s, "file:!!notepad"), vec![r"C:\Windows\notepad.exe"]);
        for bad in ["!", "foo !", "foo ! bar", "a | !", "file:!", "<a !>"] {
            assert!(compile_err(bad).contains('!'), "{bad}");
        }
    }

    #[test]
    fn a_volume_root_is_a_hit_only_when_named_exactly() {
        let s = sample();
        assert_eq!(run(&s, r#"path:wfn:"C:\""#), vec![r"C:\"]);
        assert_eq!(run(&s, r#"path:wfn:"c:\" | path:wfn:"C:\Windows""#), vec![r"C:\", r"C:\Windows"]);
        assert_eq!(run(&s, r#"file: path:wfn:"C:\""#), Vec::<String>::new());
        assert!(!run(&s, "folder:").contains(&r"C:\".to_string()), "scans never list the root");
        let req = QueryRequest { query: r#"path:wfn:"C:\""#.into(), count: 1, ..Default::default() };
        let Outcome::Done(r) = query(&s, &req, &open(), None).unwrap() else { panic!() };
        assert!(r.hits[0].folder && r.hits[0].visible && r.hits[0].size == 4561);
    }

    /// `sample()` plus a folder root `\\nas\share` in slot 1.
    fn with_share() -> Vec<StoreRef> {
        let mut s = sample();
        let mut n = Store::new(0, r"\\nas\share", 16);
        n.set(1, Some(&e(0, "docs", 0, true, 1)));
        n.set(2, Some(&e(1, "search.txt", 5, false, 2)));
        n.set(3, Some(&e(0, "top.txt", 6, false, 3)));
        s.push(StoreRef { slot: 1, store: Arc::new(RwLock::new(n)) });
        s
    }

    fn resolved(stores: &[StoreRef], q: &str) -> Node {
        let mut n = compile(&QueryRequest { query: q.into(), ..Default::default() }).unwrap();
        resolve(&mut n, stores);
        simplify(n)
    }

    #[test]
    fn unc_prefixes_resolve_to_their_store() {
        assert!(is_unc_path(r"\\nas\share") && is_unc_path(r"\\nas\share\docs\"));
        assert!(!is_unc_path(r"\\nas") && !is_unc_path(r"\\nas\") && !is_unc_path(r"\\\share") && !is_unc_path(r"C:\x"));
        let s = with_share();
        assert_eq!(run(&s, r#"path:"\\nas\share\""#), vec![r"\\nas\share\docs", r"\\nas\share\docs\search.txt", r"\\nas\share\top.txt"]);
        assert_eq!(run(&s, r#"path:"\\NAS\Share\docs\" search"#), vec![r"\\nas\share\docs\search.txt"]);
        assert_eq!(run(&s, r#"path:wfn:"\\nas\share\top.txt""#), vec![r"\\nas\share\top.txt"]);
        assert_eq!(run(&s, r#"path:"\\nas\missing\""#), Vec::<String>::new());
        assert!(matches!(resolved(&s, r#"path:"\\nas\share\" *.txt"#), Node::And(_)));
        assert_eq!(scope(&resolved(&s, r#"path:"\\nas\share\" *.txt"#)), Scope::Slots(HashSet::from([1])));
        assert!(matches!(resolved(&s, r#"path:"\\nas\missing\" *.txt"#), Node::Never));
    }

    #[test]
    fn scopes_and_simplification() {
        let s = with_share();
        assert_eq!(scope(&resolved(&s, "*.txt")), Scope::Any);
        assert_eq!(scope(&resolved(&s, r"parent:C:\Windows")), Scope::Slots(HashSet::from([0])));
        let windows = s[0].store.read().unwrap().index_of(24).unwrap();
        assert_eq!(scope(&resolved(&s, r#"path:wfn:"C:\Windows" folder:"#)), Scope::Records(HashSet::from([(0, windows)])));
        assert_eq!(scope(&resolved(&s, r#"path:wfn:"C:\Windows" path:"\\nas\share\""#)), Scope::Records(HashSet::new()));
        assert_eq!(scope(&resolved(&s, r#"path:wfn:"C:\Windows" | path:"\\nas\share\""#)), Scope::Slots(HashSet::from([0, 1])));
        assert_eq!(scope(&resolved(&s, r#"path:wfn:"C:\Windows" | *.txt"#)), Scope::Any);
        assert_eq!(scope(&resolved(&s, r#"!path:wfn:"C:\Windows""#)), Scope::Any);
        // Results agree with a full scan.
        assert_eq!(run(&s, r#"<path:wfn:"C:\Windows" | parent:C:\Windows> !folder:"#), vec![r"C:\Windows\notepad.exe"]);
        assert_eq!(run(&s, r#"path:"\\nas\share\" | path:wfn:"C:\Windows""#).len(), 4);
        // Empty record sets match nothing and fold away.
        let none = || Node::InSet(HashSet::new());
        assert!(matches!(simplify(none()), Node::Never));
        assert!(matches!(simplify(Node::And(vec![Node::Files, none()])), Node::Never));
        assert!(matches!(simplify(Node::Or(vec![none(), Node::Files])), Node::Files));
        assert!(matches!(simplify(Node::Not(Box::new(none()))), Node::All));
        assert!(matches!(simplify(Node::And(vec![Node::Not(Box::new(none())), Node::Folders])), Node::Folders));
        let q = |query: &str| QueryRequest { query: query.into(), count: 10, ..Default::default() };
        let Outcome::Done(r) = query(&s, &q("content:nothing ext:txt"), &open(), Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(r, QueryResult::default());
        let Outcome::Done(r) = query(&s, &q("file: !content:nothing"), &open(), Some(&FakeContent)).unwrap() else { panic!() };
        assert_eq!(r.total, 8, "every file of both stores");
    }

    #[test]
    fn folder_sizes_look_only_below_requested_folders() {
        let s = sample();
        {
            let mut st = s[0].store.write().unwrap();
            // C:\Projects\Pathweft\Search becomes unlistable, C:\Windows undecided.
            let mut x = e(21, "Search", 0, true, 12);
            x.sec = 2;
            st.set(22, Some(&x));
            let mut x = e(5, "Windows", 0, true, 14);
            x.sec = 99;
            st.set(24, Some(&x));
        }
        let fake = Fake { denied: vec![2], known: false };
        let hidden = |paths: &[&str]| -> Outcome<Vec<Option<(u32, u32)>>> {
            let paths: Vec<String> = paths.iter().map(|p| p.to_string()).collect();
            match folder_sizes(&s, &paths, &fake) {
                Outcome::Done(v) => Outcome::Done(v.iter().map(|f| f.map(|f| (f.hidden_files, f.hidden_dirs))).collect()),
                Outcome::NeedAccess(u) => Outcome::NeedAccess(u),
            }
        };
        // Nested requests both see what the unlistable Search hides; the
        // undecided Windows is not below them and is not asked about.
        match hidden(&[r"C:\Projects", r"C:\Projects\Pathweft", r"C:\Data Ä"]) {
            Outcome::Done(v) => assert_eq!(v, vec![Some((1, 0)), Some((1, 0)), Some((0, 0))]),
            Outcome::NeedAccess(u) => panic!("unexpected {u:?}"),
        }
        // Below the root, the undecided Windows matters.
        let windows = s[0].store.read().unwrap().index_of(24).unwrap();
        match hidden(&[r"C:\"]) {
            Outcome::NeedAccess(u) => assert_eq!(u, vec![Unknown { slot: 0, sec: 99, dir: windows }]),
            Outcome::Done(_) => panic!("expected NeedAccess"),
        }
    }
}
