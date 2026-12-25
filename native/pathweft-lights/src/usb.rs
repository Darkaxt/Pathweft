//! AMB-20: USB lights are found by what they are, and followed as they come and go.
//! `Bus` is what the rest sees, so nothing but `windows.rs` touches a real device.
use crate::devices::Hid;
use std::io;

mod windows;
pub use windows::{Watch, Windows};

/// Which HID collection takes a driver's messages.
#[derive(Clone, Copy, Debug)]
pub struct Want {
    pub vendor: u16,
    /// `None`: any product of the vendor.
    pub product: Option<u16>,
    pub interface: Option<u8>,
    pub usage_page: u16,
    pub usage: Option<u16>,
}

pub trait Bus: Send + Sync {
    /// The paths of the matching collections that are plugged in, always in the same order.
    fn find(&self, want: &Want) -> io::Result<Vec<String>>;
    fn open(&self, path: &str) -> io::Result<Box<dyn Hid>>;
}

/// The hexadecimal number of `digits` signs after `key`.
fn number(path: &str, key: &str, digits: usize) -> Option<u16> {
    let at = path.find(key)? + key.len();
    u16::from_str_radix(path.get(at..at + digits)?, 16).ok()
}

impl Want {
    /// Windows names a USB collection `\\?\hid#vid_1234&pid_5678&mi_01&col02#...`. Other vendors' devices are not even opened.
    fn matches_path(&self, path: &str) -> bool {
        let path = path.to_ascii_lowercase();
        number(&path, "vid_", 4) == Some(self.vendor)
            && self.product.is_none_or(|p| number(&path, "pid_", 4) == Some(p))
            && self.interface.is_none_or(|i| number(&path, "&mi_", 2) == Some(i.into()))
    }

    fn matches_usage(&self, page: u16, usage: u16) -> bool {
        page == self.usage_page && self.usage.is_none_or(|u| u == usage)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PATH: &str = r"\\?\HID#VID_1234&PID_ABCD&MI_01&Col02#7&1&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}";

    fn want() -> Want {
        Want { vendor: 0x1234, product: Some(0xABCD), interface: Some(1), usage_page: 0xFF00, usage: None }
    }

    #[test]
    fn a_path_says_vendor_product_and_interface() {
        assert!(want().matches_path(PATH));
        assert!(Want { product: None, interface: None, ..want() }.matches_path(PATH));
        assert!(!Want { vendor: 0x1235, ..want() }.matches_path(PATH));
        assert!(!Want { product: Some(1), ..want() }.matches_path(PATH));
        assert!(!Want { interface: Some(2), ..want() }.matches_path(PATH));
        // a device with a single interface has no number for it
        assert!(!want().matches_path(&PATH.replace("&MI_01", "")));
        assert!(!want().matches_path(r"\\?\HID#VID_12"));
    }

    #[test]
    fn the_usage_may_be_left_open() {
        assert!(want().matches_usage(0xFF00, 7));
        assert!(!want().matches_usage(0xFF01, 7));
        assert!(!Want { usage: Some(2), ..want() }.matches_usage(0xFF00, 7));
    }
}
