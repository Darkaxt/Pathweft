//! pwindex: command-line client for the Pathweft index service.
//!
//! ```text
//! pwindex [--pipe NAME] status [--json]
//! pwindex query EXPR [--offset N] [--count N] [--sort name|path|size|extension|created|modified]
//!               [--desc] [--path] [--case] [--ww] [--regex] [--visible-only] [--locations N]
//!               [--archives include|only] [--json]
//! pwindex sizes FOLDER...
//! pwindex folder add PATH [--rescan-minutes N] | folder remove PATH
//! pwindex rescan TARGET                         (a drive letter or a folder root)
//! pwindex content status|scopes|add PATH|remove PATH|state FOLDER
//! pwindex content work [--version N]            (reference plain-text worker)
//! pwindex archives status|scopes|add PATH|remove PATH|pause PATH|resume PATH|state FOLDER
//! pwindex archives work [--version N]           (reference zip lister)
//! pwindex bench EXPR [--runs N] [--count N]
//! pwindex churn --dir DIR [--seconds S] [--files N] [--query Q] [--es [PATH]]
//! pwindex compare EXPR [--es PATH] [--timeout-ms N] [--max N]
//! pwindex compare-sizes FOLDER... [--es PATH] [--timeout-ms N]
//! ```
//! `compare*` run Everything's es.exe read-only with a timeout; on timeout only
//! that es.exe process is killed, never Everything itself.

#[cfg(not(windows))]
fn main() {
    eprintln!("pwindex runs on Windows only");
    std::process::exit(1);
}

#[cfg(windows)]
mod cli {
    use pathweft_index::client::Client;
    use pathweft_index::protocol::*;
    use std::collections::HashSet;
    use std::io::Read;
    use std::path::PathBuf;
    use std::process::{Command, Stdio};
    use std::time::{Duration, Instant};

    const DEFAULT_ES: &str = r"C:\Users\darka\AppData\Local\Tools\es.exe";

    pub struct Args {
        list: Vec<String>,
    }

    impl Args {
        fn flag(&mut self, name: &str) -> bool {
            match self.list.iter().position(|a| a == name) {
                Some(i) => {
                    self.list.remove(i);
                    true
                }
                None => false,
            }
        }
        fn opt(&mut self, name: &str) -> Option<String> {
            let i = self.list.iter().position(|a| a == name)?;
            if i + 1 >= self.list.len() {
                return None;
            }
            let v = self.list.remove(i + 1);
            self.list.remove(i);
            Some(v)
        }
        /// `--es` with an optional path.
        fn opt_path(&mut self, name: &str) -> Option<String> {
            let i = self.list.iter().position(|a| a == name)?;
            let next = self.list.get(i + 1).cloned();
            match next {
                Some(v) if v.to_ascii_lowercase().ends_with(".exe") => {
                    self.list.remove(i + 1);
                    self.list.remove(i);
                    Some(v)
                }
                _ => {
                    self.list.remove(i);
                    Some(DEFAULT_ES.into())
                }
            }
        }
        fn num<T: std::str::FromStr>(&mut self, name: &str, default: T) -> T {
            self.opt(name).and_then(|v| v.parse().ok()).unwrap_or(default)
        }
    }

    fn connect(pipe: &str) -> Result<Client, String> {
        Client::connect_to(pipe, Duration::from_secs(5)).map_err(|e| e.to_string())
    }

    fn call(pipe: &str, r: &Request) -> Result<Response, String> {
        let resp = connect(pipe)?.request(r).map_err(|e| e.to_string())?;
        if !resp.ok {
            return Err(resp.error.clone().unwrap_or_else(|| "request failed".into()));
        }
        Ok(resp)
    }

    /// One connection reused for a run of requests (I6), reconnecting once
    /// when the service has closed it (its idle limit, or a restart).
    struct Session<'a> {
        pipe: &'a str,
        client: Option<Client>,
    }

    impl Session<'_> {
        fn call(&mut self, r: &Request) -> Result<Response, String> {
            let reused = self.client.is_some();
            let mut client = match self.client.take() {
                Some(c) => c,
                None => connect(self.pipe)?,
            };
            let resp = match client.request(r) {
                Ok(resp) => resp,
                Err(_) if reused => {
                    client = connect(self.pipe)?;
                    client.request(r).map_err(|e| e.to_string())?
                }
                Err(e) => return Err(e.to_string()),
            };
            self.client = Some(client);
            if !resp.ok {
                return Err(resp.error.clone().unwrap_or_else(|| "request failed".into()));
            }
            Ok(resp)
        }
    }

    fn mb(b: u64) -> String {
        format!("{:.1} MB", b as f64 / 1_048_576.0)
    }

    fn sort_key(s: &str) -> Result<SortKey, String> {
        Ok(match s {
            "name" => SortKey::Name,
            "path" => SortKey::Path,
            "size" => SortKey::Size,
            "extension" | "ext" => SortKey::Extension,
            "created" => SortKey::Created,
            "modified" | "date" => SortKey::Modified,
            _ => return Err(format!("unknown sort {s}")),
        })
    }

    fn query_request(a: &mut Args, expr: String) -> Result<QueryRequest, String> {
        Ok(QueryRequest {
            query: expr,
            offset: a.num("--offset", 0),
            count: a.num("--count", 100),
            sort: sort_key(&a.opt("--sort").unwrap_or_else(|| "name".into()))?,
            descending: a.flag("--desc"),
            match_path: a.flag("--path"),
            match_case: a.flag("--case"),
            whole_word: a.flag("--ww"),
            regex: a.flag("--regex"),
            visible_only: a.flag("--visible-only"),
            locations: a.num("--locations", 0),
            archives: match a.opt("--archives").as_deref() {
                None | Some("hide") => ArchiveMode::Hide,
                Some("include") => ArchiveMode::Include,
                Some("only") => ArchiveMode::Only,
                Some(o) => return Err(format!("--archives include|only, not {o}")),
            },
        })
    }

    fn percentiles(mut v: Vec<f64>) -> String {
        if v.is_empty() {
            return "no samples".into();
        }
        v.sort_by(|a, b| a.partial_cmp(b).unwrap());
        let p = |q: f64| v[((v.len() as f64 - 1.0) * q).round() as usize];
        format!("n={} p50={:.2} ms p95={:.2} ms max={:.2} ms", v.len(), p(0.5), p(0.95), p(1.0))
    }

    /// Runs a program with a timeout, returning stdout. Kills only that child.
    fn run_timeout(exe: &str, args: &[String], timeout: Duration) -> Result<String, String> {
        let mut child = Command::new(exe).args(args).stdout(Stdio::piped()).stderr(Stdio::null()).spawn().map_err(|e| format!("{exe}: {e}"))?;
        let mut out = child.stdout.take().unwrap();
        let reader = std::thread::spawn(move || {
            let mut s = Vec::new();
            let _ = out.read_to_end(&mut s);
            s
        });
        let end = Instant::now() + timeout;
        loop {
            if let Some(status) = child.try_wait().map_err(|e| e.to_string())? {
                let bytes = reader.join().unwrap_or_default();
                if !status.success() {
                    return Err(format!("es.exe exited with {status}"));
                }
                return Ok(String::from_utf8_lossy(&bytes).into_owned());
            }
            if Instant::now() >= end {
                let _ = child.kill();
                let _ = child.wait();
                return Err(format!("es.exe timed out after {} ms (Everything may be hung)", timeout.as_millis()));
            }
            std::thread::sleep(Duration::from_millis(10));
        }
    }

    fn status(pipe: &str, json: bool) -> Result<(), String> {
        let r = call(pipe, &Request::Status)?;
        let st = r.status.ok_or("no status")?;
        if json {
            println!("{}", serde_json::to_string_pretty(&st).unwrap());
            return Ok(());
        }
        println!(
            "pathweft-indexd {} (protocol {}) pid {} up {} s; working set {}, private {}; caller {}",
            st.version,
            st.protocol,
            st.pid,
            st.uptime_s,
            mb(st.working_set),
            mb(st.private_bytes),
            st.caller
        );
        println!("{:<24} {:<7} {:<16} {:>10} {:>9} {:>9} {:>8} {:>10} {:>18}", "store", "kind", "state", "items", "folders", "load ms", "reloads", "memory", "next USN");
        for s in st.stores {
            println!(
                "{:<24} {:<7} {:<16} {:>10} {:>9} {:>9} {:>8} {:>10} {:>18}",
                s.name,
                s.kind,
                s.state,
                s.items,
                s.folders,
                s.load_ms,
                s.reloads,
                mb(s.memory_bytes),
                s.next_usn
            );
            if let Some(m) = &s.memory {
                println!(
                    "    memory: {} records ({} dead, {} free slots), {} names ({} unused, up to {} more freed from shared names), {} key map",
                    mb(m.records_bytes),
                    m.dead_slots,
                    m.free_slots,
                    mb(m.names_bytes),
                    mb(m.unused_name_bytes),
                    mb(m.freed_shared_name_bytes),
                    mb(m.key_map_bytes)
                );
            }
            if let Some(e) = s.error {
                println!("    last error: {e}");
            }
        }
        Ok(())
    }

    fn query(pipe: &str, a: &mut Args) -> Result<(), String> {
        let json = a.flag("--json");
        let req = query_request(a, String::new())?;
        let expr = a.list.join(" ");
        let req = QueryRequest { query: expr, ..req };
        let t = Instant::now();
        let r = call(pipe, &Request::Query(req))?;
        let ms = t.elapsed().as_secs_f64() * 1000.0;
        if json {
            println!("{}", serde_json::to_string_pretty(&r).unwrap());
            return Ok(());
        }
        for h in r.hits.unwrap_or_default() {
            let size = if h.size < 0 { "-".to_string() } else { h.size.to_string() };
            // Third column only for entries the caller cannot list.
            println!("{}{}\t{size}{}", h.path, if h.folder { "\\" } else { "" }, if h.visible { "" } else { "\tnot-visible" });
            for l in h.locations.unwrap_or_default() {
                println!("    at {l}");
            }
        }
        eprintln!(
            "{} matches; {:.2} ms round trip, {} us in the service{}",
            r.total.unwrap_or(0),
            ms,
            r.elapsed_us,
            if r.updating { format!("; updating: {}", r.updating_stores.join(", ")) } else { String::new() }
        );
        Ok(())
    }

    fn content(pipe: &str, a: &mut Args) -> Result<(), String> {
        let sub = if a.list.is_empty() { String::new() } else { a.list.remove(0) };
        let arg = |a: &Args, what: &str| a.list.first().cloned().ok_or(format!("content {sub} needs {what}"));
        match sub.as_str() {
            "status" => {
                let c = call(pipe, &Request::ContentStatus)?.content.unwrap_or_default();
                for s in &c.scopes {
                    println!(
                        "{}\tfiles {} pending {} current {} stale {} failed {} unsupported {} unavailable {}{}",
                        s.path, s.files, s.pending, s.current, s.stale, s.failed, s.unsupported, s.unavailable,
                        s.error.as_ref().map(|e| format!("\terror: {e}")).unwrap_or_default()
                    );
                }
                println!("store {}; waiting {}", mb(c.store_bytes), c.waiting);
                Ok(())
            }
            "scopes" => {
                for s in call(pipe, &Request::ContentScopes)?.scopes.unwrap_or_default() {
                    println!("{}\tadded {} reconciled {}{}", s.path, s.added, s.reconciled, s.error.map(|e| format!("\terror: {e}")).unwrap_or_default());
                }
                Ok(())
            }
            "add" => call(pipe, &Request::ContentScopeAdd { path: arg(a, "a folder")? }).map(|_| println!("added")),
            "remove" => call(pipe, &Request::ContentScopeRemove { path: arg(a, "a folder")? }).map(|_| println!("removed")),
            "state" => {
                for f in call(pipe, &Request::ContentState { folder: arg(a, "a folder")? })?.files.unwrap_or_default() {
                    println!("{}\t{}{}", f["path"].as_str().unwrap_or(""), f["state"].as_str().unwrap_or(""), f["error"].as_str().map(|e| format!("\t{e}")).unwrap_or_default());
                }
                Ok(())
            }
            "work" => work(pipe, a.num("--version", 1)),
            _ => Err("content status | scopes | add PATH | remove PATH | state FOLDER | work [--version N]".into()),
        }
    }

    /// A file's stamp as the name index records it: size and UTC FILETIME.
    fn stamp(path: &str) -> Option<Stamp> {
        let m = std::fs::metadata(path).ok()?;
        let t = m.modified().ok()?.duration_since(std::time::UNIX_EPOCH).ok()?;
        Some(Stamp { size: m.len(), modified: t.as_secs() * 10_000_000 + 116_444_736_000_000_000 + t.subsec_nanos() as u64 / 100 })
    }

    const MAX_TEXT: u64 = 64 << 20;

    /// The reference worker (SPEC IDX-17): extracts UTF-8 text files as the
    /// calling user until the queue is empty.
    fn work(pipe: &str, version: u32) -> Result<(), String> {
        let (mut done, mut failed) = (0, 0);
        let mut session = Session { pipe, client: None };
        loop {
            let files = session.call(&Request::ContentNext { count: 50, version })?.files.unwrap_or_default();
            if files.is_empty() {
                break;
            }
            for f in files {
                let id = f["id"].as_i64().ok_or("bad id")?;
                let path = f["path"].as_str().ok_or("bad path")?.to_string();
                let mut fail = |read: Stamp, error: String, unsupported: bool| session.call(&Request::ContentFail { id, version, read, error, unsupported });
                let Some(read) = stamp(&path) else {
                    fail(Stamp::default(), "cannot read metadata".into(), false)?;
                    failed += 1;
                    continue;
                };
                if read.size > MAX_TEXT {
                    fail(read, "larger than 64 MiB".into(), true)?;
                    failed += 1;
                    continue;
                }
                let bytes = match std::fs::read(&path) {
                    Ok(b) => b,
                    Err(e) => {
                        fail(read, e.to_string(), false)?;
                        failed += 1;
                        continue;
                    }
                };
                let body = bytes.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(&bytes);
                let Ok(text) = std::str::from_utf8(body) else {
                    fail(read, "not UTF-8 text".into(), true)?;
                    failed += 1;
                    continue;
                };
                let after = stamp(&path).unwrap_or_default();
                let chunks = chunk(text, bytes.len() - body.len());
                let mut batches: Vec<&[ContentChunk]> = chunks.chunks(256).collect();
                if batches.is_empty() {
                    batches.push(&[]);
                }
                let n = batches.len();
                for (i, b) in batches.into_iter().enumerate() {
                    session.call(&Request::ContentPut { id, version, read, after, chunks: b.to_vec(), last: i + 1 == n })?;
                }
                done += 1;
            }
        }
        println!("indexed {done}, failed {failed}");
        Ok(())
    }

    /// Splits text into chunks of at most 8 lines or about 2048 characters.
    fn chunk(text: &str, base: usize) -> Vec<ContentChunk> {
        let mut out = Vec::new();
        let (mut cur, mut start_line, mut start_off, mut lines) = (String::new(), 1u64, base, 0);
        let mut off = base;
        for (i, line) in text.split_inclusive('\n').enumerate() {
            if cur.is_empty() {
                start_line = i as u64 + 1;
                start_off = off;
            }
            cur.push_str(line);
            off += line.len();
            lines += 1;
            if lines == 8 || cur.len() >= 2048 {
                out.push(ContentChunk { location: serde_json::json!({"line": start_line, "column": 1, "offset": start_off}), text: std::mem::take(&mut cur) });
                lines = 0;
            }
        }
        if !cur.is_empty() {
            out.push(ContentChunk { location: serde_json::json!({"line": start_line, "column": 1, "offset": start_off}), text: cur });
        }
        out
    }

    fn archives(pipe: &str, a: &mut Args) -> Result<(), String> {
        let sub = if a.list.is_empty() { String::new() } else { a.list.remove(0) };
        let arg = |a: &Args| a.list.first().cloned().ok_or(format!("archives {sub} needs a folder"));
        match sub.as_str() {
            "status" => {
                println!("{}", serde_json::to_string_pretty(&call(pipe, &Request::ArchiveStatus)?.archives).unwrap());
                Ok(())
            }
            "scopes" => {
                for s in call(pipe, &Request::ArchiveScopes)?.scopes.unwrap_or_default() {
                    let paused = if s.paused == Some(true) { "\tpaused" } else { "" };
                    println!("{}\tadded {} reconciled {}{paused}{}", s.path, s.added, s.reconciled, s.error.map(|e| format!("\terror: {e}")).unwrap_or_default());
                }
                Ok(())
            }
            "add" => call(pipe, &Request::ArchiveScopeAdd { path: arg(a)? }).map(|_| println!("added")),
            "remove" => call(pipe, &Request::ArchiveScopeRemove { path: arg(a)? }).map(|_| println!("removed")),
            "pause" | "resume" => call(pipe, &Request::ArchiveScopePause { path: arg(a)?, paused: sub == "pause" }).map(|_| println!("{sub}d")),
            "state" => {
                println!("{}", serde_json::to_string_pretty(&call(pipe, &Request::ArchiveState { folder: arg(a)? })?.archives).unwrap());
                Ok(())
            }
            "work" => list_archives(pipe, a.num("--version", 1)),
            _ => Err("archives status | scopes | add PATH | remove PATH | pause PATH | resume PATH | state FOLDER | work [--version N]".into()),
        }
    }

    /// The reference archive worker (SPEC IDX-23): lists zip files as the
    /// calling user until nothing is due. Other formats are `unreadable`.
    fn list_archives(pipe: &str, version: u32) -> Result<(), String> {
        let (mut done, mut entries, mut other, mut lost) = (0, 0, 0, 0);
        let mut session = Session { pipe, client: None };
        loop {
            let r = session.call(&Request::ArchiveNext { count: 10, version })?;
            let list = r.archives.as_ref().and_then(|a| a.as_array()).cloned().unwrap_or_default();
            if list.is_empty() {
                println!("listed {done} archives with {entries} entries; {other} not listed, {lost} leases lost; next due in {:?} s", r.retry_after);
                return Ok(());
            }
            for a in list {
                let id = a["id"].as_i64().ok_or("bad id")?;
                let (path, lease) = (a["path"].as_str().ok_or("bad path")?.to_string(), a["lease"].as_str().ok_or("bad lease")?.to_string());
                match list_one(&mut session, id, &path, &lease, version) {
                    Ok(Some(n)) => {
                        done += 1;
                        entries += n;
                    }
                    Ok(None) => other += 1,
                    Err(e) if e.contains("the lease on archive") => lost += 1,
                    Err(e) => return Err(e),
                }
            }
        }
    }

    /// Lists one archive; `None` when it could not be read.
    fn list_one(session: &mut Session, id: i64, path: &str, lease: &str, version: u32) -> Result<Option<usize>, String> {
        let lease = lease.to_string();
        let read = stamp(path).unwrap_or_default();
        let limits = session.call(&Request::ArchiveBegin { id, lease: lease.clone(), version, read })?.limits.unwrap_or_default();
        let max = limits["entries"].as_u64().unwrap_or(0) as usize;
        let mut commit = ArchiveCommit { id, lease: lease.clone(), ..Default::default() };
        let listed = match zip_entries(path) {
            Ok(mut list) => {
                commit.outcome = "complete".into();
                if list.len() > max {
                    list.truncate(max);
                    commit.outcome = "truncated".into();
                }
                for (seq, part) in list.chunks(limits["batch"].as_u64().unwrap_or(1000).max(1) as usize).enumerate() {
                    session.call(&Request::ArchivePut { id, lease: lease.clone(), seq: seq as u32, entries: part.to_vec() })?;
                    commit.batches += 1;
                }
                Some(list.len())
            }
            Err(e) => {
                const SHARING_VIOLATION: i32 = 32;
                commit.outcome = if e.raw_os_error() == Some(SHARING_VIOLATION) { "busy" } else { "unreadable" }.into();
                commit.error = Some(e.to_string());
                None
            }
        };
        commit.after = stamp(path).unwrap_or_default();
        session.call(&Request::ArchiveCommit(commit))?;
        Ok(listed)
    }

    /// The entries in a zip file's central directory. Only its end is read.
    fn zip_entries(path: &str) -> std::io::Result<Vec<ArchiveEntry>> {
        use std::io::{Seek, SeekFrom};
        let bad = |why: &str| std::io::Error::new(std::io::ErrorKind::InvalidData, why.to_string());
        let n16 = |b: &[u8], i: usize| u16::from_le_bytes([b[i], b[i + 1]]);
        let n32 = |b: &[u8], i: usize| u32::from_le_bytes(b[i..i + 4].try_into().unwrap());
        let n64 = |b: &[u8], i: usize| u64::from_le_bytes(b[i..i + 8].try_into().unwrap());
        let mut f = std::fs::File::open(path)?;
        let len = f.metadata()?.len();
        let mut tail = vec![0; len.min(65_557) as usize];
        let tail_at = len - tail.len() as u64;
        f.seek(SeekFrom::Start(tail_at))?;
        f.read_exact(&mut tail)?;
        let end = (0..tail.len().saturating_sub(21)).rev().find(|&i| tail[i..].starts_with(b"PK\x05\x06")).ok_or_else(|| bad("not a zip file"))?;
        let (mut size, mut start) = (n32(&tail, end + 12) as u64, n32(&tail, end + 16) as u64);
        let mut dir_end = tail_at + end as u64;
        if end >= 20 && tail[end - 20..].starts_with(b"PK\x06\x07") {
            let at = n64(&tail, end - 20 + 8);
            let mut z = [0; 56];
            f.seek(SeekFrom::Start(at))?;
            f.read_exact(&mut z)?;
            if !z.starts_with(b"PK\x06\x06") {
                return Err(bad("damaged zip64 record"));
            }
            (size, start, dir_end) = (n64(&z, 40), n64(&z, 48), at);
        }
        // Data in front of the zip (a self-extractor) shifts every offset.
        let start = start.max(dir_end.checked_sub(size).ok_or_else(|| bad("damaged directory"))?);
        if size > 512 << 20 || start.checked_add(size).is_none_or(|e| e > len) {
            return Err(bad("damaged directory"));
        }
        let mut dir = vec![0; size as usize];
        f.seek(SeekFrom::Start(start))?;
        f.read_exact(&mut dir)?;
        let mut out = Vec::new();
        let mut seen = HashSet::new();
        let mut b = &dir[..];
        while b.starts_with(b"PK\x01\x02") {
            if b.len() < 46 {
                return Err(bad("damaged directory"));
            }
            let (name, extra, comment) = (n16(b, 28) as usize, n16(b, 30) as usize, n16(b, 32) as usize);
            if b.len() < 46 + name + extra + comment {
                return Err(bad("damaged directory"));
            }
            let raw = &b[46..46 + name];
            // Without the UTF-8 flag the encoding is unknown; ASCII is the same in all.
            let stored = String::from_utf8(raw.to_vec()).unwrap_or_else(|_| raw.iter().map(|&c| c as char).collect()).replace('\0', "\u{fffd}");
            let (gp, method, crc) = (n16(b, 8), n16(b, 10), n32(b, 16));
            let (mut packed, mut size) = (n32(b, 20) as u64, n32(b, 24) as u64);
            let mut x = &b[46 + name..46 + name + extra];
            while x.len() >= 4 {
                let (tag, n) = (n16(x, 0), n16(x, 2) as usize);
                if x.len() < 4 + n {
                    break;
                }
                if tag == 1 {
                    let mut big = x[4..4 + n].chunks_exact(8).map(|c| n64(c, 0));
                    for v in [&mut size, &mut packed] {
                        if *v == u32::MAX as u64 {
                            *v = big.next().unwrap_or(*v);
                        }
                    }
                }
                x = &x[4 + n..];
            }
            let folder = stored.ends_with('/') || stored.ends_with('\\');
            let path = stored.split(['/', '\\']).filter(|c| !c.is_empty()).collect::<Vec<_>>().join("\\");
            let mut flags = Vec::new();
            if gp & 1 != 0 {
                flags.push("encrypted".to_string());
            }
            if n16(b, 4) >> 8 == 3 && n32(b, 38) >> 28 == 0xA {
                flags.push("link".into());
            }
            if stored.starts_with(['/', '\\']) || path.contains(':') || path.split('\\').any(|c| c == "..") {
                flags.push("unsafe".into());
            }
            if !seen.insert(path.to_lowercase()) {
                flags.push("duplicate".into());
            }
            // AES-encrypted entries (method 99) may hold 0 instead of a checksum.
            let sum = (!folder && !(method == 99 && crc == 0)).then(|| ArchiveSum { algo: "crc32".into(), value: format!("{crc:08x}") });
            if !path.is_empty() {
                out.push(ArchiveEntry { stored, folder, size, packed: Some(packed), sum, modified: dos_time(n16(b, 14), n16(b, 12)), zone: Some("local".into()), flags, path: None });
            }
            b = &b[46 + name + extra + comment..];
        }
        Ok(out)
    }

    /// A DOS date and time as a FILETIME of the same wall-clock time.
    fn dos_time(date: u16, time: u16) -> u64 {
        let (y, m, d) = (1980 + (date >> 9) as i64, (date >> 5 & 15) as i64, (date & 31) as i64);
        if !(1..=12).contains(&m) || d == 0 {
            return 0;
        }
        let days = pathweft_index::query::days_from_civil(y, m, d) + 134_774;
        let secs = (time >> 11) as u64 * 3600 + (time >> 5 & 63) as u64 * 60 + (time & 31) as u64 * 2;
        (days as u64 * 86_400 + secs) * 10_000_000
    }

    fn sizes(pipe: &str, folders: Vec<String>) -> Result<(), String> {
        let r = call(pipe, &Request::FolderSizes { paths: folders })?;
        for f in r.sizes.unwrap_or_default() {
            match (f.size, f.files, f.dirs) {
                (Some(s), Some(files), Some(dirs)) => {
                    let hidden = f.hidden_files.unwrap_or(0) + f.hidden_dirs.unwrap_or(0);
                    let note = if hidden > 0 { format!(" ({} files, {} folders you cannot list)", f.hidden_files.unwrap_or(0), f.hidden_dirs.unwrap_or(0)) } else { String::new() };
                    println!("{}\t{s}\t{files} files, {dirs} folders{note}", f.path)
                }
                (Some(s), _, _) => println!("{}\t{s}", f.path),
                (None, _, _) => println!("{}\t(not indexed)", f.path),
            }
        }
        Ok(())
    }

    fn kinds(pipe: &str, files: Vec<String>) -> Result<(), String> {
        let r = call(pipe, &Request::FileKinds { paths: files })?;
        for k in r.kinds.unwrap_or_default() {
            let what = match (&k.label, &k.mismatch) {
                (Some(l), Some(m)) => format!("{l} (the extension says {m})"),
                (Some(l), None) => l.clone(),
                _ if k.pending => "(not read yet)".into(),
                _ => "(unknown)".into(),
            };
            println!("{}\t{what}", k.path);
        }
        Ok(())
    }

    fn bench(pipe: &str, a: &mut Args) -> Result<(), String> {
        let runs: usize = a.num("--runs", 50);
        let req = query_request(a, String::new())?;
        let req = QueryRequest { query: a.list.join(" "), ..req };
        let mut c = connect(pipe)?;
        let mut rt = Vec::new();
        let mut svc = Vec::new();
        let mut total = 0;
        for _ in 0..runs {
            let t = Instant::now();
            let r = c.request(&Request::Query(req.clone())).map_err(|e| e.to_string())?;
            if !r.ok {
                return Err(r.error.unwrap_or_default());
            }
            rt.push(t.elapsed().as_secs_f64() * 1000.0);
            svc.push(r.elapsed_us as f64 / 1000.0);
            total = r.total.unwrap_or(0);
        }
        println!("query {:?}: {total} matches", req.query);
        println!("round trip: {}", percentiles(rt));
        println!("in service: {}", percentiles(svc));
        Ok(())
    }

    fn churn(pipe: &str, a: &mut Args) -> Result<(), String> {
        let dir = PathBuf::from(a.opt("--dir").ok_or("churn needs --dir (for example E:\\Temp\\pathweft-index\\churn)")?);
        let seconds: u64 = a.num("--seconds", 30);
        let files: usize = a.num("--files", 2000);
        let query_text = a.opt("--query").unwrap_or_else(|| "pwchurn".into());
        let es = a.opt_path("--es");
        std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
        let end = Instant::now() + Duration::from_secs(seconds);
        let d2 = dir.clone();
        let writer = std::thread::spawn(move || {
            let mut ops = 0u64;
            let mut i = 0usize;
            while Instant::now() < end {
                let slot = i % files;
                let a = d2.join(format!("pwchurn-{slot:06}.tmp"));
                let b = d2.join(format!("pwchurn-{slot:06}-renamed.tmp"));
                if b.exists() {
                    let _ = std::fs::remove_file(&b);
                } else if a.exists() {
                    let _ = std::fs::rename(&a, &b);
                } else {
                    let _ = std::fs::write(&a, vec![b'c'; slot % 4096]);
                }
                ops += 1;
                i += 1;
            }
            ops
        });
        let req = QueryRequest { query: query_text.clone(), count: 100, ..Default::default() };
        let mut ours = Vec::new();
        let mut theirs = Vec::new();
        let mut failures = 0;
        let mut es_failures = 0;
        let mut c = connect(pipe)?;
        while Instant::now() < end {
            let t = Instant::now();
            match c.request(&Request::Query(req.clone())) {
                Ok(r) if r.ok => ours.push(t.elapsed().as_secs_f64() * 1000.0),
                _ => {
                    failures += 1;
                    c = connect(pipe)?;
                }
            }
            if let Some(es) = &es {
                let t = Instant::now();
                match run_timeout(es, &["-n".into(), "100".into(), query_text.clone()], Duration::from_secs(5)) {
                    Ok(_) => theirs.push(t.elapsed().as_secs_f64() * 1000.0),
                    Err(_) => es_failures += 1,
                }
            }
            std::thread::sleep(Duration::from_millis(20));
        }
        let ops = writer.join().unwrap_or(0);
        println!("churn: {ops} file operations in {seconds} s in {}", dir.display());
        println!("pathweft-index query latency: {} ({failures} failed)", percentiles(ours));
        if es.is_some() {
            println!("es.exe query latency (includes es.exe process start): {} ({es_failures} failed or timed out)", percentiles(theirs));
        }
        // Leave nothing behind.
        if let Ok(rd) = std::fs::read_dir(&dir) {
            for e in rd.flatten() {
                if e.file_name().to_string_lossy().starts_with("pwchurn-") {
                    let _ = std::fs::remove_file(e.path());
                }
            }
        }
        Ok(())
    }

    fn compare(pipe: &str, a: &mut Args) -> Result<(), String> {
        let es = a.opt("--es").unwrap_or_else(|| DEFAULT_ES.into());
        let timeout = Duration::from_millis(a.num("--timeout-ms", 10_000));
        let max: u32 = a.num("--max", 100_000);
        let expr = a.list.join(" ");
        if expr.trim().is_empty() || expr.trim() == "*" {
            return Err("refusing an empty or root-wide comparison".into());
        }
        let t = Instant::now();
        let r = call(pipe, &Request::Query(QueryRequest { query: expr.clone(), count: max, sort: SortKey::Path, ..Default::default() }))?;
        let ours_ms = t.elapsed().as_secs_f64() * 1000.0;
        let ours: Vec<String> = r.hits.unwrap_or_default().into_iter().map(|h| h.path).collect();
        let t = Instant::now();
        let out = run_timeout(&es, &["-n".into(), max.to_string(), expr.clone()], timeout)?;
        let es_ms = t.elapsed().as_secs_f64() * 1000.0;
        let theirs: Vec<String> = out.lines().map(|l| l.trim_end().to_string()).filter(|l| !l.is_empty()).collect();
        let fold = |v: &[String]| v.iter().map(|s| s.to_lowercase()).collect::<HashSet<_>>();
        let (a_set, b_set) = (fold(&ours[..]), fold(&theirs[..]));
        let only_ours: Vec<&String> = ours.iter().filter(|p| !b_set.contains(&p.to_lowercase())).collect();
        let only_es: Vec<&String> = theirs.iter().filter(|p| !a_set.contains(&p.to_lowercase())).collect();
        println!("query {expr:?}");
        println!("  pathweft-index: {} results (total {}) in {ours_ms:.1} ms", ours.len(), r.total.unwrap_or(0));
        println!("  Everything:     {} results in {es_ms:.1} ms (es.exe, includes process start)", theirs.len());
        println!("  common {}, only ours {}, only Everything {}", ours.len() - only_ours.len(), only_ours.len(), only_es.len());
        for p in only_ours.iter().take(10) {
            println!("    only ours: {p}");
        }
        for p in only_es.iter().take(10) {
            println!("    only Everything: {p}");
        }
        Ok(())
    }

    fn compare_sizes(pipe: &str, a: &mut Args) -> Result<(), String> {
        let es = a.opt("--es").unwrap_or_else(|| DEFAULT_ES.into());
        let timeout = Duration::from_millis(a.num("--timeout-ms", 10_000));
        let folders = a.list.clone();
        let r = call(pipe, &Request::FolderSizes { paths: folders.clone() })?;
        for (f, ours) in folders.iter().zip(r.sizes.unwrap_or_default()) {
            let theirs = run_timeout(&es, &["-get-folder-size".into(), f.clone()], timeout).map(|s| s.trim().to_string());
            let ours = ours.size.map(|s| s.to_string()).unwrap_or_else(|| "(not indexed)".into());
            match theirs {
                Ok(t) => println!("{f}\tours {ours}\tEverything {t}\t{}", if t == ours { "equal" } else { "DIFFERENT" }),
                Err(e) => println!("{f}\tours {ours}\tEverything error: {e}"),
            }
        }
        Ok(())
    }

    const USAGE: &str = "usage:
  pwindex [--pipe NAME] status [--json]
  pwindex query EXPR [--offset N] [--count N] [--sort name|path|size|extension|created|modified]
                [--desc] [--path] [--case] [--ww] [--regex] [--visible-only] [--locations N]
                [--archives include|only] [--json]
  pwindex sizes FOLDER...
  pwindex kinds FILE...
  pwindex folder add PATH [--rescan-minutes N] | folder remove PATH
  pwindex rescan TARGET                         (a drive letter or a folder root)
  pwindex content status|scopes|add PATH|remove PATH|state FOLDER
  pwindex content work [--version N]            (reference plain-text worker)
  pwindex archives status|scopes|add PATH|remove PATH|pause PATH|resume PATH|state FOLDER
  pwindex archives work [--version N]           (reference zip lister)
  pwindex bench EXPR [--runs N] [--count N]
  pwindex churn --dir DIR [--seconds S] [--files N] [--query Q] [--es [PATH]]
  pwindex compare EXPR [--es PATH] [--timeout-ms N] [--max N]
  pwindex compare-sizes FOLDER... [--es PATH] [--timeout-ms N]";

    pub fn main() -> Result<(), String> {
        let mut a = Args { list: std::env::args().skip(1).collect() };
        let pipe = a.opt("--pipe").map(|p| if p.starts_with(r"\\") { p } else { format!(r"\\.\pipe\{p}") }).unwrap_or_else(|| PIPE_NAME.into());
        if a.list.is_empty() {
            return Err(USAGE.into());
        }
        if matches!(a.list[0].as_str(), "--help" | "-h" | "help" | "/?") {
            println!("{USAGE}");
            return Ok(());
        }
        let cmd = a.list.remove(0);
        match cmd.as_str() {
            "status" => {
                let json = a.flag("--json");
                status(&pipe, json)
            }
            "query" => query(&pipe, &mut a),
            "sizes" => sizes(&pipe, a.list.clone()),
            "kinds" => kinds(&pipe, a.list.clone()),
            "folder" => {
                let sub = if a.list.is_empty() { String::new() } else { a.list.remove(0) };
                match sub.as_str() {
                    "add" => {
                        let minutes = a.opt("--rescan-minutes").and_then(|m| m.parse().ok());
                        let path = a.list.first().cloned().ok_or("folder add needs a path")?;
                        call(&pipe, &Request::FolderAdd { path, rescan_minutes: minutes }).map(|_| println!("added"))
                    }
                    "remove" => {
                        let path = a.list.first().cloned().ok_or("folder remove needs a path")?;
                        call(&pipe, &Request::FolderRemove { path }).map(|_| println!("removed"))
                    }
                    _ => Err("folder add PATH | folder remove PATH".into()),
                }
            }
            "rescan" => {
                let target = a.list.first().cloned().ok_or("rescan needs a target")?;
                call(&pipe, &Request::Rescan { target }).map(|_| println!("requested"))
            }
            "content" => content(&pipe, &mut a),
            "archives" => archives(&pipe, &mut a),
            "bench" => bench(&pipe, &mut a),
            "churn" => churn(&pipe, &mut a),
            "compare" => compare(&pipe, &mut a),
            "compare-sizes" => compare_sizes(&pipe, &mut a),
            other => Err(format!("unknown command {other}")),
        }
    }
}

#[cfg(windows)]
fn main() {
    if let Err(e) = cli::main() {
        eprintln!("error: {e}");
        std::process::exit(1);
    }
}
