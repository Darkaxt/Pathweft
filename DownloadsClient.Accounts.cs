using System.Globalization;
using System.Text.Json;

namespace FileExplorer;

/// What a site says of the account that is signed in (MEGA-R1). Code: it asks for the code of a second factor.
internal sealed record SiteAccount(bool Ok, bool Code, string Message, string Kind = null, bool Paid = false, DateTime? Until = null, bool Expired = false, string Cycle = null,
    SiteTraffic Traffic = null, (double Percent, long? Reserved)? Shared = null, string Revision = null)
{
    static string TrafficLine(SiteTraffic t) => t switch
    {
        null => "Traffic: not known",
        { Usable: { } usable, Left: { } left, Used: { } used, Reserved: { } reserved } =>
            $"Traffic: {MainWindow.Fmt(usable)} can be used ({MainWindow.Fmt(left)} left before reservations), of {MainWindow.Fmt(t.Most)} in all; {MainWindow.Fmt(used)} used, {MainWindow.Fmt(reserved)} reserved by running transfers",
        { Left: { } left, Used: { } used } =>
            $"Traffic: {MainWindow.Fmt(left)} left of {MainWindow.Fmt(t.Most)}, {MainWindow.Fmt(used)} used; reserved by running transfers: not known",
        { Reserved: { } reserved } =>
            $"Traffic: {MainWindow.Fmt(t.Most)} in all; how much is left is not known, {MainWindow.Fmt(reserved)} reserved by running transfers",
        _ => $"Traffic: {MainWindow.Fmt(t.Most)} in all; how much is left is not known",
    };

    /// Line by line, as the settings show it. What the site did not send is not known, and never 0.
    internal IEnumerable<string> Lines()
    {
        if (!string.IsNullOrEmpty(Message)) yield return Message;
        if (!Ok) yield break;
        string end = Until is { } at ? (Expired ? "ended on " : "until ") + at.ToString("d MMMM yyyy", CultureInfo.CurrentCulture) : Paid ? "its end is not known" : null;
        string cycle = Cycle switch { null or "" => null, "M" => "paid by the month", "Y" => "paid by the year", _ => "paid every " + Cycle };
        yield return string.Join(", ", new[] { Kind, cycle, end }.OfType<string>());
        yield return TrafficLine(Traffic);
        if (Shared is { } s)
            yield return s.Reserved is { } r
                ? $"Gives {s.Percent.ToString("0.##", CultureInfo.CurrentCulture)} % of its traffic to others; {MainWindow.Fmt(r)} of that is reserved"
                : $"Gives {s.Percent.ToString("0.##", CultureInfo.CurrentCulture)} % of its traffic to others; reserved amount not known";
    }
}

internal sealed record SiteTraffic(long Most, long? Left, long? Used, long? Reserved, long? Usable);

// MEGA-R1: the one account the service keeps for a site, asked and ended.
internal sealed partial class DownloadsClient
{
    /// Asks the site. Only this ever sends a code, which the user has typed.
    internal async Task<SiteAccount> CheckSiteAsync(string site, string code = null, CancellationToken cancel = default)
    {
        var r = await CallLinksAsync("pathweft.siteCheck", new { site, code }, false, cancel);
        bool Is(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        bool Has(string name, out JsonElement v) => r.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.Object;
        static long? LongOrNull(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;
        return new(Is("ok"), Is("code"), Str(r, "message"), Str(r, "kind"), Is("paid"), LongOrNull(r, "until") is long until and > 0 ? DateTimeOffset.FromUnixTimeSeconds(until).LocalDateTime : null, Is("expired"), Str(r, "cycle"),
            Has("traffic", out var t) && LongOrNull(t, "most") is { } most ? new(most, LongOrNull(t, "left"), LongOrNull(t, "used"), LongOrNull(t, "reserved"), LongOrNull(t, "usable")) : null,
            Has("shared", out var s) && s.TryGetProperty("percent", out var percent) && percent.ValueKind == JsonValueKind.Number ? (percent.GetDouble(), LongOrNull(s, "reserved")) : null,
            Str(r, "revision"));
    }

    /// The site ends the session; the service keeps nothing of it, whatever the site answers.
    internal Task ForgetSiteAsync(string site, CancellationToken cancel = default) => CallLinksAsync("pathweft.siteForget", new { site }, true, cancel);
}
