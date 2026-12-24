//! Alerts the service finds itself (docs/NETWORK-PARITY.md): Remote Desktop
//! (NET-84), firewall changes by other programs (NET-85), connection settings
//! (NET-86), internet lost and back (NET-87) and Wi-Fi (NET-88). Each detector
//! compares what Windows says now (`system.rs`) with what it said before and
//! returns events; `watch.rs` runs them and only for kinds that are on.

use crate::events::{Event, Severity};
use crate::system::{Entry, HostsFile, Link, Wifi};
use serde::{Deserialize, Serialize};
use serde_json::json;
use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::net::IpAddr;

const MAX_WIFI: usize = 500;
/// Changes of one program closer together than this belong to one event.
const FIREWALL_QUIET_S: i64 = 20;
const FIREWALL_BATCH_S: i64 = 60;
const MAX_NAMES: usize = 10;
/// The internet must be away this many looks in a row before it counts as lost.
const LOST_AFTER: u32 = 2;

fn event(t: i64, kind: &'static str, severity: Severity, subject: impl Into<String>, detail: serde_json::Value) -> Event {
    Event { t, kind, severity, app: None, subject: subject.into(), detail }
}

/// What the detectors remember over a restart of the service (meta `alerts_state`).
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct State {
    /// The last entry read of each Windows log.
    pub records: BTreeMap<String, u64>,
    pub hosts: Option<HostsFile>,
    /// By adapter.
    pub links: BTreeMap<u64, KnownLink>,
    /// The protection each Wi-Fi name had when it was last joined.
    pub wifi: BTreeMap<String, u8>,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct KnownLink {
    pub gateway: IpAddr,
    pub mac: String,
    pub dns: Vec<IpAddr>,
}

// ---------------------------------------------------------------- Remote Desktop

pub const RDP_LOG: &str = "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational";
/// Session logon, disconnect and reconnect. A logoff has no address and follows a disconnect.
pub const RDP_IDS: [u32; 3] = [21, 24, 25];

pub fn remote_desktop(entries: &[Entry]) -> Vec<Event> {
    entries
        .iter()
        .filter_map(|e| {
            let address = e.field("Address").filter(|a| !a.is_empty() && !a.eq_ignore_ascii_case("LOCAL"))?;
            let user = e.field("User").unwrap_or_default();
            let (what, severity) = if e.id == 24 { ("left", Severity::Notice) } else { ("connected", Severity::Warning) };
            Some(event(e.t, "remote_desktop", severity, format!("{what}|{address}|{user}"), json!({"what": what, "address": address, "user": user})))
        })
        .collect()
}

// ---------------------------------------------------------------- Firewall

pub const FIREWALL_LOG: &str = "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall";
/// Windows 10's numbers, then Windows 11's for the same thing.
const ADDED: [u32; 3] = [2004, 2071, 2097];
const CHANGED: [u32; 3] = [2005, 2073, 2099];
const REMOVED: [u32; 2] = [2006, 2052];
const EMPTIED: [u32; 4] = [2033, 2059, 2032, 2060];
const PROFILE: [u32; 2] = [2003, 2082];
pub const FIREWALL_IDS: [u32; 14] = [2004, 2071, 2097, 2005, 2073, 2099, 2006, 2052, 2033, 2059, 2032, 2060, 2003, 2082];
/// `SettingType` of "the firewall is on" in the profile entries.
const SETTING_ENABLED: &str = "1";

/// Changes of one program that are still coming in.
#[derive(Debug, Default)]
pub struct Batch {
    first: i64,
    last: i64,
    by: String,
    added: u32,
    changed: u32,
    removed: u32,
    rules: BTreeSet<String>,
}

fn file_name(path: &str) -> &str {
    path.rsplit(['\\', '/']).next().unwrap_or(path)
}

/// Pathweft changes its rules through Windows' own tools, so its changes carry their names.
fn own_change(rule: &str, by: &str) -> bool {
    rule.starts_with("Pathweft ") && by.to_lowercase().contains("\\windows\\")
}

/// Windows writes a setting as little-endian hex; older entries as a number.
fn is_zero(value: &str) -> bool {
    !value.is_empty() && value.trim_start_matches("0x").bytes().all(|b| b == b'0')
}

fn profiles(mask: &str) -> Vec<&'static str> {
    let bits: i64 = mask.parse().unwrap_or(0);
    [(1, "domain"), (2, "private"), (4, "public")].into_iter().filter(|(b, _)| bits & b != 0).map(|(_, n)| n).collect()
}

/// Takes new log entries into `open` and returns the events that are complete at `now`.
pub fn firewall(entries: &[Entry], open: &mut HashMap<String, Batch>, now: i64) -> Vec<Event> {
    let mut out = Vec::new();
    for e in entries {
        let by = e.field("ModifyingApplication").unwrap_or_default();
        let rule = e.field("RuleName").unwrap_or_default();
        if own_change(&rule, &by) {
            continue;
        }
        if EMPTIED.contains(&e.id) {
            let what = if matches!(e.id, 2032 | 2060) { "reset" } else { "all_removed" };
            out.push(event(e.t, "firewall", Severity::Warning, format!("{what}|{by}"), json!({"what": what, "by": by})));
            continue;
        }
        if PROFILE.contains(&e.id) {
            if e.field("SettingType").as_deref() == Some(SETTING_ENABLED) {
                let off = e.field("SettingValue").is_some_and(|v| is_zero(&v));
                let what = if off { "off" } else { "on" };
                let which = profiles(&e.field("Profiles").unwrap_or_default());
                let severity = if off { Severity::Warning } else { Severity::Notice };
                out.push(event(e.t, "firewall", severity, format!("{what}|{by}|{}", which.join(",")), json!({"what": what, "by": by, "profiles": which})));
            }
            continue;
        }
        let b = open.entry(by.to_lowercase()).or_insert_with(|| Batch { first: e.t, by: by.clone(), ..Default::default() });
        b.last = b.last.max(e.t);
        match e.id {
            id if ADDED.contains(&id) => b.added += 1,
            id if CHANGED.contains(&id) => b.changed += 1,
            id if REMOVED.contains(&id) => b.removed += 1,
            _ => {}
        }
        b.rules.insert(rule);
    }
    // A clock set back must not hold a batch for ever.
    let done: Vec<String> = open.iter().filter(|(_, b)| now - b.last >= FIREWALL_QUIET_S || now - b.first >= FIREWALL_BATCH_S || now < b.first).map(|(k, _)| k.clone()).collect();
    for key in done {
        let b = open.remove(&key).expect("listed");
        let names: Vec<&String> = b.rules.iter().take(MAX_NAMES).collect();
        let subject = format!("rules|{key}|{}", names.iter().map(|s| s.as_str()).collect::<Vec<_>>().join("|"));
        out.push(event(
            b.last,
            "firewall",
            Severity::Notice,
            subject,
            json!({"what": "rules", "by": b.by, "program": file_name(&b.by), "added": b.added, "changed": b.changed, "removed": b.removed, "rules": names, "more": b.rules.len().saturating_sub(MAX_NAMES)}),
        ));
    }
    out
}

// ---------------------------------------------------------------- Connection settings

/// `steady`: the PC neither slept nor was this look late since the last one.
pub fn connection(known: &mut BTreeMap<u64, KnownLink>, last: &[Link], now_links: &[Link], steady: bool, t: i64) -> Vec<Event> {
    let mut out = Vec::new();
    for link in now_links {
        // Until the router's address is known, it cannot be said whether this is the same network.
        let (Some(gateway), Some(mac)) = (link.gateway, &link.mac) else { continue };
        let now_known = KnownLink { gateway, mac: mac.clone(), dns: link.dns.clone() };
        let Some(old) = known.insert(link.luid, now_known) else { continue };
        let stayed = steady && last.iter().any(|l| l.luid == link.luid && l.gateway == link.gateway && l.ssid == link.ssid && l.addresses == link.addresses);
        let name = &link.alias;
        if old.mac != *mac {
            if old.gateway == gateway && stayed {
                out.push(event(t, "connection", Severity::Warning, format!("router|{gateway}"), json!({"what": "router", "adapter": name, "address": gateway, "old": old.mac, "new": mac})));
            } else {
                // Another network: its DNS servers are expected to differ.
                out.push(event(t, "connection", Severity::Notice, format!("network|{name}|{mac}"), json!({"what": "network", "adapter": name, "network": link.ssid, "address": gateway, "dns": link.dns})));
                continue;
            }
        }
        let set = |v: &[IpAddr]| v.iter().copied().collect::<BTreeSet<_>>();
        if set(&old.dns) != set(&link.dns) {
            out.push(event(t, "connection", Severity::Warning, format!("dns|{name}|{:?}", set(&link.dns)), json!({"what": "dns", "adapter": name, "old": old.dns, "new": link.dns})));
        }
    }
    out
}

pub fn hosts_file(known: &mut Option<HostsFile>, now: Option<HostsFile>, t: i64) -> Option<Event> {
    // A file that cannot be read now (an editor holds it) is looked at again next time.
    let now = now?;
    let old = known.replace(now.clone())?;
    if old.hash == now.hash {
        return None;
    }
    let detail = if old.whole && now.whole {
        let (a, b): (BTreeSet<_>, BTreeSet<_>) = (old.lines.iter().collect(), now.lines.iter().collect());
        let (added, removed): (Vec<_>, Vec<_>) = (b.difference(&a).collect(), a.difference(&b).collect());
        if added.is_empty() && removed.is_empty() {
            return None; // only comments or the order changed
        }
        json!({"what": "hosts", "added_count": added.len(), "removed_count": removed.len(), "added": added.iter().take(MAX_NAMES).collect::<Vec<_>>(), "removed": removed.iter().take(MAX_NAMES).collect::<Vec<_>>()})
    } else {
        json!({"what": "hosts", "old_count": old.count, "new_count": now.count})
    };
    Some(event(t, "connection", Severity::Warning, format!("hosts|{}", now.hash), detail))
}

// ---------------------------------------------------------------- Internet

#[derive(Debug, Default)]
pub struct Internet {
    /// Since when it is away, once it was there.
    away_since: Option<i64>,
    looks: u32,
    reported: bool,
    was_online: bool,
}

impl Internet {
    /// After sleep or a stop nothing is known: the first look only sets the state.
    pub fn reset(&mut self) {
        *self = Internet::default();
    }

    pub fn look(&mut self, online: Option<bool>, t: i64) -> Option<Event> {
        let online = online?;
        if online {
            let out = (self.reported).then(|| {
                let from = self.away_since.unwrap_or(t);
                event(t, "internet", Severity::Notice, format!("back|{t}"), json!({"what": "back", "since": from, "away_s": (t - from).max(0)}))
            });
            *self = Internet { was_online: true, ..Default::default() };
            return out;
        }
        if !self.was_online {
            return None;
        }
        let since = *self.away_since.get_or_insert(t);
        self.looks += 1;
        if self.looks < LOST_AFTER || self.reported {
            return None;
        }
        self.reported = true;
        Some(event(since, "internet", Severity::Warning, format!("lost|{since}"), json!({"what": "lost"})))
    }
}

// ---------------------------------------------------------------- Wi-Fi

pub fn wifi(known: &mut BTreeMap<String, u8>, last: &[Wifi], now: &[Wifi], t: i64) -> Vec<Event> {
    let mut out = Vec::new();
    for w in now {
        if w.name.is_empty() || last.iter().any(|l| l.name == w.name && l.protection == w.protection) {
            continue; // still the same connection
        }
        let before = known.get(&w.name).copied();
        if before.is_some_and(|b| w.protection < b) {
            let b = before.unwrap_or(0);
            out.push(event(t, "wifi", Severity::Warning, format!("weaker|{}|{}", w.name, w.protection), json!({"what": "weaker", "name": w.name, "old": Wifi::label(b), "new": Wifi::label(w.protection)})));
        } else if w.protection == 0 {
            out.push(event(t, "wifi", Severity::Warning, format!("open|{}", w.name), json!({"what": "open", "name": w.name})));
        }
        if known.len() >= MAX_WIFI && before.is_none() {
            known.pop_first();
        }
        known.insert(w.name.clone(), w.protection);
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn entry(id: u32, t: i64, fields: &[(&str, &str)]) -> Entry {
        Entry { record: 1, id, t, fields: fields.iter().map(|(a, b)| (a.to_string(), b.to_string())).collect() }
    }

    #[test]
    fn remote_desktop_names_the_address_and_skips_the_console() {
        let e = remote_desktop(&[
            entry(21, 10, &[("User", r"PC\me"), ("Address", "LOCAL")]),
            entry(21, 20, &[("User", r"PC\me"), ("Address", "192.0.2.5")]),
            entry(24, 30, &[("User", r"PC\me"), ("Address", "192.0.2.5")]),
        ]);
        assert_eq!(e.len(), 2);
        assert_eq!((e[0].severity, &e[0].detail["what"], &e[0].detail["address"]), (Severity::Warning, &json!("connected"), &json!("192.0.2.5")));
        assert_eq!((e[1].severity, &e[1].detail["what"]), (Severity::Notice, &json!("left")));
    }

    #[test]
    fn firewall_changes_of_a_minute_are_one_event_and_ours_are_left_out() {
        let by = r"C:\Tools\setup.exe";
        let mut open = HashMap::new();
        let rule = |id, t, name: &str| entry(id, t, &[("RuleName", name), ("ModifyingApplication", by)]);
        let own = entry(2097, 100, &[("RuleName", "Pathweft Protect 4 out"), ("ModifyingApplication", r"C:\Windows\System32\netsh.exe")]);
        // Windows 10's and Windows 11's numbers
        assert!(firewall(&[rule(2004, 100, "a"), rule(2097, 101, "b"), own], &mut open, 105).is_empty());
        assert!(firewall(&[rule(2005, 110, "a"), rule(2052, 112, "c")], &mut open, 115).is_empty());
        let e = firewall(&[], &mut open, 140);
        assert_eq!(e.len(), 1);
        let d = &e[0].detail;
        assert_eq!((&d["added"], &d["changed"], &d["removed"], &d["rules"], &d["program"]), (&json!(2), &json!(1), &json!(1), &json!(["a", "b", "c"]), &json!("setup.exe")));
        // the same rule rewritten again gives the same subject, which the store counts
        let again = |t: i64, open: &mut HashMap<String, Batch>| { firewall(&[rule(2099, t, "x")], open, t); firewall(&[], open, t + 30)[0].subject.clone() };
        assert_eq!(again(200, &mut open), again(300, &mut open));
        // a program that never pauses is reported after a minute
        for t in (400..460).step_by(10) {
            assert!(firewall(&[rule(2099, t, "y")], &mut open, t).is_empty());
        }
        assert_eq!(firewall(&[rule(2099, 460, "y")], &mut open, 460).len(), 1);
    }

    #[test]
    fn a_rule_that_only_borrows_our_name_is_reported() {
        let mut open = HashMap::new();
        firewall(&[entry(2097, 10, &[("RuleName", "Pathweft helper"), ("ModifyingApplication", r"C:\Tools\x.exe")])], &mut open, 10);
        assert_eq!(firewall(&[], &mut open, 60).len(), 1);
    }

    #[test]
    fn a_profile_switched_off_and_rules_wiped_are_warnings() {
        let mut open = HashMap::new();
        for id in PROFILE {
            let e = firewall(&[entry(id, 10, &[("Profiles", "4"), ("SettingType", "1"), ("SettingValue", "00000000")])], &mut open, 10);
            assert_eq!((e[0].severity, &e[0].detail["what"], &e[0].detail["profiles"]), (Severity::Warning, &json!("off"), &json!(["public"])));
        }
        let e = firewall(&[entry(2003, 10, &[("Profiles", "6"), ("SettingType", "1"), ("SettingValue", "01000000")])], &mut open, 10);
        assert_eq!((e[0].severity, &e[0].detail["profiles"]), (Severity::Notice, &json!(["private", "public"])));
        assert!(firewall(&[entry(2003, 10, &[("Profiles", "4"), ("SettingType", "9"), ("SettingValue", "00000000")])], &mut open, 10).is_empty());
        for id in EMPTIED {
            assert_eq!(firewall(&[entry(id, 10, &[])], &mut open, 10)[0].severity, Severity::Warning);
        }
    }

    fn link(mac: Option<&str>, dns: &[&str], ssid: Option<&str>) -> Link {
        Link {
            luid: 1,
            alias: "Wi-Fi".into(),
            gateway: Some("192.0.2.1".parse().unwrap()),
            mac: mac.map(Into::into),
            dns: dns.iter().map(|d| d.parse().unwrap()).collect(),
            addresses: vec!["192.0.2.9".parse().unwrap()],
            ssid: ssid.map(Into::into),
        }
    }

    #[test]
    fn connection_settings() {
        let mut known = BTreeMap::new();
        let home = link(Some("aa"), &["192.0.2.1"], Some("home"));
        assert!(connection(&mut known, &[], &[home.clone()], true, 1).is_empty());
        assert!(connection(&mut known, &[home.clone()], &[home.clone()], true, 2).is_empty());
        // other DNS servers in the same network, also after a pause; their order does not matter
        let dns = link(Some("aa"), &["203.0.113.5", "192.0.2.1"], Some("home"));
        let e = connection(&mut known, &[home.clone()], &[dns.clone()], false, 3);
        assert_eq!((e.len(), &e[0].detail["what"], &e[0].detail["old"]), (1, &json!("dns"), &json!(["192.0.2.1"])));
        assert!(connection(&mut known, &[dns.clone()], &[link(Some("aa"), &["192.0.2.1", "203.0.113.5"], Some("home"))], true, 4).is_empty());
        // the router's hardware address changed under a steady connection
        let spoofed = Link { mac: Some("bb".into()), ..dns.clone() };
        let e = connection(&mut known, &[dns.clone()], &[spoofed.clone()], true, 5);
        assert_eq!((e.len(), e[0].severity, &e[0].detail["what"]), (1, Severity::Warning, &json!("router")));
        // another network with the same addresses: one notice, no warning per value
        let other = link(Some("cc"), &["198.51.100.1"], Some("cafe"));
        let e = connection(&mut known, &[spoofed.clone()], &[other.clone()], true, 6);
        assert_eq!((e.len(), e[0].severity, &e[0].detail["what"]), (1, Severity::Notice, &json!("network")));
        // woken up elsewhere; the router is not known at once
        assert!(connection(&mut known, &[], &[link(None, &["198.51.100.7"], None)], false, 7).is_empty());
        let e = connection(&mut known, &[], &[link(Some("dd"), &["198.51.100.7"], None)], false, 8);
        assert_eq!((e.len(), e[0].severity), (1, Severity::Notice));
    }

    fn hosts(lines: &[&str]) -> HostsFile {
        HostsFile::of(lines.join("\r\n").as_bytes())
    }

    #[test]
    fn the_hosts_file_shows_what_was_added() {
        let mut known = None;
        assert!(hosts_file(&mut known, Some(hosts(&["# comment", "192.0.2.1 a"])), 1).is_none());
        assert!(hosts_file(&mut known, None, 2).is_none());
        assert!(hosts_file(&mut known, Some(hosts(&["# other comment", "192.0.2.1   a"])), 3).is_none());
        let e = hosts_file(&mut known, Some(hosts(&["192.0.2.1 a", "192.0.2.2 bank.example"])), 4).unwrap();
        assert_eq!((&e.detail["added"], &e.detail["removed_count"]), (&json!(["192.0.2.2 bank.example"]), &json!(0)));
    }

    #[test]
    fn internet_lost_and_back_and_sleep_says_nothing() {
        let mut i = Internet::default();
        assert!(i.look(Some(false), 0).is_none(), "never online yet");
        assert!(i.look(Some(true), 10).is_none());
        assert!(i.look(Some(false), 20).is_none());
        assert_eq!(i.look(Some(false), 30).unwrap().t, 20);
        assert!(i.look(None, 35).is_none());
        assert!(i.look(Some(false), 40).is_none());
        assert_eq!(i.look(Some(true), 50).unwrap().detail["away_s"], 30);
        // one missed look is not a loss
        assert!(i.look(Some(false), 60).is_none());
        assert!(i.look(Some(true), 70).is_none());
        i.reset();
        assert!(i.look(Some(false), 1_000).is_none());
        assert!(i.look(Some(false), 1_010).is_none());
        assert!(i.look(Some(true), 1_020).is_none());
    }

    #[test]
    fn open_and_weaker_wifi() {
        let w = |name: &str, protection| Wifi { name: name.into(), protection };
        let mut known = BTreeMap::new();
        assert!(wifi(&mut known, &[], &[w("home", 4)], 1).is_empty());
        assert_eq!(wifi(&mut known, &[], &[w("cafe", 0)], 2)[0].detail["what"], "open");
        assert!(wifi(&mut known, &[w("cafe", 0)], &[w("cafe", 0)], 3).is_empty(), "the same connection");
        let e = wifi(&mut known, &[], &[w("home", 0)], 4);
        assert_eq!((e.len(), &e[0].detail["what"], &e[0].detail["old"]), (1, &json!("weaker"), &json!("WPA3")));
        assert!(wifi(&mut known, &[], &[w("home", 4)], 5).is_empty());
    }
}
