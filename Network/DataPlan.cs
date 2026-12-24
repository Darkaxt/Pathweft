using System.Globalization;
using System.Text.Json;

namespace FileExplorer;

internal sealed record DataPlanState(DateOnly From, DateOnly Next, long Used, long LimitBytes, double Percent, int DaysLeft, long? Expected);

// NET-97: data plan period, usage summing and threshold warnings. Pure functions, no clock of its own.
internal static class DataPlan
{
    const double BytesPerGb = 1_000_000_000.0;

    internal static (DateOnly From, DateOnly Next) Period(DateOnly today, int startDay)
    {
        int day = Math.Clamp(startDay, 1, 31);
        DateOnly current = MonthStart(today.Year, today.Month, day);
        if (today >= current)
        {
            var (ny, nm) = today.Month == 12 ? (today.Year + 1, 1) : (today.Year, today.Month + 1);
            return (current, MonthStart(ny, nm, day));
        }
        var (py, pm) = today.Month == 1 ? (today.Year - 1, 12) : (today.Year, today.Month - 1);
        return (MonthStart(py, pm, day), current);
    }

    static DateOnly MonthStart(int year, int month, int day) =>
        new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    // Service scopes (net.rs + api.rs):
    // - internet: always counted.
    // - shared (100.64.0.0/10 without Tailscale, i.e. CGNAT/VPN): counted with internet.
    // - other (day_hosts overflow bucket): counted with internet.
    // - lan: counted only if plan.CountLan.
    // - tailscale: counted only if plan.CountTailscale.
    // - local (loopback): never counted.
    internal static long Used(NetworkPlan plan, JsonElement hostsAnswer)
    {
        if (plan == null || hostsAnswer.ValueKind != JsonValueKind.Object) return 0;
        if (!hostsAnswer.TryGetProperty("scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Object) return 0;
        long total = 0;
        foreach (var entry in scopes.EnumerateObject())
        {
            bool count = entry.Name switch
            {
                "internet" or "shared" or "other" => true,
                "lan" => plan.CountLan,
                "tailscale" => plan.CountTailscale,
                "local" => false,
                _ => false
            };
            if (!count) continue;
            total += NetworkTraffic.Long(entry.Value, "in");
            if (plan.CountUpload) total += NetworkTraffic.Long(entry.Value, "out");
        }
        return total;
    }

    internal static DataPlanState State(NetworkPlan plan, long used, DateOnly today)
    {
        int startDay = plan?.StartDay ?? 1;
        double limitGb = plan?.LimitGb ?? 0;
        var (from, next) = Period(today, startDay);
        long limitBytes = limitGb > 0 && double.IsFinite(limitGb) ? (long)Math.Round(limitGb * BytesPerGb) : 0;
        double percent = limitBytes > 0 ? used * 100.0 / limitBytes : 0;
        int totalDays = next.DayNumber - from.DayNumber;
        int daysPassed = Math.Clamp(today.DayNumber - from.DayNumber + 1, 1, totalDays);
        int daysLeft = Math.Max(0, next.DayNumber - today.DayNumber);
        long? expected = daysPassed <= 3 ? null : (long)Math.Round((double)used * totalDays / daysPassed);
        return new(from, next, used, limitBytes, percent, daysLeft, expected);
    }

    internal static int[] Due(NetworkPlan plan, DataPlanState state)
    {
        if (plan == null || !plan.On || state == null || state.LimitBytes <= 0) return [];
        string key = PeriodKey(state.From);
        if (state.Percent >= 100)
            return string.Equals(plan.Warned100, key, StringComparison.Ordinal) ? [] : [100];
        if (state.Percent >= 75)
            return string.Equals(plan.Warned75, key, StringComparison.Ordinal) || string.Equals(plan.Warned100, key, StringComparison.Ordinal) ? [] : [75];
        return [];
    }

    internal static void Mark(NetworkPlan plan, DataPlanState state, int percent)
    {
        if (plan == null || state == null) return;
        string key = PeriodKey(state.From);
        if (percent >= 100)
        {
            plan.Warned100 = key;
            plan.Warned75 = key;
        }
        else if (percent >= 75)
        {
            plan.Warned75 = key;
        }
    }

    static string PeriodKey(DateOnly from) => from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
