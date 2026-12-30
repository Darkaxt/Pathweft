use aria2_protocol::reply_code::with_reply_code;
use thiserror::Error;

#[derive(Error, Debug, Clone, PartialEq)]
pub enum Aria2Error {
    #[error("Network error: {0}")]
    Network(String),

    #[error("IO error: {0}")]
    Io(String),

    #[error("Parse error: {0}")]
    Parse(String),

    #[error("JSON parse error: {0}")]
    JsonParse(String),

    #[error("Metalink parse error: {0}")]
    MetalinkParse(String),

    #[error("Bencode parse error: {0}")]
    BencodeParse(String),

    #[error("BitTorrent parse error: {0}")]
    BittorrentParse(String),

    #[error("Magnet parse error: {0}")]
    MagnetParse(String),

    #[error("Checksum failed: {0}")]
    Checksum(String),

    #[error("HTTP protocol error: {0}")]
    HttpProtocol(String),

    #[error("FTP protocol error: {0}")]
    FtpProtocol(String),

    #[error("File open error: {0}")]
    FileOpen(String),

    #[error("File create error: {0}")]
    FileCreate(String),

    #[error("File I/O error: {0}")]
    FileIo(String),

    #[error("File already exists: {0}")]
    FileAlreadyExists(String),

    #[error("File renaming failed: {0}")]
    FileRenamingFailed(String),

    #[error("Directory create error: {0}")]
    DirCreate(String),

    #[error("Name resolve error: {0}")]
    NameResolve(String),

    #[error("Download failed: {0}")]
    DownloadFailed(String),

    #[error("Recoverable error: {0}")]
    Recoverable(#[from] RecoverableError),

    #[error("Invalid argument: {0}")]
    InvalidArgument(String),

    #[error("Fatal error: {0}")]
    Fatal(#[from] FatalError),
}

impl Aria2Error {
    /// What kind of error it is, for the log. Its text can hold a path, the name of a file, an
    /// address or the words of a server; of those only the number of the answer is kept.
    pub fn kind(&self) -> String {
        let kind = match self {
            Self::Recoverable(error) => return error.kind(),
            Self::Fatal(error) => return error.kind().into(),
            Self::HttpProtocol(text) => return with_reply_code("HTTP protocol error", text),
            Self::FtpProtocol(text) => return with_reply_code("FTP protocol error", text),
            Self::DownloadFailed(text) => return with_reply_code("Download failed", text),
            Self::Network(_) => "Network error",
            Self::Io(_) => "IO error",
            Self::Parse(_) => "Parse error",
            Self::JsonParse(_) => "JSON parse error",
            Self::MetalinkParse(_) => "Metalink parse error",
            Self::BencodeParse(_) => "Bencode parse error",
            Self::BittorrentParse(_) => "BitTorrent parse error",
            Self::MagnetParse(_) => "Magnet parse error",
            Self::Checksum(_) => "Checksum failed",
            Self::FileOpen(_) => "File open error",
            Self::FileCreate(_) => "File create error",
            Self::FileIo(_) => "File I/O error",
            Self::FileAlreadyExists(_) => "File already exists",
            Self::FileRenamingFailed(_) => "File renaming failed",
            Self::DirCreate(_) => "Directory create error",
            Self::NameResolve(_) => "Name resolve error",
            Self::InvalidArgument(_) => "Invalid argument",
        };
        kind.into()
    }
}

impl From<serde_json::Error> for Aria2Error {
    fn from(err: serde_json::Error) -> Self {
        Aria2Error::JsonParse(err.to_string())
    }
}

impl From<std::io::Error> for Aria2Error {
    fn from(err: std::io::Error) -> Self {
        Aria2Error::Io(err.to_string())
    }
}

impl From<std::string::FromUtf8Error> for Aria2Error {
    fn from(err: std::string::FromUtf8Error) -> Self {
        Aria2Error::Parse(err.to_string())
    }
}

impl From<base64::DecodeError> for Aria2Error {
    fn from(err: base64::DecodeError) -> Self {
        Aria2Error::Parse(err.to_string())
    }
}

#[derive(Error, Debug, Clone, PartialEq)]
pub enum RecoverableError {
    #[error("Connection timeout")]
    Timeout,

    #[error("Server returned error: {code}")]
    ServerError { code: u16 },

    #[error("Range not satisfiable: {range}")]
    RangeNotSatisfiable { range: String },

    #[error("Temporary network failure: {message}")]
    TemporaryNetworkFailure { message: String },

    #[error("Max retries reached: {attempts} attempts")]
    MaxTriesReached { attempts: u32 },

    #[error("Invalid piece index: {index} (max: {max_index})")]
    InvalidPieceIndex { index: u32, max_index: u32 },

    #[error("FTP server does not support resuming (CANNOT_RESUME)")]
    CannotResume,

    #[error("FTP protocol error: {message}")]
    FtpProtocolError { message: String },

    #[error("HTTP protocol error: {message}")]
    HttpProtocolError { message: String },

    #[error("Resource not found")]
    ResourceNotFound,

    #[error("Reached max-file-not-found limit")]
    MaxFileNotFound,

    #[error("HTTP authentication failed: {message}")]
    HttpAuthFailed { message: String },

    #[error("Too many redirects: count={count}")]
    HttpTooManyRedirects { count: u32 },

    #[error("Handshake rejected: {reason}")]
    HandshakeRejection { reason: String },
}

impl RecoverableError {
    fn kind(&self) -> String {
        match self {
            // These have numbers only.
            Self::Timeout
            | Self::ServerError { .. }
            | Self::MaxTriesReached { .. }
            | Self::InvalidPieceIndex { .. }
            | Self::CannotResume
            | Self::ResourceNotFound
            | Self::MaxFileNotFound
            | Self::HttpTooManyRedirects { .. } => self.to_string(),
            Self::RangeNotSatisfiable { .. } => "Range not satisfiable".into(),
            Self::TemporaryNetworkFailure { message } => {
                with_reply_code("Temporary network failure", message)
            }
            Self::FtpProtocolError { message } => with_reply_code("FTP protocol error", message),
            Self::HttpProtocolError { message } => with_reply_code("HTTP protocol error", message),
            Self::HttpAuthFailed { .. } => "HTTP authentication failed".into(),
            Self::HandshakeRejection { .. } => "Handshake rejected".into(),
        }
    }
}

#[derive(Error, Debug, Clone, PartialEq)]
pub enum FatalError {
    #[error("Configuration error: {0}")]
    Config(String),

    #[error("Insufficient disk space")]
    DiskSpaceExhausted,

    #[error("Permission denied: {path}")]
    PermissionDenied { path: String },

    #[error("File not found: {path}")]
    FileNotFound { path: String },

    #[error("Unsupported protocol: {protocol}")]
    UnsupportedProtocol { protocol: String },
}

impl FatalError {
    fn kind(&self) -> &'static str {
        match self {
            Self::Config(_) => "Configuration error",
            Self::DiskSpaceExhausted => "Insufficient disk space",
            Self::PermissionDenied { .. } => "Permission denied",
            Self::FileNotFound { .. } => "File not found",
            Self::UnsupportedProtocol { .. } => "Unsupported protocol",
        }
    }
}

pub type Result<T> = std::result::Result<T, Aria2Error>;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_kind_of_an_error_holds_nothing_of_its_text() {
        let text = || "RETR unexpected response: 553 /mArKeR/f.bin".to_string();
        for (error, kind) in [
            (Aria2Error::FileOpen(text()), "File open error"),
            (Aria2Error::FtpProtocol(text()), "FTP protocol error (553)"),
            (
                RecoverableError::FtpProtocolError { message: text() }.into(),
                "FTP protocol error (553)",
            ),
            (
                RecoverableError::ServerError { code: 503 }.into(),
                "Server returned error: 503",
            ),
            (
                FatalError::FileNotFound { path: text() }.into(),
                "File not found",
            ),
            (
                FatalError::PermissionDenied { path: text() }.into(),
                "Permission denied",
            ),
            (FatalError::Config(text()).into(), "Configuration error"),
        ] {
            assert_eq!(error.kind(), kind);
        }
    }
}
