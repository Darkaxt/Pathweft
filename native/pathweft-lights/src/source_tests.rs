use super::*;

const MAIN: Rect = Rect(0, 0, 3840, 1600);

fn main_display() -> Monitor {
    Monitor { handle: 1, bounds: MAIN, name: "main".into() }
}

/// An ordinary window on the main display.
fn window(handle: isize, program: &str) -> Window {
    let bounds = Rect(200, 100, 1800, 1200);
    Window { handle, class: "App".into(), program: program.into(), bounds, frame: bounds, monitor: 1, caption: true, ..Window::default() }
}

/// Maximised, with the frame Windows puts outside the display.
fn maximised(handle: isize, program: &str) -> Window {
    Window { bounds: Rect(-8, -8, 3848, 1568), frame: Rect(0, 0, 3840, 1560), maximised: true, ..window(handle, program) }
}

fn borderless(handle: isize, program: &str) -> Window {
    Window { bounds: MAIN, frame: MAIN, caption: false, ..window(handle, program) }
}

/// What lies behind and beside every window.
fn shell() -> Vec<Window> {
    let whole = Rect(-2560, 0, 3840, 1600);
    ["Shell_TrayWnd", "WorkerW", "Progman"]
        .iter()
        .enumerate()
        .map(|(i, class)| Window { handle: 900 + i as isize, class: (*class).into(), bounds: whole, frame: whole, ..window(0, "explorer.exe") })
        .collect()
}

fn chosen(mut front_to_back: Vec<Window>) -> Option<(Kind, isize)> {
    front_to_back.extend(shell());
    front(&front_to_back, &main_display()).map(|(kind, w)| (kind, w.handle))
}

#[test]
fn ordinary_windows_leave_the_wallpaper() {
    assert_eq!(chosen(vec![]), None);
    assert_eq!(chosen(vec![window(1, "editor.exe"), window(2, "mail.exe")]), None);
}

#[test]
fn the_front_most_filling_program_is_taken() {
    assert_eq!(chosen(vec![window(1, "editor.exe"), maximised(2, "browser.exe"), borderless(3, "game.exe")]), Some((Kind::App, 2)));
    assert_eq!(chosen(vec![borderless(3, "game.exe"), maximised(2, "browser.exe")]), Some((Kind::App, 3)));
}

#[test]
fn a_program_on_another_display_never_takes_over() {
    let aside = Window { monitor: 2, bounds: Rect(-2560, 0, 0, 1600), frame: Rect(-2560, 0, 0, 1600), ..borderless(1, "player.exe") };
    assert_eq!(chosen(vec![aside.clone()]), None);
    assert_eq!(chosen(vec![Window { maximised: true, ..aside }, maximised(2, "browser.exe")]), Some((Kind::App, 2)));
}

#[test]
fn helpers_hidden_windows_and_the_wallpaper_itself_are_not_programs() {
    let tool = Window { tool: true, ..borderless(1, "overlay.exe") };
    let cloaked = Window { cloaked: true, ..borderless(2, "store.exe") };
    let renderer = borderless(3, "wallpaper64.exe");
    assert_eq!(chosen(vec![tool, cloaked, renderer]), None);
}

#[test]
fn a_screensaver_started_by_hand_is_taken_first() {
    // it spans all displays and is a tool window
    let whole = Rect(-2560, 0, 3840, 1600);
    let saver = Window { tool: true, bounds: whole, frame: whole, monitor: 2, ..borderless(1, "wallpaper.scr") };
    assert_eq!(chosen(vec![borderless(2, "game.exe"), saver.clone()]), Some((Kind::Screensaver, 1)));
    let by_class = Window { class: "WindowsScreenSaverClass".into(), program: String::new(), ..saver.clone() };
    assert_eq!(chosen(vec![by_class]), Some((Kind::Screensaver, 1)));
    // its small window in the settings of Windows
    let preview = Window { bounds: Rect(500, 500, 700, 600), frame: Rect(500, 500, 700, 600), ..saver };
    assert_eq!(chosen(vec![preview]), None);
}

#[test]
fn a_maximised_window_is_no_fullscreen_program() {
    let on = main_display();
    // the taskbar hides, so it covers everything
    let covering = Window { frame: MAIN, ..maximised(1, "browser.exe") };
    assert!(!covering.is_fullscreen(&on) && !maximised(1, "browser.exe").is_fullscreen(&on));
    // a browser's video: still maximised, but without its title bar
    assert!(Window { caption: false, ..covering }.is_fullscreen(&on));
    assert!(borderless(1, "game.exe").is_fullscreen(&on));
    let nearly = Window { frame: Rect(2, 2, 3838, 1598), ..borderless(1, "game.exe") };
    assert!(nearly.is_fullscreen(&on));
    assert!(!Window { frame: Rect(3, 0, 3840, 1600), ..nearly }.is_fullscreen(&on));
}

#[test]
fn the_wallpaper_is_found_behind_the_desktop() {
    let on = main_display();
    let host = |handle, inside: Vec<(&str, Rect)>, icons| Host {
        handle,
        bounds: Rect(-2560, 0, 3840, 1600),
        inside: inside.into_iter().map(|(p, r)| (p.to_owned(), r)).collect(),
        icons,
        ..Host::default()
    };
    let aside = Rect(-2560, 0, 0, 1600);
    let hosts = [
        host(1, vec![("explorer.exe", MAIN)], false),
        host(2, vec![("wallpaper64.exe", aside)], false),
        host(3, vec![("wallpaper64.exe", aside), ("webwallpaper32.exe", MAIN)], false),
    ];
    assert_eq!(wallpaper(&hosts, &on).map(|h| h.handle), Some(3));
    assert_eq!(wallpaper(&hosts[..2], &on), None);
    // icons would be seen in the lights
    assert_eq!(wallpaper(&[host(4, vec![("wallpaper64.exe", MAIN)], true)], &on), None);
}

#[test]
fn a_desktop_that_cannot_be_read_is_secure() {
    let desk = |desktop: Option<&str>, saver| Desk { monitor: None, desktop: desktop.map(Into::into), saver };
    assert!(desk(None, false).is_secure() && desk(Some("Winlogon"), false).is_secure());
    assert!(!desk(Some("Default"), false).is_secure() && !desk(Some("Default"), false).has_saver());
    assert!(!desk(Some("Screen-saver"), false).is_secure() && desk(Some("Screen-saver"), false).has_saver());
    assert!(desk(Some("Default"), true).has_saver());
}
