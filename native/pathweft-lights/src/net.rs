//! Lights on the local network: sending colours, finding them (AMB-23) and the Nanoleaf's requests.
//! No error names an address or a key (AMB-34).
use crate::{
    devices::{
        govee::{self, Found},
        nanoleaf::Api,
        Datagrams,
    },
    keys::Key,
};
use serde_json::Value;
use std::{
    io::{self, Read, Write},
    net::{IpAddr, Ipv4Addr, SocketAddr, TcpStream, UdpSocket},
    sync::{Mutex, PoisonError},
    time::{Duration, Instant},
};

const ANSWER: Duration = Duration::from_secs(2);
const LONGEST: usize = 256 * 1024;

impl Datagrams for UdpSocket {
    fn send(&mut self, data: &[u8]) -> io::Result<()> {
        match UdpSocket::send(self, data)? {
            n if n == data.len() => Ok(()),
            _ => Err(io::ErrorKind::WriteZero.into()),
        }
    }
}

pub fn datagrams(to: SocketAddr) -> io::Result<UdpSocket> {
    let any: IpAddr = if to.is_ipv4() { Ipv4Addr::UNSPECIFIED.into() } else { std::net::Ipv6Addr::UNSPECIFIED.into() };
    let socket = UdpSocket::bind((any, 0))?;
    socket.connect(to)?;
    Ok(socket)
}

/// Hands every datagram that comes before `until` to `each`, until that says it is enough.
fn collect(socket: &UdpSocket, until: Instant, mut each: impl FnMut(&[u8], IpAddr) -> bool) -> io::Result<()> {
    let mut data = [0u8; 9000];
    loop {
        let left = until.saturating_duration_since(Instant::now());
        if left.is_zero() {
            return Ok(());
        }
        socket.set_read_timeout(Some(left.max(Duration::from_millis(1))))?;
        match socket.recv_from(&mut data) {
            Ok((n, from)) if each(&data[..n], from.ip()) => return Ok(()),
            Ok(_) => {}
            Err(e) if matches!(e.kind(), io::ErrorKind::WouldBlock | io::ErrorKind::TimedOut) => return Ok(()),
            // Windows reports a refused earlier message, or one too long, at the next read
            Err(e) if e.kind() == io::ErrorKind::ConnectionReset || e.raw_os_error() == Some(10040) => {}
            Err(e) => return Err(e),
        }
    }
}

/// The broadcast address of a home network of 256 addresses, as the present program assumes.
fn broadcast(near: Ipv4Addr) -> Ipv4Addr {
    let [a, b, c, _] = near.octets();
    Ipv4Addr::new(a, b, c, 255)
}

/// This PC's address towards the router. Nothing is sent.
fn own_address() -> Option<Ipv4Addr> {
    let socket = datagrams((Ipv4Addr::new(192, 0, 2, 1), 9).into()).ok()?;
    match socket.local_addr().ok()?.ip() {
        IpAddr::V4(own) if !own.is_unspecified() => Some(own),
        _ => None,
    }
}

/// Asks for Govee lights, also near the addresses known already, until `enough` or the time is over.
pub fn find_govee(near: &[Ipv4Addr], enough: impl Fn(&Found) -> bool) -> io::Result<Vec<Found>> {
    // answers go to one port, so two lights looked for at the same time wait for each other
    static PORT: Mutex<()> = Mutex::new(());
    let _one = PORT.lock().unwrap_or_else(PoisonError::into_inner);
    let socket = UdpSocket::bind((Ipv4Addr::UNSPECIFIED, govee::ANSWER_PORT))?;
    socket.set_broadcast(true)?;
    let mut to = vec![Ipv4Addr::new(239, 255, 255, 250)];
    to.extend(near.iter().copied().chain(own_address()).map(broadcast));
    to.dedup();
    for address in to {
        // a network that is not there does not keep the others from being asked
        let _ = socket.send_to(&govee::scan(), (address, govee::SCAN_PORT));
    }
    let mut all: Vec<Found> = Vec::new();
    collect(&socket, Instant::now() + ANSWER, |data, _| {
        let Some(found) = govee::found(data).filter(|f| !all.contains(f)) else { return false };
        let done = enough(&found);
        all.push(found);
        done
    })?;
    Ok(all)
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Strip {
    pub address: IpAddr,
    pub id: String,
}

const SERVICE: &[u8] = b"\x0c_nanoleafapi\x04_tcp\x05local\x00";

/// A multicast DNS question that is answered to the asker alone.
fn strip_question() -> Vec<u8> {
    let mut ask = vec![0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0];
    ask.extend(SERVICE);
    ask.extend([0, 12, 0x80, 1]); // PTR, Internet
    ask
}

/// The id a Nanoleaf light names in an answer. Its address is the sender's.
fn strip_id(answer: &[u8]) -> Option<String> {
    let ours = answer.get(2)? & 0x80 != 0 && answer.windows(13).any(|w| w.eq_ignore_ascii_case(&SERVICE[..13]));
    if !ours {
        return None;
    }
    (0..answer.len()).find_map(|at| {
        let text = answer.get(at + 1..at + 1 + usize::from(answer[at]))?;
        Some(std::str::from_utf8(text.strip_prefix(b"id=")?).ok()?.to_owned())
    })
}

pub fn find_strips(enough: impl Fn(&Strip) -> bool) -> io::Result<Vec<Strip>> {
    let socket = UdpSocket::bind((Ipv4Addr::UNSPECIFIED, 0))?;
    socket.send_to(&strip_question(), (Ipv4Addr::new(224, 0, 0, 251), 5353))?;
    let mut all: Vec<Strip> = Vec::new();
    collect(&socket, Instant::now() + ANSWER, |data, address| {
        let Some(found) = strip_id(data).map(|id| Strip { address, id }).filter(|s| !all.contains(s)) else { return false };
        let done = enough(&found);
        all.push(found);
        done
    })?;
    Ok(all)
}

/// The requests of one Nanoleaf light.
pub struct Http {
    at: SocketAddr,
    key: Key,
}

impl Http {
    pub fn new(at: SocketAddr, key: Key) -> Self {
        Self { at, key }
    }
}

impl Api for Http {
    fn get(&mut self, path: &str) -> io::Result<Value> {
        let answer = request(self.at, "GET", &format!("/{}{path}", self.key.text()), None)?;
        serde_json::from_slice(&answer).map_err(|_| broken())
    }

    fn put(&mut self, path: &str, body: &Value) -> io::Result<()> {
        request(self.at, "PUT", &format!("/{}{path}", self.key.text()), Some(body)).map(|_| ())
    }
}

/// Asks for a key while the light is in pairing mode. `PermissionDenied`: it is not.
pub fn pair(at: SocketAddr) -> io::Result<Key> {
    let answer: Value = serde_json::from_slice(&request(at, "POST", "/new", None)?).map_err(|_| broken())?;
    answer.get("auth_token").and_then(Value::as_str).and_then(Key::new).ok_or_else(broken)
}

fn broken() -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, "the light's answer cannot be read")
}

fn request(at: SocketAddr, method: &str, path: &str, body: Option<&Value>) -> io::Result<Vec<u8>> {
    let end = Instant::now() + ANSWER;
    let mut stream = TcpStream::connect_timeout(&at, ANSWER)?;
    stream.set_write_timeout(Some(ANSWER))?;
    let body = body.map(Value::to_string).unwrap_or_default();
    let head = format!(
        "{method} /api/v1{path} HTTP/1.1\r\nHost: {at}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
        body.len()
    );
    stream.write_all((head + &body).as_bytes())?;
    let mut data = Vec::new();
    loop {
        let mut part = [0u8; 4096];
        let left = end.saturating_duration_since(Instant::now());
        if left.is_zero() {
            return Err(io::ErrorKind::TimedOut.into());
        }
        stream.set_read_timeout(Some(left.max(Duration::from_millis(1))))?;
        let n = stream.read(&mut part)?;
        data.extend(&part[..n]);
        if let Some(answer) = parse(&data, n == 0)? {
            return Ok(answer);
        }
        if n == 0 || data.len() > LONGEST {
            return Err(broken());
        }
    }
}

/// `None`: more has to come. `closed`: nothing more will.
fn parse(data: &[u8], closed: bool) -> io::Result<Option<Vec<u8>>> {
    let Some(split) = data.windows(4).position(|w| w == b"\r\n\r\n") else { return Ok(None) };
    let head = std::str::from_utf8(&data[..split]).map_err(|_| broken())?;
    let body = &data[split + 4..];
    let status: u16 = head.split(' ').nth(1).and_then(|s| s.parse().ok()).ok_or_else(broken)?;
    match status {
        204 => return Ok(Some(Vec::new())),
        200..=299 => {}
        401 | 403 => return Err(io::Error::new(io::ErrorKind::PermissionDenied, "the light refuses the key")),
        _ => return Err(io::Error::other(format!("the light answered {status}"))),
    }
    let field = |name: &str| {
        head.lines().skip(1).filter_map(|l| l.split_once(':')).find(|(n, _)| n.trim().eq_ignore_ascii_case(name)).map(|(_, v)| v.trim())
    };
    if field("transfer-encoding").is_some_and(|v| v.eq_ignore_ascii_case("chunked")) {
        return chunks(body);
    }
    match field("content-length") {
        Some(length) => {
            let length: usize = length.parse().map_err(|_| broken())?;
            Ok(body.get(..length).map(<[u8]>::to_vec))
        }
        None => Ok(closed.then(|| body.to_vec())),
    }
}

fn chunks(mut body: &[u8]) -> io::Result<Option<Vec<u8>>> {
    let mut all = Vec::new();
    loop {
        let Some(line) = body.windows(2).position(|w| w == b"\r\n") else { return Ok(None) };
        let size = std::str::from_utf8(&body[..line]).ok().and_then(|s| usize::from_str_radix(s.split(';').next()?.trim(), 16).ok());
        let size = size.filter(|s| *s <= LONGEST).ok_or_else(broken)?;
        if size == 0 {
            return Ok(Some(all));
        }
        let Some(part) = body.get(line + 2..line + 2 + size) else { return Ok(None) };
        all.extend(part);
        let Some(rest) = body.get(line + 4 + size..) else { return Ok(None) };
        body = rest;
    }
}

#[cfg(test)]
#[path = "net_tests.rs"]
pub(crate) mod tests;
