//! URI utility functions for session serialization
//!
//! Provides URI escaping/unescaping and hex decoding used by the session
//! file format to safely encode URIs and bitfield data.

use crate::error::{Aria2Error, Result};

/// Escapes special characters in URIs for safe serialization.
pub fn escape_uri(s: &str) -> String {
    s.replace('\\', "\\\\")
        .replace('\t', "\\t")
        .replace('\n', "\\n")
}

/// Strips embedded `user[:password]@` credentials from a URI (Pathweft DL-22/46).
pub fn strip_uri_userinfo(uri: &str) -> String {
    let Some(scheme_end) = uri.find("://") else {
        return uri.to_string();
    };
    let authority_start = scheme_end + 3;
    let rest = &uri[authority_start..];
    let authority_end = rest.find(['/', '?', '#']).unwrap_or(rest.len());
    let authority = &rest[..authority_end];
    let Some(at_pos) = authority.rfind('@') else {
        return uri.to_string();
    };
    format!("{}{}", &uri[..authority_start], &rest[at_pos + 1..])
}

/// What a line of the log says of an address (Pathweft #871): its site. The path and the query of a tracker or a file host can hold the user's key.
pub fn uri_for_log(uri: impl AsRef<str>) -> String {
    let uri = uri.as_ref();
    if is_magnet(uri) {
        "magnet".to_string()
    } else if uri.contains("://") {
        aria2_protocol::http::redirect::url_origin_for_logging(uri)
    } else {
        "<invalid URL>".to_string()
    }
}

/// The same for a text with addresses in it, as those of errors. A blank ends an address.
pub fn text_for_log(text: impl std::fmt::Display) -> String {
    let text = text.to_string();
    let mut said = String::with_capacity(text.len());
    for word in text.split_inclusive(char::is_whitespace) {
        let bare = word.trim_end_matches(|c: char| c.is_whitespace() || "\"')]}>,;:.".contains(c));
        let scheme = bare.find("://").map(|at| {
            let before = bare[..at].trim_end_matches(|c: char| c.is_ascii_alphanumeric() || "+-.".contains(c));
            before.len()
        });
        let magnet = (0..bare.len()).find(|at| bare.is_char_boundary(*at) && is_magnet(&bare[*at..]));
        match scheme.into_iter().chain(magnet).min() {
            Some(start) => {
                said.push_str(&bare[..start]);
                said.push_str(&uri_for_log(&bare[start..]));
                said.push_str(&word[bare.len()..]);
            }
            None => said.push_str(word),
        }
    }
    said
}

fn is_magnet(uri: &str) -> bool {
    uri.get(..7).is_some_and(|start| start.eq_ignore_ascii_case("magnet:"))
}

/// Unescapes special characters previously escaped by [`escape_uri()`].
pub fn unescape_uri(s: &str) -> String {
    let mut result = String::with_capacity(s.len());
    let mut chars = s.chars().peekable();

    while let Some(c) = chars.next() {
        if c == '\\' {
            if let Some(&next) = chars.peek() {
                match next {
                    't' => {
                        result.push('\t');
                        chars.next();
                    }
                    'n' => {
                        result.push('\n');
                        chars.next();
                    }
                    '\\' => {
                        result.push('\\');
                        chars.next();
                    }
                    _ => {
                        result.push(c);
                    }
                }
            } else {
                result.push(c);
            }
        } else {
            result.push(c);
        }
    }

    result
}

/// Decodes a hexadecimal string to a byte vector.
pub fn decode_hex(hex: &str) -> Result<Vec<u8>> {
    if !hex.len().is_multiple_of(2) {
        return Err(Aria2Error::Io(format!(
            "Hex string has odd length: {}",
            hex.len()
        )));
    }

    let mut bytes = Vec::with_capacity(hex.len() / 2);

    for i in (0..hex.len()).step_by(2) {
        let byte_str = &hex[i..i + 2];
        let byte = u8::from_str_radix(byte_str, 16).map_err(|e| {
            Aria2Error::Io(format!("Invalid hex character at position {}: {}", i, e))
        })?;
        bytes.push(byte);
    }

    Ok(bytes)
}
