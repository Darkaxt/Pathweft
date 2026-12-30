//! The number in a server's answer. The words beside it can hold the path of a file or an address.

/// Finds it where the errors of this project have it: `RETR failed: 550 <words>` or `READ failed (code=4): <words>`.
fn reply_code(text: &str) -> Option<&str> {
    let number = |part: &str| !part.is_empty() && part.bytes().all(|b| b.is_ascii_digit());
    let (before, after) = text.split_once(": ")?;
    let first = after.split_whitespace().next().unwrap_or_default();
    if first.len() == 3 && number(first) {
        return Some(first);
    }
    // The mapped error of an SFTP request has one more part in front.
    [before, after.split(": ").next()?]
        .into_iter()
        .filter_map(|part| part.split_once("(code=")?.1.strip_suffix(')'))
        .find(|code| code.len() <= 10 && number(code))
}

/// A kind of error, with that number when the text of the error has one.
pub fn with_reply_code(kind: &str, text: &str) -> String {
    match reply_code(text) {
        Some(code) => format!("{kind} ({code})"),
        None => kind.to_string(),
    }
}

#[cfg(test)]
mod tests {
    use super::with_reply_code;

    #[test]
    fn only_the_number_of_an_answer_is_kept() {
        for (text, kept) in [
            ("RETR failed: 553 /private/f.bin", "Failed (553)"),
            ("READ failed (code=4): /private/f.bin", "Failed (4)"),
            (
                "SFTP file op error: READ failed (code=4): /private",
                "Failed (4)",
            ),
            ("RETR failed: 5531 /private", "Failed"),
            ("OPEN failed (code=private): no", "Failed"),
            ("mkdir failed: /private/553", "Failed"),
            ("/private/f.bin", "Failed"),
        ] {
            assert_eq!(with_reply_code("Failed", text), kept, "{text}");
        }
    }
}
