// AMB-43 (docs/AMBILIGHT-PARITY.md): a time of the day as somebody types it.
using System.Globalization;

namespace FileExplorer.Ambient;

internal static class AmbientTime
{
    internal static TimeSpan? Clock(string text)
        => DateTime.TryParseExact(text, ["H:mm", "HH:mm", "H.mm", "h:mm tt"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t) ? t.TimeOfDay
            : TimeOnly.TryParse(text, CultureInfo.CurrentCulture, out var only) ? only.ToTimeSpan() : null;

}
