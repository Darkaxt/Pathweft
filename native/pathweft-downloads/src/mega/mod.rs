//! After JDownloader's MegaConz plugin (https://svn.jdownloader.org/projects/jd).
//!
//! MEGA's public links, with an account (account.rs) or without: a link gives an id and a key, the API gives the encrypted name and a temporary
//! address of the encrypted file. The engine decrypts it while it downloads (util/pathweft_crypt.rs there), with the key links/keys.rs lends it.

pub mod account;
pub mod api;
pub mod crypt;
pub mod folder;
pub mod link;
pub mod nodes;
pub mod signed;
#[cfg(test)]
mod account_tests;
#[cfg(test)]
mod nodes_tests;
#[cfg(test)]
mod signed_tests;
#[cfg(test)]
pub(crate) mod tests;

use std::fmt;

/// Why MEGA gave nothing. No text in here holds a key, an address or a file name, so it may be shown and logged.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MegaError {
    /// Deleted, taken down, or never there.
    Gone,
    /// The key does not open what MEGA sent.
    WrongKey,
    /// The transfer limit; it ends by itself.
    Limit { seconds: u64 },
    /// MEGA is busy.
    Again { seconds: u64 },
    /// The session of the account has ended.
    SignedOut,
    Other(String),
}

/// How the words for a limit begin.
pub const LIMIT: &str = "The transfer limit is reached";

impl fmt::Display for MegaError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Gone => f.write_str("Mega no longer has this file or folder"),
            Self::WrongKey => f.write_str("The key in the link is wrong"),
            Self::Limit { seconds } => write!(f, "{LIMIT}; it ends in {} minutes", seconds.div_ceil(60)),
            Self::Again { seconds } => write!(f, "Busy; try again in {} minutes", seconds.div_ceil(60)),
            Self::SignedOut => f.write_str("Mega has ended the account's sign-in"),
            Self::Other(text) => f.write_str(text),
        }
    }
}

impl std::error::Error for MegaError {}
