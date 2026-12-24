#if DEBUG
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

// NET-89 and NET-97 checks: suspicious-address list parsing/download and data plan maths.
internal static class NetworkListPlanVerification
{
    const string SampleV4 = """
        {"cidr":"192.0.2.0/24","sblid":"SBL1","rir":"example"}
        {"cidr":"198.51.100.0/24","sblid":"SBL2","rir":"example"}
        {"type":"metadata","timestamp":1700000000,"size":123,"records":2}
        """;

    const string SampleV6 = """
        {"cidr":"2001:db8::/32","sblid":"SBL3","rir":"example"}
        {"type":"metadata","timestamp":1700086400,"size":99,"records":1}
        """;

    internal static async Task RunAsync(Action<bool, string> check)
    {
        CheckParse(check);
        await CheckDownloadAsync(check).ConfigureAwait(false);
        await CheckRefreshGatesAsync(check).ConfigureAwait(false);
        CheckDataPlanPeriod(check);
        CheckDataPlanUsed(check);
        CheckDataPlanStateAndWarnings(check);
    }

    static void CheckParse(Action<bool, string> check)
    {
        var parsed = SuspiciousList.Parse(SampleV4, SampleV6);
        check(parsed.Date == "2023-11-15" && parsed.Ranges.Length == 3, "SuspiciousList.Parse picks the newer metadata date and collects v4 and v6 ranges");

        var noMeta = SuspiciousList.Parse("{\"cidr\":\"203.0.113.0/24\"}", "{\"cidr\":\"2001:db8:1::/48\"}");
        check(noMeta.Date == DateTimeOffset.UtcNow.ToString("yyyy-MM-dd") && noMeta.Ranges.Length == 2, "SuspiciousList.Parse falls back to UTC today when metadata is absent");

        var bareMeta = SuspiciousList.Parse("{\"cidr\":\"203.0.113.0/24\"}\n{\"type\":\"metadata\"}", SampleV6);
        check(bareMeta.Ranges.Length == 2 && bareMeta.Ranges.All(r => r != null), "SuspiciousList.Parse takes a metadata line without a time as no range");

        check(ThrowsInvalidData(() => SuspiciousList.Parse("", SampleV6)), "SuspiciousList.Parse refuses an empty v4 list");
        check(ThrowsInvalidData(() => SuspiciousList.Parse(SampleV4, "{\"type\":\"metadata\",\"timestamp\":1700000000}")), "SuspiciousList.Parse refuses a v6 list with no ranges");

        // 1 invalid line out of 20 (5%) is allowed; 2 out of 20 (10%) is refused.
        var ok20 = string.Join('\n', Enumerable.Range(0, 19).Select(i => $"{{\"cidr\":\"192.0.2.{i}/32\"}}").Append("not-json"));
        check(SuspiciousList.Parse(ok20, SampleV6).Ranges.Length == 20, "SuspiciousList.Parse tolerates up to 5% invalid lines");
        var bad20 = string.Join('\n', Enumerable.Range(0, 18).Select(i => $"{{\"cidr\":\"192.0.2.{i}/32\"}}").Append("bad1").Append("bad2"));
        check(ThrowsInvalidData(() => SuspiciousList.Parse(bad20, SampleV6)), "SuspiciousList.Parse refuses more than 5% invalid lines");

        // Wrong address family is invalid.
        check(ThrowsInvalidData(() => SuspiciousList.Parse("{\"cidr\":\"2001:db8::/32\"}", SampleV6)), "SuspiciousList.Parse refuses v6 CIDR in the v4 file");
        check(ThrowsInvalidData(() => SuspiciousList.Parse(SampleV4, "{\"cidr\":\"192.0.2.0/24\"}")), "SuspiciousList.Parse refuses v4 CIDR in the v6 file");

        // Prefix width limits: v4 /7 ok, /6 refused; v6 /16 ok, /15 refused.
        check(SuspiciousList.Parse("{\"cidr\":\"198.0.0.0/7\"}", "{\"cidr\":\"2001::/16\"}").Ranges.Length == 2, "SuspiciousList.Parse accepts /7 for v4 and /16 for v6");
        check(ThrowsInvalidData(() => SuspiciousList.Parse("{\"cidr\":\"196.0.0.0/6\"}", SampleV6)), "SuspiciousList.Parse refuses v4 ranges wider than /7");
        check(ThrowsInvalidData(() => SuspiciousList.Parse(SampleV4, "{\"cidr\":\"2000::/15\"}")), "SuspiciousList.Parse refuses v6 ranges wider than /16");

        // Forbidden ranges (private, loopback, link-local, multicast, CGNAT, and supernet overlapping CGNAT).
        string[] badV4 = ["10.0.0.0/8", "172.16.0.0/12", "192.168.1.0/24", "127.0.0.0/8", "169.254.0.0/16", "224.0.0.0/4", "100.64.0.0/10", "100.0.0.0/9"];
        check(badV4.All(c => ThrowsInvalidData(() => SuspiciousList.Parse($"{{\"cidr\":\"{c}\"}}", SampleV6))), "SuspiciousList.Parse refuses private, loopback, link-local, multicast and CGNAT v4 ranges");
        string[] badV6 = ["::1/128", "fc00::/16", "fd12::/32", "fe80::/16", "ff00::/16"];
        check(badV6.All(c => ThrowsInvalidData(() => SuspiciousList.Parse(SampleV4, $"{{\"cidr\":\"{c}\"}}"))), "SuspiciousList.Parse refuses loopback, ULA, link-local and multicast v6 ranges");

        // Over 30,000 total ranges is refused.
        var manyV4 = string.Join('\n', Enumerable.Range(0, 30_001).Select(i => $"{{\"cidr\":\"198.51.{i / 256}.{i % 256}/32\"}}"));
        check(ThrowsInvalidData(() => SuspiciousList.Parse(manyV4, SampleV6)), "SuspiciousList.Parse refuses more than 30,000 ranges");
    }

    static async Task CheckDownloadAsync(Action<bool, string> check)
    {
        int port = FreeLoopbackPort();
        string prefix = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(cts.Token).ConfigureAwait(false); }
                catch (Exception) { break; }
                string path = ctx.Request.Url?.AbsolutePath ?? "";
                if (path == "/ok/drop_v4.json") await WriteResponseAsync(ctx, 200, SampleV4).ConfigureAwait(false);
                else if (path == "/ok/drop_v6.json") await WriteResponseAsync(ctx, 200, SampleV6).ConfigureAwait(false);
                else if (path == "/redir/drop_v4.json")
                {
                    ctx.Response.StatusCode = 302;
                    ctx.Response.Headers["Location"] = "http://example.invalid/drop_v4.json";
                    ctx.Response.Close();
                }
                else if (path == "/huge/drop_v4.json")
                {
                    ctx.Response.StatusCode = 200;
                    byte[] block = new byte[65536];
                    Array.Fill(block, (byte)' ');
                    try
                    {
                        for (int i = 0; i < 70; i++) await ctx.Response.OutputStream.WriteAsync(block, cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception) { }
                    ctx.Response.Close();
                }
                else
                {
                    await WriteResponseAsync(ctx, 500, "error").ConfigureAwait(false);
                }
            }
        });

        try
        {
            var downloaded = await SuspiciousList.DownloadAsync(cts.Token, prefix + "ok/").ConfigureAwait(false);
            check(downloaded.Ranges.Length == 3 && downloaded.Date == "2023-11-15", "SuspiciousList.DownloadAsync fetches and parses v4 and v6 from loopback");

            bool redirBlocked = await ThrowsAsync<InvalidOperationException>(() => SuspiciousList.DownloadAsync(cts.Token, prefix + "redir/")).ConfigureAwait(false);
            check(redirBlocked, "SuspiciousList.DownloadAsync refuses redirects to another host");

            bool hugeBlocked = await ThrowsAsync<InvalidDataException>(() => SuspiciousList.DownloadAsync(cts.Token, prefix + "huge/")).ConfigureAwait(false);
            check(hugeBlocked, "SuspiciousList.DownloadAsync refuses files over 4 MB");

            bool httpErr = await ThrowsAsync<InvalidOperationException>(() => SuspiciousList.DownloadAsync(cts.Token, prefix + "err/")).ConfigureAwait(false);
            check(httpErr, "SuspiciousList.DownloadAsync reports HTTP errors");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    static async Task CheckRefreshGatesAsync(Action<bool, string> check)
    {
        SuspiciousList.ForgetFailure();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var offPrefs = new NetworkPrefs { SuspiciousList = false };
        string offResult = await SuspiciousList.RefreshAsync(null, offPrefs, now, cts.Token, "http://127.0.0.1:1/").ConfigureAwait(false);
        check(offResult == null, "SuspiciousList.RefreshAsync does nothing when SuspiciousList is off");

        var recentPrefs = new NetworkPrefs { SuspiciousList = true, SuspiciousChecked = now.AddHours(-12).ToUnixTimeSeconds() };
        string recentResult = await SuspiciousList.RefreshAsync(null, recentPrefs, now, cts.Token, "http://127.0.0.1:1/").ConfigureAwait(false);
        check(recentResult == null, "SuspiciousList.RefreshAsync skips download within 24 hours of last success");
    }

    static void CheckDataPlanPeriod(Action<bool, string> check)
    {
        check(DataPlan.Period(new DateOnly(2026, 1, 1), 1) == (new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)), "DataPlan.Period handles startDay 1");
        check(DataPlan.Period(new DateOnly(2026, 3, 30), 31) == (new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31)), "DataPlan.Period clamps startDay 31 to Feb 28 in non-leap year");
        check(DataPlan.Period(new DateOnly(2024, 2, 29), 31) == (new DateOnly(2024, 2, 29), new DateOnly(2024, 3, 31)), "DataPlan.Period handles Feb 29 in leap year");
        check(DataPlan.Period(new DateOnly(2024, 2, 28), 31) == (new DateOnly(2024, 1, 31), new DateOnly(2024, 2, 29)), "DataPlan.Period before leap-year Feb 29 stays in Jan 31..Feb 29");
        check(DataPlan.Period(new DateOnly(2026, 3, 31), 31) == (new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30)), "DataPlan.Period clamps Apr 31 to Apr 30");
        check(DataPlan.Period(new DateOnly(2026, 12, 20), 15) == (new DateOnly(2026, 12, 15), new DateOnly(2027, 1, 15)), "DataPlan.Period rolls over from December to January");
        check(DataPlan.Period(new DateOnly(2027, 1, 5), 15) == (new DateOnly(2026, 12, 15), new DateOnly(2027, 1, 15)), "DataPlan.Period in early January starts in previous December");
    }

    static void CheckDataPlanUsed(Action<bool, string> check)
    {
        using var doc = JsonDocument.Parse("""
            {"scopes":{
                "internet":{"in":1000,"out":200},
                "shared":{"in":300,"out":50},
                "other":{"in":100,"out":20},
                "lan":{"in":400,"out":80},
                "tailscale":{"in":500,"out":90},
                "local":{"in":9999,"out":9999}
            }}
            """);
        var root = doc.RootElement;

        var basePlan = new NetworkPlan { CountUpload = false, CountLan = false, CountTailscale = false };
        check(DataPlan.Used(basePlan, root) == 1400, "DataPlan.Used counts internet, shared and other download by default and excludes local/lan/tailscale");

        var withUp = new NetworkPlan { CountUpload = true, CountLan = false, CountTailscale = false };
        check(DataPlan.Used(withUp, root) == 1670, "DataPlan.Used adds upload when CountUpload is on");

        var withAll = new NetworkPlan { CountUpload = true, CountLan = true, CountTailscale = true };
        check(DataPlan.Used(withAll, root) == 2740, "DataPlan.Used adds lan and tailscale when enabled while still excluding local");
    }

    static void CheckDataPlanStateAndWarnings(Action<bool, string> check)
    {
        var plan = new NetworkPlan { On = true, LimitGb = 100, StartDay = 1 };
        var day1 = DataPlan.State(plan, 10_000_000_000, new(2026, 4, 1));
        check(day1.LimitBytes == 100_000_000_000 && day1.Percent == 10 && day1.DaysLeft == 30 && day1.Expected == null, "DataPlan.State computes limit, percent, days left and hides Expected on day 1");

        var day3 = DataPlan.State(plan, 15_000_000_000, new(2026, 4, 3));
        check(day3.Expected == null, "DataPlan.State hides Expected on day 3");

        var day4 = DataPlan.State(plan, 20_000_000_000, new(2026, 4, 4));
        check(day4.Expected == 150_000_000_000 && day4.DaysLeft == 27, "DataPlan.State extrapolates Expected from day 4 onward");

        // Warning thresholds.
        var at75 = DataPlan.State(plan, 75_000_000_000, new(2026, 4, 10));
        check(DataPlan.Due(plan, at75).SequenceEqual([75]), "DataPlan.Due reports 75 when 75% is reached");
        DataPlan.Mark(plan, at75, 75);
        check(DataPlan.Due(plan, at75).Length == 0, "DataPlan.Due does not repeat 75 in the same period");

        var at100 = DataPlan.State(plan, 100_000_000_000, new(2026, 4, 15));
        check(DataPlan.Due(plan, at100).SequenceEqual([100]), "DataPlan.Due reports 100 when 100% is reached");

        // Reaching both 75 and 100 at once reports only 100, and marking 100 marks 75 too.
        var fresh = new NetworkPlan { On = true, LimitGb = 100, StartDay = 1 };
        check(DataPlan.Due(fresh, at100).SequenceEqual([100]), "DataPlan.Due reports only 100 when both 75 and 100 are reached at once");
        DataPlan.Mark(fresh, at100, 100);
        check(fresh.Warned75 == "2026-04-01" && fresh.Warned100 == "2026-04-01" && DataPlan.Due(fresh, at75).Length == 0, "DataPlan.Mark(100) marks both 75 and 100 for the period");

        // Next period resets warnings.
        var nextPeriod75 = DataPlan.State(fresh, 80_000_000_000, new(2026, 5, 5));
        check(DataPlan.Due(fresh, nextPeriod75).SequenceEqual([75]), "DataPlan.Due reports again in a new period");

        fresh.On = false;
        check(DataPlan.Due(fresh, nextPeriod75).Length == 0, "DataPlan.Due reports nothing when the plan is off");
    }

    static bool ThrowsInvalidData(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    static async Task<bool> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action().ConfigureAwait(false); return false; }
        catch (T) { return true; }
    }

    static int FreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    static async Task WriteResponseAsync(HttpListenerContext ctx, int status, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.Close();
    }
}
#endif
