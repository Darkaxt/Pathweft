//! What a thread needs before it asks Windows for windows and pictures.
use std::{marker::PhantomData, ptr::null};
use windows_sys::Win32::{
    System::Com::{CoInitializeEx, CoUninitialize, COINIT_MULTITHREADED},
    UI::HiDpi::{SetThreadDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2},
};

/// Places of windows and displays are then true pixels on every display.
pub fn see_true_pixels() {
    // SAFETY: only this thread is concerned
    unsafe { SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
}

/// COM for this thread, as long as this lives.
pub struct Com(bool, PhantomData<*const ()>);

impl Com {
    pub fn new() -> Self {
        // SAFETY: given back on the same thread, which the marker sees to
        Self(unsafe { CoInitializeEx(null(), COINIT_MULTITHREADED as u32) } >= 0, PhantomData)
    }
}

impl Default for Com {
    fn default() -> Self {
        Self::new()
    }
}

impl Drop for Com {
    fn drop(&mut self) {
        if self.0 {
            // SAFETY: pairs with the successful call above
            unsafe { CoUninitialize() };
        }
    }
}
