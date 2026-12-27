//! AMB-12: which picture the lights follow. Everything is decided here from what `eyes` has seen, so a noted list of windows
//! gives the same answer as the real desktop.

/// Left, top, right, bottom in the pixels of the whole desktop.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Rect(pub i32, pub i32, pub i32, pub i32);

impl Rect {
    pub fn width(&self) -> i32 {
        self.2.saturating_sub(self.0)
    }
    pub fn height(&self) -> i32 {
        self.3.saturating_sub(self.1)
    }
    pub fn is_empty(&self) -> bool {
        self.width() <= 0 || self.height() <= 0
    }
    /// Windows places some windows a pixel or two inside.
    fn covers(&self, other: &Self) -> bool {
        self.0 <= other.0 + 2 && self.1 <= other.1 + 2 && self.2 >= other.2 - 2 && self.3 >= other.3 - 2
    }
    pub fn touches(&self, other: &Self) -> bool {
        self.0.max(other.0) < self.2.min(other.2) && self.1.max(other.1) < self.3.min(other.3)
    }
}

/// The Windows main display.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Monitor {
    pub handle: isize,
    pub bounds: Rect,
    pub name: String,
}

/// What can be seen without looking at any window.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Desk {
    /// `None`: no display.
    pub monitor: Option<Monitor>,
    /// The desktop that takes input. `None`: this program may not even open it.
    pub desktop: Option<String>,
    /// Windows runs the automatic screensaver.
    pub saver: bool,
}

impl Desk {
    pub fn is_secure(&self) -> bool {
        !self.desktop.as_deref().is_some_and(|d| d == "Default" || d == "Screen-saver")
    }
    pub fn has_saver(&self) -> bool {
        self.saver || self.desktop.as_deref() == Some("Screen-saver")
    }
}

/// A window that is shown and not minimised, front to back in a list.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Window {
    pub handle: isize,
    pub pid: u32,
    pub class: String,
    /// The program's file name in small letters, empty when it is not told.
    pub program: String,
    pub bounds: Rect,
    /// Without the invisible frame.
    pub frame: Rect,
    /// The display it is on, 0 for none.
    pub monitor: isize,
    pub maximised: bool,
    pub caption: bool,
    pub tool: bool,
    /// Kept by Windows without being shown.
    pub cloaked: bool,
}

/// A window of Explorer that holds the desktop's background.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Host {
    pub handle: isize,
    pub pid: u32,
    pub class: String,
    pub program: String,
    pub bounds: Rect,
    /// The windows inside that are shown: program and place.
    pub inside: Vec<(String, Rect)>,
    /// It also shows desktop icons, which would be in the picture.
    pub icons: bool,
}

const RENDERERS: [&str; 5] = ["wallpaper64.exe", "wallpaper32.exe", "webwallpaper32.exe", "webwallpaper64.exe", "edgewallpaper64.exe"];

fn is_shell(class: &str) -> bool {
    matches!(class, "Progman" | "WorkerW" | "Shell_TrayWnd" | "Shell_SecondaryTrayWnd")
}

impl Window {
    /// A maximised window can cover the whole display when the taskbar hides, but it keeps its title bar.
    pub fn is_fullscreen(&self, on: &Monitor) -> bool {
        !(self.maximised && self.caption) && self.frame.covers(&on.bounds)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    /// Started by hand, so it is watched like a program.
    Screensaver,
    App,
    Wallpaper,
}

impl Kind {
    pub fn name(self) -> &'static str {
        match self {
            Self::Screensaver => "screensaver",
            Self::App => "app",
            Self::Wallpaper => "wallpaper",
        }
    }
}

/// The screensaver or program that fills the main display.
pub fn front<'a>(windows: &'a [Window], on: &Monitor) -> Option<(Kind, &'a Window)> {
    let saver = windows.iter().find(|w| {
        w.bounds.covers(&on.bounds) && !is_shell(&w.class) && (w.class == "WindowsScreenSaverClass" || w.program.ends_with(".scr"))
    });
    if let Some(w) = saver {
        return Some((Kind::Screensaver, w));
    }
    let app = windows.iter().find(|w| {
        w.monitor == on.handle
            && !is_shell(&w.class)
            && !w.tool
            && !w.cloaked
            && !RENDERERS.contains(&w.program.as_str())
            && (w.maximised || w.is_fullscreen(on))
    });
    app.map(|w| (Kind::App, w))
}

/// The window Wallpaper Engine draws the main display's background in.
pub fn wallpaper<'a>(hosts: &'a [Host], on: &Monitor) -> Option<&'a Host> {
    hosts.iter().find(|h| !h.icons && h.inside.iter().any(|(program, at)| RENDERERS.contains(&program.as_str()) && at.touches(&on.bounds)))
}

#[cfg(test)]
#[path = "source_tests.rs"]
mod tests;
