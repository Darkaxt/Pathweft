//! Speed limit schedule evaluation (DL-27).

use crate::settings::ScheduleSettings;

/// Local wall-clock time: `weekday` is 1 (Monday) through 7 (Sunday).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct LocalTime {
    pub weekday: u8,
    pub hour: u8,
    pub minute: u8,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct ScheduleState {
    pub on: bool,
    pub until: Option<String>,
    pub max_download_kbps: Option<u64>,
    pub max_upload_kbps: Option<u64>,
}

fn parse_hhmm(s: &str) -> Option<u16> {
    let (h, m) = s.trim().split_once(':')?;
    let hour: u16 = h.trim().parse().ok()?;
    let minute: u16 = m.trim().parse().ok()?;
    if hour > 23 || minute > 59 {
        return None;
    }
    Some(hour * 60 + minute)
}

fn prev_weekday(day: u8) -> u8 {
    if day <= 1 { 7 } else { day - 1 }
}

/// Evaluate whether the schedule is active at `now`, returning the limits in force and until when.
pub fn evaluate(schedule: &ScheduleSettings, now: LocalTime) -> ScheduleState {
    if !schedule.enabled || schedule.days.is_empty() {
        return ScheduleState::default();
    }
    let (Some(from), Some(to)) = (parse_hhmm(&schedule.from), parse_hhmm(&schedule.to)) else {
        return ScheduleState::default();
    };
    let current = u16::from(now.hour) * 60 + u16::from(now.minute);
    let active = if from < to {
        schedule.days.contains(&now.weekday) && current >= from && current < to
    } else if from > to {
        // Overnight window: [from, 24:00) on a chosen day, or [00:00, to) on the following day.
        (schedule.days.contains(&now.weekday) && current >= from)
            || (schedule.days.contains(&prev_weekday(now.weekday)) && current < to)
    } else {
        // Equal from/to means all day on chosen days.
        schedule.days.contains(&now.weekday)
    };

    if active {
        ScheduleState {
            on: true,
            until: Some(schedule.to.trim().to_string()),
            max_download_kbps: Some(schedule.max_download_kbps),
            max_upload_kbps: Some(schedule.max_upload_kbps),
        }
    } else {
        ScheduleState::default()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sched(days: Vec<u8>, from: &str, to: &str) -> ScheduleSettings {
        ScheduleSettings {
            enabled: true,
            days,
            from: from.to_string(),
            to: to.to_string(),
            max_download_kbps: 1024,
            max_upload_kbps: 256,
        }
    }

    #[test]
    fn daytime_window_before_inside_after() {
        let s = sched(vec![1, 2, 3, 4, 5], "08:00", "18:00");
        assert!(!evaluate(&s, LocalTime { weekday: 1, hour: 7, minute: 59 }).on);
        let inside = evaluate(&s, LocalTime { weekday: 1, hour: 8, minute: 0 });
        assert!(inside.on);
        assert_eq!(inside.until.as_deref(), Some("18:00"));
        assert_eq!(inside.max_download_kbps, Some(1024));
        assert_eq!(inside.max_upload_kbps, Some(256));
        assert!(!evaluate(&s, LocalTime { weekday: 1, hour: 18, minute: 0 }).on);
    }

    #[test]
    fn day_not_chosen_is_inactive() {
        let s = sched(vec![1, 2, 3, 4, 5], "08:00", "18:00");
        assert!(!evaluate(&s, LocalTime { weekday: 6, hour: 12, minute: 0 }).on);
        assert!(!evaluate(&s, LocalTime { weekday: 7, hour: 12, minute: 0 }).on);
    }

    #[test]
    fn overnight_window_crosses_midnight_and_handles_clock_change() {
        let s = sched(vec![5], "22:00", "06:00"); // Friday night into Saturday morning
        assert!(!evaluate(&s, LocalTime { weekday: 5, hour: 21, minute: 59 }).on);
        assert!(evaluate(&s, LocalTime { weekday: 5, hour: 22, minute: 0 }).on);
        assert!(evaluate(&s, LocalTime { weekday: 6, hour: 3, minute: 30 }).on);
        assert!(!evaluate(&s, LocalTime { weekday: 6, hour: 6, minute: 0 }).on);
        // Sunday morning after Saturday (not chosen) is inactive.
        assert!(!evaluate(&s, LocalTime { weekday: 7, hour: 2, minute: 0 }).on);
        // Clock jumps back from 06:05 to 05:05: becomes active again.
        assert!(!evaluate(&s, LocalTime { weekday: 6, hour: 6, minute: 5 }).on);
        assert!(evaluate(&s, LocalTime { weekday: 6, hour: 5, minute: 5 }).on);
    }
}
