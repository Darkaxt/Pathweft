use super::*;
use serde_json::json;
use std::{net::TcpListener, thread::JoinHandle};

/// A light on this PC that gives one answer to each request and returns the requests.
pub fn serve(answers: Vec<String>) -> (SocketAddr, JoinHandle<Vec<String>>) {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    let at = listener.local_addr().unwrap();
    let thread = std::thread::spawn(move || {
        let mut heard = Vec::new();
        for answer in answers {
            let (mut stream, _) = listener.accept().unwrap();
            stream.set_read_timeout(Some(ANSWER)).unwrap();
            let (mut data, mut part) = (Vec::new(), [0u8; 4096]);
            loop {
                let n = stream.read(&mut part).unwrap();
                data.extend(&part[..n]);
                let text = String::from_utf8_lossy(&data);
                let length = text.split("Content-Length: ").nth(1).and_then(|t| t.split("\r\n").next()).and_then(|t| t.parse::<usize>().ok());
                if n == 0 || text.split_once("\r\n\r\n").is_some_and(|(_, body)| Some(body.len()) >= length) {
                    break;
                }
            }
            heard.push(String::from_utf8(data).unwrap());
            stream.write_all(answer.as_bytes()).unwrap();
        }
        heard
    });
    (at, thread)
}

pub fn ok(body: &Value) -> String {
    let body = body.to_string();
    format!("HTTP/1.1 200 OK\r\nContent-Length: {}\r\n\r\n{body}", body.len())
}

pub const DONE: &str = "HTTP/1.1 204 No Content\r\n\r\n";

#[test]
fn requests_carry_the_key_and_errors_do_not() {
    let (at, heard) = serve(vec![ok(&json!("Forest")), DONE.into(), "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\n\r\n".into()]);
    let mut api = Http::new(at, Key::new("abc123").unwrap());
    assert_eq!(api.get("/effects/select").unwrap(), json!("Forest"));
    api.put("/effects", &json!({ "select": "Forest" })).unwrap();
    let refused = api.get("").unwrap_err();
    assert_eq!(refused.kind(), io::ErrorKind::PermissionDenied);
    assert!(!format!("{refused:?}").contains("abc123"));
    let heard = heard.join().unwrap();
    assert!(heard[0].starts_with("GET /api/v1/abc123/effects/select HTTP/1.1\r\n"));
    assert!(heard[1].starts_with("PUT /api/v1/abc123/effects HTTP/1.1\r\n"));
    assert!(heard[1].ends_with("\r\n\r\n{\"select\":\"Forest\"}"));
    assert!(heard[2].starts_with("GET /api/v1/abc123 HTTP/1.1\r\n"));
}

#[test]
fn pairing_gives_a_key() {
    let (at, heard) = serve(vec![ok(&json!({ "auth_token": "newKey1" })), "HTTP/1.1 403 Forbidden\r\n\r\n".into()]);
    assert!(pair(at).unwrap() == Key::new("newKey1").unwrap());
    assert_eq!(pair(at).unwrap_err().kind(), io::ErrorKind::PermissionDenied);
    assert!(heard.join().unwrap()[0].starts_with("POST /api/v1/new HTTP/1.1\r\n"));
}

#[test]
fn answers_are_read_in_every_form() {
    let whole = |text: &str, closed| parse(text.as_bytes(), closed);
    assert_eq!(whole("HTTP/1.1 200 OK\r\nCont", false).unwrap(), None);
    assert_eq!(whole("HTTP/1.1 200 OK\r\ncontent-length: 3\r\n\r\nab", false).unwrap(), None);
    assert_eq!(whole("HTTP/1.1 200 OK\r\ncontent-length: 3\r\n\r\nabc", false).unwrap(), Some(b"abc".to_vec()));
    assert_eq!(whole("HTTP/1.1 200 OK\r\n\r\nabc", false).unwrap(), None);
    assert_eq!(whole("HTTP/1.1 200 OK\r\n\r\nabc", true).unwrap(), Some(b"abc".to_vec()));
    let chunked = "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabc\r\n2;x=1\r\nde\r\n0\r\n\r\n";
    assert_eq!(whole(chunked, false).unwrap(), Some(b"abcde".to_vec()));
    for cut in chunked.find("3\r\n").unwrap()..chunked.len() - 4 {
        assert_eq!(whole(&chunked[..cut], false).unwrap(), None, "cut at {cut}");
    }
    assert!(whole("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nffffffffffffffff\r\n", false).is_err());
    assert!(whole("nonsense\r\n\r\n", false).is_err());
    assert!(whole("HTTP/1.1 500 No\r\n\r\n", false).is_err());
}

#[test]
fn a_light_that_says_nothing_is_given_up() {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    let before = Instant::now();
    assert!(request(listener.local_addr().unwrap(), "GET", "", None).is_err());
    assert!(before.elapsed() < ANSWER * 2);
}

#[test]
fn answers_are_collected_until_it_is_enough() {
    let socket = UdpSocket::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    let mut sender = datagrams(socket.local_addr().unwrap()).unwrap();
    for data in [&b"one"[..], b"two", b"three"] {
        Datagrams::send(&mut sender, data).unwrap();
    }
    let mut heard = Vec::new();
    collect(&socket, Instant::now() + ANSWER, |data, from| {
        assert_eq!(from, IpAddr::from(Ipv4Addr::LOCALHOST));
        heard.push(data.to_vec());
        heard.len() == 2
    })
    .unwrap();
    assert_eq!(heard, [b"one", b"two"]);
    collect(&socket, Instant::now() + Duration::from_millis(20), |_, _| false).unwrap();
}

#[test]
fn a_strip_names_its_id() {
    let mut answer = strip_question();
    answer[2] = 0x84;
    answer.extend(b"\x09md=NL00XX\x08id=AB:CD\x05srcve");
    assert_eq!(strip_id(&answer), Some("AB:CD".into()));
    assert_eq!(strip_id(&strip_question()), None, "our own question is no answer");
    assert_eq!(strip_id(b"\0\0\x84\0 something else"), None);
    assert_eq!(strip_id(b""), None);
}

#[test]
fn the_neighbourhood_of_an_address() {
    assert_eq!(broadcast(Ipv4Addr::new(192, 0, 2, 7)), Ipv4Addr::new(192, 0, 2, 255));
}
