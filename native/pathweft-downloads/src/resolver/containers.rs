//! Container files and Click'n'Load's encrypted lists (DL-13, DL-17). After JDownloader's org/jdownloader/container/D.java
//! (DLC), C.java (CCF), R.java (RSDF) and jd/plugins/decrypter/DummyCNL.java (https://jdownloader.org).

use super::text::{base64_any, decode_entities, links_in_text};
use super::web::{Body, Req, Web};
use aes::cipher::{BlockCipherDecrypt, BlockCipherEncrypt, KeyInit};
use aes::{Aes128, Aes192, Aes256};
use regex::Regex;
use std::sync::LazyLock;

/// JDownloader's key service: a DLC holds its key encrypted for it.
pub const DLC_SERVICE: &str = "https://service.jdownloader.org/dlcrypt/service.php";
const DLC_KEY: &str = "447e787351e60e2c6a96b3964be0c9bd";

#[derive(Debug, Default, PartialEq, Eq)]
pub struct Contents {
    /// Package name (when the container has one) and its links.
    pub packages: Vec<(Option<String>, Vec<String>)>,
}

impl Contents {
    fn single(links: Vec<String>) -> Result<Self, String> {
        if links.is_empty() { Err("The container holds no links".into()) } else { Ok(Self { packages: vec![(None, links)] }) }
    }
}

pub async fn open(web: &dyn Web, name: &str, bytes: &[u8]) -> Result<Contents, String> {
    let lower = name.to_ascii_lowercase();
    if lower.ends_with(".rsdf") {
        rsdf(bytes)
    } else if lower.ends_with(".ccf") {
        ccf(bytes)
    } else {
        dlc(web, bytes).await
    }
}

fn blocks<const N: usize>(data: &[u8]) -> Result<Vec<[u8; N]>, String> {
    if data.is_empty() || data.len() % N != 0 {
        return Err("The container is damaged".into());
    }
    Ok(data.chunks_exact(N).map(|c| c.try_into().expect("chunk size")).collect())
}

/// AES-CBC without padding, any key length JDownloader's containers use.
fn cbc(key: &[u8], iv: &[u8; 16], data: &[u8]) -> Result<Vec<u8>, String> {
    let mut last = *iv;
    let mut out = Vec::with_capacity(data.len());
    let one = decryptor(key)?;
    for block in blocks::<16>(data)? {
        let mut plain = one(block);
        for (p, l) in plain.iter_mut().zip(last) {
            *p ^= l;
        }
        out.extend_from_slice(&plain);
        last = block;
    }
    Ok(out)
}

fn ecb(key: &[u8], data: &[u8]) -> Result<Vec<u8>, String> {
    let one = decryptor(key)?;
    Ok(blocks::<16>(data)?.into_iter().flat_map(one).collect())
}

fn decryptor(key: &[u8]) -> Result<Box<dyn Fn([u8; 16]) -> [u8; 16]>, String> {
    let bad = |_| "The container's key has a wrong length".to_string();
    macro_rules! with {
        ($cipher:ty) => {{
            let c = <$cipher>::new_from_slice(key).map_err(bad)?;
            Box::new(move |b: [u8; 16]| {
                let mut b = b.into();
                c.decrypt_block(&mut b);
                b.into()
            })
        }};
    }
    Ok(if key.len() == 32 { with!(Aes256) } else { with!(Aes128) })
}

/// Base64 text with the padding a cipher leaves behind it (zeros, spaces or PKCS#5) dropped.
fn base64_text(bytes: &[u8]) -> Result<String, String> {
    let text: String = String::from_utf8_lossy(bytes).chars().filter(|c| c.is_ascii_alphanumeric() || matches!(c, '+' | '/' | '=')).collect();
    base64_any(&text).map(|b| String::from_utf8_lossy(&b).into_owned()).ok_or_else(|| "The container is damaged".into())
}

async fn dlc(web: &dyn Web, bytes: &[u8]) -> Result<Contents, String> {
    let text: String = String::from_utf8_lossy(bytes).chars().filter(|c| !c.is_whitespace()).collect();
    if text.len() < 100 || !text.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'+' | b'/' | b'=')) {
        return Err("This is not a DLC file".into());
    }
    let (data, key_part) = text.split_at(text.len() - 88);
    let fields = [("destType", "jdtc6"), ("b", "JD"), ("srcType", "dlc"), ("data", key_part), ("v", "54000")];
    let answer = web.send(Req::post(DLC_SERVICE, Body::Form(fields.iter().map(|(k, v)| (k.to_string(), v.to_string())).collect())).header("rev", "54000")).await.map_err(|e| format!("JDownloader's key service: {e}"))?;
    let page = answer.text();
    static RC: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<rc>(.*?)</rc>").expect("valid pattern"));
    let rc = RC.captures(&page).map(|c| c[1].trim().to_string()).filter(|r| !r.is_empty()).ok_or_else(|| format!("JDownloader's key service gave no key (HTTP {})", answer.status))?;
    if rc == "2YVhzRFdjR2dDQy9JL25aVXFjQ1RPZ" {
        return Err("JDownloader's key service allows no more DLC files for a few minutes".into());
    }
    let wrapped = base64_any(&rc).ok_or("JDownloader's key service gave an unusable key")?;
    let master = hex::decode(DLC_KEY).expect("valid key");
    let key: String = base64_text(&ecb(&master, &wrapped)?)?.chars().take(16).collect();
    if key.len() != 16 {
        return Err("JDownloader's key service gave an unusable key".into());
    }
    dlc_content(data, key.as_bytes())
}

/// The list itself, once the key is known: Base64 of AES of Base64 of XML; older files use ECB.
fn dlc_content(data: &str, key: &[u8]) -> Result<Contents, String> {
    let cipher = base64_any(data).ok_or("The container is damaged")?;
    let iv: [u8; 16] = key.try_into().map_err(|_| "The container's key has a wrong length")?;
    let mut xml = base64_text(&cbc(key, &iv, &cipher)?).unwrap_or_default();
    if !xml.contains("<content") {
        xml = base64_text(&ecb(key, &cipher)?)?;
    }
    if !xml.contains("<content") {
        return Err("The container could not be decoded".into());
    }
    static PACKAGE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?is)<package\b([^>]*)>(.*?)</package>"#).expect("valid pattern"));
    static NAME: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?is)\bname\s*=\s*"([^"]*)""#).expect("valid pattern"));
    static ADDRESS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?is)<url>(.*?)</url>").expect("valid pattern"));
    // Since the second version names and links are Base64; the first had them as text.
    let plain = |s: &str| {
        let s = decode_entities(s.trim());
        if s.contains("://") { return s; }
        base64_any(&s).and_then(|b| String::from_utf8(b).ok()).unwrap_or(s)
    };
    let packages: Vec<_> = PACKAGE
        .captures_iter(&xml)
        .map(|p| {
            let name = NAME.captures(&p[1]).map(|n| plain(&n[1])).filter(|n| !n.trim().is_empty() && !matches!(n.as_str(), "various" | "n.A."));
            let links = ADDRESS.captures_iter(&p[2]).flat_map(|u| links_in_text(&plain(&u[1]))).collect::<Vec<_>>();
            (name, links)
        })
        .filter(|(_, l)| !l.is_empty())
        .collect();
    if packages.is_empty() { Err("The container holds no links".into()) } else { Ok(Contents { packages }) }
}

const RSDF_KEY: [u8; 24] = [0x8C, 0x35, 0x19, 0x2D, 0x96, 0x4D, 0xC3, 0x18, 0x2C, 0x6F, 0x84, 0xF3, 0x25, 0x22, 0x39, 0xEB, 0x4A, 0x32, 0x0D, 0x25, 0, 0, 0, 0];
const RSDF_IV: [u8; 16] = [0xa3, 0xd5, 0xa3, 0x3c, 0xb9, 0x5a, 0xc1, 0xf5, 0xcb, 0xdb, 0x1a, 0xd2, 0x5c, 0xb0, 0xa7, 0xaa];

/// Hex of lines of Base64, each a link in AES-192 with 8-bit feedback that runs on from line to line.
fn rsdf(bytes: &[u8]) -> Result<Contents, String> {
    let digits: String = String::from_utf8_lossy(bytes).trim().chars().take_while(|c| c.is_ascii_hexdigit()).collect();
    let coded = hex::decode(&digits).map_err(|_| "This is not an RSDF file")?;
    // getEKey: each key byte minus its position.
    let key: Vec<u8> = RSDF_KEY.iter().enumerate().map(|(i, b)| b.wrapping_sub(i as u8)).collect();
    let aes = Aes192::new_from_slice(&key).expect("24 bytes");
    let mut iv = RSDF_IV;
    let mut all = String::new();
    for line in String::from_utf8_lossy(&coded).lines().map(str::trim).filter(|l| !l.is_empty()) {
        let input = base64_any(line).ok_or("The container is damaged")?;
        let mut plain = Vec::with_capacity(input.len());
        for b in input {
            let mut pad = iv.into();
            aes.encrypt_block(&mut pad);
            plain.push(b ^ pad[0]);
            iv.rotate_left(1);
            iv[15] = b;
        }
        all.push_str(&String::from_utf8_lossy(&plain).replace("CCF:", "\nCCF: ").replace("http:/", "\r\nhttp:/"));
        all.push('\n');
    }
    Contents::single(links_in_text(&all))
}

const CCF_OLD: [(&str, &str); 3] = [
    ("026900E977C6402442B661329CFE62D6ED21BDEB0CD6321318A8EDC7BC5A6C86", "8CE1173EBAD76E08584B94573926231E"),
    ("171BF8E34C3D0C0C2693FDD2B080423A5B98F4D028A0AF4D82A385D837A8F95F", "9FE95FFF7CA4FC0FCEF25E4F7444AE67"),
    ("5F679C00548737E120E6518A981BD0BA11AF5C719E97502983AD6AA38ED721C3", "E3D153AD609EF7358D66684180C7331A"),
];
const CCF_5: [(&str, &str); 2] = [
    ("64e9e143ce4634da5cd99b0cbfa3002a9a3765e10cb19cff906db6a68f95b398", "e0feabe3f4b13e6f05f4a5a35b7fbdc8"),
    ("ffc9122b34fae1043087dca5faaaab109414049a6ad2f9f161c7576be464e48a", "b506b639984c9285adfac5b42bae6f47"),
];

fn ccf(bytes: &[u8]) -> Result<Contents, String> {
    let layer = |(key, iv): (&str, &str), data: &[u8]| -> Result<Vec<u8>, String> {
        let iv: [u8; 16] = hex::decode(iv).expect("valid iv").try_into().expect("16 bytes");
        cbc(&hex::decode(key).expect("valid key"), &iv, data)
    };
    let known = |b: &[u8]| Some(String::from_utf8_lossy(b).into_owned()).filter(|t| t.contains("CryptLoad"));
    let text = if bytes.starts_with(b"CCF3.0") {
        ccf3(bytes).as_deref().and_then(known)
    } else {
        let old = CCF_OLD.iter().find_map(|k| layer(*k, bytes).ok().as_deref().and_then(known));
        old.or_else(|| {
            let a = layer(CCF_5[0], bytes).ok()?;
            let b = layer(CCF_5[1], &a).ok()?;
            layer(CCF_5[0], &b).ok().as_deref().and_then(known)
        })
    };
    let text = text.ok_or("This CCF file could not be decoded")?;
    static ADDRESS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?is)<url>(.*?)</url>").expect("valid pattern"));
    Contents::single(ADDRESS.captures_iter(&text).flat_map(|u| links_in_text(&u[1])).collect())
}

/// CryptLoad 3.0's own cipher. The key is 32 bits wide in every rotation (the Java works on its low 32 binary digits).
fn ccf3(bytes: &[u8]) -> Option<Vec<u8>> {
    let mut key = u32::from_le_bytes(bytes.get(6..10)?.try_into().ok()?);
    let padding = 64usize.checked_sub(*bytes.get(10)? as usize)?;
    let mut out = Vec::with_capacity(bytes.len());
    for chunk in bytes.get(11..)?.chunks(64) {
        let mut buf: [u8; 64] = chunk.try_into().ok()?;
        for i in 0..64 {
            let low = key & 0xFF;
            key = if key & 1 != 0 { key.rotate_right(low % 12) } else { key.rotate_left(low % 9) };
            buf[i] ^= key as u8;
            let mut turned = [0u8; 64];
            for r in 0..8 {
                for c in 0..8 {
                    turned[r * 8 + c] = buf[c * 8 + r];
                }
            }
            buf = turned;
        }
        for row in buf.chunks_exact_mut(8) {
            for m in 0..8 {
                row[m] ^= key as u8;
                let mut turned = [0u8; 8];
                for i in 0..8 {
                    for (j, t) in turned.iter_mut().enumerate() {
                        if row[i] & (1 << j) != 0 {
                            *t |= 1 << i;
                        }
                    }
                }
                row.copy_from_slice(&turned);
                key = if key & 1 != 0 { key.rotate_right(key & 12) } else { key.rotate_left(key & 9) };
            }
        }
        out.extend_from_slice(&buf);
    }
    out.truncate(out.len().checked_sub(padding)?);
    Some(out)
}

/// Click'n'Load 2: the links in AES-CBC with the key as its own IV. The page sends the key as a JavaScript function; only the
/// plain `return '<hex>'` form is read, the script is never run.
pub fn click_n_load(crypted: &str, script: &str, key: &str) -> Result<Vec<String>, String> {
    static RETURNED: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"return\s*\(?\s*["']([0-9a-fA-F]{32})["']"#).expect("valid pattern"));
    let hexed = RETURNED.captures(script).map(|c| c[1].to_string()).unwrap_or_else(|| key.trim().to_string());
    let key: [u8; 16] = hex::decode(&hexed).ok().and_then(|k| k.try_into().ok()).ok_or("The page hides its key in a script Pathweft does not run")?;
    // A form decoded once too often has spaces for its plus signs.
    let data = base64_any(&crypted.trim().split_whitespace().collect::<Vec<_>>().join("+")).ok_or("The page's links are damaged")?;
    let plain = cbc(&key, &key, &data)?;
    Ok(links_in_text(&String::from_utf8_lossy(&plain).replace('\0', "\n")))
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::resolver::tests::Pages;
    use base64::Engine;

    fn b64(b: impl AsRef<[u8]>) -> String {
        base64::engine::general_purpose::STANDARD.encode(b)
    }

    fn encrypt_cbc(key: &[u8; 16], iv: &[u8; 16], data: &[u8]) -> Vec<u8> {
        let aes = Aes128::new_from_slice(key).unwrap();
        let mut last = *iv;
        let mut out = Vec::new();
        for c in data.chunks(16) {
            let mut b = [0u8; 16];
            b[..c.len()].copy_from_slice(c);
            for (x, l) in b.iter_mut().zip(last) { *x ^= l; }
            let mut g = b.into();
            aes.encrypt_block(&mut g);
            last = g.into();
            out.extend_from_slice(&last);
        }
        out
    }

    /// A DLC as JDownloader writes it (D.java encrypt), and the answer its key service would give.
    pub fn make_dlc(xml: &str, key: &[u8; 16]) -> (String, String) {
        let body = b64(encrypt_cbc(key, key, b64(xml).as_bytes()));
        let master: [u8; 16] = hex::decode(DLC_KEY).unwrap().try_into().unwrap();
        let aes = Aes128::new_from_slice(&master).unwrap();
        let mut wrapped = Vec::new();
        for c in b64(key).as_bytes().chunks(16) {
            let mut b = [0u8; 16];
            b[..c.len()].copy_from_slice(c);
            let mut g = b.into();
            aes.encrypt_block(&mut g);
            wrapped.extend_from_slice(&g);
        }
        (body + &"K".repeat(88), format!("<rc>{}</rc>", b64(wrapped)))
    }

    #[tokio::test]
    async fn opens_a_dlc_with_its_packages() {
        let xml = format!(
            "<dlc><content><package name=\"{}\"><file><url>{}</url></file><file><url>{}</url></file></package><package name=\"{}\"><file><url>{}</url></file></package></content></dlc>",
            b64("My files"), b64("http://a.example/1.zip"), b64("http://a.example/2.zip"), b64("various"), b64("http://b.example/3.zip")
        );
        let (file, answer) = make_dlc(&xml, b"0123456789abcdef");
        let web = Pages::new([(DLC_SERVICE, 200, answer.as_str())]);
        let got = open(&web, "x.dlc", file.as_bytes()).await.unwrap();
        assert_eq!(got.packages, [(Some("My files".to_string()), vec!["http://a.example/1.zip".to_string(), "http://a.example/2.zip".to_string()]), (None, vec!["http://b.example/3.zip".to_string()])]);
        // Only the key part goes to the service, never the links.
        assert!(web.sent().iter().all(|(_, body)| !body.contains(&file[..40])));
        assert!(open(&web, "x.dlc", b"short").await.is_err());
    }

    #[test]
    fn opens_an_rsdf() {
        let key: Vec<u8> = RSDF_KEY.iter().enumerate().map(|(i, b)| b.wrapping_sub(i as u8)).collect();
        let aes = Aes192::new_from_slice(&key).unwrap();
        let mut iv = RSDF_IV;
        let mut lines = String::new();
        for link in ["http://a.example/1.rar", "http://a.example/2.rar"] {
            let mut out = Vec::new();
            for b in link.bytes() {
                let mut pad = iv.into();
                aes.encrypt_block(&mut pad);
                let c = b ^ pad[0];
                out.push(c);
                iv.rotate_left(1);
                iv[15] = c;
            }
            lines += &(b64(out) + "\r\n");
        }
        let got = rsdf(hex::encode_upper(lines).as_bytes()).unwrap();
        assert_eq!(got.packages[0].1, ["http://a.example/1.rar", "http://a.example/2.rar"]);
        assert!(rsdf(b"zz").is_err());
    }

    #[test]
    fn reads_click_n_load() {
        let key = *b"\x31\x32\x33\x34\x35\x36\x37\x38\x39\x30\x39\x38\x37\x36\x35\x34";
        let data = b64(encrypt_cbc(&key, &key, b"http://a.example/1.zip\r\nhttp://a.example/2.zip"));
        let script = format!("function f(){{ return '{}';}}", hex::encode(key));
        assert_eq!(click_n_load(&data, &script, "").unwrap(), ["http://a.example/1.zip", "http://a.example/2.zip"]);
        assert_eq!(click_n_load(&data.replace('+', " "), "", &hex::encode(key)).unwrap().len(), 2);
        assert!(click_n_load(&data, "function f(){return atob('x')}", "").is_err());
    }
}
