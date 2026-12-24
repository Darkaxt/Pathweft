//! Suspicious hosts (NET-89): an app reached an address of a list the owner
//! turned on. Pathweft downloads the list and hands it over; it stays in one
//! file beside the store. Without a list nothing is compared.

use crate::events::{Event, Severity};
use crate::net;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::net::IpAddr;
use std::path::{Path, PathBuf};

/// What one request can hold (`pipe::MAX_LINE`).
const MAX_RANGES: usize = 30_000;

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
struct File {
    name: String,
    date: String,
    ranges: Vec<String>,
}

#[derive(Debug, Default)]
pub struct List {
    pub name: String,
    pub date: String,
    /// First and last address, by first address; ranges inside others are joined.
    v4: Vec<(u128, u128)>,
    v6: Vec<(u128, u128)>,
}

fn number(ip: IpAddr) -> u128 {
    match ip {
        IpAddr::V4(v) => u128::from(u32::from(v)),
        IpAddr::V6(v) => u128::from(v),
    }
}

fn range(text: &str) -> Option<(bool, u128, u128)> {
    let (ip, bits) = text.trim().split_once('/').map_or((text.trim(), None), |(a, b)| (a, Some(b)));
    let ip: IpAddr = ip.parse().ok()?;
    let width = if ip.is_ipv4() { 32 } else { 128 };
    let bits: u32 = bits.map_or(Some(width), |b| b.parse().ok()).filter(|b| (1..=width).contains(b))?;
    let host = if bits == 128 { 0 } else { (1u128 << (width - bits)) - 1 };
    let first = number(ip) & !host;
    Some((ip.is_ipv4(), first, first | host))
}

fn joined(mut v: Vec<(u128, u128)>) -> Vec<(u128, u128)> {
    v.sort_unstable();
    let mut out: Vec<(u128, u128)> = Vec::with_capacity(v.len());
    for (a, b) in v {
        match out.last_mut() {
            Some(l) if a <= l.1 => l.1 = l.1.max(b),
            _ => out.push((a, b)),
        }
    }
    out
}

impl List {
    fn of(f: &File) -> Result<List, String> {
        let (mut v4, mut v6) = (Vec::new(), Vec::new());
        for r in &f.ranges {
            let (four, a, b) = range(r).ok_or_else(|| format!("not an address range: {r}"))?;
            if four { v4.push((a, b)) } else { v6.push((a, b)) }
        }
        Ok(List { name: f.name.clone(), date: f.date.clone(), v4: joined(v4), v6: joined(v6) })
    }

    pub fn has(&self, ip: IpAddr) -> bool {
        let ip = net::canonical(ip);
        if net::scope(&ip) != "internet" {
            return false;
        }
        let (v, n) = (if ip.is_ipv4() { &self.v4 } else { &self.v6 }, number(ip));
        let at = v.partition_point(|r| r.0 <= n);
        at > 0 && n <= v[at - 1].1
    }

    pub fn event(&self, app: i64, name: &str, ip: IpAddr, host: Option<&str>, t: i64) -> Event {
        Event {
            t,
            kind: "suspicious_host",
            severity: Severity::Warning,
            app: Some(app),
            subject: format!("{app}|{ip}"),
            detail: json!({"name": name, "address": ip, "host": host, "list": self.name, "date": self.date}),
        }
    }
}

fn path(data: &Path) -> PathBuf {
    data.join("suspicious.json")
}

pub fn load(data: &Path) -> Option<List> {
    let bytes = std::fs::read(path(data)).ok()?;
    List::of(&serde_json::from_slice(&bytes).ok()?).ok()
}

/// `suspicious_set(name, date, ranges)`: replaces the list; no ranges takes it away.
pub fn set(data: &Path, req: &Value) -> Result<Value, String> {
    let ranges = req.get("ranges").and_then(Value::as_array).ok_or("ranges is required")?;
    if ranges.len() > MAX_RANGES {
        return Err(format!("ranges: at most {MAX_RANGES}"));
    }
    if ranges.is_empty() {
        match std::fs::remove_file(path(data)) {
            Err(e) if e.kind() != std::io::ErrorKind::NotFound => return Err(e.to_string()),
            _ => return Ok(json!({"ranges": 0})),
        }
    }
    let text = |n: &str| req.get(n).and_then(Value::as_str).map(|s| s.chars().take(200).collect::<String>()).ok_or_else(|| format!("{n} is required"));
    let f = File { name: text("name")?, date: text("date")?, ranges: ranges.iter().map(|r| r.as_str().map(str::to_string).ok_or("ranges: texts")).collect::<Result<_, _>>()? };
    List::of(&f)?;
    let tmp = path(data).with_extension("json.tmp");
    std::fs::write(&tmp, serde_json::to_vec(&f).map_err(|e| e.to_string())?).map_err(|e| e.to_string())?;
    std::fs::rename(&tmp, path(data)).map_err(|e| e.to_string())?;
    Ok(json!({"ranges": f.ranges.len(), "name": f.name, "date": f.date}))
}

pub fn status(list: Option<&List>) -> Value {
    list.map_or(Value::Null, |l| json!({"name": l.name, "date": l.date, "ranges": l.v4.len() + l.v6.len()}))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ranges_match_and_local_addresses_never_do() {
        let dir = std::env::temp_dir().join(format!("pathweft-network-suspicious-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        assert!(load(&dir).is_none());
        // The documentation ranges count as internet addresses here.
        set(&dir, &json!({"name": "List", "date": "2026-12-24", "ranges": ["203.0.113.0/25", "203.0.113.64/26", "198.51.100.7", "192.168.0.0/16", "2001:db8:5::/48"]})).unwrap();
        let l = load(&dir).unwrap();
        let has = |s: &str| l.has(s.parse().unwrap());
        assert!(has("203.0.113.0") && has("203.0.113.127") && has("198.51.100.7") && has("2001:db8:5::9"));
        assert!(!has("203.0.113.128") && !has("198.51.100.8") && !has("192.168.1.1") && !has("2001:db8:6::1"));
        assert!(set(&dir, &json!({"name": "x", "date": "x", "ranges": ["203.0.113.0/0"]})).is_err());
        assert_eq!(load(&dir).unwrap().name, "List", "a wrong list keeps the old one");
        set(&dir, &json!({"ranges": []})).unwrap();
        assert!(load(&dir).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
