//! File hosts and shares whose links lead to files without an account, a CAPTCHA or a bot check (DL-13), each ported from
//! the JDownloader plugin named in its file (https://jdownloader.org; docs/DOWNLOADS-JDOWNLOADER.md lists them all).

use super::web::Web;
use crate::links::SignedIn;
use crate::mega::crypt::FileKey;
use async_trait::async_trait;
use std::sync::Arc;
use url::Url;

/// Why a host gave nothing.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Refusal {
    /// Deleted, expired or never there.
    Gone,
    /// The share has a password: none was given, or this one is wrong.
    Password,
    /// Try again after this many seconds (HOST-04).
    Retry(u32, String),
    /// A transfer limit that holds across Resume and restart until this many seconds pass, with the actual account user (`None` for anonymous) (MEGA-R1).
    Limit(u32, String, Option<String>),
    /// The address leads to no file as it is: a key is missing or wrong, or a folder has nothing in it. Asking later does not help.
    Unusable(String),
    /// The host asks for something Pathweft does not do (an account, a CAPTCHA, a check of the browser), or it failed; the text is
    /// shown as it is, so it is a short sentence without an address.
    Other(String),
}

impl From<String> for Refusal {
    fn from(s: String) -> Self {
        Self::Other(s)
    }
}
impl From<&str> for Refusal {
    fn from(s: &str) -> Self {
        Self::Other(s.to_string())
    }
}

impl std::fmt::Display for Refusal {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(match self {
            Self::Gone => "The file is no longer there",
            Self::Password => "The share needs its password",
            Self::Retry(_, s) | Self::Limit(_, s, _) => s,
            Self::Unusable(s) | Self::Other(s) => s,
        })
    }
}

/// One file of a share.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct HostFile {
    /// The address `direct` takes later, also after a restart: the file's own page or API address, never a link that expires.
    pub page: String,
    pub name: Option<String>,
    pub size: Option<u64>,
    pub size_precision: Option<crate::resolver::text::SizePrecision>,
    /// The folders inside the share, outermost first; empty for its top level.
    pub folder: Vec<String>,
    /// The host says this file is gone.
    pub gone: bool,
    /// What the file is encrypted with, when its page does not say it (HOST-17).
    pub key: Option<FileKey>,
}

/// What an address of the host holds.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Listing {
    /// The share's or folder's name; None for a single file.
    pub package: Option<String>,
    pub files: Vec<HostFile>,
    /// Subfolders to open next: address and name.
    pub folders: Vec<(String, String)>,
    /// Addresses on other hosts (e.g. mirror sites), resolved like pasted links.
    pub links: Vec<String>,
    /// These are other files than the link leads to: the user has to choose (MEGA-R6).
    pub unchosen: bool,
    /// What is to be said about the list.
    pub notes: Vec<String>,
    /// Files the host has whose names or keys could not be read.
    pub unread: usize,
}

impl Listing {
    pub fn file(page: impl Into<String>, name: Option<String>, size: Option<u64>) -> Self {
        Self { files: vec![HostFile { page: page.into(), name, size, ..Default::default() }], ..Default::default() }
    }

    pub fn labeled_file(page: impl Into<String>, name: Option<String>, label: Option<(u64, Option<crate::resolver::text::SizePrecision>)>) -> Self {
        let mut out = Self::file(page, name, label.map(|s| s.0));
        out.files[0].size_precision = label.and_then(|s| s.1);
        out
    }
}

/// The link the engine downloads, asked for right before it starts.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Direct {
    pub url: String,
    /// Extra request headers; the host's cookies and user agent are added by the caller.
    pub headers: Vec<(String, String)>,
    /// The host's limit of connections per file; None for as many as the user allows.
    pub connections: Option<u8>,
    pub name: Option<String>,
    /// For comparing with the size the file had when it was added.
    pub size: Option<u64>,
    /// Whether the address was fetched with the user's account (MEGA-R1).
    pub with_account: bool,
}

/// A CAPTCHA prompt requested by a host script during `direct` (HOST-05).
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct CaptchaSpec {
    pub kind: String,
    pub site_key: Option<String>,
    pub page: Option<String>,
    pub action: Option<String>,
    pub invisible: bool,
    pub image: Option<String>,
    /// `text`: what the page shows and the user types.
    pub text: Option<String>,
}

/// Interactive hooks for `direct`: countdown waits and user-answered CAPTCHAs (HOST-04, HOST-05).
#[async_trait]
pub trait DirectHooks: Send + Sync {
    async fn wait(&self, host_name: &str, seconds: u32, why: Option<&str>) -> Result<(), Refusal>;
    async fn captcha(&self, host_id: &str, host_name: &str, spec: CaptchaSpec, web: &dyn Web) -> Result<String, Refusal>;
}

#[async_trait]
pub trait Host: Send + Sync {
    /// Short and stable, as stored with a download: "mediafire".
    fn id(&self) -> &'static str;
    /// As shown: "MediaFire".
    fn name(&self) -> &'static str;
    /// As shown for this address: the site's own name when the host stands for many (HOST-08).
    fn name_at(&self, _url: &Url) -> &'static str {
        self.name()
    }
    /// Whether this address is a file or folder of the host (not its home page or help).
    fn takes(&self, url: &Url) -> bool;
    /// Whether there is no file to download before the list has answered: a folder's address, or one with two keys to choose from.
    fn needs_list(&self, _url: &Url, _password: Option<&str>) -> bool {
        false
    }
    /// Why nothing can come from this address, when that shows without asking the site.
    fn refused(&self, _url: &Url, _password: Option<&str>) -> Option<Refusal> {
        None
    }
    /// For a host whose addresses hold their key: the address to keep, with the typed key when its own is missing or damaged. What is typed is
    /// then kept with nothing else.
    fn keyed_page(&self, _url: &Url, _password: Option<&str>) -> Option<String> {
        None
    }
    /// Names and sizes, without asking for direct links.
    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal>;
    /// The direct link of one HostFile.page.
    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal>;
    /// `direct` may make the user wait or answer a CAPTCHA.
    fn may_ask(&self) -> bool {
        false
    }
    /// The direct link of one HostFile.page with wait/CAPTCHA hooks.
    async fn direct_with(
        &self,
        web: &dyn Web,
        page: &Url,
        password: Option<&str>,
        hooks: Option<Arc<dyn DirectHooks>>,
    ) -> Result<Direct, Refusal> {
        let _ = hooks;
        self.direct(web, page, password).await
    }
    /// The same with the HostFile.key that is kept beside the page, and the user's account where the site has one of its own kind.
    async fn direct_keyed(
        &self,
        web: &dyn Web,
        page: &Url,
        key: Option<&FileKey>,
        account: Option<&SignedIn<'_>>,
        password: Option<&str>,
        hooks: Option<Arc<dyn DirectHooks>>,
    ) -> Result<Direct, Refusal> {
        let _ = (key, account);
        self.direct_with(web, page, password, hooks).await
    }
}

/// `host` is `domain` or a subdomain of it.
pub fn on(url: &Url, domains: &[&str]) -> bool {
    let host = url.host_str().unwrap_or("").to_ascii_lowercase();
    domains.iter().any(|d| host == *d || host.strip_suffix(d).is_some_and(|h| h.ends_with('.')))
}

/// The non-empty parts of the path.
pub fn parts(url: &Url) -> Vec<&str> {
    url.path_segments().map(|s| s.filter(|p| !p.is_empty()).collect()).unwrap_or_default()
}

pub fn query(url: &Url, name: &str) -> Option<String> {
    url.query_pairs().find(|(k, _)| k == name).map(|(_, v)| v.into_owned()).filter(|v| !v.is_empty())
}

pub mod archiveorg;
pub mod boxcom;
pub mod buzzheavier;
pub mod dropbox;
pub mod filebin;
pub mod filemail;
pub mod filesfm;
pub mod fromsmash;
pub mod fuckingfast;
pub mod gigafile;
pub mod github;
pub mod gofile;
pub mod googledrive;
pub mod icedrive;
pub mod mailru;
pub mod mediafire;
pub mod mega;
pub mod onedrive;
pub mod pcloud;
pub mod pixeldrain;
pub mod qiwi;
pub mod ranoz;
pub mod rootz;
pub mod sendcm;
pub mod sendgb;
pub mod sourceforge;
pub mod swisstransfer;
pub mod transfernow;
pub mod wetransfer;
pub mod workupload;
pub mod yandexdisk;

/// Every host, asked in this order.
pub fn all() -> Vec<Box<dyn Host>> {
    vec![
        Box::new(pixeldrain::Pixeldrain),
        Box::new(gofile::Gofile),
        Box::new(mediafire::Mediafire),
        Box::new(mega::Mega),
        Box::new(googledrive::GoogleDrive),
        Box::new(dropbox::Dropbox),
        Box::new(onedrive::OneDrive),
        Box::new(github::GitHub),
        Box::new(archiveorg::ArchiveOrg),
        Box::new(sourceforge::SourceForge),
        Box::new(buzzheavier::Buzzheavier),
        Box::new(fuckingfast::FuckingFast),
        Box::new(wetransfer::WeTransfer),
        Box::new(swisstransfer::SwissTransfer),
        Box::new(yandexdisk::YandexDisk),
        Box::new(pcloud::PCloud),
        Box::new(boxcom::BoxCom),
        Box::new(mailru::MailRu),
        Box::new(icedrive::Icedrive),
        Box::new(filesfm::FilesFm),
        Box::new(filebin::Filebin),
        Box::new(qiwi::Qiwi),
        Box::new(workupload::Workupload),
        Box::new(gigafile::Gigafile),
        Box::new(sendgb::SendGb),
        Box::new(fromsmash::FromSmash),
        Box::new(filemail::Filemail),
        Box::new(transfernow::TransferNow),
        Box::new(ranoz::Ranoz),
        Box::new(rootz::Rootz),
        Box::new(sendcm::SendCm),
    ]
}
