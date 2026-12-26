#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// NET-91, NET-92, NET-93: verification of NetworkRecordingPage against a minimal fake pipe service.
internal static class NetworkRecordingPageVerification
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    internal static async Task Run(Action<bool, string> check)
    {
        var prevConfirm = NetworkRecordingPage.ConfirmForVerification;
        var prevPeriod = NetworkRecordingPage.PeriodForVerification;
        var prevPoll = NetworkRecordingPage.ClearPollIntervalForVerification;
        bool prevReverseDns = NetworkPrefs.Shared.ReverseDns;
        var fake = new FakeRecordingService("Pathweft.Network.RecVerify." + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource();
        var serving = fake.Serve(stop.Token);
        using var client = new NetworkClient(fake.Name);
        try
        {
            NetworkRecordingPage.ClearPollIntervalForVerification = TimeSpan.FromMilliseconds(20);
            var page = new NetworkRecordingPage(client);
            await page.RefreshAsync().WaitAsync(Limit);
            check(page.ServiceEnabledForVerification && page.HistoryValueForVerification("fine_days") == "14",
                "NET-93 NetworkRecordingPage loads options and history limits from the service");

            // 1. Leaving out a program sends all ids for its path.
            await page.ExcludeProgramForVerification(@"C:\Program Files\Example\browser.exe").WaitAsync(Limit);
            bool sentBothIds = fake.Requests.Any(r => r.Contains("\"op\":\"options_set\"") && r.Contains("[10,11]"));
            check(sentBothIds && page.ExcludedCountForVerification == 1,
                "NET-91 leaving out a program sends all ids of its path and shows one row");

            // 2. A refused history value puts the old one back and shows the reason.
            await page.SetHistoryForVerification("fine_days", "999").WaitAsync(Limit);
            check(page.HistoryValueForVerification("fine_days") == "14" && page.ErrorTextForVerification.Contains("1 to 365"),
                "NET-93 a refused history value restores the old value and shows the service's reason");

            // 3. A shorter time asks first and Cancel sends nothing.
            int beforeShorter = fake.Requests.Count;
            string askedShort = null;
            NetworkRecordingPage.ConfirmForVerification = (q, _) => { askedShort = q; return false; };
            await page.SetHistoryForVerification("fine_days", "7").WaitAsync(Limit);
            check(askedShort != null && fake.Requests.Count == beforeShorter && page.HistoryValueForVerification("fine_days") == "14",
                "NET-93 a shorter history time asks first and Cancel sends nothing");

            // 4. Clearing asks with the service's real (wider) period and sends that confirmed period once.
            var origFrom = new DateTimeOffset(2026, 6, 10, 10, 15, 0, TimeSpan.Zero);
            var origTo = new DateTimeOffset(2026, 6, 10, 11, 15, 0, TimeSpan.Zero);
            var realFrom = new DateTimeOffset(2026, 6, 10, 10, 0, 0, TimeSpan.Zero);
            var realTo = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
            fake.RealStart = realFrom.ToUnixTimeSeconds();
            fake.RealEnd = realTo.ToUnixTimeSeconds();
            fake.RunningPolls = 1;
            NetworkRecordingPage.PeriodForVerification = () => (origFrom, origTo);
            string askedClear = null;
            NetworkRecordingPage.ConfirmForVerification = (q, _) => { askedClear = q; return true; };
            int clearedEvents = 0;
            Action onCleared = () => clearedEvents++;
            NetworkRecordingPage.HistoryCleared += onCleared;
            try { await page.ClearForVerification(2).WaitAsync(Limit); }
            finally { NetworkRecordingPage.HistoryCleared -= onCleared; }
            string expectedReal = PerformancePanel.PeriodText(realFrom, realTo);
            var clearCalls = fake.Requests.Where(r => r.Contains("\"op\":\"clear\"")).ToArray();
            check(askedClear != null && askedClear.Contains(expectedReal)
                && clearCalls.Length == 1
                && clearCalls[0].Contains($"\"start\":{realFrom.ToUnixTimeSeconds()}")
                && clearCalls[0].Contains($"\"end\":{realTo.ToUnixTimeSeconds()}")
                && clearCalls[0].Contains("\"confirmed\":true")
                && clearedEvents == 1,
                "NET-92 clearing sends the confirmed period once, waits for completion, and raises HistoryCleared");

            // An acknowledged clear with no usable status is not a completion.
            fake.OmitClearStatusAfter = clearCalls.Length + 1;
            NetworkRecordingPage.HistoryCleared += onCleared;
            try { await page.ClearForVerification(2).WaitAsync(Limit); }
            finally { NetworkRecordingPage.HistoryCleared -= onCleared; }
            check(clearedEvents == 1 && page.ErrorTextForVerification.Contains("Could not confirm"),
                "NET-92 a missing clear status does not report completion");

            // 5. Cancel on clearing sends no clear.
            int clearCountBefore = fake.Requests.Count(r => r.Contains("\"op\":\"clear\""));
            NetworkRecordingPage.ConfirmForVerification = (_, _) => false;
            await page.ClearForVerification(0).WaitAsync(Limit);
            check(fake.Requests.Count(r => r.Contains("\"op\":\"clear\"")) == clearCountBefore,
                "NET-92 cancelling clear history sends no clear request");

            // 6. Absent service disables service sections and explains why.
            using var absentClient = new NetworkClient("Pathweft.Network.Absent." + Guid.NewGuid().ToString("N"));
            var absentPage = new NetworkRecordingPage(absentClient);
            await absentPage.RefreshAsync().WaitAsync(Limit);
            check(!absentPage.ServiceEnabledForVerification && absentPage.ReverseDnsEnabledForVerification && !string.IsNullOrEmpty(absentPage.ErrorTextForVerification),
                "NET-91 absent service disables service controls, keeps reverse DNS enabled, and shows the reason");
        }
        finally
        {
            NetworkRecordingPage.ConfirmForVerification = prevConfirm;
            NetworkRecordingPage.PeriodForVerification = prevPeriod;
            NetworkRecordingPage.ClearPollIntervalForVerification = prevPoll;
            if (NetworkPrefs.Shared.ReverseDns != prevReverseDns)
            {
                NetworkPrefs.Shared.ReverseDns = prevReverseDns;
                NetworkPrefs.Shared.Save();
            }
            stop.Cancel();
            try { await serving.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
    }

    sealed class FakeRecordingService(string name)
    {
        internal string Name => name;
        internal readonly ConcurrentQueue<string> Requests = new();
        internal long RealStart, RealEnd;
        internal int RunningPolls;
        internal int OmitClearStatusAfter = int.MaxValue;
        bool excludeLocal;
        long[] excludedApps = [];
        long? leftOutSince;
        readonly Dictionary<string, long> history = new()
        {
            ["fine_days"] = 14, ["minute_hours"] = 48, ["hour_days"] = 90, ["day_days"] = 730, ["size_cap_mb"] = 1024
        };
        static readonly Dictionary<string, long[]> Limits = new()
        {
            ["fine_days"] = [1, 365], ["minute_hours"] = [24, 744], ["hour_days"] = [7, 730], ["day_days"] = [30, 3650], ["size_cap_mb"] = [64, 20480]
        };

        internal async Task Serve(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var server = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try { await server.WaitForConnectionAsync(token); }
                catch (OperationCanceledException) { server.Dispose(); return; }
                _ = Task.Run(async () =>
                {
                    using (server)
                    using (var reader = new StreamReader(server, new UTF8Encoding(false), false, 1 << 16, true))
                    {
                        try
                        {
                            while (await reader.ReadLineAsync(token) is { } line)
                            {
                                Requests.Enqueue(line);
                                var bytes = Encoding.UTF8.GetBytes(Answer(JsonNode.Parse(line)!.AsObject()) + "\n");
                                await server.WriteAsync(bytes, token);
                                await server.FlushAsync(token);
                            }
                        }
                        catch (Exception error) when (error is IOException or OperationCanceledException) { }
                    }
                });
            }
        }

        string Answer(JsonObject req)
        {
            string op = (string)req["op"];
            object res = op switch
            {
                "options" => OptionsReply(),
                "options_set" => SetOptions(req),
                "apps" => new
                {
                    v = 1, ok = true, truncated = false,
                    apps = new object[]
                    {
                        new { id = 10L, key = "signed:browser-old", kind = "app", name = "Example Browser", path = @"C:\Program Files\Example\browser.exe", publisher = "Example", signed = true, first_seen = "2026-01-01T00:00:00Z" },
                        new { id = 11L, key = "signed:browser-new", kind = "app", name = "Example Browser", path = @"C:\Program Files\Example\browser.exe", publisher = "Example", signed = true, first_seen = "2026-06-01T00:00:00Z" },
                        new { id = 12L, key = "service:sync", kind = "service", name = "Example Sync", path = @"C:\Program Files\Example\sync.exe", publisher = "Example", signed = true, first_seen = "2026-02-01T00:00:00Z" },
                    }
                },
                "health" => new { v = 1, ok = true, store = new { used_bytes = 120L * 1024 * 1024, file_bytes = 128L * 1024 * 1024, bytes_per_day_estimate = 3L * 1024 * 1024 } },
                "clear_period" => ClearPeriod(req),
                "clear" => new { v = 1, ok = true, start = req["start"]!.GetValue<long>(), end = req["end"]!.GetValue<long>(), app = req["app"]?.GetValue<long>() },
                _ => new { v = 1, ok = false, error = "unknown op " + op }
            };
            return JsonSerializer.Serialize(res);
        }

        object OptionsReply() => new
        {
            v = 1, ok = true,
            options = new { alerts = Array.Empty<string>(), event_log = false, excluded_apps = excludedApps, exclude_local = excludeLocal, left_out_since = leftOutSince },
            history, limits = Limits
        };

        object SetOptions(JsonObject req)
        {
            if (req["exclude_local"] is { } el) excludeLocal = el.GetValue<bool>();
            if (req["excluded_apps"] is JsonArray ea) excludedApps = ea.Select(x => x!.GetValue<long>()).ToArray();
            if (req["history"] is JsonObject h)
            {
                foreach (var kv in h)
                {
                    if (kv.Value == null) continue;
                    long n = kv.Value.GetValue<long>();
                    var lim = Limits[kv.Key];
                    if (n < lim[0] || n > lim[1]) return new { v = 1, ok = false, error = $"{kv.Key}: {lim[0]} to {lim[1]}" };
                    history[kv.Key] = n;
                }
            }
            leftOutSince = excludeLocal || excludedApps.Length > 0 ? leftOutSince ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : null;
            return OptionsReply();
        }

        object ClearPeriod(JsonObject req)
        {
            bool running = RunningPolls > 0 && Requests.Any(r => r.Contains("\"op\":\"clear\""));
            if (running) RunningPolls--;
            long s = RealStart != 0 ? RealStart : req["start"]!.GetValue<long>();
            long e = RealEnd != 0 ? RealEnd : req["end"]!.GetValue<long>();
            if (Requests.Count(r => r.Contains("\"op\":\"clear\"")) >= OmitClearStatusAfter)
                return new { v = 1, ok = true, start = s, end = e };
            return new { v = 1, ok = true, start = s, end = e, running };
        }
    }
}
#endif
