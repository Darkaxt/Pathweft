use super::*;
use serde_json::json;

#[test]
fn the_defaults_are_those_of_the_present_program() {
    let s = Settings::default();
    assert!(s.enabled && s.follow_display && !s.black_bars && s.ema.is_none());
    assert_eq!((s.fps, s.smoothing_ms, s.scene_cut), (15, 140.0, 255.0));
    assert_eq!((s.level, s.fullscreen_level, s.standby, s.standby_brightness), (100.0, 50.0, Standby::Hold, 0.15));
    let shader = s.shader();
    assert_eq!(shader[..9], [0.0, 0.1, 0.03, 0.2, 0.0, 1.0, 1.0, 0.0, 0.0]);
    assert_eq!(shader[9..], [0.0; 7]);
}

#[test]
fn settings_are_read_whole_or_not_at_all() {
    let s = Settings::read(&json!({
        "strategy": "dominant", "smoothing_mode": "ema", "ema_alpha": 0.5, "fps": 60, "standby": "off", "black_bar_detect": true,
        "device_intensity": {"strip": 40}, "device_night_level": {"strip": 0}, "fullscreen_profiles": {"player.exe": {"strip": 30}},
        "something_newer": [1]
    }))
    .unwrap();
    assert_eq!((s.strategy, s.ema, s.fps, s.standby), (Strategy::Dominant, Some(0.5), 60, Standby::Off));
    assert_eq!((s.levels["strip"], s.night_levels["strip"], s.programs["player.exe"]["strip"]), (40.0, 0.0, 30.0));
    assert_eq!((s.shader()[0], s.shader()[8]), (4.0, 1.0));
    for bad in [
        json!([]),
        json!({"fps": 0}),
        json!({"fps": 61}),
        json!({"fps": 14.5}),
        json!({"smoothing_ms": -1}),
        json!({"blur": 11}),
        json!({"brightness": "1"}),
        json!({"enabled": 1}),
        json!({"strategy": "other"}),
        json!({"standby": 3}),
        json!({"adaptive_min": 30, "adaptive_max": 20}),
        json!({"device_intensity": {"strip": 101}}),
        json!({"device_intensity": {"": 10}}),
        json!({"device_night_level": [1]}),
        json!({"fullscreen_profiles": {"Player.exe": {}}}),
        json!({"fullscreen_profiles": {"c:\\player.exe": {}}}),
        json!({"fullscreen_profiles": {"player": {}}}),
        json!({"fullscreen_profiles": {"player.exe": {"strip": -1}}}),
        json!({"fullscreen_profiles": {"player.exe": 5}}),
    ] {
        assert!(Settings::read(&bad).is_err(), "{bad}");
    }
}

#[test]
fn a_program_is_known_by_its_file_name() {
    assert_eq!(program_key(r"C:\Program Files\Some\PLAYER.EXE"), "player.exe");
    assert_eq!(program_key("player.exe"), "player.exe");
    assert_eq!(program_key(""), "");
}

#[test]
fn the_map_keeps_every_light_and_its_groups() {
    let map = read_map(&json!([
        {"id": "strip", "name": "Strip", "led_names": ["a", "b", "c"], "enabled": true,
         "regions": [[0, 0, 0.5, 1], [0.5, 0, 1, 1], [0, 0.5, 1, 1]],
         "groups": [{"id": "l", "name": "Left", "first": 0, "count": 2, "enabled": false}, {"id": "r", "name": "Right", "first": 2, "count": 1}]},
        {"id": "lamp", "enabled": false, "regions": [[0, 0, 1, 1]], "groups": []}
    ]))
    .unwrap();
    assert_eq!(map[0].regions[1], Region(0.5, 0.0, 1.0, 1.0));
    assert_eq!([0, 1, 2].map(|led| map[0].is_on(led)), [false, false, true]);
    assert!(!map[1].is_on(0));
    assert_eq!(map[0].regions[1].centre(), (0.75, 0.5));
}

#[test]
fn a_broken_map_is_refused() {
    let light = |regions: serde_json::Value| json!([{"id": "a", "regions": regions}]);
    let region = json!([0, 0, 1, 1]);
    for bad in [
        json!({}),
        json!([{"regions": []}]),
        json!([{"id": "a"}]),
        light(json!([[0, 0, 1]])),
        light(json!([[0, 0, 1.1, 1]])),
        light(json!([[0.5, 0, 0.5, 1]])),
        light(json!([[0, 0, "1", 1]])),
        light(json!(vec![region; MOST_LIGHTS + 1])),
        json!([{"id": "a", "regions": []}, {"id": "a", "regions": []}]),
        json!([{"id": "a", "regions": [], "groups": [{"first": -1, "count": 1}]}]),
    ] {
        assert!(read_map(&bad).is_err(), "{bad}");
    }
}
