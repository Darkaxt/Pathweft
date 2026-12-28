//! Made-up keys, names and contents only; nothing here reaches the network.

use super::MegaError;
use super::api::{self, Http};
use super::crypt::{self, FileKey, FolderKey};
use super::folder::{self, Listing};
use super::link::{FileLink, FolderLink, MegaLink, Refusal, kept, keyed, needs_list, parse, shown, web_form};
use aes::Aes128;
use aes::cipher::{BlockCipherEncrypt, KeyInit};
use aria2_core::util::pathweft_crypt::Cipher;
use async_trait::async_trait;
use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::collections::VecDeque;
use std::sync::Mutex;

pub(crate) const KIB: usize = 1024;
pub(crate) const AES_KEY: [u8; 16] = [0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x1b, 0x1c, 0x1d, 0x1e, 0x1f];
const NONCE: [u8; 8] = [0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7];
pub(crate) const MASTER: [u8; 16] = [7; 16];
/// The value of `sealed(&content(400 KiB + 5))`, from another implementation.
const KNOWN_KEY: &str = "sLCwsLCwsLB6-dZzr-TjMaChoqOkpaanYuDMaLP5_S4";

pub(crate) fn base64(bytes: &[u8]) -> String {
    URL_SAFE_NO_PAD.encode(bytes)
}

fn aes(key: &[u8; 16]) -> Aes128 {
    Aes128::new_from_slice(key).unwrap()
}

fn encrypt(aes: &Aes128, block: [u8; 16]) -> [u8; 16] {
    let mut block = block.into();
    aes.encrypt_block(&mut block);
    block.into()
}

fn mixed(a: &[u8], b: &[u8]) -> [u8; 16] {
    std::array::from_fn(|i| a[i] ^ b.get(i).copied().unwrap_or(0))
}

pub(crate) fn content(size: usize) -> Vec<u8> {
    (0..size).map(|i| (i * 7 + i / 251) as u8).collect()
}

/// The 32 bytes of a file's key around this cipher key and integrity value.
pub(crate) fn file_key(check: [u8; 8]) -> [u8; 32] {
    let mut key = [0u8; 32];
    key[16..24].copy_from_slice(&NONCE);
    key[24..].copy_from_slice(&check);
    for i in 0..16 {
        key[i] = AES_KEY[i] ^ key[i + 16];
    }
    key
}

/// Encrypts as an uploading client does, by the ends of the pieces written out.
pub(crate) fn sealed(plain: &[u8]) -> (Vec<u8>, [u8; 32]) {
    let aes = aes(&AES_KEY);
    let mut coded = Vec::with_capacity(plain.len());
    for (i, part) in plain.chunks(16).enumerate() {
        let mut counter = [0u8; 16];
        counter[..8].copy_from_slice(&NONCE);
        counter[8..].copy_from_slice(&(i as u64).to_be_bytes());
        coded.extend_from_slice(&mixed(&encrypt(&aes, counter), part)[..part.len()]);
    }
    let mut ends: Vec<usize> = [128usize, 384, 768, 1280, 1920, 2688, 3584, 4608].iter().map(|k| k * KIB).collect();
    while ends[ends.len() - 1] < plain.len() {
        ends.push(ends[ends.len() - 1] + 1024 * KIB);
    }
    let (mut whole, mut from) = ([0u8; 16], 0);
    for end in ends {
        if from >= plain.len() {
            break;
        }
        let mut mac = [0u8; 16];
        mac[..8].copy_from_slice(&NONCE);
        mac[8..].copy_from_slice(&NONCE);
        for part in plain[from..end.min(plain.len())].chunks(16) {
            mac = encrypt(&aes, mixed(&mac, part));
        }
        whole = encrypt(&aes, mixed(&whole, &mac));
        from = end;
    }
    let mut check = [0u8; 8];
    for i in 0..4 {
        check[i] = whole[i] ^ whole[i + 4];
        check[i + 4] = whole[i + 8] ^ whole[i + 12];
    }
    (coded, file_key(check))
}

fn sealed_attributes(text: &str, key: &[u8; 16]) -> String {
    let (aes, mut last, mut out) = (aes(key), [0u8; 16], Vec::new());
    for part in text.as_bytes().chunks(16) {
        last = encrypt(&aes, mixed(&last, part));
        out.extend_from_slice(&last);
    }
    base64(&out)
}

pub(crate) fn sealed_name(name: &str, key: &[u8; 16]) -> String {
    sealed_attributes(&format!("MEGA{}", json!({ "n": name })), key)
}

pub(crate) fn sealed_key(key: &[u8]) -> String {
    let aes = aes(&MASTER);
    base64(&key.chunks(16).flat_map(|part| encrypt(&aes, mixed(part, &[]))).collect::<Vec<u8>>())
}

/// Answers in order and keeps what was asked.
#[derive(Default)]
pub(super) struct Mega {
    answers: Mutex<VecDeque<Result<(u16, Option<u64>, Vec<u8>), String>>>,
    asked: Mutex<Vec<(String, Value)>>,
}

#[async_trait]
impl Http for Mega {
    async fn post(&self, url: &str, body: Value, _: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
        self.asked.lock().unwrap().push((url.into(), body));
        // A real one takes a while: whoever asks at the same time gets a turn.
        tokio::task::yield_now().await;
        self.answers.lock().unwrap().pop_front().expect("a request too many")
    }
}

pub(super) fn mega(status: u16, time_left: Option<u64>, body: &str) -> Mega {
    let mega = Mega::default();
    mega.answers.lock().unwrap().push_back(Ok((status, time_left, body.into())));
    mega
}

pub(super) fn says(body: Value) -> Mega {
    mega(200, None, &json!([body]).to_string())
}

/// The same with one more answer after it.
pub(super) fn then(mega: Mega, body: String) -> Mega {
    mega.answers.lock().unwrap().push_back(Ok((200, None, body.into())));
    mega
}

pub(super) fn asked(mega: &Mega) -> Vec<(String, Value)> {
    mega.asked.lock().unwrap().clone()
}

pub(super) fn a_file(folder: Option<&str>) -> FileLink {
    FileLink { id: "AAAAbbbb".into(), key: FileKey::from_bytes(&file_key([1; 8])).unwrap(), folder: folder.map(str::to_string) }
}

pub(super) fn a_folder(node: Option<&str>) -> FolderLink {
    FolderLink { id: "FFFFffff".into(), key: FolderKey::from_bytes(&MASTER).unwrap(), node: node.map(str::to_string) }
}

#[test]
fn aes_gives_the_standard_answer() {
    // FIPS-197, appendix C.1.
    let key: [u8; 16] = std::array::from_fn(|i| i as u8);
    let plain: [u8; 16] = std::array::from_fn(|i| (i * 0x11) as u8);
    let coded = encrypt(&aes(&key), plain);
    assert_eq!(hex::encode(coded), "69c4e0d86a7b0430d8cdb78070b4c55a");
    assert_eq!(crypt::decrypt(&aes(&key), coded), plain);
}

#[test]
fn another_implementation_agrees() {
    let (mut coded, key) = sealed(&content(400 * KIB + 5));
    assert_eq!(hex::encode(Sha256::digest(&coded)), "158b987a111d998e79a208fd3897011584d0680616968779c3a7fe8cb8b2709b");
    assert_eq!(base64(&key), KNOWN_KEY);
    let key = FileKey::parse(KNOWN_KEY).unwrap();
    assert_eq!(key.encode(), KNOWN_KEY);
    let (cipher, counter, check) = key.parts();
    Cipher::new(&cipher, counter, check, None).apply(0, &mut coded);
    assert!(coded == content(400 * KIB + 5));
    assert_eq!(check, [0x62, 0xe0, 0xcc, 0x68, 0xb3, 0xf9, 0xfd, 0x2e]);
    assert_eq!(api::name("QTLLzzN47TAOQuc4ksTThJ_klpvnaHOQo7n9Tb2o8gQ", &key.cipher()), Ok("sample.txt".into()));
}

#[test]
fn file_links_in_every_form() {
    let key = FileKey::parse(KNOWN_KEY).unwrap();
    let expected = Some(MegaLink::File(FileLink { id: "AAAAbbbb".into(), key, folder: None }));
    for start in ["https://mega.nz/", "https://www.mega.nz/", "https://mega.co.nz/", "http://www.mega.co.nz/", "HTTPS://Mega.NZ/"] {
        for form in ["file/AAAAbbbb#", "#!AAAAbbbb!", "#%21AAAAbbbb%21", "embed/AAAAbbbb#", "File/AAAAbbbb#"] {
            for end in ["", "=", " ", "!"] {
                let link = format!("{start}{form}{KNOWN_KEY}{end}");
                assert_eq!(parse(&link), expected, "{link}");
            }
        }
    }
}

#[test]
fn folder_links_in_every_form() {
    let key = base64(&MASTER);
    for start in ["https://mega.nz/", "https://www.mega.co.nz/"] {
        for (form, node) in [
            (format!("folder/FFFFffff#{key}"), None),
            (format!("folder/FFFFffff#{key}/file/NNNNnnnn"), Some("NNNNnnnn")),
            (format!("folder/FFFFffff#{key}/folder/NNNNnnnn"), Some("NNNNnnnn")),
            (format!("#F!FFFFffff!{key}"), None),
            (format!("#F!FFFFffff!{key}!NNNNnnnn"), Some("NNNNnnnn")),
            (format!("#F%21FFFFffff%21{key}"), None),
            (format!("folder/FFFFffff/file/NNNNnnnn#{key}"), Some("NNNNnnnn")),
            (format!("folder/FFFFffff/folder/NNNNnnnn#{key}="), Some("NNNNnnnn")),
        ] {
            assert_eq!(parse(&format!("{start}{form}")), Some(MegaLink::Folder(a_folder(node))), "{form}");
        }
    }
}

#[test]
fn links_of_other_programs_are_found_in_text() {
    let file = format!("https://mega.nz/#!AAAAbbbb!{KNOWN_KEY}");
    let expected = parse(&file);
    // The hidden forms come from another implementation (OpenSSL).
    for form in [
        format!("mega:#!AAAAbbbb!{KNOWN_KEY}"),
        format!("mega://#!AAAAbbbb!{KNOWN_KEY}"),
        format!("mega:///file/AAAAbbbb#{KNOWN_KEY}"),
        format!("chrome://mega/content/secure.html#!AAAAbbbb!{KNOWN_KEY}"),
        "mega://enc?6pWhXsh76dr5nRDWkxtLlNi_T6QO5qggAf5bCbNl6r63akdDoi-6i3BrOPcfBRK0JSAUKv0iy9J4KzHfIjMRkg".into(),
        "mega://enc2?0TDG0krdaL_a_6mEIJ6sSMrYpBudCuOFyqmauIhUnczu_7yCDeHtLuw8Mk7OPw7PYBeGUjlNa7q7MT-jBa2vCA".into(),
    ] {
        assert_eq!(parse(&form), expected, "{form}");
        let found = crate::resolver::text::links_in_text(&format!("Get it: {form} today."));
        assert_eq!(found.iter().map(|l| parse(l)).collect::<Vec<_>>(), [expected.clone()], "{form}: {found:?}");
        assert!(found[0].starts_with("https://mega.nz/"));
    }
    for form in ["file/!AAAAbbbb!", "file/AAAAbbbb%23", "embed/!AAAAbbbb%21"] {
        assert_eq!(parse(&format!("https://mega.nz/{form}{KNOWN_KEY}")), expected, "{form}");
    }
    // A folder says so before the question mark; what was hidden with the other key gives nothing.
    let folder = parse("mega://fenc2?0TDG0krdaL_a_6mEIJ6sSMrYpBudCuOFyqmauIhUnczu_7yCDeHtLuw8Mk7OPw7PYBeGUjlNa7q7MT-jBa2vCA");
    assert_eq!(folder, Some(MegaLink::Refused(Refusal::KeyLength)));
    for text in ["mega://enc2?6pWhXsh76dr5nRDWkxtLlNi_T6QO5qggAf5bCbNl6r63akdDoi-6i3BrOPcfBRK0JSAUKv0iy9J4KzHfIjMRkg", "mega://enc?AAAA", "mega://encx?AAAA", "mega:", "mega:pixel", "https://a.example/"] {
        assert!(web_form(text).is_none(), "{text}");
    }
}

#[test]
fn a_typed_key_completes_a_link() {
    let whole = parse(&format!("https://mega.nz/file/AAAAbbbb#{KNOWN_KEY}"));
    for typed in [KNOWN_KEY.to_string(), format!(" #{KNOWN_KEY}= "), format!("!{KNOWN_KEY}"), format!("https://mega.nz/file/AAAAbbbb#{KNOWN_KEY}")] {
        for link in ["https://mega.nz/file/AAAAbbbb", "https://mega.nz/#!AAAAbbbb!short"] {
            assert_eq!(keyed(link, &typed), whole, "{link} {typed}");
        }
    }
    let inside = keyed("https://mega.nz/folder/FFFFffff/file/NNNNnnnn", &base64(&MASTER));
    assert_eq!(inside, Some(MegaLink::Folder(a_folder(Some("NNNNnnnn")))));
    assert_eq!(keyed("https://mega.nz/file/AAAAbbbb", "secret"), Some(MegaLink::Refused(Refusal::KeyLength)));
    let Some(MegaLink::File(link)) = whole else { panic!() };
    assert_eq!(link.address(), format!("https://mega.nz/file/AAAAbbbb#{KNOWN_KEY}"));
}

#[test]
fn an_address_is_shown_without_its_key_and_kept_with_it() {
    let (key, other) = (base64(&MASTER), base64(&[8; 16]));
    let wrong = &KNOWN_KEY[..20];
    for (link, without) in [
        (format!("https://mega.nz/file/AAAAbbbb#{KNOWN_KEY}"), "https://mega.nz/file/AAAAbbbb"),
        (format!("https://mega.nz/#!AAAAbbbb!{wrong}"), "https://mega.nz/file/AAAAbbbb"),
        (format!("mega:#!AAAAbbbb!{KNOWN_KEY}"), "https://mega.nz/file/AAAAbbbb"),
        (format!("https://mega.nz/folder/FFFFffff#{key}/file/NNNNnnnn"), "https://mega.nz/folder/FFFFffff/file/NNNNnnnn"),
        (format!("https://mega.nz/#F!FFFFffff!{key}!NNNNnnnn"), "https://mega.nz/folder/FFFFffff/folder/NNNNnnnn"),
        ("https://a.example/file/x#part".into(), "https://a.example/file/x#part"),
    ] {
        assert_eq!(shown(&link), without, "{link}");
        // The key put back behind it makes the same link.
        if let Some(MegaLink::Folder(link)) = parse(&link) {
            assert_eq!(parse(&format!("{without}#{key}")), Some(MegaLink::Folder(link)));
        }
        assert_eq!(needs_list(&link, None), without.contains("/folder/"), "{link}");
    }
    let bare = "https://mega.nz/folder/FFFFffff/file/NNNNnnnn";
    let whole = format!("https://mega.nz/folder/FFFFffff#{key}/file/NNNNnnnn");
    assert_eq!(kept(bare, Some(&key)).as_deref(), Some(whole.as_str()));
    assert_eq!(kept(&whole, Some(&other)).as_deref(), Some(whole.as_str()));
    assert_eq!((kept(bare, None), kept(bare, Some("short")), kept("https://a.example/", Some(&key))), (None, None, None));
}

#[test]
fn links_that_cannot_work_say_why() {
    let short = base64(&MASTER);
    for (link, why) in [
        ("file/AAAAbbbb".to_string(), Refusal::NoKey),
        ("file/AAAAbbbb#".into(), Refusal::NoKey),
        ("#!AAAAbbbb".into(), Refusal::NoKey),
        ("#!AAAAbbbb!".into(), Refusal::NoKey),
        ("folder/FFFFffff".into(), Refusal::NoKey),
        ("folder/FFFFffff/file/NNNNnnnn".into(), Refusal::NoKey),
        ("#F!FFFFffff".into(), Refusal::NoKey),
        (format!("file/AAAAbbbb#{short}"), Refusal::KeyLength),
        (format!("file/AAAAbbbb#{}", &KNOWN_KEY[..42]), Refusal::KeyLength),
        (format!("file/AAAAbbbb#{KNOWN_KEY}A"), Refusal::KeyLength),
        (format!("#!AAAAbbbb!{}", &KNOWN_KEY[..20]), Refusal::KeyLength),
        (format!("folder/FFFFffff#{KNOWN_KEY}"), Refusal::KeyLength),
        (format!("#F!FFFFffff!{}", &short[..21]), Refusal::KeyLength),
        (format!("file/AAAA#{KNOWN_KEY}"), Refusal::Id),
        (format!("folder/FFFFffff#{short}/file/NNN"), Refusal::Id),
    ] {
        assert_eq!(parse(&format!("https://mega.nz/{link}")), Some(MegaLink::Refused(why)), "{link}");
    }
}

#[test]
fn other_addresses_are_not_mega_links() {
    for text in ["", "mega.nz", "https://mega.nz/", "https://mega.nz/pro", "https://mega.nz/file/", "https://mega.nz/#!", "https://mega.nz/folder/#x", "ftp://mega.nz/file/AAAAbbbb"] {
        assert_eq!(parse(text), None, "{text}");
    }
    for host in ["mega.example", "notmega.nz", "mega.nz.example"] {
        assert_eq!(parse(&format!("https://{host}/file/AAAAbbbb#{KNOWN_KEY}")), None, "{host}");
    }
}

#[test]
fn names_open_only_with_their_key() {
    let name = "Größe \"a\" }.bin";
    let coded = sealed_name(name, &AES_KEY);
    assert_eq!(crypt::attributes(&coded, &aes(&AES_KEY)), Some(json!({ "n": name })));
    assert_eq!(crypt::attributes(&coded, &aes(&MASTER)), None);
    assert_eq!(crypt::attributes("", &aes(&AES_KEY)), None);
    assert_eq!(crypt::attributes("not base64!", &aes(&AES_KEY)), None);
}

#[tokio::test]
async fn a_file_is_asked_for_by_id_or_node() {
    let answer = || json!({ "s": 1234, "at": sealed_name("a:b.txt", &AES_KEY) });
    let web = says(answer());
    let (_, info) = api::file_info(&web, &[a_file(None)]).await.unwrap();
    assert_eq!((info.name.as_str(), info.size), ("a-b.txt", 1234));
    let asked = web.asked.lock().unwrap().remove(0);
    assert!(asked.0.starts_with("https://g.api.mega.co.nz/cs?id=") && !asked.0.contains("&n="));
    assert_eq!(asked.1, json!([{ "a": "g", "p": "AAAAbbbb" }]));

    let web = says(answer());
    api::file_info(&web, &[a_file(Some("FFFFffff"))]).await.unwrap();
    let asked = web.asked.lock().unwrap().remove(0);
    assert!(asked.0.ends_with("&n=FFFFffff"));
    assert_eq!(asked.1, json!([{ "a": "g", "n": "AAAAbbbb" }]));

    let other = json!({ "s": 1234, "at": sealed_name("a.txt", &MASTER) });
    assert_eq!(api::file_info(&says(other), &[a_file(None)]).await, Err(MegaError::WrongKey));
}

#[tokio::test]
async fn one_question_answers_for_every_key() {
    let (fits, other) = (a_file(None), FileLink { key: FileKey::from_bytes(&[5; 32]).unwrap(), ..a_file(None) });
    // The answers are one each: a second question would panic.
    for (links, number) in [([fits.clone(), other.clone()], 0), ([other.clone(), fits], 1)] {
        let web = says(json!({ "s": 1, "at": sealed_name("a.txt", &AES_KEY) }));
        assert_eq!(api::file_info(&web, &links).await.unwrap().0, number);
    }
    let web = says(json!({ "s": 1, "at": sealed_name("a.txt", &AES_KEY) }));
    assert_eq!(api::file_info(&web, &[other.clone(), other]).await, Err(MegaError::WrongKey));

    let wrong = FolderLink { key: FolderKey::from_bytes(&[8; 16]).unwrap(), ..a_folder(None) };
    for (links, number) in [([a_folder(None), wrong.clone()], 0), ([wrong, a_folder(None)], 1)] {
        let (n, listing) = folder::list(&says(a_tree()), &links, None).await.unwrap();
        assert_eq!((n, listing.files.len()), (number, 4));
    }
}

#[test]
fn only_an_answer_decides_between_two_whole_keys() {
    let (one, two) = (super::link::keyed("https://mega.nz/file/AAAAbbbb", &"A".repeat(43)), "B".repeat(42) + "A");
    let Some(MegaLink::File(link)) = one else { panic!("{one:?}") };
    let link = link.address();
    assert!(needs_list(&link, Some(&two)));
    let (own, two) = (link.as_str(), Some(two.as_str()));
    for (link, typed) in [(own, None), (own, Some("short")), (own, Some(own)), ("https://mega.nz/file/AAAAbbbb", two), ("https://a.example/f", two)] {
        assert!(!needs_list(link, typed), "{link} {typed:?}");
    }
}

#[tokio::test]
async fn the_address_comes_alone_or_in_a_list_of_one() {
    for g in [json!("https://files.example/x"), json!(["https://files.example/x"])] {
        let web = says(json!({ "s": 5, "g": g }));
        let address = api::address(&web, &a_file(None), None).await.unwrap();
        assert_eq!((address.url.as_str(), address.size, address.name.as_deref()), ("https://files.example/x", 5, None));
        assert!(!format!("{address:?}").contains("example"));
        assert_eq!(web.asked.lock().unwrap()[0].1, json!([{ "a": "g", "g": 1, "ssl": 2, "v": 1, "p": "AAAAbbbb" }]));
    }
    let named = |key| says(json!({ "s": 5, "g": "https://files.example/x", "at": sealed_name("a.txt", key) }));
    assert_eq!(api::address(&named(&AES_KEY), &a_file(None), None).await.unwrap().name.as_deref(), Some("a.txt"));
    assert_eq!(api::address(&named(&MASTER), &a_file(None), None).await, Err(MegaError::WrongKey));
    let parts = says(json!({ "s": 5, "g": ["https://a.example/", "https://b.example/"] }));
    let error = api::address(&parts, &a_file(None), None).await.unwrap_err();
    assert!(matches!(&error, MegaError::Other(text) if !text.contains("example")));
    let limited = says(json!({ "s": 5, "e": -17 }));
    assert_eq!(api::address(&limited, &a_file(None), None).await, Err(MegaError::Limit { seconds: 3600 }));
}

#[tokio::test]
async fn every_error_number_has_its_meaning() {
    for code in -30..0i64 {
        for body in [format!("{code}"), format!("[{code}]"), format!(" [ {code} ] ")] {
            let error = api::file_info(&mega(200, None, &body), &[a_file(None)]).await.unwrap_err();
            match code {
                -9 | -16 => assert_eq!(error, MegaError::Gone),
                -15 => assert_eq!(error, MegaError::SignedOut),
                -17 => assert_eq!(error, MegaError::Limit { seconds: 3600 }),
                -3 | -4 | -6 | -18 => assert_eq!(error, MegaError::Again { seconds: 300 }),
                _ => assert!(matches!(&error, MegaError::Other(text) if text.contains(&code.to_string())), "{code}"),
            }
        }
    }
    let error = api::address(&mega(200, Some(7200), "-17"), &a_file(None), None).await;
    assert_eq!(error, Err(MegaError::Limit { seconds: 7200 }));
}

#[tokio::test]
async fn http_errors_have_their_meaning() {
    for (time_left, seconds) in [(None, 1800), (Some(5), 1800), (Some(9000), 9000)] {
        let error = api::address(&mega(509, time_left, ""), &a_file(None), None).await;
        assert_eq!(error, Err(MegaError::Limit { seconds }));
    }
    assert_eq!(api::address(&mega(500, None, ""), &a_file(None), None).await, Err(MegaError::Again { seconds: 600 }));
    for (status, body) in [(404, "-9"), (200, ""), (200, "<html>"), (200, "[]"), (200, "[-9,-9]"), (200, "[{}]"), (200, "null")] {
        let error = api::address(&mega(status, None, body), &a_file(None), None).await;
        assert!(matches!(error, Err(MegaError::Other(_))), "{status} {body}");
    }
}

pub(crate) fn folder_node(id: &str, parent: &str, name: &str) -> Value {
    let key: [u8; 16] = std::array::from_fn(|i| i as u8 ^ id.as_bytes()[0]);
    json!({ "h": id, "p": parent, "t": 1, "a": sealed_name(name, &key), "k": format!("top00000:{}", sealed_key(&key)) })
}

pub(crate) fn file_node(id: &str, parent: &str, name: &str) -> Value {
    json!({ "h": id, "p": parent, "t": 0, "s": 10, "a": sealed_name(name, &AES_KEY), "k": format!("top00000:{}", sealed_key(&file_key([1; 8]))) })
}

fn a_tree() -> Value {
    let mut several = file_node("file0003", "deep0000", "three.txt");
    several["k"] = json!(format!("other000:AAAA/{}/other000:{}", several["k"].as_str().unwrap(), sealed_key(&[9; 32])));
    let mut broken = file_node("file0004", "deep0000", "four.txt");
    broken["k"] = json!("top00000:AAAA");
    json!({ "f": [
        folder_node("top00000", "gone0000", "Shared"),
        folder_node("sub00000", "top00000", ".."),
        folder_node("deep0000", "sub00000", "a/b\\c"),
        folder_node("side0000", "top00000", "Side"),
        file_node("file0001", "top00000", "one.txt"),
        file_node("file0002", "sub00000", "..\\two.txt"),
        several,
        broken,
        file_node("file0005", "side0000", "five.txt"),
        { "h": "bin00000", "p": "", "t": 4 },
    ] })
}

/// The list of a folder with one key and room for every file.
async fn listed(http: &dyn Http, link: &FolderLink) -> Result<Listing, MegaError> {
    folder::list(http, std::slice::from_ref(link), None).await.map(|(_, listing)| listing)
}

fn rows(listing: &Listing) -> Vec<(&str, String, &str)> {
    listing.files.iter().map(|f| (f.node.as_str(), f.path.join("|"), f.name.as_str())).collect()
}

#[tokio::test]
async fn a_folder_lists_its_files_with_safe_paths() {
    let web = says(a_tree());
    let listing = listed(&web, &a_folder(None)).await.unwrap();
    let asked = web.asked.lock().unwrap().remove(0);
    assert!(asked.0.ends_with("&n=FFFFffff"));
    assert_eq!(asked.1, json!([{ "a": "f", "c": 1, "r": 1, "ca": 1 }]));
    assert_eq!(listing.name.as_deref(), Some("Shared"));
    assert_eq!(listing.skipped, 1);
    let expected = [
        ("file0001", "", "one.txt"),
        ("file0002", "download", ".._two.txt"),
        ("file0003", "download|a_b_c", "three.txt"),
        ("file0005", "Side", "five.txt"),
    ];
    assert_eq!(rows(&listing), expected.map(|(node, path, name)| (node, path.to_string(), name)));
    assert_eq!(listing.files[0].key, FileKey::from_bytes(&file_key([1; 8])).unwrap());
}

#[tokio::test]
async fn a_link_into_a_folder_lists_only_that_part() {
    let listing = listed(&says(a_tree()), &a_folder(Some("sub00000"))).await.unwrap();
    assert_eq!(rows(&listing), [("file0002", String::new(), ".._two.txt"), ("file0003", "a_b_c".to_string(), "three.txt")]);
    assert_eq!(listing.skipped, 1);
    let listing = listed(&says(a_tree()), &a_folder(Some("side0000"))).await.unwrap();
    assert_eq!((listing.name.as_deref(), listing.skipped), (Some("Side"), 0));
    assert_eq!(rows(&listing), [("file0005", String::new(), "five.txt")]);
    let listing = listed(&says(a_tree()), &a_folder(Some("file0005"))).await.unwrap();
    assert_eq!(rows(&listing), [("file0005", String::new(), "five.txt")]);
    // Nothing of that name: everything, and why.
    let listing = listed(&says(a_tree()), &a_folder(Some("none0000"))).await.unwrap();
    assert!(listing.files.len() == 4 && listing.instead.is_some());
    let bare = says(json!({ "f": [folder_node("top00000", "gone0000", "Shared")] }));
    assert_eq!(listed(&bare, &a_folder(Some("none0000"))).await, Err(MegaError::Gone));
}

#[tokio::test]
async fn folders_that_cannot_be_listed() {
    let mut other = a_folder(None);
    other.key = FolderKey::from_bytes(&[8; 16]).unwrap();
    assert_eq!(listed(&says(a_tree()), &other).await, Err(MegaError::WrongKey));
    assert_eq!(listed(&mega(200, None, "-9"), &a_folder(None)).await, Err(MegaError::Gone));
    assert!(matches!(listed(&says(json!({})), &a_folder(None)).await, Err(MegaError::Other(_))));
    let empty = listed(&says(json!({ "f": [folder_node("top00000", "gone0000", "Shared")] })), &a_folder(None)).await.unwrap();
    assert_eq!((empty.files.len(), empty.skipped), (0, 0));
}

#[tokio::test]
async fn folders_inside_each_other_end() {
    let circle = json!({ "f": [folder_node("aaaa0000", "bbbb0000", "a"), folder_node("bbbb0000", "aaaa0000", "b"), file_node("file0001", "aaaa0000", "x")] });
    let listing = listed(&says(circle), &a_folder(None)).await.unwrap();
    assert_eq!(rows(&listing), [("file0001", String::new(), "x")]);
}

#[tokio::test]
async fn names_windows_takes_for_the_same_are_kept_apart() {
    let mut nodes = vec![
        folder_node("top00000", "gone0000", "Shared"),
        folder_node("sub00000", "top00000", "a?.txt"),
        folder_node("twin0000", "top00000", "A?.txt"),
        file_node("file0001", "top00000", "a?.txt"),
        file_node("file0002", "top00000", "a*.txt"),
        file_node("file0003", "top00000", "A?.TXT"),
        file_node("file0004", "sub00000", "same.bin"),
        file_node("file0005", "twin0000", "same.bin"),
        file_node("file0006", "sub00000", "SAME (2).bin"),
        file_node("file0007", "sub00000", "Same.bin"),
    ];
    let at = |listing: &Listing| {
        let mut all: Vec<(String, String)> = listing.files.iter().map(|f| (f.node.clone(), format!("{}/{}", f.path.join("/"), f.name).trim_start_matches('/').to_string())).collect();
        all.sort();
        all
    };
    let first = at(&listed(&says(json!({ "f": nodes })), &a_folder(None)).await.unwrap());
    let places: std::collections::HashSet<String> = first.iter().map(|(_, p)| p.to_lowercase()).collect();
    assert_eq!((first.len(), places.len()), (7, 7), "{first:?}");
    // A file's name is no folder's name either.
    for (_, place) in &first {
        assert!(!places.iter().any(|p| p.starts_with(&format!("{}/", place.to_lowercase()))), "{place}: {first:?}");
    }
    nodes.reverse();
    // The shared folder is told by its parent, wherever it stands.
    assert_eq!(at(&listed(&says(json!({ "f": nodes })), &a_folder(None)).await.unwrap()), first);
}

#[tokio::test]
async fn a_long_folder_is_listed_whole() {
    let mut nodes = vec![folder_node("top00000", "gone0000", "Shared")];
    nodes.extend((0..20_001).map(|n| file_node(&format!("f{n:07}"), "top00000", &format!("{n}.bin"))));
    let (_, listing) = folder::list(&says(json!({ "f": nodes })), &[a_folder(None)], None).await.unwrap();
    assert_eq!((listing.files.len(), listing.files[20_000].name.as_str(), listing.skipped), (20_001, "20000.bin", 0));
    // Deeper than Windows goes.
    let mut nodes = vec![folder_node("top00000", "gone0000", "Shared")];
    nodes.extend((0..300).map(|n| folder_node(&format!("sub{n:05}"), &if n == 0 { "top00000".into() } else { format!("sub{:05}", n - 1) }, "x")));
    nodes.extend([file_node("file0001", "sub00299", "deep.bin"), file_node("file0002", "sub00009", "x.bin")]);
    let listing = listed(&says(json!({ "f": nodes })), &a_folder(None)).await.unwrap();
    assert_eq!((listing.files.len(), listing.files[0].path.len(), listing.skipped), (1, 10, 1));
}

#[tokio::test]
async fn nothing_secret_is_shown() {
    let key = FileKey::parse(KNOWN_KEY).unwrap();
    assert_eq!(format!("{key:?}"), "FileKey(hidden)");
    let (cipher, counter, check) = key.parts();
    assert_eq!(format!("{:?}", Cipher::new(&cipher, counter, check, None)), "Cipher(hidden)");
    let link = parse(&format!("https://mega.nz/file/AAAAbbbb#{KNOWN_KEY}"));
    assert!(!format!("{link:?}").contains(&KNOWN_KEY[..8]));
    let link = parse(&format!("https://mega.nz/folder/FFFFffff#{}", base64(&MASTER)));
    assert!(!format!("{link:?}").contains(&base64(&MASTER)[..8]));

    // A failed request names its address; the error does not.
    struct Broken;
    #[async_trait]
    impl Http for Broken {
        async fn post(&self, url: &str, _: Value, _: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
            Err(format!("no route to ({url})"))
        }
    }
    let lost = api::file_info(&Broken, &[a_file(Some("FFFFffff"))]).await.unwrap_err();
    let nameless = json!({ "s": 1, "at": sealed_attributes("MEGA{\"x\":\"secret.txt\"}", &AES_KEY) });
    let nameless = api::file_info(&says(nameless), &[a_file(None)]).await.unwrap_err();
    let page = api::file_info(&mega(200, None, "https://files.example/secret.txt"), &[a_file(None)]).await.unwrap_err();
    for error in [lost, nameless, page] {
        assert!(matches!(error, MegaError::Other(_)));
        let shown = format!("{error} {error:?}");
        assert!(!shown.contains("://") && !shown.contains("secret") && !shown.contains("FFFFffff"), "{shown}");
    }
}
