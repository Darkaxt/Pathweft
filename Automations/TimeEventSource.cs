using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's TimeAutoListener.cs, SunriseSunset.cs, TimeAutomationPipelineTrigger.cs,
// TimeRangeAutomationPipelineTrigger.cs and PeriodicAutomationPipelineTrigger.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class TimeEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds = ["time.at", "time.range", "time.sunrise", "time.sunset", "time.every"];
    public string[] Kinds => SupportedKinds;

    readonly object sync = new();
    IReadOnlyList<AutomationPart> wanted = [];
    Action<AutomationSignal> raise;
    Timer timer;
    bool timeChangedHooked;
    bool disposed;

    DateOnly cachedSunDate;
    (TimeOnly? Sunrise, TimeOnly? Sunset) cachedSun;

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        lock (sync)
        {
            this.wanted = wanted.ToArray();
            this.raise = raise;
            if (!timeChangedHooked)
            {
                SystemEvents.TimeChanged += OnSystemTimeChanged;
                SystemEvents.PowerModeChanged += OnPowerModeChanged; // a timer does not run on while the PC sleeps
                timeChangedHooked = true;
            }
            ScheduleNextLocked(DateTimeOffset.Now);
        }
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        if (!DateTimeOffset.TryParse(signal["at"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            return false;
        return Occurs(wanted, at, TimeZoneInfo.Local, GetCachedSun(DateOnly.FromDateTime(at.LocalDateTime)));
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null || wanted.Kind != "time.range") return null;
        var local = DateTime.Now;
        bool inside = InRange(ParseTime(wanted["start"], new(22, 0)), ParseTime(wanted["end"], new(7, 0)), ParseDays(wanted), local);
        return wanted["edge"] == "left" ? !inside : inside;
    }

    internal static bool HasLocation() => QueryWindowsLocation() != null;

    internal static (double Lat, double Lon)? QueryWindowsLocation()
    {
        int geoId = GetUserGeoID(GeoClassNation);
        if (geoId == -1) return null;
        string latText = ReadGeoInfo(geoId, GeoLatitude);
        string lonText = ReadGeoInfo(geoId, GeoLongitude);
        if (double.TryParse(latText, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(lonText, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
            return (lat, lon);
        return null;
    }

    static string ReadGeoInfo(int geoId, int geoType)
    {
        int len = GetGeoInfo(geoId, geoType, null, 0, 0);
        if (len <= 1) return null;
        var sb = new StringBuilder(len);
        return GetGeoInfo(geoId, geoType, sb, len, 0) > 0 ? sb.ToString() : null;
    }

    internal static TimeOnly ParseTime(string text, TimeOnly fallback)
        => TimeOnly.TryParseExact(text, ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : fallback;

    internal static DayOfWeek[] ParseDays(AutomationPart part)
    {
        var raw = part.List("days");
        if (raw.Length == 0) return [];
        var list = new List<DayOfWeek>();
        foreach (string s in raw)
        {
            if (int.TryParse(s, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 6) list.Add((DayOfWeek)n);
            else if (Enum.TryParse<DayOfWeek>(s, true, out var d)) list.Add(d);
        }
        return [.. list];
    }

    internal static bool InRange(TimeOnly start, TimeOnly end, DayOfWeek[] days, DateTime localNow)
    {
        var t = TimeOnly.FromDateTime(localNow);
        var day = localNow.DayOfWeek;
        bool allDays = days == null || days.Length == 0;
        if (start <= end)
            return t >= start && t < end && (allDays || days.Contains(day));

        // Range crosses midnight: start..23:59:59 belongs to today, 00:00..end belongs to yesterday's start day.
        if (t >= start) return allDays || days.Contains(day);
        if (t < end)
        {
            var yesterday = (DayOfWeek)(((int)day + 6) % 7);
            return allDays || days.Contains(yesterday);
        }
        return false;
    }

    /// Whether the event falls on exactly this moment, by the same rule that schedules it (also in the hour the clock skips or repeats).
    internal static bool Occurs(AutomationPart part, DateTimeOffset at, TimeZoneInfo tz, (TimeOnly? Sunrise, TimeOnly? Sunset) sun) => NextOccurrence(part, at.AddSeconds(-1), tz, sun) == at;

    internal static DateTimeOffset? NextOccurrence(AutomationPart part, DateTimeOffset after, TimeZoneInfo tz, (TimeOnly? Sunrise, TimeOnly? Sunset) sun)
    {
        var localAfter = TimeZoneInfo.ConvertTime(after, tz).DateTime;
        if (part.Kind == "time.every")
        {
            int mins = Math.Clamp(part.Number("minutes", 30), 1, 1440);
            int nowMin = localAfter.Hour * 60 + localAfter.Minute;
            int nextMin = Math.Min(((nowMin / mins) + 1) * mins, 1440);
            var date = localAfter.Date.AddMinutes(nextMin);
            var next = ToDateTimeOffsetSafe(date, tz);
            // In the hour that comes twice in autumn the first one can be over already.
            return next > after || !tz.IsAmbiguousTime(date) ? next : new DateTimeOffset(date, tz.GetAmbiguousTimeOffsets(date).Min());
        }

        TimeOnly? target = part.Kind switch
        {
            "time.at" => ParseTime(part["time"], new(9, 0)),
            "time.sunrise" => sun.Sunrise,
            "time.sunset" => sun.Sunset,
            "time.range" => part["edge"] == "left" ? ParseTime(part["end"], new(7, 0)) : ParseTime(part["start"], new(22, 0)),
            _ => null,
        };
        if (target is not { } tgt) return null;

        var days = ParseDays(part);
        bool allDays = days.Length == 0;
        bool crossMidnightEnd = part.Kind == "time.range" && part["edge"] == "left" &&
            ParseTime(part["start"], new(22, 0)) > tgt;

        for (int add = 0; add <= 8; add++)
        {
            var candidateLocal = localAfter.Date.AddDays(add).Add(tgt.ToTimeSpan());
            if (candidateLocal <= localAfter) continue;
            var checkDay = crossMidnightEnd ? (DayOfWeek)(((int)candidateLocal.DayOfWeek + 6) % 7) : candidateLocal.DayOfWeek;
            if (!allDays && !days.Contains(checkDay)) continue;
            var dto = ToDateTimeOffsetSafe(candidateLocal, tz);
            if (dto > after) return dto;
        }
        return null;
    }

    /// The timer's tick for a scheduled moment: a little early or late still counts, one that comes after a sleep does not.
    internal static bool InTime(DateTimeOffset now, DateTimeOffset scheduled) => (now - scheduled).Duration() < TimeSpan.FromSeconds(now < scheduled ? 2 : 60);

    /// Resolves a local wall-clock time across DST gaps (spring forward) and folds (fall back).
    static DateTimeOffset ToDateTimeOffsetSafe(DateTime local, TimeZoneInfo tz)
    {
        if (tz.IsInvalidTime(local))
        {
            while (tz.IsInvalidTime(local)) local = local.AddMinutes(1);
        }
        var offset = tz.IsAmbiguousTime(local) ? tz.GetAmbiguousTimeOffsets(local).Max() : tz.GetUtcOffset(local);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset);
    }

    /// Standard NOAA solar calculation for sunrise and sunset on a given date and location.
    internal static (TimeOnly? Sunrise, TimeOnly? Sunset) CalculateSunTimes(DateOnly date, double lat, double lon, TimeSpan utcOffset)
    {
        int n = date.DayOfYear;
        double lngHour = lon / 15.0;
        TimeOnly? Compute(bool sunrise)
        {
            double t = n + ((sunrise ? 6.0 : 18.0) - lngHour) / 24.0;
            double m = (0.9856 * t) - 3.289;
            double l = (m + (1.916 * Math.Sin(DegToRad(m))) + (0.020 * Math.Sin(2 * DegToRad(m))) + 282.634) % 360.0;
            if (l < 0) l += 360.0;
            double ra = RadToDeg(Math.Atan(0.91764 * Math.Tan(DegToRad(l)))) % 360.0;
            if (ra < 0) ra += 360.0;
            ra = (ra + Math.Floor(l / 90.0) * 90.0 - Math.Floor(ra / 90.0) * 90.0) / 15.0;
            double sinDec = 0.39782 * Math.Sin(DegToRad(l));
            double cosDec = Math.Cos(Math.Asin(sinDec));
            double cosH = (Math.Cos(DegToRad(90.833)) - (sinDec * Math.Sin(DegToRad(lat)))) / (cosDec * Math.Cos(DegToRad(lat)));
            if (cosH is > 1.0 or < -1.0) return null;
            double h = (sunrise ? 360.0 - RadToDeg(Math.Acos(cosH)) : RadToDeg(Math.Acos(cosH))) / 15.0;
            double ut = (h + ra - (0.06571 * t) - 6.622 - lngHour) % 24.0;
            if (ut < 0) ut += 24.0;
            double localHours = (ut + utcOffset.TotalHours) % 24.0;
            if (localHours < 0) localHours += 24.0;
            int totalMinutes = (int)Math.Round(localHours * 60.0) % 1440;
            return new TimeOnly(totalMinutes / 60, totalMinutes % 60);
        }
        return (Compute(true), Compute(false));
    }

    static double DegToRad(double d) => d * Math.PI / 180.0;
    static double RadToDeg(double r) => r * 180.0 / Math.PI;

    void ScheduleNextLocked(DateTimeOffset now)
    {
        timer?.Dispose();
        timer = null;
        if (disposed || raise == null || wanted.Count == 0) return;

        var tz = TimeZoneInfo.Local;
        var sun = GetCachedSun(DateOnly.FromDateTime(now.LocalDateTime));
        DateTimeOffset? soonest = null;
        bool hasSun = false;
        foreach (var w in wanted)
        {
            if (w.Kind is "time.sunrise" or "time.sunset") hasSun = true;
            var next = NextOccurrence(w, now, tz, sun);
            if (next is { } n && (soonest == null || n < soonest.Value)) soonest = n;
        }
        if (hasSun)
        {
            var nextMidnight = ToDateTimeOffsetSafe(now.LocalDateTime.Date.AddDays(1).AddSeconds(1), tz);
            if (soonest == null || nextMidnight < soonest.Value) soonest = nextMidnight;
        }
        if (soonest is not { } target) return;

        var delay = target - now;
        if (delay < TimeSpan.FromMilliseconds(200)) delay = TimeSpan.FromMilliseconds(200);
        if (delay > TimeSpan.FromHours(12)) delay = TimeSpan.FromHours(12);
        timer = new Timer(_ => OnTimerTick(target), null, delay, Timeout.InfiniteTimeSpan);
    }

    void OnTimerTick(DateTimeOffset scheduled)
    {
        List<AutomationSignal> toEmit = [];
        lock (sync)
        {
            if (disposed || raise == null) return;
            var now = DateTimeOffset.Now;
            var tz = TimeZoneInfo.Local;
            var sun = GetCachedSun(DateOnly.FromDateTime(scheduled.LocalDateTime));
            if (InTime(now, scheduled))
                foreach (string kind in wanted.Where(w => Occurs(w, scheduled, tz, sun)).Select(w => w.Kind).Distinct())
                    toEmit.Add(new AutomationSignal(kind, new() { ["at"] = scheduled.ToString("O", CultureInfo.InvariantCulture) }));
            ScheduleNextLocked(toEmit.Count > 0 && scheduled > now ? scheduled : now);
        }
        foreach (var sig in toEmit) raise?.Invoke(sig);
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) OnSystemTimeChanged(sender, e); }

    void OnSystemTimeChanged(object sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData();
        lock (sync)
        {
            cachedSunDate = default;
            ScheduleNextLocked(DateTimeOffset.Now);
        }
    }

    (TimeOnly? Sunrise, TimeOnly? Sunset) GetCachedSun(DateOnly date)
    {
        if (cachedSunDate == date) return cachedSun;
        if (QueryWindowsLocation() is { } c)
        {
            cachedSun = CalculateSunTimes(date, c.Lat, c.Lon, TimeZoneInfo.Local.GetUtcOffset(date.ToDateTime(new TimeOnly(12, 0))));
            cachedSunDate = date;
            return cachedSun;
        }
        return (null, null);
    }

    void Stop()
    {
        Timer t;
        lock (sync)
        {
            t = timer; timer = null;
            raise = null;
            wanted = [];
            if (timeChangedHooked)
            {
                SystemEvents.TimeChanged -= OnSystemTimeChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                timeChangedHooked = false;
            }
        }
        t?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    const int GeoClassNation = 16, GeoLatitude = 2, GeoLongitude = 3;

    [DllImport("kernel32.dll")] static extern int GetUserGeoID(int geoClass);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetGeoInfoW")] static extern int GetGeoInfo(int location, int geoType, StringBuilder data, int count, ushort langId);
}
