//! App identity (NET-03): path, verified Authenticode publisher (embedded or
//! catalog signature), version resource and SHA-256, and the stable app key.
//!
//! Key rules, in order:
//! - svchost: `service:<hosted services>` (split by service, not by host process);
//! - signed with a verified publisher and a product name:
//!   `signed:<publisher>|<product>|<file name>`, so updates of a signed app,
//!   wherever installed, keep one id;
//! - otherwise `path:<lower-case path>`.

use crate::collector::Source;
use crate::ffi::*;
use crate::store::AppRecord;
use crate::lru::Lru;
use std::ffi::c_void;
use std::time::SystemTime;

#[derive(Clone, Debug, Default, PartialEq)]
pub struct ImageInfo {
    pub publisher: Option<String>,
    pub product: Option<String>,
    pub company: Option<String>,
    pub description: Option<String>,
    pub version: Option<String>,
    pub sha256: Option<String>,
}

fn file_name(path: &str) -> &str {
    path.rsplit(['\\', '/']).next().unwrap_or(path)
}

/// Builds the app record for a source; `info` is None for buckets.
pub fn record(src: &Source, info: Option<&ImageInfo>) -> AppRecord {
    let bucket = |key: &str, kind: &str, name: &str| AppRecord { key: key.into(), kind: kind.into(), name: name.into(), ..Default::default() };
    match src {
        Source::System => bucket("bucket:system", "system", "System (SMB, kernel)"),
        Source::Unknown | Source::Pending(_) => bucket("bucket:unknown", "unknown", "Unknown process"),
        Source::TunnelOverhead => bucket("bucket:tunnel-overhead", "tunnel", "Tailscale tunnel overhead"),
        Source::Guests => bucket("bucket:vethernet-guests", "guests", "vEthernet guests (WSL, Hyper-V)"),
        Source::ImageName(n) => AppRecord { key: format!("name:{}", n.to_lowercase()), kind: "unknown".into(), name: format!("{n} (path unknown)"), ..Default::default() },
        Source::Image { path, service } => {
            let info = info.cloned().unwrap_or_default();
            let fname = file_name(path);
            let signed = info.publisher.is_some();
            let (key, kind, name) = match (service, &info.publisher, &info.product) {
                (Some(svc), _, _) => (format!("service:{}", svc.to_lowercase()), "service", format!("Service: {svc}")),
                (None, Some(publisher), Some(product)) if !product.trim().is_empty() => (
                    format!("signed:{}|{}|{}", publisher.to_lowercase(), product.trim().to_lowercase(), fname.to_lowercase()),
                    "app",
                    info.description.clone().filter(|d| !d.trim().is_empty()).unwrap_or_else(|| fname.to_string()),
                ),
                _ => (format!("path:{}", path.to_lowercase()), "app", info.description.clone().filter(|d| !d.trim().is_empty()).unwrap_or_else(|| fname.to_string())),
            };
            AppRecord {
                key,
                kind: kind.into(),
                name,
                path: Some(path.to_string()),
                publisher: info.publisher,
                product: info.product,
                version: info.version,
                sha256: info.sha256,
                service: service.as_deref().map(str::to_string),
                signed,
            }
        }
    }
}

/// NET-75: images cached, least recently used dropped first over the cap.
pub const IMAGES_CACHED: usize = 1_000;

/// Image facts cached by (path, size, modified time).
pub struct Cache {
    map: Lru<String, (u64, Option<SystemTime>, ImageInfo)>,
}

impl Default for Cache {
    fn default() -> Cache {
        Cache { map: Lru::new(IMAGES_CACHED) }
    }
}

impl Cache {
    pub fn len(&self) -> usize {
        self.map.len()
    }

    pub fn set_now(&mut self, now: u64) {
        self.map.set_now(now);
    }

    pub fn evict_idle(&mut self, max_idle: u64) -> usize {
        self.map.evict_idle(max_idle)
    }

    pub fn get(&mut self, path: &str) -> ImageInfo {
        let meta = std::fs::metadata(path).ok();
        let (len, mtime) = (meta.as_ref().map(|m| m.len()).unwrap_or(0), meta.as_ref().and_then(|m| m.modified().ok()));
        let key = path.to_lowercase();
        if let Some((l, m, info)) = self.map.get(&key) {
            if *l == len && *m == mtime {
                return info.clone();
            }
        }
        let info = inspect(path);
        self.map.insert(key, (len, mtime, info.clone()));
        info
    }
}

pub fn inspect(path: &str) -> ImageInfo {
    let mut info = version_info(path);
    info.publisher = publisher(path);
    info.sha256 = sha256_file(path);
    info
}

/// ProductName, CompanyName, FileDescription and FileVersion.
pub fn version_info(path: &str) -> ImageInfo {
    let mut info = ImageInfo::default();
    let wpath = wide(path);
    unsafe {
        let mut zero = 0u32;
        let size = GetFileVersionInfoSizeW(wpath.as_ptr(), &mut zero);
        if size == 0 {
            return info;
        }
        let mut data = vec![0u8; size as usize];
        if GetFileVersionInfoW(wpath.as_ptr(), 0, size, data.as_mut_ptr()) == 0 {
            return info;
        }
        let mut langs: Vec<String> = Vec::new();
        let mut p: *mut c_void = std::ptr::null_mut();
        let mut len = 0u32;
        if VerQueryValueW(data.as_ptr(), wide(r"\VarFileInfo\Translation").as_ptr(), &mut p, &mut len) != 0 && !p.is_null() {
            let pairs = std::slice::from_raw_parts(p as *const u16, (len / 2) as usize);
            for c in pairs.chunks_exact(2) {
                langs.push(format!("{:04x}{:04x}", c[0], c[1]));
            }
        }
        langs.extend(["040904b0".to_string(), "040904e4".to_string(), "000004b0".to_string()]);
        let query = |lang: &str, field: &str| -> Option<String> {
            let mut p: *mut c_void = std::ptr::null_mut();
            let mut len = 0u32;
            let sub = wide(&format!(r"\StringFileInfo\{lang}\{field}"));
            if VerQueryValueW(data.as_ptr(), sub.as_ptr(), &mut p, &mut len) == 0 || p.is_null() || len == 0 {
                return None;
            }
            let s = from_wide(std::slice::from_raw_parts(p as *const u16, len as usize)).trim().to_string();
            (!s.is_empty()).then_some(s)
        };
        let first = |field: &str| langs.iter().find_map(|l| query(l, field));
        info.product = first("ProductName");
        info.company = first("CompanyName");
        info.description = first("FileDescription");
        info.version = first("FileVersion");
    }
    info
}

unsafe fn signer_name(state: HANDLE) -> Option<String> {
    let prov = WTHelperProvDataFromStateData(state);
    if prov.is_null() {
        return None;
    }
    let sgnr = WTHelperGetProvSignerFromChain(prov, 0, 0, 0) as *const u8;
    if sgnr.is_null() {
        return None;
    }
    // CRYPT_PROVIDER_SGNR: csCertChain at 12, pasCertChain at 16 (x64).
    let count = *(sgnr.add(12) as *const u32);
    let chain = *(sgnr.add(16) as *const *const u8);
    if count == 0 || chain.is_null() {
        return None;
    }
    // CRYPT_PROVIDER_CERT: pCert at 8.
    let cert = *(chain.add(8) as *const *const c_void);
    if cert.is_null() {
        return None;
    }
    let mut buf = vec![0u16; 512];
    let n = CertGetNameStringW(cert, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, std::ptr::null(), buf.as_mut_ptr(), buf.len() as u32);
    (n > 1).then(|| from_wide(&buf))
}

/// Runs WinVerifyTrust; on success returns the leaf signer's display name.
unsafe fn verify(data: &mut WINTRUST_DATA) -> Option<String> {
    let action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
    data.dwStateAction = WTD_STATEACTION_VERIFY;
    let rc = WinVerifyTrust(INVALID_HANDLE_VALUE, &action, data);
    let name = if rc == 0 { signer_name(data.hWVTStateData) } else { None };
    data.dwStateAction = WTD_STATEACTION_CLOSE;
    WinVerifyTrust(INVALID_HANDLE_VALUE, &action, data);
    name
}

fn new_trust_data(choice: u32, union: *mut c_void) -> WINTRUST_DATA {
    WINTRUST_DATA {
        cbStruct: std::mem::size_of::<WINTRUST_DATA>() as u32,
        pPolicyCallbackData: std::ptr::null_mut(),
        pSIPClientData: std::ptr::null_mut(),
        dwUIChoice: WTD_UI_NONE,
        fdwRevocationChecks: WTD_REVOKE_NONE,
        dwUnionChoice: choice,
        pUnion: union,
        dwStateAction: 0,
        hWVTStateData: std::ptr::null_mut(),
        pwszURLReference: std::ptr::null_mut(),
        dwProvFlags: WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE,
        dwUIContext: 0,
        pSignatureSettings: std::ptr::null_mut(),
    }
}

/// Verified publisher: the embedded signature, else a system catalog.
/// Offline only (no revocation or URL retrieval).
pub fn publisher(path: &str) -> Option<String> {
    let wpath = wide(path);
    unsafe {
        let mut file = WINTRUST_FILE_INFO { cbStruct: std::mem::size_of::<WINTRUST_FILE_INFO>() as u32, pcwszFilePath: wpath.as_ptr(), hFile: std::ptr::null_mut(), pgKnownSubject: std::ptr::null() };
        let mut data = new_trust_data(WTD_CHOICE_FILE, &mut file as *mut _ as *mut c_void);
        if let Some(n) = verify(&mut data) {
            return Some(n);
        }
        catalog_publisher(path, &wpath)
    }
}

unsafe fn catalog_publisher(path: &str, wpath: &[u16]) -> Option<String> {
    let file = Handle::valid(CreateFileW(wpath.as_ptr(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, std::ptr::null(), OPEN_EXISTING, 0, std::ptr::null_mut()))?;
    for alg in [Some("SHA256"), None] {
        let mut admin: HANDLE = std::ptr::null_mut();
        let walg = alg.map(wide);
        if CryptCATAdminAcquireContext2(&mut admin, std::ptr::null(), walg.as_ref().map_or(std::ptr::null(), |w| w.as_ptr()), std::ptr::null(), 0) == 0 {
            continue;
        }
        let mut hash = vec![0u8; 64];
        let mut size = hash.len() as u32;
        let mut found = None;
        if CryptCATAdminCalcHashFromFileHandle2(admin, file.raw(), &mut size, hash.as_mut_ptr(), 0) != 0 {
            hash.truncate(size as usize);
            let mut prev: HANDLE = std::ptr::null_mut();
            let cat = CryptCATAdminEnumCatalogFromHash(admin, hash.as_ptr(), size, 0, &mut prev);
            if !cat.is_null() {
                let mut ci = CATALOG_INFO { cbStruct: std::mem::size_of::<CATALOG_INFO>() as u32, wszCatalogFile: [0; 260] };
                if CryptCATCatalogInfoFromContext(cat, &mut ci, 0) != 0 {
                    let tag = wide(&hash.iter().map(|b| format!("{b:02X}")).collect::<String>());
                    let mut info = WINTRUST_CATALOG_INFO {
                        cbStruct: std::mem::size_of::<WINTRUST_CATALOG_INFO>() as u32,
                        dwCatalogVersion: 0,
                        pcwszCatalogFilePath: ci.wszCatalogFile.as_ptr(),
                        pcwszMemberTag: tag.as_ptr(),
                        pcwszMemberFilePath: wpath.as_ptr(),
                        hMemberFile: file.raw(),
                        pbCalculatedFileHash: hash.as_ptr(),
                        cbCalculatedFileHash: size,
                        pcCatalogContext: std::ptr::null_mut(),
                        hCatAdmin: admin,
                    };
                    let mut data = new_trust_data(WTD_CHOICE_CATALOG, &mut info as *mut _ as *mut c_void);
                    found = verify(&mut data);
                }
                CryptCATAdminReleaseCatalogContext(admin, cat, 0);
            }
        }
        CryptCATAdminReleaseContext(admin, 0);
        if found.is_some() {
            return found;
        }
    }
    let _ = path;
    None
}

/// SHA-256 of a file (CNG), lower-case hex.
pub fn sha256_file(path: &str) -> Option<String> {
    use std::io::Read;
    let mut f = std::fs::File::open(path).ok()?;
    unsafe {
        let mut alg: HANDLE = std::ptr::null_mut();
        if BCryptOpenAlgorithmProvider(&mut alg, wide("SHA256").as_ptr(), std::ptr::null(), 0) != 0 {
            return None;
        }
        let mut hash: HANDLE = std::ptr::null_mut();
        let mut out = None;
        if BCryptCreateHash(alg, &mut hash, std::ptr::null_mut(), 0, std::ptr::null(), 0, 0) == 0 {
            let mut buf = vec![0u8; 1 << 20];
            let mut ok = true;
            loop {
                match f.read(&mut buf) {
                    Ok(0) => break,
                    Ok(n) => {
                        if BCryptHashData(hash, buf.as_ptr(), n as u32, 0) != 0 {
                            ok = false;
                            break;
                        }
                    }
                    Err(_) => {
                        ok = false;
                        break;
                    }
                }
            }
            let mut digest = [0u8; 32];
            if ok && BCryptFinishHash(hash, digest.as_mut_ptr(), 32, 0) == 0 {
                out = Some(digest.iter().map(|b| format!("{b:02x}")).collect());
            }
            BCryptDestroyHash(hash);
        }
        BCryptCloseAlgorithmProvider(alg, 0);
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keys() {
        let img = Source::Image { path: r"C:\Program Files\VideoLAN\VLC\vlc.exe".into(), service: None };
        let signed = ImageInfo { publisher: Some("VideoLAN".into()), product: Some("VLC media player".into()), description: Some("VLC media player".into()), ..Default::default() };
        let r = record(&img, Some(&signed));
        assert_eq!(r.key, "signed:videolan|vlc media player|vlc.exe");
        assert!(r.signed);
        let moved = Source::Image { path: r"D:\Tools\VLC-3.0.22\vlc.exe".into(), service: None };
        assert_eq!(record(&moved, Some(&signed)).key, r.key);
        let unsigned = record(&img, Some(&ImageInfo { product: Some("VLC media player".into()), ..Default::default() }));
        assert_eq!(unsigned.key, r"path:c:\program files\videolan\vlc\vlc.exe");
        assert!(!unsigned.signed);
        let svc = Source::Image { path: r"C:\Windows\System32\svchost.exe".into(), service: Some("Dnscache".into()) };
        assert_eq!(record(&svc, Some(&ImageInfo::default())).key, "service:dnscache");
        assert_eq!(record(&Source::System, None).kind, "system");
        assert_eq!(record(&Source::TunnelOverhead, None).kind, "tunnel");
        assert_eq!(record(&Source::Guests, None).kind, "guests");
        assert_eq!(record(&Source::ImageName("curl.exe".into()), None).key, "name:curl.exe");
    }

    #[test]
    fn inspects_a_system_binary() {
        let windir = std::env::var("WINDIR").unwrap_or_else(|_| r"C:\Windows".into());
        let path = format!(r"{windir}\System32\curl.exe");
        let info = inspect(&path);
        assert_eq!(info.sha256.as_deref().map(str::len), Some(64));
        assert!(info.version.is_some(), "{info:?}");
        assert!(info.publisher.as_deref().is_some_and(|p| p.contains("Microsoft")), "{info:?}");
    }
}
