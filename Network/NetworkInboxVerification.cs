#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace FileExplorer;

// NET-81: verification of NetworkInbox against a fake pipe service.
internal static class NetworkInboxVerification
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    internal static async Task Run(Action<bool, string> check)
    {
        var fake = new FakeEventsService("Pathweft.Network.InboxVerify." + Guid.NewGuid().ToString("N"));
        fake.Seed(500);
        using var stop = new CancellationTokenSource();
        var serving = fake.Serve(stop.Token);
        using var client = new NetworkClient(fake.Name);
        Window host = null;
        try
        {
            var inbox = new NetworkInbox(() => client);
            host = new Window { Content = inbox, Width = 960, Height = 640, ShowInTaskbar = false };
            HiddenTrialPresentation.Prepare(host);
            host.Show();
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);

            // 1. 500 events load 200, rows and texts, unread bold.
            var rows = inbox.RowsForVerification;
            bool textsOk = rows.Length == 200
                && !string.IsNullOrEmpty(rows[0].Title)
                && !string.IsNullOrEmpty(rows[0].TimeText)
                && inbox.ShowOlderVisibleForVerification;
            var unreadRow = rows.FirstOrDefault(r => !r.Read);
            var readRow = rows.FirstOrDefault(r => r.Read);
            check(textsOk && unreadRow != null && readRow != null
                && unreadRow.TitleWeight == FontWeights.SemiBold
                && readRow.TitleWeight == FontWeights.Normal,
                "NET-81 NetworkInbox loads first 200 of 500 events with texts and SemiBold unread rows");

            // 2. Show older gives 400 without duplicates.
            await inbox.ShowOlderForVerification().WaitAsync(Limit);
            var afterOlder = inbox.RowsForVerification;
            int distinctIds = afterOlder.Select(r => r.Event.Id).Distinct().Count();
            check(afterOlder.Length == 400 && distinctIds == 400 && inbox.ShowOlderVisibleForVerification,
                "NET-81 Show older appends next 200 events to 400 without duplicates");

            // 3. Search and sort work without sending a request.
            int reqBeforeSearchSort = fake.Requests.Count;
            inbox.SetSearchForVerification("ExampleApp");
            int searchedCount = inbox.RowsForVerification.Length;
            inbox.SetSortForVerification(1);
            inbox.SetSortForVerification(2);
            inbox.SetSortForVerification(0);
            inbox.SetSearchForVerification("");
            check(fake.Requests.Count == reqBeforeSearchSort && searchedCount > 0 && searchedCount < 400,
                "NET-81 search and sort filter and reorder loaded rows without asking the service");

            // 4. Each filter sends its own request without null fields.
            int reqBeforeKind = fake.Requests.Count;
            inbox.SetKindForVerification("suspicious_host");
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);
            var kindReq = fake.Requests.Skip(reqBeforeKind).LastOrDefault() ?? "";
            bool kindOk = kindReq.Contains("\"kinds\":[\"suspicious_host\"]") && !kindReq.Contains("\"severity\":null") && !kindReq.Contains("\"unread\":null");

            int reqBeforeWarn = fake.Requests.Count;
            inbox.SetKindForVerification(null);
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);
            inbox.SetShowForVerification(1);
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);
            var warnReq = fake.Requests.Skip(reqBeforeWarn).LastOrDefault() ?? "";
            bool warnOk = warnReq.Contains("\"severity\":\"warning\"") && !warnReq.Contains("\"kinds\"");

            int reqBeforeUnread = fake.Requests.Count;
            inbox.SetShowForVerification(2);
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);
            var unreadReq = fake.Requests.Skip(reqBeforeUnread).LastOrDefault() ?? "";
            bool unreadOk = unreadReq.Contains("\"unread\":true") && !unreadReq.Contains("\"severity\"");

            inbox.SetShowForVerification(0);
            await inbox.WaitRefreshForVerification().WaitAsync(Limit);
            check(kindOk && warnOk && unreadOk,
                "NET-81 kind, warnings, and unread filters send exact service requests and omit unset fields");

            // 5. Hint with the same numbers sends nothing.
            int reqBeforeHint = fake.Requests.Count;
            inbox.Hint(fake.UnreadCount, fake.TotalCount, fake.NewestId);
            await Task.Delay(50).WaitAsync(Limit);
            check(fake.Requests.Count == reqBeforeHint,
                "NET-81 Hint with unchanged unread, total, and newest sends no request");

            // 6. Click marks read and raises Open and Changed.
            NetworkEvent opened = null;
            int changedCount = 0;
            inbox.Open += ev => opened = ev;
            inbox.Changed += () => changedCount++;
            int unreadIndex = Array.FindIndex(inbox.RowsForVerification, r => !r.Read);
            long clickedId = inbox.RowsForVerification[unreadIndex].Event.Id;
            await inbox.ClickRowForVerification(unreadIndex).WaitAsync(Limit);
            bool clickedNowRead = inbox.RowsForVerification.First(r => r.Event.Id == clickedId).Read;
            check(opened != null && opened.Id == clickedId && opened.Read && clickedNowRead && changedCount >= 1,
                "NET-81 clicking an unread row marks it read and raises Open and Changed");

            // 7. Mark all read.
            await inbox.MarkAllReadForVerification().WaitAsync(Limit);
            check(fake.UnreadCount == 0 && inbox.RowsForVerification.All(r => r.Read) && !inbox.MarkAllEnabledForVerification,
                "NET-81 Mark all read marks all events read and disables the button");

            // 8. Clear asks; Cancel removes nothing.
            int totalBeforeCancel = fake.TotalCount;
            bool askedClear = false;
            inbox.AskClearForVerification = () => { askedClear = true; return false; };
            await inbox.ClearListForVerification().WaitAsync(Limit);
            check(askedClear && fake.TotalCount == totalBeforeCancel,
                "NET-81 Clear list asks first and Cancel removes nothing");

            // 9. Clear confirmed removes all events.
            inbox.AskClearForVerification = () => true;
            await inbox.ClearListForVerification().WaitAsync(Limit);
            check(fake.TotalCount == 0 && inbox.RowsForVerification.Length == 0 && inbox.CountTextForVerification == "No events",
                "NET-81 confirming Clear list removes all events and shows No events");

            // 10. Absent service shows its explanation text.
            using var absentClient = new NetworkClient("Pathweft.Network.InboxAbsent." + Guid.NewGuid().ToString("N"));
            var absentInbox = new NetworkInbox(() => absentClient);
            await absentInbox.RefreshAsync().WaitAsync(Limit);
            check(!string.IsNullOrEmpty(absentInbox.CountTextForVerification) && absentInbox.RowsForVerification.Length == 0,
                "NET-81 absent service shows its error text");
        }
        finally
        {
            host?.Close();
            stop.Cancel();
            try { await serving.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
    }

    sealed class FakeEventsService(string name)
    {
        sealed class Entry
        {
            public long Id;
            public long Time;
            public string Kind;
            public string Severity;
            public string AppName;
            public string Subject;
            public object Detail;
            public bool Read;
        }

        readonly object gate = new();
        readonly List<Entry> entries = [];
        internal string Name => name;
        internal readonly ConcurrentQueue<string> Requests = new();

        internal int TotalCount { get { lock (gate) return entries.Count; } }
        internal int UnreadCount { get { lock (gate) return entries.Count(e => !e.Read); } }
        internal long NewestId { get { lock (gate) return entries.Count > 0 ? entries.Max(e => e.Id) : 0; } }

        internal void Seed(int count)
        {
            long baseTime = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            lock (gate)
            {
                entries.Clear();
                for (int i = 1; i <= count; i++)
                {
                    bool warning = i % 3 == 0;
                    string kind = warning ? "suspicious_host" : (i % 2 == 0 ? "app_new" : "device");
                    string appName = i % 5 == 0 ? "ExampleApp" : $"Tool{i % 7}";
                    object detail = kind switch
                    {
                        "suspicious_host" => new { host = "bad.example", address = "198.51.100.10", list = "example-list", date = "2026-06-01" },
                        "app_new" => new { publisher = "Example Corp" },
                        _ => new { name = "Router", address = "192.0.2.1", maker = "Example", mac = "00:00:5E:00:53:01" }
                    };
                    entries.Add(new Entry
                    {
                        Id = i,
                        Time = baseTime + i * 60L,
                        Kind = kind,
                        Severity = warning ? "warning" : "notice",
                        AppName = appName,
                        Subject = appName,
                        Detail = detail,
                        Read = i % 2 == 0
                    });
                }
            }
        }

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
                "events" => HandleEvents(req),
                "events_read" => HandleRead(req),
                "events_remove" => HandleRemove(req),
                _ => new { v = 1, ok = false, error = "unknown op " + op }
            };
            return JsonSerializer.Serialize(res);
        }

        object HandleEvents(JsonObject req)
        {
            string[] kinds = req["kinds"] is JsonArray ka ? ka.Select(x => (string)x).ToArray() : null;
            string severity = (string)req["severity"];
            bool? unread = req["unread"]?.GetValue<bool>();
            long? before = req["before"]?.GetValue<long>();
            int limit = Math.Clamp(req["limit"]?.GetValue<int>() ?? 200, 1, 1000);

            lock (gate)
            {
                IEnumerable<Entry> q = entries.OrderByDescending(e => e.Id);
                if (kinds is { Length: > 0 }) q = q.Where(e => kinds.Contains(e.Kind));
                if (!string.IsNullOrEmpty(severity)) q = q.Where(e => e.Severity == severity);
                if (unread == true) q = q.Where(e => !e.Read);
                if (before is { } b) q = q.Where(e => e.Id < b);

                var matched = q.Take(limit + 1).ToList();
                bool truncated = matched.Count > limit;
                if (truncated) matched.RemoveAt(matched.Count - 1);

                return new
                {
                    v = 1,
                    ok = true,
                    events = matched.Select(e => new
                    {
                        id = e.Id,
                        t = e.Time,
                        last = e.Time,
                        count = 1L,
                        kind = e.Kind,
                        severity = e.Severity,
                        app = (long?)null,
                        app_name = e.AppName,
                        subject = e.Subject,
                        detail = e.Detail,
                        read = e.Read
                    }).ToArray(),
                    truncated,
                    unread = entries.Count(e => !e.Read),
                    unread_warnings = entries.Count(e => !e.Read && e.Severity == "warning"),
                    total = entries.Count
                };
            }
        }

        object HandleRead(JsonObject req)
        {
            int changed = 0;
            lock (gate)
            {
                if (req["ids"] is JsonArray arr)
                {
                    var ids = arr.Select(x => x!.GetValue<long>()).ToHashSet();
                    foreach (var e in entries) if (ids.Contains(e.Id) && !e.Read) { e.Read = true; changed++; }
                }
                else if (req["through"] is { } th)
                {
                    long through = th.GetValue<long>();
                    foreach (var e in entries) if (e.Id <= through && !e.Read) { e.Read = true; changed++; }
                }
            }
            return new { v = 1, ok = true, changed };
        }

        object HandleRemove(JsonObject req)
        {
            int removed = 0;
            lock (gate)
            {
                if (req["ids"] is JsonArray arr)
                {
                    var ids = arr.Select(x => x!.GetValue<long>()).ToHashSet();
                    removed = entries.RemoveAll(e => ids.Contains(e.Id));
                }
                else if (req["through"] is { } th)
                {
                    long through = th.GetValue<long>();
                    removed = entries.RemoveAll(e => e.Id <= through);
                }
            }
            return new { v = 1, ok = true, removed };
        }
    }
}
#endif
