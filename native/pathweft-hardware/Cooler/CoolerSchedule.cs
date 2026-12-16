// THERM-32: THRM's schedules for fan curves (THRM internal/types/fan_features.go, internal/coreapp/fan_features.go,
// https://github.com/TIANLI0/THRM at 655646e): by weekday and time of day a rule makes its curve the active one.
using System.Globalization;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Cooler;

internal sealed class ScheduleRule
{
    public string Id { get; set; }
    public string Name { get; set; }
    public bool Enabled { get; set; } = true;
    /// 0..6, Sunday 0 (THRM's time.Weekday).
    public int[] Weekdays { get; set; } = [0, 1, 2, 3, 4, 5, 6];
    /// HH:mm, local time.
    public string Start { get; set; } = "00:00";
    public string End { get; set; } = "23:59";
    public string Profile { get; set; }
}

internal sealed class CoolerSchedule
{
    /// THRM maxTimeCurveScheduleRules; cooler_set refuses more instead of dropping them (audit issue 94).
    public const int MaxRules = 64;
    public bool Enabled { get; set; }
    public List<ScheduleRule> Rules { get; set; } = [];

    /// THRM NormalizeTimeCurveScheduleConfig: ids, names, clocks, weekdays and curves made valid; a curve that no longer
    /// exists becomes the active one (else the first). Every rule keeps a unique id (audit issue 93): a missing or repeated id
    /// becomes the first free schedule-<n>, so Remove takes out only the period it belongs to. No rule is dropped.
    public void Normalize(IReadOnlyList<CurveProfile> profiles, string active)
    {
        Rules = (Rules ?? []).Where(r => r != null).ToList();
        string fallback = !string.IsNullOrWhiteSpace(active) ? active.Trim() : profiles.FirstOrDefault()?.Id?.Trim() ?? "";
        var used = new HashSet<string>(StringComparer.Ordinal);
        int free = 1;
        for (int i = 0; i < Rules.Count; i++)
        {
            var rule = Rules[i];
            rule.Id = rule.Id?.Trim();
            if (string.IsNullOrEmpty(rule.Id) || !used.Add(rule.Id))
            {
                while (Rules.Any(r => r.Id == $"schedule-{free}") || used.Contains($"schedule-{free}")) free++;
                rule.Id = $"schedule-{free}";
                used.Add(rule.Id);
            }
            rule.Name = string.IsNullOrWhiteSpace(rule.Name) ? $"Period {i + 1}" : rule.Name.Trim()[..Math.Min(rule.Name.Trim().Length, 32)];
            rule.Start = Clock(rule.Start) is int s ? Format(s) : "00:00";
            rule.End = Clock(rule.End) is int e ? Format(e) : "23:59";
            var days = (rule.Weekdays ?? []).Where(d => d is >= 0 and <= 6).Distinct().Order().ToArray();
            rule.Weekdays = days.Length == 0 ? [0, 1, 2, 3, 4, 5, 6] : days;
            string id = rule.Profile?.Trim();
            rule.Profile = !string.IsNullOrEmpty(id) && profiles.Any(p => p.Id?.Trim() == id) ? id : fallback;
        }
    }

    /// THRM findMatchingTimeCurveScheduleRule: the first rule that is on, names a curve and covers this moment.
    public ScheduleRule Match(DateTime now)
    {
        int minutes = now.Hour * 60 + now.Minute;
        int weekday = (int)now.DayOfWeek, previous = (weekday + 6) % 7;
        foreach (var rule in Rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Profile)) continue;
            if (Clock(rule.Start) is not int start || Clock(rule.End) is not int end) continue;
            if (Matches(rule.Weekdays, weekday, previous, minutes, start, end)) return rule;
        }
        return null;
    }

    /// THRM scheduleRuleMatches: equal start and end is the whole day; a start after the end runs overnight, so the hours
    /// after midnight belong to the day before.
    internal static bool Matches(int[] days, int weekday, int previous, int minutes, int start, int end)
    {
        if (start == end) return days.Contains(weekday);
        if (start < end) return days.Contains(weekday) && minutes >= start && minutes < end;
        if (minutes >= start) return days.Contains(weekday);
        return days.Contains(previous) && minutes < end;
    }

    /// THRM parseScheduleClock (Go's "15:04": hours 0..23 with one or two digits, minutes two digits).
    internal static int? Clock(string value)
    {
        string text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        int colon = text.IndexOf(':');
        if (colon is < 1 or > 2 || text.Length != colon + 3) return null;
        if (!int.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int h) ||
            !int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int m) || h > 23 || m > 59) return null;
        return h * 60 + m;
    }

    private static string Format(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// THRM's timeCurveSchedule block from its config.json.
    public static CoolerSchedule FromThrm(JsonNode node)
    {
        var schedule = new CoolerSchedule();
        if (node is not JsonObject o) return schedule;
        schedule.Enabled = o["enabled"] is JsonValue e && e.TryGetValue(out bool on) && on;
        if (o["rules"] is JsonArray rules)
            foreach (var r in rules.OfType<JsonObject>())
                schedule.Rules.Add(new()
                {
                    Id = Text(r["id"]), Name = Text(r["name"]),
                    Enabled = r["enabled"] is JsonValue v && v.TryGetValue(out bool b) && b,
                    Weekdays = r["weekdays"] is JsonArray days ? days.Select(d => d is JsonValue dv && dv.TryGetValue(out int i) ? i : -1).ToArray() : [],
                    Start = Text(r["startTime"]), End = Text(r["endTime"]), Profile = Text(r["curveProfileId"]),
                });
        return schedule;

        static string Text(JsonNode n) => n is JsonValue v && v.TryGetValue(out string s) ? s : null;
    }
}
