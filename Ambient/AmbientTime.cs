// AMB-43 (docs/AMBILIGHT-PARITY.md): a time to keep awake until, as somebody types it: a time of today or tomorrow, or a date with one.
using System.Globalization;

namespace FileExplorer.Ambient;

internal static class AmbientTime
{
    internal const string Question = "Keep the PC awake until (a time, or a date and a time)";

    /// What the field begins with: the next full hour but one, with its date.
    internal static string Start(DateTime now) => now.Date.AddHours(now.Hour + 2).ToString("g", CultureInfo.CurrentCulture);

    internal static string Refused(string text) => $"\u201C{text}\u201D is not a time ahead. Write it as {DateTime.Today.AddHours(18.5):t}, or as {DateTime.Today.AddDays(1).AddHours(18.5):g}.";

    internal static TimeSpan? Clock(string text)
        => DateTime.TryParseExact(text, ["H:mm", "HH:mm", "H.mm", "h:mm tt"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t) ? t.TimeOfDay
            : TimeOnly.TryParse(text, CultureInfo.CurrentCulture, out var only) ? only.ToTimeSpan() : null;

    internal static DateTime Next(TimeSpan time, DateTime now) => now.Date + time > now ? now.Date + time : now.Date.AddDays(1) + time;

    /// Null: no time, or one that is over.
    internal static DateTime? Until(string text, DateTime now)
    {
        text = text?.Trim() ?? "";
        if (Clock(text) is { } time) return Next(time, now);
        bool date = DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var at)
            || DateTime.TryParseExact(text, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at);
        return date && at > now ? at : null;
    }
}
