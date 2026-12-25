//! Takes secrets out of text that may leave the PC.

use regex::Regex;
use std::sync::LazyLock;

static SECRETS: LazyLock<[(Regex, &str); 4]> = LazyLock::new(|| {
    [
        (
            r#"(?i)(authorization\s*[:=]\s*bearer\s+|bearer\s+)[^\s,;"]+"#,
            "${1}[REDACTED]",
        ),
        (
            r#"(?i)("[^"]*(?:token|password|secret|api[_-]?key|authorization)[^"]*"\s*:\s*")[^"]*(")"#,
            "${1}[REDACTED]${2}",
        ),
        (
            r"(?i)(https?://)[^/@\s:]+(?::[^/@\s]*)?@",
            "${1}[REDACTED]@",
        ),
        (
            r#"(?i)([?&][^=&#]*(?:token|password|secret|api[_-]?key|authorization)[^=&#]*=)[^&#\s"]+"#,
            "${1}[REDACTED]",
        ),
    ]
    .map(|(pattern, replacement)| (Regex::new(pattern).expect("a valid pattern"), replacement))
});

#[must_use]
pub fn redact(text: &str) -> String {
    SECRETS
        .iter()
        .fold(text.to_owned(), |text, (pattern, replacement)| {
            pattern.replace_all(&text, *replacement).into_owned()
        })
}

#[cfg(test)]
mod tests {
    use super::redact;

    #[test]
    fn secrets_go_and_the_rest_stays() {
        for (text, redacted) in [
            (
                "Authorization: Bearer abc123, then",
                "Authorization: Bearer [REDACTED], then",
            ),
            (
                r#"{"CustomToken":"abc","client_secret" : "abc","name":"TV"}"#,
                r#"{"CustomToken":"[REDACTED]","client_secret" : "[REDACTED]","name":"TV"}"#,
            ),
            (
                "at https://user:abc@example.invalid/path",
                "at https://[REDACTED]@example.invalid/path",
            ),
            (
                "https://example.invalid/?access_token=abc&page=2#top",
                "https://example.invalid/?access_token=[REDACTED]&page=2#top",
            ),
            (
                "?authorization=abc&API-Key=abc",
                "?authorization=[REDACTED]&API-Key=[REDACTED]",
            ),
        ] {
            assert_eq!(redact(text), redacted);
        }
    }
}
