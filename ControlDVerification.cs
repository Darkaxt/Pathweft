#if DEBUG
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

public partial class MainWindow
{
    // A fake Control D on loopback: the account, two endpoints and an activity log of neutral example
    // names. It answers only the fixture token and returns at most 1000 rows per window, newest first,
    // with both ends of the window included.
    internal sealed class FakeControlD : IDisposable
    {
        internal const string Token = "fixture-read-token-185";
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();
        readonly Task serving;
        internal readonly List<ControlDDecision> Rows = [];
        internal volatile int Status = 200;
        int logRequests;
        internal int LogRequests => Volatile.Read(ref logRequests);
        // CTRLD-07: the profile both endpoints use, its rule folder and its custom rules. ReadOnly answers changes
        // with Control D's 403 for a token that can only read; WriteStatus fails the next changes with that status.
        internal readonly Dictionary<string, (int Do, int Status, int? Group, string Comment)> Rules = new() { ["one.one.one.one"] = (3, 1, null, "") };
        internal volatile bool ReadOnly;
        internal volatile int WriteStatus = 200;
        internal volatile string LastWrite = "";
        // CTRLD-06: the profile's filters (the Ads filter's two levels are filters of their own), its service rules,
        // Control D's service catalog and the options the profile has on, with their values.
        internal readonly Dictionary<string, int> Filters = new() { ["ads_small"] = 0, ["ads_medium"] = 0, ["malware"] = 0, ["fixture_list"] = 1 };
        internal readonly Dictionary<string, (int Do, int Status)> Services = new() { ["example_social"] = (0, 1) };
        internal readonly Dictionary<string, string> Options = new() { ["ttl_blck"] = "30" };
        int writes;
        internal int Writes => Volatile.Read(ref writes);
        internal string Base { get; }

        internal FakeControlD()
        {
            listener.Start();
            Base = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            serving = Task.Run(Serve);
        }

        async Task Serve()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (Exception) when (stop.IsCancellationRequested) { return; }
                catch (SocketException) { return; }
                _ = Task.Run(() => Answer(client));
            }
        }

        async Task Answer(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string first = await reader.ReadLineAsync() ?? "", auth = ""; int length = 0;
                while (await reader.ReadLineAsync() is { Length: > 0 } line)
                {
                    if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) auth = line[14..].Trim();
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[15..].Trim(), out length);
                }
                var form = new char[Math.Clamp(length, 0, 65536)]; int got = 0;
                while (got < form.Length && await reader.ReadAsync(form, got, form.Length - got) is > 0 and var n) got += n;
                var parts = first.Split(' ');
                string method = parts.Length >= 1 ? parts[0] : "GET", target = parts.Length >= 2 ? parts[1] : "/";
                var (status, type, body) = method == "GET" ? Respond(target, auth) : Change(method, target, auth, new string(form, 0, got));
                var bytes = Encoding.UTF8.GetBytes(body);
                string head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n"
                    + (status == 429 ? "Retry-After: 120\r\n" : "") + "Connection: close\r\n\r\n";
                try { await stream.WriteAsync(Encoding.ASCII.GetBytes(head)); await stream.WriteAsync(bytes); }
                catch (IOException) { }
            }
        }

        (int, string, string) Respond(string target, string auth)
        {
            if (auth != "Bearer " + Token) return (401, "application/json", "{\"success\":false}");
            int q = target.IndexOf('?');
            string path = q < 0 ? target : target[..q];
            var query = (q < 0 ? "" : target[(q + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "");
            if (path == "/api/users") return (200, "application/json", "{\"success\":true,\"body\":{\"org\":{\"stats_endpoint\":\"fixture\"}}}");
            if (path == "/api/devices")
                return (200, "application/json", "{\"success\":true,\"body\":{\"devices\":[{\"PK\":\"fixturehome\",\"name\":\"Home PC\",\"profile\":{\"PK\":\"fixtureprofile\",\"name\":\"Home profile\"}},"
                    + "{\"PK\":\"fixturephone\",\"name\":\"Phone\",\"profile\":{\"PK\":\"fixtureprofile\",\"name\":\"Home profile\"}}]}}");
            if (path == "/api/profiles/fixtureprofile/groups")
                return (200, "application/json", "{\"success\":true,\"body\":{\"groups\":[{\"PK\":7,\"group\":\"Fixture folder\",\"action\":{\"status\":1}}]}}");
            if (path == "/api/profiles/fixtureprofile/rules/all")
            {
                var json = new StringBuilder("{\"success\":true,\"body\":{\"rules\":[");
                lock (Rules) json.AppendJoin(',', Rules.Select(r => $"{{\"PK\":\"{r.Key}\",\"order\":1,\"group\":{r.Value.Group ?? 0},\"comment\":\"{r.Value.Comment}\",\"action\":{{\"do\":{r.Value.Do},\"status\":{r.Value.Status}}}}}"));
                return (200, "application/json", json.Append("]}}").ToString());
            }
            if (Policy(path) is { } policy) return (200, "application/json", "{\"success\":true,\"body\":" + policy + "}");
            if (path != "/analytics/fixture/v2/activity-log/csv") return (404, "application/json", "{}");
            Interlocked.Increment(ref logRequests);
            if (Status != 200) return (Status, "application/json", "{\"success\":false}");
            long Ms(string key) => DateTimeOffset.Parse(query[key], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();
            long start = Ms("startTime"), end = Ms("endTime");
            string endpoint = query["endpointId"];
            ControlDDecision[] picked;
            lock (Rows) picked = Rows.Where(r => r.Endpoint == endpoint && r.At >= start && r.At <= end).OrderByDescending(r => r.At).Take(ControlDApi.Full).ToArray();
            var csv = new StringBuilder("timestamp,endpointId,question,rrType,action,trigger,triggerValue,answerCountryCode,answers,profileId\n");
            foreach (var r in picked)
                csv.Append(DateTimeOffset.FromUnixTimeMilliseconds(r.At).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append(',')
                    .Append(r.Endpoint).Append(',').Append(r.Domain).Append('.').Append(',').Append(r.Type).Append(',')
                    .Append(r.Action.ToString(CultureInfo.InvariantCulture)).Append(',').Append(r.Trigger).Append(',').Append(r.Value).Append(',')
                    .Append(r.Country).Append(',').Append(r.Answers).Append(',').Append(r.Profile).Append('\n');
            return (200, "text/csv", csv.ToString());
        }

        // CTRLD-06: the Policy view's reads, as Control D's API answers them (the body only).
        string Policy(string path)
        {
            const string P = "/api/profiles/fixtureprofile";
            lock (Rules)
            {
                string Level(string id, string title) => $"{{\"name\":\"{id}\",\"title\":\"{title}\",\"status\":{Filters[id]}}}";
                if (path == P + "/filters")
                    return "{\"filters\":[{\"PK\":\"ads\",\"name\":\"Ads & Trackers\",\"description\":\"Ads and tracking\",\"status\":0,\"options\":["
                        + Level("ads_small", "Relaxed") + "," + Level("ads_medium", "Balanced") + "]},"
                        + $"{{\"PK\":\"malware\",\"name\":\"Malware\",\"description\":\"Known malware domains\",\"status\":{Filters["malware"]}}}]}}";
                if (path == P + "/filters/external")
                    return $"{{\"filters\":[{{\"PK\":\"fixture_list\",\"name\":\"Fixture list\",\"description\":\"A third-party list\",\"status\":{Filters["fixture_list"]}}}]}}";
                if (path == P + "/services")
                    return "{\"services\":[" + string.Join(",", Services.Select(r => $"{{\"PK\":\"{r.Key}\",\"name\":\"{r.Key}\",\"category\":\"social\",\"action\":{{\"do\":{r.Value.Do},\"status\":{r.Value.Status}}}}}")) + "]}";
                if (path == "/api/services/categories")
                    return "{\"categories\":[{\"PK\":\"social\",\"name\":\"Social\"},{\"PK\":\"video\",\"name\":\"Video\"}]}";
                if (path == "/api/services/categories/social")
                    return "{\"services\":[{\"PK\":\"example_social\",\"name\":\"Example social\"},{\"PK\":\"example_chat\",\"name\":\"Example chat\",\"warning\":\"May break sign-in\"}]}";
                if (path == "/api/services/categories/video")
                    return "{\"services\":[{\"PK\":\"example_video\",\"name\":\"Example video\"}]}";
                if (path == "/api/profiles/options")
                    return "{\"options\":[{\"PK\":\"ai_malware\",\"title\":\"AI malware filter\",\"description\":\"Blocks domains a model flags\",\"type\":\"toggle\"},"
                        + "{\"PK\":\"ttl_blck\",\"title\":\"Block TTL\",\"description\":\"Seconds a blocked answer is kept\",\"type\":\"field\",\"default_value\":\"10\"}]}";
                if (path == "/api/profiles")
                    return "{\"profiles\":[{\"PK\":\"fixtureprofile\",\"name\":\"Home profile\",\"profile\":{\"opt\":{\"data\":["
                        + string.Join(",", Options.Select(o => $"{{\"PK\":\"{o.Key}\",\"value\":\"{o.Value}\"}}")) + "]},\"da\":{\"do\":1,\"status\":1}}}]}";
            }
            return null;
        }

        // CTRLD-06: PUT switches a filter (or one of its levels), a service rule or an option.
        (int, string, string)? PolicyChange(string method, string target, string body)
        {
            const string P = "/api/profiles/fixtureprofile/";
            if (method != "PUT" || !target.StartsWith(P, StringComparison.Ordinal) || target.StartsWith(P + "rules", StringComparison.Ordinal)) return null;
            var fields = body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
            string rest = target[P.Length..]; int status = fields.TryGetValue("status", out var st) && int.TryParse(st, out int v) ? v : -1;
            var ok = (200, "application/json", "{\"success\":true,\"body\":{}}"); var bad = (400, "application/json", "{\"success\":false,\"error\":{\"message\":\"Bad change\",\"code\":40000}}");
            lock (Rules)
            {
                if (rest.StartsWith("filters/filter/", StringComparison.Ordinal) && status is 0 or 1)
                {
                    string id = rest["filters/filter/".Length..];
                    if (id == "ads") { Filters["ads_small"] = Filters["ads_medium"] = 0; return ok; }
                    if (!Filters.ContainsKey(id)) return (404, "application/json", "{\"success\":false}");
                    if (id.StartsWith("ads_", StringComparison.Ordinal) && status == 1) Filters["ads_small"] = Filters["ads_medium"] = 0;
                    Filters[id] = status; return ok;
                }
                if (rest.StartsWith("services/", StringComparison.Ordinal) && status is 0 or 1 && int.TryParse(fields.GetValueOrDefault("do"), out int does))
                { Services[rest["services/".Length..]] = (does, status); return ok; }
                if (rest.StartsWith("options/", StringComparison.Ordinal) && status is 0 or 1)
                {
                    string id = rest["options/".Length..];
                    if (status == 0) Options.Remove(id); else Options[id] = fields.GetValueOrDefault("value") ?? Options.GetValueOrDefault(id) ?? "";
                    return ok;
                }
            }
            return bad;
        }

        // CTRLD-07: POST adds rules, PUT changes existing ones (a missing group keeps the rule's folder), DELETE removes one.
        (int, string, string) Change(string method, string target, string auth, string body)
        {
            if (auth != "Bearer " + Token) return (401, "application/json", "{\"success\":false}");
            Interlocked.Increment(ref writes); LastWrite = method + " " + target;
            if (ReadOnly) return (403, "application/json", "{\"success\":false,\"error\":{\"message\":\"Insufficient permissions\",\"code\":40301}}");
            if (WriteStatus != 200) return (WriteStatus, "application/json", "{\"success\":false,\"error\":{\"message\":\"Fixture failure\",\"code\":50000}}");
            if (PolicyChange(method, target, body) is { } policyChange) return policyChange;
            const string Root = "/api/profiles/fixtureprofile/rules";
            lock (Rules)
            {
                if (method == "DELETE" && target.StartsWith(Root + "/", StringComparison.Ordinal))
                    return Rules.Remove(Uri.UnescapeDataString(target[(Root.Length + 1)..])) ? (200, "application/json", "{\"success\":true,\"body\":[]}") : (404, "application/json", "{\"success\":false}");
                if (target != Root || method is not ("POST" or "PUT")) return (404, "application/json", "{\"success\":false}");
                var fields = body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
                    .Select(p => (Key: Uri.UnescapeDataString(p[0].Replace('+', ' ')), Value: p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "")).ToArray();
                string Field(string key) => fields.FirstOrDefault(f => f.Key == key).Value;
                string host = Field("hostnames[]") ?? "";
                bool exists = Rules.TryGetValue(host, out var old);
                if (host.Length == 0 || exists != (method == "PUT") || !int.TryParse(Field("do"), out int does) || !int.TryParse(Field("status"), out int status))
                    return (400, "application/json", "{\"success\":false,\"error\":{\"message\":\"Bad rule\",\"code\":40000}}");
                int? group = int.TryParse(Field("group"), out int g) ? g : exists ? old.Group : null;
                Rules[host] = (does, status, group, Field("comment") ?? "");
                return (200, "application/json", "{\"success\":true,\"body\":{\"rules\":[]}}");
            }
        }

        public void Dispose()
        {
            stop.Cancel(); listener.Stop();
            try { serving.Wait(2000); } catch (AggregateException) { }
        }
    }

    // CTRLD-07, CTRLD-09: changes from a row against the fake Control D. The decision is Protect's pill; its menu's Allow,
    // Block and Remove rule apply at once (a read-only token, a failed change, a redirect rule, nothing to change), and
    // Edit rule… is reviewed (folder and comment, a rule changed between review and Apply).
    async Task VerifyControlD187(Action<bool, string> check, Func<Task> settle, FakeControlD fake)
    {
        var rows = performance.ControlDRowsForVerification;
        ControlDRow plain = rows.First(r => r.Domain == "example.com"), redirect = rows.First(r => r.Domain == "one.one.one.one");
        var menu = performance.ControlDMenuForVerification(plain);
        check(menu.Select(m => m.Header).SequenceEqual(["Allow", "Block", "Edit rule…"]) && menu.All(m => m.Enabled)
            && menu[0].Checked == (plain.Class == 1) && menu[1].Checked == (plain.Class == 0) && !menu[2].Checked
            && performance.ControlDMenuForVerification(redirect).Any(m => m.Header == "Remove rule"),
            "CTRLD-09 the decision pill's menu is Protect's: Allow and Block with the decision checked, Edit rule…, and Remove rule when a custom rule decided: "
            + string.Join(", ", menu.Select(m => m.Header + (m.Checked ? " (checked)" : ""))));
        check(plain.DecisionState == (plain.Class switch { 0 => "blocked", 1 => "allowed", 2 => "redirected", _ => "failed" }) && redirect.DecisionState == "redirected"
            && performance.ControlDColumnsForVerification.SequenceEqual(["Time", "Domain", "Decision", "Reason", "App", "Country", "Answers"]),
            "CTRLD-09 the decision is a pill tinted by its decision, and the … column is gone: " + string.Join(", ", performance.ControlDColumnsForVerification));
        int windows = 0; string[] seenFolders = [];
        (int, int, int?, string)? Rule(string host) { lock (fake.Rules) return fake.Rules.TryGetValue(host, out var r) ? r : null; }
        try
        {
            // Allow, Block and Remove never open the review window.
            ControlDChangeWindow.ShownForVerification = window => { windows++; return Task.CompletedTask; };
            // A token that can only read: Control D refuses, nothing changes and the menu says a Write token is needed.
            fake.ReadOnly = true; int writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "block"); await settle();
            var result = performance.ControlDChangeResultForVerification;
            var denied = performance.ControlDMenuForVerification(plain);
            check(result.Text == "Write token needed" && result.Tone == "TransferWarn" && fake.Writes == writes + 1 && Rule("example.com") == null
                && denied[0].Header.StartsWith("Write token needed", StringComparison.Ordinal) && denied.All(m => !m.Enabled) && windows == 0,
                "CTRLD-07 with a token that can only read, Control D's refusal is shown once and the menu says Write token needed: " + result.Text + " | " + result.Note);
            CaptureNetwork("10c-controld-write-needed");
            // Saving a token clears the state; Block applies at once with POST and is read back.
            ControlDApi.SaveToken(FakeControlD.Token); fake.ReadOnly = false; writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "block"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(performance.ControlDMenuForVerification(plain).All(m => m.Enabled) && result.Text == "Confirmed" && result.Tone == "NetworkAllowed" && fake.Writes == writes + 1
                && fake.LastWrite == "POST /api/profiles/fixtureprofile/rules" && Rule("example.com") is (0, 1, null, "") && windows == 0,
                "CTRLD-09 Block in the pill's menu adds the rule at once, without a review window, confirmed from the read-back: " + result.Note);
            // S207: the row shows the rule now in force, the logged decision in its tooltip.
            var blockedRow = performance.ControlDRowsForVerification.First(r => r.Domain == "example.com");
            check(blockedRow is { Class: 0, Decision: "Blocked", DecisionState: "blocked" } && blockedRow.Reason == "Custom rule (changed in Pathweft)" && blockedRow.DecisionTip.Contains("Logged ")
                && performance.ControlDMenuForVerification(blockedRow).Any(m => m.Header == "Remove rule"),
                "CTRLD-09 after a confirmed Block the domain's row shows Blocked by the custom rule, with the logged decision in its tooltip: " + blockedRow.Decision + " | " + blockedRow.DecisionTip);
            // Nothing to change: Block again sends nothing.
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "block"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(result.Text == "Nothing to change" && fake.Writes == writes, "CTRLD-09 Block on a domain already blocked sends nothing: " + result.Note);
            // Edit rule…: reviewed; allow, in the folder, with a comment; applied with PUT.
            ControlDChangeWindow.ShownForVerification = async window =>
            {
                windows++; seenFolders = window.FoldersForVerification;
                window.EditForVerification(1, true, 7, "fixture note");
                HiddenTrialPresentation.Prepare(window); window.Show(); await settle();
                CaptureNetwork("10b-controld-review", window.Content as FrameworkElement);
                await window.ApplyForVerification(); window.Close();
            };
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "edit"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(windows == 1 && seenFolders.SequenceEqual(["No folder", "Fixture folder"]) && result.Text == "Confirmed" && fake.Writes == writes + 1
                && fake.LastWrite == "PUT /api/profiles/fixtureprofile/rules" && Rule("example.com") is (1, 1, 7, "fixture note"),
                "CTRLD-07 Edit rule… opens the review and changes the action, folder and comment with PUT: " + result.Note);
            // Changed at Control D between the review and Apply: refused, nothing written.
            ControlDChangeWindow.ShownForVerification = window => { lock (fake.Rules) fake.Rules["example.com"] = (0, 1, 7, "fixture note"); window.EditForVerification(1, false, 7, "fixture note"); return window.ApplyForVerification(); };
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "edit"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(result.Text == "Not applied" && result.Note.Contains("changed at Control D since the review") && fake.Writes == writes && Rule("example.com") is (0, 1, 7, "fixture note"),
                "CTRLD-07 a rule changed at Control D between the review and Apply is refused and nothing is written: " + result.Note);
            ControlDChangeWindow.ShownForVerification = window => { windows++; return Task.CompletedTask; };
            int reviewed = windows;
            // A change that fails is shown as not confirmed and is not repeated; Allow keeps the folder and comment.
            fake.WriteStatus = 500; writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "allow"); await settle();
            result = performance.ControlDChangeResultForVerification; fake.WriteStatus = 200;
            check(result.Text == "Not confirmed" && result.Tone == "RiskHigh" && result.Note.Contains("does not try again") && fake.Writes == writes + 1 && Rule("example.com") is (0, 1, 7, "fixture note"),
                "CTRLD-07 a failed change is shown as not confirmed and sent once: " + result.Note);
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "allow"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(result.Text == "Confirmed" && fake.Writes == writes + 1 && Rule("example.com") is (1, 1, 7, "fixture note"),
                "CTRLD-09 Allow switches the rule to allow at once and keeps its folder and comment: " + result.Note);
            var allowedRow = performance.ControlDRowsForVerification.First(r => r.Domain == "example.com");
            check(allowedRow is { Class: 1, Decision: "Allowed", DecisionState: "allowed" } && performance.ControlDMenuForVerification(allowedRow)[0].Checked,
                "CTRLD-09 after a confirmed Allow the domain's row shows Allowed, with Allow checked in its menu: " + allowedRow.Decision + " | " + allowedRow.DecisionTip);
            // Remove rule: DELETE at once, read back as gone.
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(plain, "remove"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(result.Text == "Confirmed" && fake.LastWrite == "DELETE /api/profiles/fixtureprofile/rules/example.com" && fake.Writes == writes + 1 && Rule("example.com") == null,
                "CTRLD-09 Remove rule deletes the domain's rule at once and reads it back as gone: " + result.Note);
            var removedRow = performance.ControlDRowsForVerification.First(r => r.Domain == "example.com");
            check(removedRow.Class == plain.Class && removedRow.Reason == plain.Reason && removedRow.Logged == null,
                "CTRLD-09 after Remove rule the row shows the decision Control D logged again: " + removedRow.Decision + " | " + removedRow.Reason);
            // A redirect rule is changed in Control D, not here.
            writes = fake.Writes;
            await performance.ControlDChangeForVerification(redirect, "block"); await settle();
            result = performance.ControlDChangeResultForVerification;
            check(result.Text == "Not applied" && result.Note.Contains("spoofs or redirects") && fake.Writes == writes && Rule("one.one.one.one") is (3, 1, null, ""),
                "CTRLD-07 a redirect rule is not changed by Pathweft: " + result.Note);
            await performance.ControlDChangeForVerification(plain, "block"); await settle();
            check(windows == reviewed && performance.ControlDStatusForVerification.Pills.Contains("Confirmed"), "CTRLD-07 the last change's outcome shows as a chip in the tab's status line, with no review window for Block, Allow or Remove");
            CaptureNetwork("10d-controld-pills");
            // S207: the rows now show the rule in force, so put the fixture back for the Explorer and Map checks, which
            // count the decisions Control D logged.
            await performance.ControlDChangeForVerification(plain, "remove"); await settle();
            check(performance.ControlDRowsForVerification.First(r => r.Domain == "example.com").Logged == null && Rule("example.com") == null,
                "CTRLD-09 the fixture's rule is removed again and the rows show the logged decisions");
        }
        finally { ControlDChangeWindow.ShownForVerification = null; fake.ReadOnly = false; fake.WriteStatus = 200; }
    }

    // CTRLD-06 (S186): the Explorer, the Map and the Policy view against the fake Control D: the Home PC endpoint over 24 hours.
    async Task VerifyControlD186(Action<bool, string> check, Func<Task> settle, FakeControlD fake)
    {
        string Pills() => string.Join(", ", performance.ControlDToolbarForVerification);
        // Explorer: the decisions grouped, with Group by and Export in the toolbar.
        performance.ControlDModeForVerification(1); await settle();
        var bar = performance.ControlDToolbarForVerification;
        var byDomain = performance.ControlDGroupsForVerification;
        var example = byDomain.FirstOrDefault(g => g.Key == "example.com");
        check(performance.ControlDBarFitsForVerification, "CTRLD-06 the Explorer toolbar's search, pills, Group by, Export, endpoint and range sit side by side without overlapping: " + performance.ControlDBarLayoutForVerification);
        var decisionButtons = performance.ControlDDecisionButtonsForVerification;
        bool decisionsIconOnly = decisionButtons.Length == 4 && decisionButtons.All(b =>
            !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))
            && b.ToolTip is string { Length: > 0 }
            && b.Content is StackPanel { Children.Count: 1 } sp && sp.Children[0] is TextBlock);
        var decisionPill = performance.ControlDDecisionPillForVerification;
        var chipsRow = performance.ControlDChipsRowForVerification;
        bool onChipsRow = ReferenceEquals(decisionPill.Parent, chipsRow) && decisionPill.Visibility == Visibility.Visible;
        double pillRight = decisionPill.TranslatePoint(new Point(decisionPill.ActualWidth, 0), chipsRow).X;
        check(decisionsIconOnly && onChipsRow && Math.Abs(chipsRow.ActualWidth - pillRight) <= 2,
            $"NET-101 the Control D decision pill is icon-only, named, on the chips row and right-aligned with the table ({decisionsIconOnly}, {onChipsRow}, {pillRight:0}/{chipsRow.ActualWidth:0})");
        check(bar.SequenceEqual([true, false, true, true, true]) && example is { Questions: 3, Allowed: 3, Blocked: 0, Domains: 1 } && byDomain.Sum(g => g.Questions) == performance.ControlDRowsForVerification.Sum(r => r.Count),
            "CTRLD-06 Explorer groups the shown decisions by domain, with their questions per decision; Group by and Export show: " + Pills() + " | " + example?.Tip);
        performance.ControlDGroupByForVerification(3); await settle();
        var byCountry = performance.ControlDGroupsForVerification;
        var us = byCountry.FirstOrDefault(g => g.Key == "US"); var au = byCountry.FirstOrDefault(g => g.Key == "AU");
        string csv = performance.ControlDCsvForVerification;
        check(us is { Questions: 4, Allowed: 4, Domains: 2 } && au is { Questions: 1, Redirected: 1 } && us.Name.Contains("(US)")
            && csv.StartsWith("Country,Questions,Allowed,Blocked,Redirected,Failed,Domains,Last asked\r\n", StringComparison.Ordinal) && csv.Contains("\r\nUS,4,4,0,0,0,2,") && csv.Contains("\r\nAU,1,0,0,1,0,1,"),
            "CTRLD-06 Explorer groups by country, and Export writes the groups as CSV: " + us?.Tip + " | " + au?.Tip);
        CaptureNetwork("10g-controld-explorer");
        performance.ControlDDoubleClickForVerification(us); await settle();
        var drilled = performance.ControlDRowsForVerification;
        check(performance.ControlDSearchTextForVerification == "country:US" && drilled.Length == 2 && drilled.All(r => r.Country == "US") && !performance.ControlDToolbarForVerification[3],
            "CTRLD-06 a double-click on a group opens the Log searched for it: " + performance.ControlDSearchTextForVerification + ", " + drilled.Length + " rows");
        performance.ControlDSearchForVerification(""); performance.ControlDGroupByForVerification(0);
        // Map: the countries the answers point to, with their list.
        performance.ControlDModeForVerification(2); await settle();
        var countries = performance.ControlDCountriesForVerification; var map = performance.ControlDMapForVerification;
        var mapUs = map.Countries.FirstOrDefault(c => c.Code == "US");
        string tip = mapUs == null ? "" : map.Describe("US", mapUs);
        check(countries.Select(c => c.Key).SequenceEqual(["US", "AU"]) && countries[0].Top == "example.com, dns.google" && map.Countries.Length == 2
            && mapUs is { In: 4, Hosts: 2 } && tip.Contains("4 questions · 2 domains") && tip.Contains("example.com"),
            "CTRLD-06 Map shows the answers' countries on the map and in the list, with their busiest domains: " + string.Join(", ", countries.Select(c => c.Name + " " + c.Questions)) + " | " + tip.Replace('\n', ' '));
        CaptureNetwork("10h-controld-map");
        // Policy: the profile's filters, services, options and rules, switched at Control D and read back.
        lock (fake.Rules) fake.Rules["policy.example.com"] = (0, 1, 7, "fixture policy");
        performance.ControlDModeForVerification(3); await settle(); await performance.ControlDPolicyLoadForVerification; await settle();
        bar = performance.ControlDToolbarForVerification;
        var narrow = performance.ControlDLabelsForRoomForVerification(200);
        var wide = performance.ControlDLabelsForRoomForVerification(2000);
        performance.ControlDRefitForVerification(); await settle();
        check(!narrow && wide, "CTRLD-06 a narrow Policy toolbar shows the section pill's icons only and the labels return when there is room: " + narrow + ", " + wide);
        var filters = performance.ControlDPolicyRowsForVerification;
        ControlDPolicyRow Policy(string name) => performance.ControlDPolicyRowsForVerification.FirstOrDefault(r => r.Name == name);
        var status = performance.ControlDStatusForVerification;
        check(bar.SequenceEqual([false, true, false, false, false]) && filters.Select(f => f.Name + "=" + f.State).SequenceEqual(["Fixture list=On", "Ads & Trackers=Off", "Malware=Off"])
            && Policy("Fixture list")?.Group == "Third-party" && status.Pills.Contains("Profile Home profile") && status.Pills.Contains("Used by 2 endpoints") && status.Pills.Contains("Default: Bypassed")
            && status.Pills.Contains("1 of 3 filters on"),
            "CTRLD-06 Policy lists the profile's filters, what is on first, with the profile's chips: " + string.Join(", ", filters.Select(f => f.Name + "=" + f.State)) + " | " + string.Join(", ", status.Pills));
        // The Profile view picks a profile, not a device: the device picker hides there, and the profile picker hides
        // with one profile (both fixture endpoints use the same one).
        var choices = ControlDApi.ProfileChoices([("pc", "PC", "p1", "Hardened"), ("tab", "Tab", "p2", "Kids"), ("phone", "Phone", "p1", "Hardened"), ("tv", "TV", "p3", null)], "phone");
        check(!performance.ControlDEndpointShownForVerification && !performance.ControlDProfileShownForVerification
            && choices.Select(c => c.Name + ":" + c.Endpoint + ":" + string.Join("+", c.Endpoints)).SequenceEqual(["Hardened:phone:PC+Phone", "Kids:tab:Tab", "p3:tv:TV"]),
            "CTRLD-06 Profile view: a profile picker instead of the device picker, every profile with the devices using it, the main device's first: "
            + string.Join(", ", choices.Select(c => c.Name + ":" + c.Endpoint + ":" + string.Join("+", c.Endpoints))));
        var adsMenu = performance.ControlDPolicyMenuForVerification(Policy("Ads & Trackers"));
        string appliesTo = performance.ControlDPolicyMenuAppliesForVerification(Policy("Ads & Trackers"));
        check(appliesTo != null && appliesTo.StartsWith("Applies to ", StringComparison.Ordinal) && appliesTo.Contains("(profile ", StringComparison.Ordinal),
            "CTRLD-14 a policy switch's menu first names the devices using the profile and the profile: " + appliesTo);
        check(adsMenu.Select(m => m.Header).SequenceEqual(["Relaxed", "Balanced", "Off"]) && adsMenu.All(m => m.Enabled) && adsMenu[2].Checked,
            "CTRLD-06 a filter with levels offers its levels and Off, with the current one checked: " + string.Join(", ", adsMenu.Select(m => m.Header + (m.Checked ? " (checked)" : ""))));
        int writes = fake.Writes;
        await performance.ControlDPolicyChangeForVerification(Policy("Ads & Trackers"), "Balanced"); await performance.ControlDPolicyLoadForVerification; await settle();
        var result = performance.ControlDChangeResultForVerification;
        check(result.Text == "Confirmed" && fake.Writes == writes + 1 && fake.LastWrite == "PUT /api/profiles/fixtureprofile/filters/filter/ads_medium" && fake.Filters["ads_medium"] == 1
            && Policy("Ads & Trackers")?.State == "Balanced",
            "CTRLD-06 picking a filter's level switches it at Control D at once and reads it back: " + result.Note);
        CaptureNetwork("10i-controld-policy");
        // Changed at Control D since it was shown: refused, nothing written.
        var malware = Policy("Malware"); lock (fake.Rules) fake.Filters["malware"] = 1; writes = fake.Writes;
        await performance.ControlDPolicyChangeForVerification(malware, "On"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        check(result.Text == "Not applied" && result.Note.Contains("changed at Control D since it was shown") && fake.Writes == writes && Policy("Malware")?.State == "On",
            "CTRLD-06 a switch changed at Control D since it was shown is refused, nothing is written and the view reads it again: " + result.Note);
        // A token that can only read: Control D refuses once and every switch says a Write token is needed.
        fake.ReadOnly = true; writes = fake.Writes;
        await performance.ControlDPolicyChangeForVerification(Policy("Malware"), "Off"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        var denied = performance.ControlDPolicyMenuForVerification(Policy("Malware"));
        check(result.Text == "Write token needed" && fake.Writes == writes + 1 && fake.Filters["malware"] == 1 && denied[0].Header.StartsWith("Write token needed", StringComparison.Ordinal) && denied.All(m => !m.Enabled),
            "CTRLD-06 with a token that can only read, the refusal shows once and the switches say Write token needed: " + result.Note);
        ControlDApi.SaveToken(FakeControlD.Token); fake.ReadOnly = false;
        // Services: Control D's whole catalog by category, the profile's rule as the pill.
        performance.ControlDSectionForVerification(1); await settle();
        var services = performance.ControlDPolicyRowsForVerification;
        check(services.Length == 3 && services[0].Name == "Example social" && services[0].State == "Blocked" && services[0].Group == "Social" && Policy("Example chat")?.Detail == "May break sign-in" && Policy("Example video")?.State == "Off",
            "CTRLD-06 Services lists Control D's catalog with the profile's rules first: " + string.Join(", ", services.Select(r => r.Name + "=" + r.State + " (" + r.Group + ")")));
        writes = fake.Writes;
        await performance.ControlDPolicyChangeForVerification(Policy("Example social"), "Bypass"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        check(result.Text == "Confirmed" && fake.Writes == writes + 1 && fake.Services["example_social"] == (1, 1) && Policy("Example social")?.State == "Bypassed",
            "CTRLD-06 Bypass on a service switches its rule at Control D and reads it back: " + result.Note);
        // Options: a switch and a value.
        performance.ControlDSectionForVerification(2); await settle();
        var ttl = Policy("Block TTL");
        check(ttl is { State: "On: 30", Editable: true, Value: "30" } && Policy("AI malware filter") is { State: "Off", Editable: false },
            "CTRLD-06 Options lists Control D's options with the profile's values: " + string.Join(", ", performance.ControlDPolicyRowsForVerification.Select(r => r.Name + "=" + r.State)));
        await performance.ControlDPolicyValueForVerification(ttl, "60"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        check(result.Text == "Confirmed" && fake.Options.GetValueOrDefault("ttl_blck") == "60" && Policy("Block TTL")?.State == "On: 60",
            "CTRLD-06 Enter in an option's value sets it at Control D and reads it back: " + result.Note);
        await performance.ControlDPolicyChangeForVerification(Policy("AI malware filter"), "On"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        check(result.Text == "Confirmed" && fake.Options.ContainsKey("ai_malware") && Policy("AI malware filter")?.State == "On", "CTRLD-06 an option's switch turns it on at Control D: " + result.Note);
        // Rules: the profile's custom rules with their folder; Off keeps the rule, switched off.
        performance.ControlDSectionForVerification(3); await settle();
        var rule = Policy("policy.example.com");
        (string Header, bool Enabled, bool Checked)[] ruleMenu = rule == null ? [] : performance.ControlDPolicyMenuForVerification(rule);
        check(rule is { State: "Blocked", Group: "Fixture folder", Detail: "fixture policy" } && ruleMenu.Select(m => m.Header).SequenceEqual(["Block", "Allow", "Off", "Edit rule…", "Remove rule"]) && ruleMenu[0].Checked
            && performance.ControlDPolicyMenuForVerification(Policy("one.one.one.one")).Single().Header.Contains("spoofs or redirects"),
            "CTRLD-06 Rules lists the custom rules with their folder and comment, and the rule's pill menu: " + rule?.State + " | " + string.Join(", ", ruleMenu.Select(m => m.Header)));
        writes = fake.Writes;
        await performance.ControlDPolicyChangeForVerification(rule, "Off"); await performance.ControlDPolicyLoadForVerification; await settle();
        result = performance.ControlDChangeResultForVerification;
        (int, int, int?, string)? after; lock (fake.Rules) after = fake.Rules.TryGetValue("policy.example.com", out var found) ? found : null;
        check(result.Text == "Confirmed" && fake.Writes == writes + 1 && after is (0, 0, 7, "fixture policy") && Policy("policy.example.com")?.State == "Off",
            "CTRLD-06 Off keeps a rule but switches it off at Control D, keeping its folder and comment: " + result.Note);
        performance.ControlDSearchForVerification("policy"); await settle();
        check(performance.ControlDPolicyRowsForVerification.Select(p => p.Name).SequenceEqual(["policy.example.com"]), "CTRLD-06 the search filters the Policy view");
        performance.ControlDSearchForVerification(""); performance.ControlDSectionForVerification(0);
        lock (fake.Rules) fake.Rules.Remove("policy.example.com");
        performance.ControlDModeForVerification(0); await settle(); await performance.ControlDLoadForVerification; await settle();
        check(performance.ControlDToolbarForVerification.SequenceEqual([true, false, true, false, false]) && performance.ControlDRowsForVerification.Length > 0, "CTRLD-06 Log returns to the decisions and their graph");
    }

    // CTRLD-01..05: Settings, the widget, the collection, the tab and the app names, against the fake
    // Control D and the fake network service (its hosts name the apps). A test-only Credential Manager
    // target holds the token and is deleted afterwards; the real API and token are never touched.
    async Task VerifyControlD185(Action<bool, string> check, Func<Task> settle, FakeNetworkService network)
    {
        var realTarget = ControlDApi.TokenTarget; var realApi = ControlDApi.ApiBase; var realAnalytics = ControlDApi.AnalyticsBase; var realNow = ControlDCollector.Now;
        bool realOn = Settings.ControlD; string realEndpoint = Settings.ControlDEndpoint; int realDays = Settings.ControlDDays;
        using var fake = new FakeControlD();
        ControlDApi.TokenTarget = "Pathweft/ControlD/Test/" + Guid.NewGuid().ToString("N");
        ControlDApi.ApiBase = new Uri(fake.Base + "api/");
        ControlDApi.AnalyticsBase = instance => new Uri(fake.Base + "analytics/" + instance + "/");
        ControlDCollector.Manual = true;
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()); long n = start.ToUnixTimeSeconds();
        ControlDCollector.Now = () => start;
        void Add(long at, string endpoint, string domain, string type, int action, string trigger = "", string value = "", string country = "", string answers = "")
        { lock (fake.Rows) fake.Rows.Add(new(at * 1000, endpoint, domain, type, action, trigger, value, country, answers, "fixtureprofile")); }
        Add(n - 30, "fixturehome", "example.com", "A", 1, "default", "", "US", "192.0.2.5");
        Add(n - 31, "fixturehome", "example.com", "AAAA", 1, "default", "", "", "2001:db8::5");
        Add(n - 35, "fixturehome", "example.com", "A", 1, "default", "", "US", "192.0.2.5");
        Add(n - 80, "fixturehome", "folder.example.com", "A", 1, "grule");
        Add(n - 40, "fixturehome", "ads.example.net", "A", 0, "filter", "ads_small");
        Add(n - 50, "fixturehome", "dns.google", "A", 1, "default", "", "US", "8.8.8.8");
        Add(n - 55, "fixturehome", "one.one.one.one", "AAAA", 2, "custom", "*.one.one.one.one", "AU", "2001:db8::1");
        Add(n - 60, "fixturehome", "unseen.example.org", "A", -1);
        Add(n - 70, "fixturehome", "tracker.example.com", "A", 0, "service", "example_social");
        for (int i = 0; i < 1500; i++) Add(n - 3000 + i, "fixturehome", $"bulk{i}.example.com", "A", 1, "default");
        for (int i = 0; i < 1001; i++) Add(n - 5000, "fixturehome", "burst.example.com", "A", 1, "default");
        Add(n - 3 * 86400, "fixturehome", "older.example.com", "A", 1, "default");
        Add(n - 100, "fixturephone", "phone.example.com", "A", 1, "default");
        Add(n - 3 * 3600, "fixturephone", "earlier.example.com", "A", 1, "default");
        // CTRLD-12: the network monitor's lookups: one app looked up the blocked ads name, two apps the tracker (ambiguous), the
        // failed name only as AAAA (another record type), and the phone's name on this PC too (provider-only rows of another device).
        lock (network.LookupSpans)
        {
            network.LookupSpans.Add((24, "ads.example.net", "A", "zero", n - 41, n - 40, 1));
            network.LookupSpans.Add((24, "tracker.example.com", "A", "zero", n - 71, n - 70, 1));
            network.LookupSpans.Add((42, "tracker.example.com", "A", "zero", n - 70, n - 70, 1));
            network.LookupSpans.Add((24, "unseen.example.org", "AAAA", "failed", n - 60, n - 60, 1));
            network.LookupSpans.Add((24, "phone.example.com", "A", "answered", n - 100, n - 100, 1));
        }
        static string Shared(string path)
        {
            if (!File.Exists(path)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1); return reader.ReadToEnd();
        }
        static int Sum(int[,] slots) { int total = 0; foreach (int v in slots) total += v; return total; }
        var settings = new SettingsWindow(this); HiddenTrialPresentation.Prepare(settings);
        try
        {
            Settings.ControlD = false; Settings.ControlDDays = 1; Settings.ControlDEndpoint = "";
            // CTRLD-01: Settings > Services.
            settings.Show(); settings.Body.Visibility = Visibility.Visible; settings.ShowPage(SettingsWindow.SettingsPage.ControlD); await settle();
            // SERVICES-06: the token field and the two choices use the settings' styles, and the token's buttons share its row
            {
                var tokenAt = settings.ControlDToken.TranslatePoint(new Point(0, settings.ControlDToken.ActualHeight / 2), settings);
                var checkAt = settings.ControlDCheck.TranslatePoint(new Point(0, settings.ControlDCheck.ActualHeight / 2), settings);
                check(ReferenceEquals(settings.ControlDToken.Style, settings.FindResource("SettingsSecret")) && ReferenceEquals(settings.ControlDEndpointBox.Style, settings.FindResource("PreviewClipCombo"))
                    && ReferenceEquals(settings.ControlDDaysBox.Style, settings.FindResource("PreviewClipCombo")) && Math.Abs(tokenAt.Y - checkAt.Y) < 4 && checkAt.X > tokenAt.X + settings.ControlDToken.ActualWidth,
                    $"SERVICES-06 Control D's token field and choices use the settings' look and Save, Remove and Check sit on the token's row (token y {tokenAt.Y:0}, Check y {checkAt.Y:0})");
            }
            check(settings.ControlDChipsForVerification.SequenceEqual(["No token"]) && settings.ControlDEndpointsForVerification.Length == 0,
                "CTRLD-01 Control D starts off, with no token and no endpoints until checked: " + string.Join(", ", settings.ControlDChipsForVerification));
            settings.ControlDSaveForVerification("fixture-wrong-token"); await settings.ControlDCheckWork; await settle();
            var denied = settings.ControlDChipsForVerification;
            check(denied.Contains("Token saved") && denied.Contains("Control D refused the token") && settings.ControlDTokenBoxForVerification.Length == 0,
                "CTRLD-01 a token Control D refuses is saved, Check shows the refusal and the box is cleared: " + string.Join(", ", denied));
            settings.ControlDSaveForVerification(FakeControlD.Token); await settings.ControlDCheckWork; await settle();
            var chips = settings.ControlDChipsForVerification;
            string file = Shared(Settings.FilePath), store = Shared(ControlDStore.FilePath) + Shared(ControlDStore.FilePath + "-wal");
            check(chips.SequenceEqual(["Token saved", "Analytics region: fixture", "2 endpoints", "Choose which endpoint is this PC"]) && settings.ControlDEndpointBox.SelectedItem == null && settings.ControlDEndpointsForVerification.SequenceEqual(["Home PC", "Phone"]),
                "CTRLD-01 Check shows the account's region and endpoint count as chips and fills the endpoint picker: " + string.Join(", ", chips) + " | " + string.Join(", ", settings.ControlDEndpointsForVerification));
            settings.ControlDEndpointBox.SelectedIndex = 0; await settle(); // PC-26: the user says which one this PC is
            file = Shared(Settings.FilePath);
            check(RemoteCredentials.Read(ControlDApi.TokenTarget) == FakeControlD.Token && settings.ControlDTokenBoxForVerification.Length == 0 && file.Contains("controld.endpoint=fixturehome") && settings.ControlDChipsForVerification.Length == 3
                && !file.Contains(FakeControlD.Token) && !store.Contains(FakeControlD.Token),
                "CTRLD-01 the token is read back from Credential Manager and is in neither the settings file nor controld.db");
            settings.ControlDRemoveForVerification(); await settle();
            check(RemoteCredentials.Read(ControlDApi.TokenTarget) == null && settings.ControlDChipsForVerification.FirstOrDefault() == "No token",
                "CTRLD-01 Remove deletes the token from Credential Manager");
            settings.ControlDSaveForVerification(FakeControlD.Token); await settings.ControlDCheckWork; await settle();
            // CTRLD-02: the widget shows with the setting and a saved token.
            var card = performance.ControlDCardForVerification;
            check(card.Visibility != Visibility.Visible && performance.NetworkCardsForVerification.Columns == 3, "CTRLD-02 no Control D widget while Control D is off");
            settings.ControlDToggleForVerification(true); await settle();
            check(Settings.ControlD && card.Visibility == Visibility.Visible && performance.NetworkCardsForVerification.Columns == 4,
                "CTRLD-02 turning Control D on with a saved token shows the fourth widget");
            var widgetNames = performance.NetworkCardsForVerification.Children.OfType<Button>().Where(w => w.Visibility == Visibility.Visible).Select(w => System.Windows.Automation.AutomationProperties.GetName(w)).ToArray();
            check(widgetNames.Length == 4 && widgetNames[2] == "Control D" && widgetNames[3].StartsWith("Network Scanner", StringComparison.Ordinal),
                "CTRLD-02 the Control D widget sits left of Network Scanner: " + string.Join(", ", widgetNames));
            settings.ShowControlDSectionForVerification(); await settle();
            CaptureNetwork("10a-controld-settings", settings.Content as FrameworkElement);
        }
        finally { settings.Close(); }
        try
        {
            // CTRLD-03: collection rounds until nothing is left to read.
            int rounds = 1;
            await ControlDCollector.RoundAsync(CancellationToken.None);
            await performance.ControlDCardLoadForVerification; performance.ShowControlDCardForVerification();
            await performance.ControlDCardLoadForVerification; await settle();
            string catching = performance.ControlDCardTextForVerification;
            check(ControlDCollector.State().Pending > 0 && catching.Contains("so far · still reading the last 24 hours"),
                "CTRLD-02 while windows of the last 24 hours are still to read, the widget says it is catching up: " + catching);
            while (ControlDCollector.State().Pending > 0 && rounds < 300) { await ControlDCollector.RoundAsync(CancellationToken.None); rounds++; }
            int requests = fake.LogRequests;
            ControlDDecision[] home, phone; (long Start, long End)[] gaps;
            using (var opened = ControlDStore.Open())
            {
                home = opened.Decisions("fixturehome", 0, long.MaxValue, 10_000);
                phone = opened.Decisions("fixturephone", 0, long.MaxValue, 100);
                gaps = opened.Gaps("fixturehome", 0, long.MaxValue);
            }
            var state = ControlDCollector.State();
            var plain = home.Where(d => d.Domain != "burst.example.com").ToArray();
            check(state.Pending == 0 && state.Error == null && state.Collected != null && requests > 26 && plain.Length == 1509
                && plain.Select(d => (d.At, d.Domain)).Distinct().Count() == plain.Length && home.All(d => d.Domain != "older.example.com"),
                $"CTRLD-03 a full window is split and every decision stored once: {plain.Length} decisions from {requests} requests in {rounds} rounds");
            check(home.Count(d => d.Domain == "burst.example.com") == 1000 && gaps.Length >= 1 && gaps.All(g => g.End - g.Start == 1) && gaps.Any(g => g.Start == n - 5000 || g.End == n - 5000),
                $"CTRLD-03 a one-second window that stays full is kept as a gap: {gaps.Length} gaps");
            check(phone.Length == 2 && phone.Any(d => d.Domain == "phone.example.com") && phone.Any(d => d.Domain == "earlier.example.com"),
                "CTRLD-03, CTRLD-10 every endpoint is read over the kept days: " + string.Join(", ", phone.Select(d => d.Domain)));
            int asked = fake.LogRequests;
            await ControlDCollector.RoundAsync(CancellationToken.None);
            using (var opened = ControlDStore.Open())
                check(fake.LogRequests > asked && opened.Decisions("fixturehome", 0, long.MaxValue, 10_000).Length == home.Length, "CTRLD-03 reading the newest window again adds nothing");
            // Failures are shown, keep the stored decisions and wait for the retry time.
            fake.Status = 401; await ControlDCollector.RoundAsync(CancellationToken.None);
            var refused = ControlDCollector.State();
            fake.Status = 429; await ControlDCollector.RoundAsync(CancellationToken.None);
            var limited = ControlDCollector.State(); asked = fake.LogRequests;
            int waited = await ControlDCollector.RoundAsync(CancellationToken.None);
            using (var opened = ControlDStore.Open())
                check(refused.Error == "Control D refused the token" && refused.Retry == null && limited.Error?.StartsWith("Control D asked Pathweft to wait 120 seconds") == true
                    && limited.Retry == DateTimeOffset.FromUnixTimeSeconds(n + 120) && waited == 0 && fake.LogRequests == asked
                    && opened.Decisions("fixturehome", 0, long.MaxValue, 10_000).Length == home.Length,
                    "CTRLD-03 a refused token and a rate limit are shown, the next round waits for the retry time and the stored decisions stay: " + refused.Error + " | " + limited.Error);
            fake.Status = 200; ControlDCollector.Now = () => start.AddSeconds(121);
            await ControlDCollector.RoundAsync(CancellationToken.None);
            check(ControlDCollector.State().Error == null, "CTRLD-03 the error clears once a round succeeds");
            // CTRLD-02: the widget's value, line and bar over the last 24 hours.
            await performance.ControlDCardLoadForVerification; performance.ShowControlDCardForVerification();
            await performance.ControlDCardLoadForVerification; await settle();
            string cardText = performance.ControlDCardTextForVerification;
            var bar = performance.ControlDBarForVerification.Select(p => p.Brush).ToArray();
            check(cardText == $"{100.0 * 2 / 2511:0.#}% | 2 of {2511:N0} questions blocked in 24 hours" && bar.Contains("NetworkAllowed") && bar.Contains("RiskHigh") && bar.Contains("Accent"),
                "CTRLD-02 the widget shows the share blocked, the questions and the decisions' bar: " + cardText + " | " + string.Join(",", bar));
            // CTRLD-04: the tab.
            var card = performance.ControlDCardForVerification;
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await settle();
            await performance.ControlDLoadForVerification; await settle();
            check(performance.NetworkTabForVerification == 3 && performance.NetworkTitleForVerification == "Control D" && (string)card.Tag == "on" && performance.ControlDEndpointShownForVerification
                && performance.ControlDEndpointTextForVerification == "All devices" && performance.ControlDEndpointsForVerification.SequenceEqual(["All devices", "Home PC", "Phone"]),
                "CTRLD-02, CTRLD-10 the widget opens the Control D tab and is marked; the endpoint picker shows All devices first, then the endpoints by name: "
                + performance.ControlDEndpointTextForVerification + " | " + string.Join(", ", performance.ControlDEndpointsForVerification));
            check(performance.ControlDRangeTextForVerification == "3 hours" && performance.ControlDRangesForVerification.SequenceEqual(["5 minutes", "15 minutes", "1 hour", "3 hours", "8 hours", "24 hours"]),
                "MONITOR-46 Control D opens on 3 hours and offers the shared windows up to the 1 day the log keeps: " + performance.ControlDRangeTextForVerification + " | " + string.Join(", ", performance.ControlDRangesForVerification));
            // The checks below read the last hour.
            performance.ControlDRangeForVerification("1 hour"); await Task.Delay(50); await performance.ControlDLoadForVerification; await settle();
            // CTRLD-10: every device at once, with a Device column; another device's questions name no app.
            var everyDevice = performance.ControlDRowsForVerification;
            ControlDRow phoneRow = everyDevice.FirstOrDefault(r => r.Domain == "phone.example.com"), homeRow = everyDevice.FirstOrDefault(r => r.Domain == "dns.google");
            check(everyDevice.Length == 1508 && everyDevice.Sum(r => r.Count) == 1510 && phoneRow?.Device == "Phone" && phoneRow.App == "Another device"
                && homeRow?.Device == "Home PC" && homeRow.App.Contains("The curl executable")
                && performance.ControlDColumnsForVerification.SequenceEqual(["Time", "Device", "Domain", "Decision", "Reason", "App", "Country", "Answers"]),
                "CTRLD-10 All devices lists both endpoints' decisions with the Device column; another device names no app: " + everyDevice.Length + " rows | "
                + phoneRow?.Device + ": " + phoneRow?.App + " | " + homeRow?.Device + ": " + homeRow?.App + " | " + string.Join(", ", performance.ControlDColumnsForVerification));
            performance.ControlDSearchForVerification("Phone"); await settle();
            check(performance.ControlDRowsForVerification.Length == 1 && performance.ControlDRowsForVerification[0].Device == "Phone", "CTRLD-10 the search finds decisions by device");
            performance.ControlDSearchForVerification(""); await settle();
            CaptureNetwork("10e-controld-all-devices");
            performance.ControlDEndpointForVerification(1); await settle(); await performance.ControlDLoadForVerification; await settle();
            check(performance.ControlDEndpointTextForVerification == "Home PC" && !performance.ControlDColumnsForVerification.Contains("Device")
                && performance.ControlDRowsForVerification.All(r => r.Device == "Home PC"),
                "CTRLD-10 picking one endpoint shows only its decisions, without the Device column: " + string.Join(", ", performance.ControlDColumnsForVerification));
            var rows = performance.ControlDRowsForVerification;
            ControlDRow Row(string domain) => rows.FirstOrDefault(r => r.Domain == domain);
            ControlDRow ads = Row("ads.example.net"), redirect = Row("one.one.one.one"), unseen = Row("unseen.example.org"), tracker = Row("tracker.example.com"), dns = Row("dns.google"), folder = Row("folder.example.com");
            check(rows.Length == 1507 && rows.Sum(r => r.Count) == 1509 && rows[0].Domain == "example.com" && rows[0].Count == 3 && rows[0].Repeat == "×3" && rows[0].Type == "A AAAA"
                && rows[0].Answers == "192.0.2.5, 2001:db8::5" && rows.Count(r => r.Domain == "example.com") == 1 && folder?.Reason == "Folder rule",
                "CTRLD-04 the same question with the same decision within a minute is one row with its count and record types; a folder rule is named: "
                + rows.Length + " rows | " + rows[0].Domain + " ×" + rows[0].Count + " " + rows[0].Type + " | " + folder?.Reason);
            check(rows[0].Decision == "Allowed" && rows[0].Reason == "Profile default" && rows[0].Country == "US"
                && ads?.Decision == "Blocked" && ads.Reason == "Filter: Ads small" && tracker?.Reason == "Service: Example social"
                && redirect?.Decision == "Redirected" && redirect.Type == "AAAA" && redirect.Reason == "Custom rule: *.one.one.one.one" && unseen?.Decision == "Failed" && unseen.Reason == "Request failed",
                "CTRLD-04 the last hour's decisions with their chips and reasons: " + rows.Length + " | " + string.Join(" | ", new[] { ads, tracker, redirect, unseen }.Select(r => r == null ? "missing" : r.Decision + ": " + r.Reason)));
            check(PerformancePanel.ControlDReason("filter", "nrd", 0) == "Filter: New Registered Domains" && PerformancePanel.ControlDReason("filter", "ads_small", 0) == "Filter: Ads small",
                "CTRLD-04 abbreviated filter ids get their full names: " + PerformancePanel.ControlDReason("filter", "nrd", 0));
            check(Sum(performance.ControlDSlotsForVerification) == rows.Sum(r => r.Count) && performance.ControlDChartTopForVerification > 0
                && performance.ControlDChartRangeForVerification.Item2 > performance.ControlDChartRangeForVerification.Item1,
                "CTRLD-04 the graph's slots add up to the list's questions, with its scale and time axis");
            check(performance.ControlDRowsOrderForVerification.SequenceEqual([1, 2, 3]), "CTRLD-04 the toolbar, then the graph, the chips and the list, as on the CPU page");
            // CTRLD-04 (spec 1.180): the Traffic Monitor's graph: hover readout and top domains, drag to a window, double-click back.
            var chart = performance.ControlDChartForVerification; var slotsNow = performance.ControlDSlotsForVerification;
            int busy = Enumerable.Range(0, slotsNow.GetLength(0)).OrderByDescending(i => slotsNow[i, 0] + slotsNow[i, 1] + slotsNow[i, 2] + slotsNow[i, 3]).First();
            int busyTotal = slotsNow[busy, 0] + slotsNow[busy, 1] + slotsNow[busy, 2] + slotsNow[busy, 3];
            string readout = chart.HoverForVerification(busy); var slotTops = chart.HoverTopsForVerification(busy);
            check(readout.Contains("Allowed " + slotsNow[busy, 1].ToString("N0")) && readout.Contains("Blocked " + slotsNow[busy, 0].ToString("N0")) && readout.Contains("Redirected ")
                && slotTops.Length is > 0 and <= 5 && slotTops.Sum(t => t.Count) <= busyTotal && slotTops.Zip(slotTops.Skip(1)).All(p => p.First.Count >= p.Second.Count),
                "CTRLD-04 hovering the graph shows the slice's time and counts per decision, and its busiest domains: " + readout + " | " + string.Join(", ", slotTops.Select(t => t.Domain + " " + t.Count)));
            await settle(); CaptureNetwork("10f-controld-graph-hover");
            chart.LeaveForVerification();
            var whole = performance.ControlDChartRangeForVerification;
            chart.ZoomForVerification(Math.Max(0, busy - 1) / 60.0, Math.Min(60, busy + 2) / 60.0); await settle();
            var zoomed = performance.ControlDRowsForVerification; var window = performance.ControlDChartRangeForVerification;
            check(zoomed.Length > 0 && zoomed.Length <= rows.Length && window.Item2 - window.Item1 < whole.Item2 - whole.Item1 && zoomed.All(r => r.At >= window.Item1 && r.At < window.Item2)
                && Sum(performance.ControlDSlotsForVerification) == zoomed.Sum(r => r.Count) && performance.ControlDStatusForVerification.Pills.Any(p => p.StartsWith("Window ")),
                "CTRLD-04 dragging on the graph narrows the list and the graph to the window: " + zoomed.Length + " of " + rows.Length + " rows | " + string.Join(", ", performance.ControlDStatusForVerification.Pills));
            chart.ResetForVerification(); await settle();
            check(performance.ControlDRowsForVerification.Length == rows.Length && performance.ControlDChartRangeForVerification == whole
                && !performance.ControlDStatusForVerification.Pills.Any(p => p.StartsWith("Window ")), "CTRLD-04 double-click on the graph returns to the whole range");
            check(performance.ControlDSearchHintForVerification == "Search domain, app or device", "CTRLD-04 the search box's hint is the short one: " + performance.ControlDSearchHintForVerification);
            performance.ControlDPauseForVerification(); bool pausedNow = !performance.ControlDFollowForVerification;
            performance.ControlDPauseForVerification();
            check(pausedNow && performance.ControlDFollowForVerification, "CTRLD-04 Pause on the graph stops and resumes following");
            // CTRLD-05: the network monitor's hosts name the apps.
            check(dns?.App.Contains("The curl executable") == true && redirect?.App == "The curl executable" && unseen?.App == "Not seen by the network monitor",
                "CTRLD-05 a domain an app connected to names the app; an unknown one says so: " + dns?.App + " | " + redirect?.App + " | " + unseen?.App);
            // CTRLD-12: a blocked name no app connected to is matched to the app whose lookup came within seconds of it; two apps stay unknown.
            check(ads?.App == "The curl executable · looked up" && tracker?.App == "Unknown: looked up by lookup-only.exe, The curl executable",
                "CTRLD-12 a blocked name is matched to the app that looked it up; two apps stay unknown with their names: " + ads?.App + " | " + tracker?.App);
            // CTRLD-13: the decision's details: the provider's trigger and identifier, "unavailable" where the log has none.
            check(ads?.Details == "Trigger: filter\nRule, filter or service: ads_small\nCategory: unavailable"
                && unseen?.Details == "Trigger: unavailable\nRule, filter or service: unavailable\nCategory: unavailable",
                "CTRLD-13 the reason's tooltip gives the trigger, the identifier and the category, unavailable where missing: " + ads?.Details?.Replace("\n", " / ") + " | " + unseen?.Details?.Replace("\n", " / "));
            check(performance.ControlDMenuAppliesForVerification(ads) is { } applies && applies.StartsWith("Applies to ", StringComparison.Ordinal),
                "CTRLD-14 the decision's menu says the change applies to the device's profile and its devices: " + performance.ControlDMenuAppliesForVerification(ads));
            performance.ControlDDecisionForVerification(1); await settle();
            var blocked = performance.ControlDRowsForVerification;
            check(blocked.Length == 2 && blocked.All(r => r.Decision == "Blocked") && Sum(performance.ControlDSlotsForVerification) == 2, "CTRLD-04 the Blocked pill shows only blocked decisions");
            performance.ControlDDecisionForVerification(0); performance.ControlDSearchForVerification("curl"); await settle();
            // The app search also finds the decisions matched through the app's lookups (CTRLD-12): the two it connected for, ads and tracker.
            var byApp = performance.ControlDRowsForVerification;
            check(byApp.Length == 4 && byApp.All(r => r.App.Contains("The curl executable")) && byApp.Any(r => r.Domain == "ads.example.net") && byApp.Any(r => r.Domain == "tracker.example.com")
                && Sum(performance.ControlDSlotsForVerification) == byApp.Sum(r => r.Count),
                "CTRLD-04 the search finds decisions by app, those it looked up included: " + string.Join(" | ", byApp.Select(r => r.Domain + " " + r.App + " " + r.Count)));
            performance.ControlDSearchForVerification(""); performance.ControlDRangeForVerification("24 hours"); await Task.Delay(50); await performance.ControlDLoadForVerification; await settle();
            var shown = performance.ControlDStatusForVerification;
            check(performance.ControlDRowsForVerification.Length == 1508 && shown.Pills.Contains($"{2509:N0} decisions") && shown.Pills.Any(p => p.StartsWith("Collected "))
                && shown.Pills.Any(p => p.EndsWith(" gap") || p.EndsWith(" gaps")) && shown.Note?.StartsWith("Over 1,000 decisions in one second") == true,
                "CTRLD-04 over 24 hours the status lists the count, the collection and the gap: " + string.Join(", ", shown.Pills) + " | " + shown.Note);
            // CTRLD-11: past the list's limit the graph still counts every decision of the range from the store.
            performance.ControlDListLimitForVerification(1000); performance.ControlDRangeForVerification("8 hours"); await Task.Delay(50); await performance.ControlDLoadForVerification;
            performance.ControlDRangeForVerification("24 hours"); await Task.Delay(50); await performance.ControlDLoadForVerification; await settle();
            var capped = performance.ControlDStatusForVerification; int listed = performance.ControlDRowsForVerification.Sum(r => r.Count);
            check(Sum(performance.ControlDSlotsForVerification) == 2509 && listed == 1000 && capped.Pills.Contains($"{2509:N0} decisions (list: newest {1000:N0})"),
                "CTRLD-11 a capped list keeps the whole range in the graph: graph " + Sum(performance.ControlDSlotsForVerification) + ", listed " + listed + ", " + string.Join(", ", capped.Pills));
            performance.ControlDDecisionForVerification(1); await settle();
            int blockedStored = Sum(performance.ControlDSlotsForVerification);
            performance.ControlDDecisionForVerification(0); performance.ControlDListLimitForVerification(5000);
            performance.ControlDRangeForVerification("8 hours"); await Task.Delay(50); await performance.ControlDLoadForVerification;
            performance.ControlDRangeForVerification("24 hours"); await Task.Delay(50); await performance.ControlDLoadForVerification; await settle();
            check(blockedStored == 2 && Sum(performance.ControlDSlotsForVerification) == 2509, "CTRLD-11 the decision pill filters the stored counts too: " + blockedStored);
            await VerifyControlD187(check, settle, fake);
            await VerifyControlDMcp(check, fake, n);
            await VerifyControlD186(check, settle, fake);
            CaptureNetwork("10-controld");
            // CTRLD-03: decisions past the kept day are removed.
            ControlDCollector.Now = () => start.AddSeconds(86_400 - 1000);
            rounds = 0;
            do { await ControlDCollector.RoundAsync(CancellationToken.None); rounds++; } while (ControlDCollector.State().Pending > 0 && rounds < 300);
            using (var opened = ControlDStore.Open())
            {
                var kept = opened.Decisions("fixturehome", 0, long.MaxValue, 10_000);
                check(kept.Length == 9 && kept.All(d => d.At >= (n - 1000) * 1000), $"CTRLD-03 decisions older than the kept days are removed: {kept.Length} left");
            }
        }
        finally
        {
            try { RemoteCredentials.Delete(ControlDApi.TokenTarget); } catch (System.ComponentModel.Win32Exception) { }
            ControlDApi.TokenTarget = realTarget; ControlDApi.ApiBase = realApi; ControlDApi.AnalyticsBase = realAnalytics; ControlDCollector.Now = realNow;
            Settings.ControlD = realOn; Settings.ControlDEndpoint = realEndpoint; Settings.ControlDDays = realDays; Settings.Save();
            ControlDCollector.Apply(); ControlDCollector.Manual = false;
            await settle();
        }
        check(performance.ControlDCardForVerification.Visibility != Visibility.Visible && performance.NetworkCardsForVerification.Columns == 3 && performance.NetworkTabForVerification != 3,
            "CTRLD-02 with Control D off again the widget and its tab go");
    }
}
#endif
