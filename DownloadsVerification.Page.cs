#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

// DL-18..DL-21, DL-27..DL-29: Downloads settings page verification using fake resolver answers and a scratch profile.
internal static partial class DownloadsVerification
{
    /// The texts a list shows on the screen.
    static IEnumerable<string> Drawn(DependencyObject node)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is System.Windows.Controls.TextBlock { IsVisible: true, ActualHeight: > 0, Text.Length: > 0 } text) yield return text.Text;
            foreach (string below in Drawn(child)) yield return below;
        }
    }

    internal static async Task VerifyDownloadsPageAsync(MainWindow main, Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string realPrefix = DownloadsSecrets.TargetPrefix;
        DownloadsSecrets.TargetPrefix = $"Pathweft/Downloads/Test/{Guid.NewGuid():N}/";
        var client = new DownloadsClient(scratch);
        var settings = new SettingsWindow(main) { ServicesDownloads = client };
        HiddenTrialPresentation.Prepare(settings);
        try
        {
            // Seed a 1.1.264 settings.json with an unknown field and a custom speed limit (3000 KB/s).
            Directory.CreateDirectory(client.DownloadsDir);
            File.WriteAllText(client.SettingsPath, """
                {
                  "dir": "C:\\DownloadsTest",
                  "max_concurrent": 4,
                  "connections_per_server": 6,
                  "max_download_kbps": 3000,
                  "seeding": "ratio1",
                  "unknown_future_field": { "keep": true },
                  "engine": { "split": "12" }
                }
                """);
            client.Enabled = true;

            // Value-dependent fake checkOptions: refuses split > 16 or max-tries < 0, accepts valid values.
            client.ResolverOverrideForVerification = (method, args) =>
            {
                if (method == "pathweft.checkOptions")
                {
                    var doc = JsonDocument.Parse(JsonSerializer.Serialize(args));
                    var errors = new Dictionary<string, string>();
                    if (doc.RootElement.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in opts.EnumerateObject())
                        {
                            string v = p.Value.GetString() ?? "";
                            if (p.Name == "split" && (!int.TryParse(v, out int n) || n < 1 || n > 16))
                                errors[p.Name] = "Must be between 1 and 16";
                            if (p.Name == "max-tries" && (!int.TryParse(v, out int t) || t < 0))
                                errors[p.Name] = "Must be 0 or greater";
                        }
                    }
                    return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(new { errors })).RootElement.Clone());
                }
                string json = method switch
                {
                    "pathweft.engineOptions" => """
                        {
                          "options": [
                            { "name": "min-split-size", "type": "size", "default": "20M", "values": [], "description": "Friendly option", "group": "performance", "live": true },
                            { "name": "max-tries", "type": "int", "default": "5", "values": [], "description": "Number of tries", "group": "http", "live": true },
                            { "name": "enable-utp", "type": "bool", "default": "false", "values": [], "description": "Enable uTP", "group": "bittorrent", "live": false },
                            { "name": "split", "type": "int", "default": "5", "values": [], "description": "Number of connections", "group": "performance", "live": true },
                            { "name": "file-allocation", "type": "enum", "default": "prealloc", "values": ["none", "prealloc", "trunc", "falloc"], "description": "File allocation method", "group": "general", "live": false }
                          ]
                        }
                        """,
                    "pathweft.hosts" => """[{"id":"1fichier","name":"1Fichier","version":3,"origin":"update","kind":"script","problem":null},{"id":"family","name":"Many sites","version":2,"origin":"built-in","kind":"script","sites":293,"problem":null},{"id":"mine","name":"Mine","version":1,"origin":"folder","kind":"script","problem":"line 4: unexpected token"},{"id":"pixeldrain","name":"Pixeldrain","version":0,"origin":"built-in","kind":"rust","problem":null}]""",
                    "pathweft.updateHosts" => """{ "updated": 2 }""",
                    "pathweft.state" => """{ "restart": ["listen-port"], "refused": {}, "schedule": { "on": true, "until": "18:00" }, "notes": {} }""",
                    _ => "{}",
                };
                return Task.FromResult(JsonDocument.Parse(json).RootElement.Clone());
            };

            settings.Show();
            settings.Body.Visibility = Visibility.Visible;
            settings.ShowPage(SettingsWindow.SettingsPage.Downloads);
            await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);

            var view = settings.DownloadsView;
            check(view != null && settings.DownloadsCard.IsVisible, "DL-18: Downloads page hosts DownloadsSettingsView");

            // Item 7: without a catalogue, engine rows are disabled.
            check(!view.EngineRowsEnabledForVerification, "DL-18: engine rows are disabled until EngineOptionsAsync answers");

            // Item 11: custom speed limit (3000 KB/s) is shown as an entry in the combo, not "No limit".
            var selectedSpeed = view.DownLimitComboForVerification.SelectedItem is KeyValuePair<int, string> sp ? sp : default;
            check(selectedSpeed.Key == 3000 && selectedSpeed.Value.Contains("KB/s"), "DL-18: custom speed limit 3000 KB/s appears as its own combo entry");

            // Load catalogue: engine rows enable, friendly options excluded from Advanced, defaults read from engine.
            var catalogue = await client.EngineOptionsAsync();
            view.LoadCatalogueForVerification(catalogue);
            check(view.EngineRowsEnabledForVerification, "DL-18: engine rows enable once EngineOptionsAsync answers");
            check(view.AdvancedItemCountForVerification >= 2, "DL-19: Advanced lists non-friendly options with group headings");

            // The rows as drawn, not only as counted: the owner's list was there and empty to the eye (2026-12-24).
            view.AdvancedHeaderForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var drawn = Drawn(view.AdvancedListForVerification).ToArray();
            check(drawn.Contains("General") && drawn.Contains(catalogue.First(o => !DownloadsSettingsView.FriendlyEngineOptions.Contains(o.Name)).Name), "DL-19: the options under Advanced are drawn: " + string.Join(", ", drawn.Take(6)));
            if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 }) MainWindow.WholePagePicture(settings, "settings-whole-Downloads-advanced");

            view.AdvancedFilterForVerification.Text = "alloc";
            view.FlushAdvancedFilterForVerification();
            check(view.AdvancedItemCountForVerification == 2, "DL-19: Advanced filter narrows to heading + matching option");
            view.AdvancedFilterForVerification.Text = "";
            view.FlushAdvancedFilterForVerification();

            // Item 8 & 9: friendly row validation via CheckOptionsAsync refuses bad value and removes default.
            bool badOk = await view.CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-tries"] = "-1" }, view.TriesErrorForVerification);
            check(!badOk && view.TriesErrorForVerification.Visibility == Visibility.Visible && !client.ReadSettings().Engine.ContainsKey("max-tries"),
                "DL-18/DL-19: refused friendly option shows error and is not saved");
            bool goodOk = await view.CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-tries"] = "10" }, view.TriesErrorForVerification);
            check(goodOk && client.ReadSettings().Engine.GetValueOrDefault("max-tries") == "10",
                "DL-18/DL-19: valid friendly option is saved");
            bool defOk = await view.CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-tries"] = "5" }, view.TriesErrorForVerification);
            check(defOk && !client.ReadSettings().Engine.ContainsKey("max-tries"),
                "DL-18/DL-19: setting friendly option back to engine default removes it from engine map");

            // Item 13: Schedule validates times and normalizes "8:00" to "08:00".
            view.ScheduleBoxForVerification.IsChecked = true;
            view.ScheduleFromForVerification.Text = "25:99";
            view.ScheduleFromForVerification.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            check(view.ScheduleErrorForVerification.Visibility == Visibility.Visible && !client.ReadSettings().Schedule.Enabled,
                "DL-27: invalid schedule time shows error and is not saved");
            view.ScheduleFromForVerification.Text = "8:00";
            view.ScheduleFromForVerification.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            check(view.ScheduleErrorForVerification.Visibility == Visibility.Collapsed && client.ReadSettings().Schedule.From == "08:00",
                "DL-27: valid schedule time '8:00' normalizes to '08:00' and saves");

            // DL-20: a sign-in typed inside the proxy address goes to its own places.
            view.ProxyAddressForVerification.Text = "me:p%40ss@proxy.invalid:8080";
            view.ProxyAddressForVerification.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            var typedProxy = client.ReadSettings().Proxy;
            check(typedProxy is { Address: "http://proxy.invalid:8080", User: "me" } && RemoteCredentials.Read(DownloadsSecrets.ProxyTarget) == "p@ss" && !System.IO.File.ReadAllText(client.SettingsPath).Contains("p%40ss", StringComparison.Ordinal),
                "DL-20: user name and password inside the proxy address go to the user field and Credential Manager");
            DownloadsSecrets.Remove(DownloadsSecrets.ProxyTarget);
            view.ProxyAddressForVerification.Text = "";
            view.ProxyAddressForVerification.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));

            // DL-19: a number or true written by hand is a value, not a damaged file.
            var loose = System.Text.Json.JsonSerializer.Deserialize<DownloadsSettings>("{\"engine\":{\"max-tries\":7,\"continue\":true,\"dir\":\"x\"}}");
            check(loose.Engine is { Count: 3 } && loose.Engine["max-tries"] == "7" && loose.Engine["continue"] == "true", "DL-19: engine options written as numbers or true are read");

            // Item 3: DownloadSignIns normalizes URL to host, saves to Credential Manager and settings.json, and removes cleanly.
            DownloadSignIns.Save("https://Files.Example.com/path", "alice", "s3cr3t", client);
            check(DownloadSignIns.List(client).Any(x => x.Host == "files.example.com" && x.User == "alice")
                && DownloadsSecrets.Saved(DownloadsSecrets.SiteTarget("files.example.com")),
                "DL-21: DownloadSignIns.Save normalizes host and writes settings.json + Credential Manager");
            DownloadSignIns.Remove("files.example.com", client);
            check(DownloadSignIns.List(client).Count == 0 && !DownloadsSecrets.Saved(DownloadsSecrets.SiteTarget("files.example.com")),
                "DL-21: DownloadSignIns.Remove clears both settings.json and Credential Manager");

            // HOST-03: the file hosts, a damaged one with its reason, the update and its daily switch.
            await view.ShowHostsAsync(true);
            if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 }) MainWindow.WholePagePicture(settings, "settings-whole-Downloads-hosts");
            check(view.HostRowsForVerification.SequenceEqual(["Mine |  | 1 | line 4: unexpected token", "1Fichier |  | 3 | updated", "Many sites | 293 | 2 | came with Pathweft", "Pixeldrain |  |  | came with Pathweft"]),
                "HOST-03: every site or family has a line in the table, a damaged file first with its reason: " + string.Join("; ", view.HostRowsForVerification));
            await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var hostsDrawn = Drawn(view.HostsListForVerification).ToArray();
            check(hostsDrawn.Contains("Many sites") && hostsDrawn.Contains("293") && view.HostsListForVerification.ActualHeight <= 260, "HOST-03: the table is drawn within its height: " + string.Join(", ", hostsDrawn.Take(8)));
            await MegaSectionAsync(client, settings, view, check);
            await AtOnceInBothPlacesAsync(client, view, check);
            await ProgramsSectionAsync(client, settings, view, check);
            await ReviewWindowAsync(Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 } captures ? captures : client.DownloadsDir, check);
            await view.UpdateHostsAsync();
            check(view.HostsStatusForVerification == "2 host files updated.", "HOST-03: Update hosts says how many changed");
            bool offAtFirst = view.HostsDailyForVerification.IsChecked == false;
            view.HostsDailyForVerification.IsChecked = true;
            view.HostsDailyForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            check(offAtFirst && client.ReadSettings().Hosts.DailyUpdate, "HOST-03: the daily update is off at first and saved when switched on");

            // Item 1: damaged settings.json is preserved as settings.damaged.json on save; locked file fails without overwriting.
            File.WriteAllText(client.SettingsPath, "{not valid json");
            client.UpdateSettings(s => s.Unpack.Enabled = true);
            check(File.Exists(Path.Combine(client.DownloadsDir, "settings.damaged.json"))
                && !string.IsNullOrEmpty(client.DamagedSettingsNotice)
                && client.ReadSettings().Unpack.Enabled,
                "DL-18: damaged settings.json is preserved as settings.damaged.json with notice");

            bool lockedFailed = false;
            using (var lockStream = new FileStream(client.SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                try { client.UpdateSettings(s => s.Unpack.Enabled = false); }
                catch (IOException) { lockedFailed = true; }
            }
            check(lockedFailed && client.ReadSettings().Unpack.Enabled,
                "DL-18: locked settings.json fails save without overwriting");

            await VerifySummaryAndCutListAsync(check);
            await VerifyChoiceNumbersAsync(check);
            await VerifyInitialTorrentSelectAsync(scratch, check);
            await VerifyMakingRoomAsync(check);
            await VerifyStartOfSeveralAsync(check);
            await VerifyFailedChoiceAsync(check);
        }
        finally
        {
            DownloadsSecrets.TargetPrefix = realPrefix;
            settings.Close();
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }

    internal static async Task VerifySummaryAndCutListAsync(Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-sum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            // 1. Row parsed from pathweftFiles summary equals row parsed from full files.
            using var fullDoc = JsonDocument.Parse("""
                {
                  "gid": "0000000000000001", "status": "active", "dir": "D:\\Out",
                  "totalLength": "300", "completedLength": "150", "downloadSpeed": "10", "uploadSpeed": "0",
                  "bittorrent": { "info": { "name": "Pack" } },
                  "files": [
                    { "index": "1", "path": "D:\\Out\\Pack\\a.bin", "length": "100", "completedLength": "100", "selected": "true", "uris": [] },
                    { "index": "2", "path": "D:\\Out\\Pack\\b.bin", "length": "50", "completedLength": "0", "selected": "false", "uris": [] },
                    { "index": "3", "path": "D:\\Out\\Pack\\c.bin", "length": "200", "completedLength": "50", "selected": "true", "uris": [] }
                  ]
                }
                """);
            using var sumDoc = JsonDocument.Parse("""
                {
                  "gid": "0000000000000001", "status": "active", "dir": "D:\\Out",
                  "totalLength": "300", "completedLength": "150", "downloadSpeed": "10", "uploadSpeed": "0",
                  "bittorrent": { "info": { "name": "Pack" } },
                  "pathweftFiles": {
                    "count": 3, "selectedCount": 2,
                    "first": { "index": "1", "path": "D:\\Out\\Pack\\a.bin", "length": "100", "completedLength": "100", "uris": [] },
                    "selected": [
                      { "index": "1", "path": "D:\\Out\\Pack\\a.bin", "length": "100", "completedLength": "100" },
                      { "index": "3", "path": "D:\\Out\\Pack\\c.bin", "length": "200", "completedLength": "50" }
                    ]
                  }
                }
                """);
            var fromFull = DownloadsClient.ParseItemForVerification(fullDoc.RootElement);
            var fromSum = DownloadsClient.ParseItemForVerification(sumDoc.RootElement);
            check(fromFull.Files.SequenceEqual(fromSum.Files)
                && fromFull.FileLengths.SequenceEqual(fromSum.FileLengths)
                && fromFull.FirstFile == fromSum.FirstFile
                && fromFull.SelectedFileCount == fromSum.SelectedFileCount,
                "#732: row parsed from pathweftFiles summary matches row parsed from files");

            // 2. Row with pathweftChoose gets "Choose files" note.
            using var chooseDoc = JsonDocument.Parse("""
                { "gid": "0000000000000002", "status": "paused", "dir": "D:\\Out", "pathweftChoose": "true",
                  "pathweftFiles": { "count": 3, "selectedCount": 3, "first": { "index": "1", "path": "D:\\Out\\a.bin", "length": "10", "completedLength": "0", "uris": [] } } }
                """);
            var chooseItem = DownloadsClient.ParseItemForVerification(chooseDoc.RootElement);
            check(chooseItem.ModuleNote == "Choose files" && chooseItem.Chooses == chooseItem.Gid, "#737: pathweftChoose sets ModuleNote to Choose files, and the row says itself that it waits (#766)");

            // 3. Earlier service returning neither pathweftFiles nor files is retried without keys,
            // and RemoveAndDeleteAsync keeps a shared file while deleting a file only the removed download owns.
            var client = new DownloadsClient(scratch);
            string sharedPath = Path.Combine(scratch, "shared.bin");
            string onlyPath = Path.Combine(scratch, "only.bin");
            File.WriteAllText(sharedPath, "keep-me");
            File.WriteAllText(onlyPath, "delete-me");
            // Both are unfinished, so the engine's control file is beside each: only the other download's list keeps the shared pair.
            File.WriteAllText(sharedPath + ".aria2", "control");
            File.WriteAllText(onlyPath + ".aria2", "control");
            bool sawNoKeysRetry = false;
            bool removedGid3 = false;
            client.RpcReadOverrideForVerification = (method, args) =>
            {
                if (method == "aria2.tellStatus")
                {
                    string gid = args.Length > 0 ? args[0]?.ToString() : "";
                    if (gid == "0000000000000003")
                    {
                        string st = JsonSerializer.Serialize(new
                        {
                            gid = "0000000000000003",
                            status = removedGid3 ? "removed" : "paused",
                            dir = scratch,
                            files = new[]
                            {
                                new { index = "1", path = sharedPath, length = "7", completedLength = "0", selected = "true", uris = Array.Empty<object>() },
                                new { index = "2", path = onlyPath, length = "9", completedLength = "0", selected = "true", uris = Array.Empty<object>() }
                            }
                        });
                        return Task.FromResult<JsonElement?>(JsonDocument.Parse(st).RootElement.Clone());
                    }
                    return Task.FromResult<JsonElement?>(null);
                }
                if (method == "aria2.tellActive")
                {
                    if (args.Length > 0)
                        return Task.FromResult<JsonElement?>(JsonDocument.Parse("""[{"gid":"0000000000000004","status":"active","dir":"D:\\Out"}]""").RootElement.Clone());
                    sawNoKeysRetry = true;
                    string full = JsonSerializer.Serialize(new[]
                    {
                        new { gid = "0000000000000004", status = "active", dir = scratch, files = new[] { new { index = "1", path = sharedPath, length = "7", completedLength = "7", selected = "true", uris = Array.Empty<object>() } } }
                    });
                    return Task.FromResult<JsonElement?>(JsonDocument.Parse(full).RootElement.Clone());
                }
                return Task.FromResult<JsonElement?>(JsonDocument.Parse("[]").RootElement.Clone());
            };
            client.RpcWriteOverrideForVerification = (method, args) =>
            {
                if (method is "aria2.remove" or "aria2.forceRemove") removedGid3 = true;
                return Task.FromResult<JsonElement?>(JsonDocument.Parse("\"OK\"").RootElement.Clone());
            };
            client.ResolverOverrideForVerification = (_, _) => Task.FromResult(JsonDocument.Parse("""{"jobs":[],"notes":{}}""").RootElement.Clone());
            var fallbackList = await client.ListAllPagedAsync();
            check(sawNoKeysRetry && fallbackList is { Complete: true, Items.Count: 1 } && fallbackList.Items[0].Files.Contains(sharedPath, StringComparer.OrdinalIgnoreCase),
                "#734: earlier service without pathweftFiles is retried without keys and keeps files");

            sawNoKeysRetry = false;
            var delRes = await client.RemoveAndDeleteAsync("0000000000000003", deleteFiles: true);
            check(sawNoKeysRetry && removedGid3 && delRes.Removed && File.Exists(sharedPath) && File.Exists(sharedPath + ".aria2") && !File.Exists(onlyPath) && !File.Exists(onlyPath + ".aria2"),
                "#734: RemoveAndDeleteAsync with earlier-service list keeps shared file and deletes unshared file: " + delRes.Error);

            // 4. First tellActive unanswered while service process is running shows "has not answered yet" and no Stopped banner; next good answer shows rows.
            bool firstSilent = true;
            client.ServiceProcessRunningForVerification = true;
            client.Enabled = true; // the page reads nothing while Downloads is off
            client.RpcReadOverrideForVerification = (method, args) =>
            {
                if (method == "aria2.tellActive")
                {
                    if (firstSilent) return Task.FromResult<JsonElement?>(null);
                    string ok = JsonSerializer.Serialize(new[]
                    {
                        new { gid = "0000000000000005", status = "active", dir = scratch, totalLength = "10", completedLength = "5", downloadSpeed = "1", uploadSpeed = "0",
                            pathweftFiles = new { count = 1, selectedCount = 1, first = new { index = "1", path = sharedPath, length = "10", completedLength = "5", uris = Array.Empty<object>() } } }
                    });
                    return Task.FromResult<JsonElement?>(JsonDocument.Parse(ok).RootElement.Clone());
                }
                return Task.FromResult<JsonElement?>(JsonDocument.Parse("[]").RootElement.Clone());
            };
            var panel = new PerformancePanel { DownloadsClientInstance = client };
            panel.BuildDownloadsForVerification();
            await panel.RefreshDownloadsAsync();
            bool waitingMsg = panel.DownloadsMessageForVerification.Contains("has not answered yet", StringComparison.OrdinalIgnoreCase);
            bool noStopped = !panel.DownloadsStoppedShownForVerification;
            firstSilent = false;
            await panel.RefreshDownloadsAsync();
            check(waitingMsg && noStopped && panel.DownloadsRowsForVerification.Count == 1,
                "#736: first unanswered tellActive with running service shows 'has not answered yet' without Stopped banner, then rows appear on next answer");

            // CHO-2: Resume all and several selected rows leave a torrent that waits for a choice waiting and say so; that row alone starts.
            string Paused(string gid, string status, string choose) => $$"""{"gid":"{{gid}}","status":"{{status}}","dir":"D:\\Out","infoHash":"00112233445566778899aabbccddeeff00112233","pathweftChoose":"{{choose}}","pathweftFiles":{"count":1,"selectedCount":1,"first":{"index":"1","path":"D:\\Out\\{{gid}}.bin","length":"10","completedLength":"0","uris":[] } } }""";
            client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(JsonDocument.Parse(method switch
            {
                "aria2.tellActive" => "[" + Paused("0000000000000009", "active", "false") + "]",
                "aria2.tellWaiting" => "[" + string.Join(",", Paused("0000000000000006", "paused", "true"), Paused("0000000000000007", "paused", "false"), Paused("0000000000000008", "waiting", "false")) + "]",
                _ => "[]",
            }).RootElement.Clone());
            List<string> resumed = [], started = [];
            int? stillWaiting = 3;
            int programWaiting = 0;
            var autoSelection = new Dictionary<string, string>();
            client.ResolverOverrideForVerification = (method, args) =>
            {
                if (method == "pathweft.state") return Task.FromResult(JsonSerializer.SerializeToElement(new { notes = new { }, auto_torrent_selection = autoSelection }));
                // Two files of one torrent that TorBox has: their note does not say that they wait for a choice.
                if (method == "pathweft.jobs") return Task.FromResult(JsonDocument.Parse("""
                    {"jobs":[
                      {"id":"job-1","name":"a.bin","size":4,"state":"paused","note":"Through TorBox","torbox":true,"chooses":"sub-1:0"},
                      {"id":"job-2","name":"b.bin","size":5,"state":"paused","note":"Through TorBox","torbox":true,"chooses":"sub-1:0"},
                      {"id":"job-3","name":"c.bin","size":6,"state":"paused","note":"Through TorBox","torbox":true,"chooses":"sub-2:0"},
                      {"id":"job-4","name":"d.bin","size":7,"state":"paused","note":"Through TorBox","torbox":true,"chooses":"sub-2:0"}
                     ],"notes":{},"torboxSets":{"9":{"name":"Alpha","hash":"ee","files":{"job-1":"sub/a.bin","job-2":"sub/b.bin"}},"10":{"name":"Beta","hash":"dd","files":{"job-3":"c.bin","job-4":"d.bin"}}}}
                    """).RootElement.Clone());
                if (method == "pathweft.forceStart") { var one = JsonSerializer.SerializeToElement(args); started.Add(one.GetProperty("id").GetString() + (one.GetProperty("whole").GetBoolean() ? " whole" : "")); return Task.FromResult(JsonDocument.Parse("{\"started\":true,\"left\":false}").RootElement.Clone()); }
                if (method != "pathweft.resume") return Task.FromResult(JsonDocument.Parse("""{"jobs":[],"notes":{}}""").RootElement.Clone());
                var sent = JsonSerializer.SerializeToElement(args);
                string[] several = sent.TryGetProperty("ids", out var all) ? [.. all.EnumerateArray().Select(g => g.GetString())] : null;
                string id = several != null ? string.Join("+", several) : sent.TryGetProperty("id", out var given) ? given.GetString() : "all";
                resumed.Add(id);
                string[] left = [.. (several ?? []).Where(g => g != "0000000000000007")];
                return Task.FromResult(JsonSerializer.SerializeToElement(new { id, errors = Array.Empty<string>(), waiting = stillWaiting, program_waiting = programWaiting, left, ids = new Dictionary<string, string>() }));
            };
            async Task SelectRowsAsync(string[] gids)
            {
                await panel.RefreshDownloadsAsync();
                var shown = panel.DownloadsListForVerification;
                shown.SelectedItems.Clear();
                foreach (var row in shown.Items.OfType<DownloadRow>().Where(r => gids.Contains(r.Gid)).ToArray()) shown.SelectedItems.Add(row);
            }
            async Task<string> ResumeRowsAsync(params string[] gids)
            {
                await SelectRowsAsync(gids);
                return await panel.ResumeForVerification(all: false);
            }
            string allThree = await panel.ResumeForVerification(all: true);
            stillWaiting = null;
            string unread = await panel.ResumeForVerification(all: true);
            check(unread == DownloadsClient.WaitingUnread && resumed.SequenceEqual(["all", "all"]), $"#781: a number that could not be read is told as that, and nothing is started twice: {unread} ({string.Join(", ", resumed)})");
            resumed.RemoveAt(1);
            stillWaiting = 1;
            string allOne = await panel.ResumeForVerification(all: true);
            string two = await ResumeRowsAsync("0000000000000006", "0000000000000007"), alone = await ResumeRowsAsync("0000000000000006");
            check(allThree == "3 downloads are still on hold and were not started." && allOne == "1 download is still on hold and was not started." && two == allOne && string.IsNullOrEmpty(alone)
                && resumed.SequenceEqual(["all", "all", "0000000000000006+0000000000000007", "0000000000000006"]),
                $"CHO-2: resuming several leaves a torrent that waits for a choice, one alone starts: {string.Join(" | ", allThree, allOne, two, alone)} ({string.Join(", ", resumed)})");
            // #766: what waits is the service's word, not the note's.
            resumed.Clear();
            programWaiting = 2;
            stillWaiting = 3;
            string mixedAll = await panel.ResumeForVerification(all: true);
            check(mixedAll == allThree + " " + DownloadsClient.ProgramChoiceHelp && resumed.SequenceEqual(["all"]),
                "#1037: Resume all reports the requesting program without claiming a local chooser hold is a TorBox candidate");
            resumed.Clear();
            stillWaiting = 1;
            await SelectRowsAsync(["torbox:9"]);
            panel.OpenDetailsForVerification();
            await panel.RefreshDownloadDetailsAsync();
            var heldGroups = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().Where(r => DownloadSets.IsSet(r.Gid)).ToArray();
            var heldTree = DownloadTree.Rows(heldGroups.SelectMany(r => r.Downloads), ["torbox:9", "torbox:9/sub", "torbox:10"]);
            var leafNode = heldTree.Single(n => n.Kind == DownloadRowKind.File && n.Key == "job-1");
            var heldLeaf = new DownloadRow { Gid = leafNode.Key };
            heldLeaf.Update(leafNode, trees: true);
            var selectedCandidate = PerformancePanel.CandidateToStart([heldLeaf]);
            check(selectedCandidate is { Set.Id: "9", Status: "paused", Chooses: "sub-1:0", ProgramCandidates: 1 }
                && selectedCandidate.Gid == "job-1" && selectedCandidate.Gid == heldLeaf.Gid
                && PerformancePanel.CandidateToStart(heldGroups.Take(1).ToArray()) == null
                && PerformancePanel.CandidateToStart([heldLeaf, heldGroups[0]]) == null,
                "#1040: only one named candidate can be offered for explicit start, never a group or multiple rows");
            var candidate = heldGroups.SelectMany(r => r.Downloads).First(i => i.Gid == "job-1") with { ModuleNote = "Synthetic provider warning" };
            var retrying = heldGroups.SelectMany(r => r.Downloads).First(i => i.Gid == "job-2") with
            { ProgramCandidates = 0, Chooses = null, Status = "waiting", Again = 30, Phase = "retry", ModuleNote = "Synthetic sibling retry reason" };
            var mixed = JsonSerializer.SerializeToElement(McpTools.DownloadRows([candidate, retrying]))[0];
            check(mixed.GetProperty("note").GetString() == retrying.ModuleNote
                && mixed.GetProperty("files")[0].GetProperty("note").GetString().Contains(candidate.ModuleNote, StringComparison.Ordinal)
                && mixed.GetProperty("files")[0].GetProperty("note").GetString().Contains(DownloadsClient.ProgramChoiceHelp, StringComparison.Ordinal)
                && mixed.GetProperty("files")[1].GetProperty("note").GetString() == retrying.ModuleNote,
                "#1038: mixed group keeps the committed sibling's retry reason and adds the choice explanation only to the candidate warning");
            check(heldTree.Count(n => n.Kind == DownloadRowKind.File && n.Item.ProgramCandidates == 1) == 4
                && heldTree.Any(n => n.Kind == DownloadRowKind.Folder && n.Item.ProgramCandidates == 2 && n.Item.TotalLength == 0),
                "#1037: expanding nested folders exposes candidates without counting their bytes as selected");
            check(heldGroups.Length == 2 && heldGroups.All(r => r.Item.ProgramCandidates == 2 && r.Item.TotalLength == 0
                && r.StatusText.Contains(DownloadsClient.ProgramChoiceActivity, StringComparison.Ordinal))
                && !panel.DetailsFilesAvailableForVerification && resumed.Count == 0,
                "#1037: both distinct groups show two candidates, no selected total or desktop chooser, and reading Details does not resume them");
            string files = await panel.ResumeForVerification(all: false);
            await SelectRowsAsync(["0000000000000006", "0000000000000007", "0000000000000008"]);
            await panel.ForceStartSelectedAsync();
            check(files == allOne + " " + DownloadsClient.ProgramChoiceHelp && resumed.SequenceEqual(["job-1+job-2"]) && started.SequenceEqual(["0000000000000007", "0000000000000008"]) && panel.DownloadsMessageForVerification.Contains(allOne, StringComparison.Ordinal),
                $"CHO-2: the files of a torrent at TorBox are resumed in one request, and Force start of several leaves the one that waits: {files}; {string.Join(", ", resumed)}; {string.Join(", ", started)}; {panel.DownloadsMessageForVerification}");
            started.Clear();
            await SelectRowsAsync(["0000000000000006"]);
            await panel.ForceStartSelectedAsync();
            check(started.SequenceEqual(["0000000000000006 whole"]), "CHO-2: Force start of one row that waits for a choice is the user's own start: " + string.Join(", ", started));
            string behind = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == "0000000000000008")?.StatusText;
            check(behind == "Waiting (Another download of this torrent is running)", "CHO-6, TORR-11: of two downloads of one torrent that an earlier version left, the one that waits says what for: " + behind);

            const string AutoGid = "0000000000000006", Pending = "Verifying selected torrent path", Failed = "Selected torrent path was not found";
            started.Clear(); resumed.Clear();
            var autoMenu = panel.DownloadsListForVerification.ContextMenu;
            MenuItem AutoAction(string label) => autoMenu.Items.OfType<MenuItem>().First(m => ((string)m.Header).StartsWith(label, StringComparison.Ordinal));
            foreach (string note in new[] { Pending, Failed })
            {
                autoSelection[AutoGid] = note;
                await SelectRowsAsync([AutoGid]);
                panel.OpenDetailsForVerification();
                await panel.RefreshDownloadDetailsAsync();
                var heldRow = (DownloadRow)panel.DownloadsListForVerification.SelectedItem;
                await panel.ResumeForVerification(all: false);
                await panel.ForceStartSelectedAsync();
                autoMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                check(heldRow.StatusText == note && heldRow.Engine.Status == "paused" && heldRow.Engine.Chooses == AutoGid &&
                    AutoAction("Choose files").Visibility == Visibility.Collapsed && !AutoAction("Force start").IsEnabled && !AutoAction("Resume").IsEnabled &&
                    !panel.DetailsFilesAvailableForVerification && resumed.Count == 0 && started.Count == 0,
                    "#1020 an exact-owned engine hold shows its pending/failure note, keeps raw engine state, and offers no interactive chooser or start: " + note);
            }
            // Valid independent rows still respond while an exact-owned hold exists.
            await SelectRowsAsync(["0000000000000007"]);
            await panel.ForceStartSelectedAsync();
            check(started.SequenceEqual(["0000000000000007"]), "#1020 an unmarked sibling is still startable while an exact engine hold exists");
            autoSelection.Clear();
            await SelectRowsAsync([AutoGid]);
            await panel.RefreshDownloadDetailsAsync();
            autoMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            check(panel.DetailsFilesAvailableForVerification && AutoAction("Choose files").Visibility == Visibility.Visible &&
                AutoAction("Force start whole download").IsEnabled && AutoAction("Resume whole download").IsEnabled,
                "#1020 an unmarked interactive hold retains its normal chooser and explicit whole-start controls");

            // #1019: the engine reports both requested before either side has chosen.
            const string HeldGid = "0000000000000006";
            bool heldForFiles = true;
            int[] byEngine = [1, 2];
            List<int[]> sentChoices = [];
            var previousRead = client.RpcReadOverrideForVerification;
            var previousResolve = client.ResolverOverrideForVerification;
            client.RpcReadOverrideForVerification = (method, args) => method == "aria2.tellStatus"
                ? Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new
                {
                    gid = HeldGid, status = heldForFiles ? "paused" : "active", dir = @"D:\Out",
                    pathweftChoose = heldForFiles ? "true" : "false",
                    files = new[] { 1, 2 }.Select(n => new { index = n.ToString(), path = $@"D:\Out\{n}.bin", length = "1024", selected = byEngine.Contains(n) }),
                })) : previousRead(method, args);
            client.ResolverOverrideForVerification = (method, args) =>
            {
                if (method != "pathweft.chooseFiles") return previousResolve(method, args);
                var sent = JsonSerializer.SerializeToElement(args);
                if (!sent.GetProperty("start").GetBoolean() || !sent.GetProperty("expectedHeld").GetBoolean())
                    throw new InvalidOperationException("The held Details command lost its hold precondition.");
                byEngine = [.. sent.GetProperty("files").EnumerateArray().Select(n => n.GetInt32())];
                sentChoices.Add(byEngine);
                heldForFiles = false;
                return Task.FromResult(JsonSerializer.SerializeToElement(new { }));
            };
            await SelectRowsAsync([HeldGid]);
            panel.OpenDetailsForVerification();
            panel.SelectDetailsTabForVerification(1);
            await panel.RefreshDownloadDetailsAsync();
            bool InitiallyEmpty() => panel.DetailsFilesForVerification is { Count: 2 } rows && rows.All(f => !f.Selected)
                && !panel.DetailsFilesApplyForVerification.IsEnabled && panel.DetailsFilesMessageForVerification.Contains("Awaiting file selection");
            bool openedEmpty = InitiallyEmpty();
            await panel.RefreshDownloadDetailsAsync();
            await panel.ApplyDetailsFilesAsync();
            var localHeld = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().Single(r => r.Gid == HeldGid);
            check(panel.DetailsFilesAvailableForVerification && localHeld.Item.ProgramCandidates == 0
                && localHeld.StatusText.StartsWith("Choose files", StringComparison.Ordinal)
                && PerformancePanel.CandidateToStart([localHeld]) == null
                && openedEmpty && InitiallyEmpty() && sentChoices.Count == 0,
                "#1019: the local chooser remains available, shows no implicit choices and sends nothing before an explicit selection");
            if (panel.DetailsFilesForVerification is { Count: 2 } heldRows)
            {
                heldRows[0].Selected = true;
                heldRows[1].Selected = true;
                bool wholeLabel = Equals(panel.DetailsFilesApplyForVerification.Content, "Start whole torrent");
                heldRows[0].Selected = false;
                await panel.RefreshDownloadDetailsAsync();
                bool showsOne = panel.DetailsFilesApplyForVerification.IsEnabled && panel.DetailsFilesMessageForVerification.Contains("1 selected");
                await panel.ApplyDetailsFilesAsync();
                check(wholeLabel && showsOne && sentChoices.Count == 1 && sentChoices[0].SequenceEqual([2]), "#1019: explicitly taking one member sends only that number; choosing every member labels the whole action");

                heldForFiles = true;
                byEngine = [1, 2];
                await panel.RefreshDownloadDetailsAsync();
                panel.DetailsFilesForVerification[0].Selected = true;
                // The program wins while a contrary draft is open; the queue row still says held.
                heldForFiles = false;
                byEngine = [2];
                await panel.RefreshDownloadDetailsAsync();
                await panel.ApplyDetailsFilesAsync();
                check(sentChoices.Count == 1 && panel.DetailsFilesForVerification.Where(f => f.Selected).Select(f => f.Index).SequenceEqual([2])
                    && !panel.DetailsFilesApplyForVerification.IsEnabled, "#1019: a program take replaces the obsolete held draft without an owner write");
            }
            else check(false, "#1019: held file rows unavailable for the selection and program-take checks");
            panel.CloseDetailsForVerification();
            client.ResolverOverrideForVerification = previousResolve;

            // 5. #747: the card on a page of its own. A missing totals answer says "Stopped" only without the process.
            bool totalsSilent = true;
            int waitingCount = 0; // with one waiting the list is asked for, and it does not come
            client.RpcReadOverrideForVerification = (method, args) =>
            {
                if (method == "aria2.getGlobalStat")
                    return Task.FromResult<JsonElement?>(totalsSilent ? null : JsonSerializer.SerializeToElement(new { downloadSpeed = "0", uploadSpeed = "0", numActive = "0", numWaiting = waitingCount.ToString(), numStopped = "0" }));
                if (method == "aria2.tellActive") return Task.FromResult<JsonElement?>(null);
                return Task.FromResult<JsonElement?>(JsonDocument.Parse("[]").RootElement.Clone());
            };
            var card = new PerformancePanel { DownloadsClientInstance = client };
            async Task<string> CardAsync(bool silent, bool running)
            {
                totalsSilent = silent;
                client.ServiceProcessRunningForVerification = running;
                await card.RefreshDownloadsCardForVerificationAsync();
                return card.DownloadsCardShownForVerification;
            }
            string before = await CardAsync(silent: true, running: true);
            string good = await CardAsync(silent: false, running: true);
            string kept = await CardAsync(silent: true, running: true);
            string stopped = await CardAsync(silent: true, running: false);
            string back = await CardAsync(silent: true, running: true);
            await CardAsync(silent: true, running: false);
            waitingCount = 1;
            string noList = await CardAsync(silent: false, running: true);
            check(before == "Loading... / Waiting for downloads service" && good == "0 / No downloads" && kept == good && stopped == "Stopped / Service not running" && back == before && noList == "1 / Waiting for downloads service",
                "#747: the downloads card waits or keeps its totals while the service runs, and says Stopped only without it: " + string.Join(" | ", before, good, kept, stopped, back, noList));
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }
}
#endif
