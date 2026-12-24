//! Filters of the Traffic Monitor (NET-94): apps, addresses and kinds of
//! traffic, as one condition added to the sums of `usage`, `series`, `hosts`,
//! `ports` and `app_hosts`. Publisher, country and "unsigned" are turned into
//! apps and addresses by Pathweft, which shows them. Addresses and ports are
//! only in the per-second history; a range older than that is refused.

use crate::net;
use rusqlite::{Connection, OptionalExtension};
use serde_json::Value;
use std::net::IpAddr;

const MAX_VALUES: usize = 20_000;

#[derive(Debug, Default, PartialEq)]
pub struct Filter {
    apps: Option<Vec<i64>>,
    hosts: Option<Vec<i64>>,
    ports: Option<Vec<(u8, u16)>>,
}

fn numbers(v: &[i64]) -> String {
    v.iter().map(|n| n.to_string()).collect::<Vec<_>>().join(",")
}

impl Filter {
    /// `filter: {apps: [ids], ips: ["1.2.3.4"], ports: ["tcp/443"]}`; a list that is given but empty matches nothing.
    pub fn of(conn: &Connection, req: &Value) -> Result<Filter, String> {
        let Some(f) = req.get("filter").filter(|v| !v.is_null()) else { return Ok(Filter::default()) };
        let list = |name: &str| -> Result<Option<&Vec<Value>>, String> {
            match f.get(name) {
                None | Some(Value::Null) => Ok(None),
                Some(v) => v.as_array().filter(|a| a.len() <= MAX_VALUES).map(Some).ok_or_else(|| format!("filter.{name}: a list of at most {MAX_VALUES}")),
            }
        };
        let apps = list("apps")?.map(|a| a.iter().map(|v| v.as_i64().ok_or("filter.apps: app ids")).collect::<Result<Vec<_>, _>>()).transpose()?;
        let hosts = match list("ips")? {
            None => None,
            Some(ips) => {
                let mut st = conn.prepare("SELECT id FROM hosts WHERE ip = ?1").map_err(|e| e.to_string())?;
                let mut ids = Vec::new();
                for ip in ips {
                    let ip: IpAddr = ip.as_str().and_then(|s| s.parse().ok()).ok_or("filter.ips: IP addresses")?;
                    ids.extend(st.query_row([net::canonical(ip).to_string()], |r| r.get::<_, i64>(0)).optional().map_err(|e| e.to_string())?);
                }
                Some(ids)
            }
        };
        let port = |v: &Value| -> Option<(u8, u16)> {
            let (proto, port) = v.as_str()?.split_once('/')?;
            let proto = match proto {
                "tcp" => net::PROTO_TCP,
                "udp" => net::PROTO_UDP,
                _ => return None,
            };
            Some((proto, port.parse().ok()?))
        };
        let ports = list("ports")?.map(|p| p.iter().map(|v| port(v).ok_or("filter.ports: such as \"tcp/443\"")).collect::<Result<Vec<_>, _>>()).transpose()?;
        Ok(Filter { apps, hosts, ports })
    }

    /// Only the per-second rows can answer it.
    pub fn needs_fine(&self) -> bool {
        self.hosts.is_some() || self.ports.is_some()
    }

    /// ` AND ...` for the table called `alias`, or nothing.
    pub fn sql(&self, alias: &str) -> String {
        let mut s = String::new();
        if let Some(a) = &self.apps {
            s.push_str(&format!(" AND {alias}.app IN ({})", numbers(a)));
        }
        if let Some(h) = &self.hosts {
            s.push_str(&format!(" AND {alias}.host IN ({})", numbers(h)));
        }
        if let Some(p) = &self.ports {
            // One number per kind, so a long list stays one simple condition.
            let keys: Vec<i64> = p.iter().map(|(proto, port)| i64::from(*proto) * 65_536 + i64::from(*port)).collect();
            s.push_str(&format!(" AND {alias}.proto * 65536 + {alias}.port IN ({})", numbers(&keys)));
        }
        s
    }
}

pub const TOO_OLD: &str = "addresses and kinds of traffic are only known for the detailed history; choose a later start";

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn conditions_and_wrong_values() {
        let s = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        s.conn.execute("INSERT INTO hosts(id, ip) VALUES(7, '198.51.100.20')", []).unwrap();
        let f = |v: Value| Filter::of(&s.conn, &json!({ "filter": v }));
        assert_eq!(Filter::of(&s.conn, &json!({})).unwrap().sql("x"), "");
        let one = f(json!({"apps": [1, 2]})).unwrap();
        assert!(!one.needs_fine());
        assert_eq!(one.sql("u"), " AND u.app IN (1,2)");
        let all = f(json!({"ips": ["198.51.100.20", "203.0.113.1"], "ports": ["tcp/443"]})).unwrap();
        assert!(all.needs_fine());
        assert_eq!(all.sql("f"), " AND f.host IN (7) AND f.proto * 65536 + f.port IN (393659)");
        assert_eq!(f(json!({"apps": []})).unwrap().sql("u"), " AND u.app IN ()");
        for wrong in [json!({"apps": ["1"]}), json!({"ips": ["1; DROP TABLE apps"]}), json!({"ports": ["443"]}), json!({"ports": ["tcp/70000"]}), json!({"apps": 5})] {
            assert!(f(wrong).is_err());
        }
    }

    #[test]
    fn a_filter_narrows_every_sum_and_refuses_what_is_gone() {
        let (s, a, now) = crate::api::tests::setup("filter");
        let ask = |op: &str, start: i64, f: Value| crate::api::tests::call(&s, now, json!({"op": op, "start": start, "end": now, "filter": f}));
        let host = json!({"ips": ["198.51.100.20"], "ports": ["tcp/443"]});
        let u = ask("usage", now - 60, host.clone());
        assert_eq!((&u["tier"], &u["network_total"]["in"], u["apps"].as_array().unwrap().len()), (&json!("fine"), &json!(1500), 1), "{u}");
        assert_eq!(ask("series", now - 60, host.clone())["points"].as_array().unwrap().iter().map(|p| p[1].as_i64().unwrap()).sum::<i64>(), 1500);
        assert_eq!(ask("hosts", now - 60, host.clone())["hosts"].as_array().unwrap().len(), 1);
        assert_eq!(ask("ports", now - 60, json!({"ips": ["203.0.113.99"]}))["ports"], json!([]));
        assert_eq!(ask("app_hosts", now - 60, json!({"apps": [a]}))["apps"].as_array().unwrap().len(), 1);
        assert_eq!(ask("usage", now - 60, json!({"apps": []}))["apps"], json!([]));
        s.set_meta("deleted_through", "1").unwrap();
        for op in ["usage", "series", "hosts"] {
            assert_eq!(ask(op, now - 3600, host.clone())["error"], TOO_OLD, "{op}");
        }
        assert_eq!(ask("usage", now - 3600, json!({"apps": [a]}))["tier"], "minute");
    }
}
