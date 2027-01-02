#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

internal sealed partial class DownloadProgramsCommand
{
    /// What one member of a request takes: some values, or numbers of a range, or anything.
    internal sealed record Takes(string[] Values = null, long? Min = null, long? Max = null);

    /// Takes a handler out of the real dispatch; the action puts it back.
    internal static Action WithoutHandlerForVerification(string kind)
    {
        Handlers.Remove(kind, out var had);
        return () => Handlers[kind] = had;
    }

    /// Requests that are only read, or only answered.
    internal static string[] UnevenForVerification() =>
        [.. Members.Keys.Except(Handlers.Keys).Select(k => "read but not answered: " + k), .. Handlers.Keys.Except(Members.Keys).Select(k => "answered but not read: " + k)];

    internal static string[] DetailPartsForVerification => DetailParts;

    /// Everything the command dispatches: the requests of its handlers, with the members it reads for them and the engine's own catalogue.
    internal static Dictionary<string, Takes> FunctionsForVerification(EngineOption[] engine)
    {
        var all = new Dictionary<string, Takes>(StringComparer.Ordinal);
        foreach (string kind in Handlers.Keys)
        {
            all[kind] = new();
            if (kind == "details") foreach (string part in DetailParts) all["details=" + part] = new();
            foreach (string member in Members.GetValueOrDefault(kind, []).Concat(FullMembers.GetValueOrDefault(kind, [])))
                switch (member)
                {
                    case "options": foreach (string o in OptionNames.Except(kind == "change" ? OnceOptions : [])) all[$"{kind}.options.{o}"] = o == "piece_order" ? new(engine.First(e => e.Name == "bt-piece-selection-strategy").Values) : new(); break;
                    case "secrets": foreach (string s in Secrets) all[$"{kind}.secrets.{s}"] = new(); break;
                    case "set":
                        all["settings.set.enabled"] = new();
                        foreach (var s in DownloadsRules.All) all["settings.set." + s.Id] = new(s.Values, s.Min, s.Max);
                        foreach (var c in DownloadsRules.EngineChoices) all["settings.set." + c.Id] = new([.. c.Choices.Select(x => x.Value)]);
                        foreach (var o in engine.Where(o => !DownloadsRules.OwnedOptions.ContainsKey(o.Name))) all["settings.set." + o.Name] = new(o.Type == "enum" && o.Values.Length > 0 ? o.Values : null);
                        break;
                    default:
                        all[$"{kind}.{member}"] = (kind, member) switch
                        {
                            ("settings", "do") => new(Actions), ("change", "queue") => new(Places), ("change", "priority") => new(Priorities), ("change", "start") => new(["now"]), ("submit", "start") => new(Starts), ("submit", "torrents") => new(TorrentWays), _ => new(),
                        };
                        break;
                }
        }
        return all;
    }
}

// PROG-26: what the page binds against what the command dispatches, in both directions, with the choices.
internal static partial class DownloadsVerification
{
    /// One control: its functions, the values when it is a choice box, and whether that has an entry for any other value.
    sealed record Bound(string[] Does, string[] Choices, bool Open, string What);

    /// Rows of docs/DOWNLOADS-PARITY.md that are a way of handling the window, or the owner's.
    static readonly Dictionary<string, string> NoProgram = new()
    {
        ["owner:start_torbox_candidate"] = "CHO-2: only explicit owner confirmation can claim and release one TorBox candidate before its program chooses",
        ["window:open_file"] = "REM-7", ["window:show_in_folder"] = "REM-8", ["window:details_pane"] = "DET-1", ["window:reload_captcha"] = "CAP-4", ["window:open_options"] = "opens a part of the Add box",
        ["window:search_files"] = "ADD-1 and TORR-05, search the lists that find and list give", ["window:advanced"] = "SET-36, opens and filters the list", ["window:hosts_folder"] = "SET-32, opens a folder that settings names", ["window:close"] = "closes a window", ["owner:answer_captcha"] = "CAP-2", ["owner:sign_in_code"] = "MEGA-R1, the code of a second factor is typed by the owner only", ["owner:programs"] = "PROG-3 to PROG-6", ["owner:rights"] = "PROG-23",
    };

    /// How a request says what it is about and how it is answered; in the window that is the selection, and the owner himself.
    static readonly string[] Addresses = ["submission", "files", "downloads", "review", "key", "session", "sessions", "from", "keep", "captcha", "domain", "partial", "dry_run", "wait"];

    static readonly Dictionary<string, string> OnlyPrograms = new()
    {
        ["status"] = "a submission is a program's own", ["list.since"] = "STATE-16", ["submit.torrents=save"] = "as before full requests",
        ["submit.options.upload_limit_kb"] = "in the window after adding", ["submit.options.seed_ratio"] = "in the window after adding", ["submit.options.seed_minutes"] = "in the window after adding", ["submit.options.max_peers"] = "in the window after adding",
        ["submit.options.piece_order"] = "in the window after adding",
        ["submit.torrent_select"] = "initial exact source-member input for callers that already know the path; the window chooses manually",
    };

    static List<Bound> Walk(params DependencyObject[] roots)
    {
        var found = new List<Bound>();
        var seen = new HashSet<DependencyObject>();
        void Visit(DependencyObject o)
        {
            if (!seen.Add(o)) return;
            string[] does = DownloadFunctions.Of(o);
            if (does.Length > 0 || o is Button or MenuItem or ComboBox or TextBox or CheckBox or PasswordBox)
            {
                var choices = (o as ComboBox)?.Items.Cast<object>().Select(i => i switch { ComboBoxItem c => c.Tag?.ToString(), KeyValuePair<string, string> k => k.Key, KeyValuePair<int, string> k => k.Key.ToString(), _ => i.ToString() }).ToArray();
                string name = o is MenuItem { Header: string head } ? head : AutomationProperties.GetName(o) is { Length: > 0 } n ? n : (o as ContentControl)?.Content as string;
                // -1 is "Other…"; an empty one puts the default back.
                found.Add(new(does, choices == null ? null : [.. choices.Where(c => c is not ("-1" or "" or null))], choices?.Contains("-1") == true, $"{o.GetType().Name} \"{name}\""));
            }
            if (o is FrameworkElement { ContextMenu: { } menu }) Visit(menu);
            foreach (object child in LogicalTreeHelper.GetChildren(o)) if (child is DependencyObject d) Visit(d);
            if (o is ItemsControl { ItemsSource: not null } items) foreach (object item in items.Items) if (item is DependencyObject d) Visit(d);
        }
        foreach (var root in roots) Visit(root);
        return found;
    }

    /// Everything that only one side has, by name. Nothing when both are the same.
    static List<string> Drift(IEnumerable<Bound> page, Dictionary<string, DownloadProgramsCommand.Takes> command)
    {
        var wrong = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in page)
        {
            if (b.Does.Length == 0) { wrong.Add("not registered: " + b.What); continue; }
            foreach (string id in b.Does)
            {
                if (id.StartsWith("window:", StringComparison.Ordinal) || id.StartsWith("owner:", StringComparison.Ordinal)) { if (!NoProgram.ContainsKey(id)) wrong.Add($"no reason for {id}: {b.What}"); else used.Add(id); continue; }
                var takes = command.GetValueOrDefault(id);
                if (b.Choices == null || b.Does.Length > 1 || takes == null) { used.Add(id); continue; }
                if (takes.Values != null) { foreach (string c in b.Choices) used.Add($"{id}={c}"); continue; }
                used.Add(id);
                // Without an entry for another value the box has to offer all that a program may give.
                if (!b.Open && takes is { Min: { } min, Max: { } max } && !b.Choices.Select(long.Parse).Order().SequenceEqual(Enumerable.Range((int)min, (int)(max - min + 1)).Select(n => (long)n))
                    || !b.Open && takes is { Min: not null, Max: null })
                    wrong.Add($"{id}: the window offers {string.Join(",", b.Choices)}, a program may give {takes.Min} to {takes.Max?.ToString() ?? "any number"}");
            }
        }
        var there = command.SelectMany(c => c.Value.Values == null ? [c.Key] : c.Value.Values.Select(v => $"{c.Key}={v}")).ToHashSet(StringComparer.Ordinal);
        // A reason holds for every value of its function.
        bool Own(string id) => OnlyPrograms.ContainsKey(id) || OnlyPrograms.ContainsKey(id.Split('=')[0]) || Addresses.Contains(id[(id.IndexOf('.') + 1)..]);
        wrong.AddRange(used.Where(id => !id.Contains(':') && !there.Contains(id) && !OnlyPrograms.ContainsKey(id)).Select(id => "only the window has " + id));
        wrong.AddRange(there.Where(id => !used.Contains(id) && !Own(id)).Select(id => "only a program has " + id));
        wrong.AddRange(OnlyPrograms.Keys.Where(id => !there.Any(t => t == id || t.StartsWith(id + "=", StringComparison.Ordinal))).Concat(NoProgram.Keys.Where(id => !used.Contains(id))).Select(id => "a reason without its function: " + id));
        return wrong;
    }

    static async Task RunFunctionsAsync(DownloadsClient client, string profile, Action<bool, string> check)
    {
        var engine = await client.EngineOptionsAsync();
        var before = client.ReadSettings();
        var programs = new AllowedPrograms(client);
        var (me, key) = programs.Allow(null, "Functions", @"C:\Made up\functions.exe", profile);
        DownloadAddDialog add = null;
        try
        {
            client.UpdateSettings(s => { s.Folders.Enabled = true; s.Folders.Rules = [new() { Name = "One", Types = ["one"], Dir = "One" }, new() { Name = "Two", Types = ["two"], Dir = "Two" }]; });
            DownloadSignIns.Save("functions.example", "made-up", "made-up", client);
            var panel = new PerformancePanel { DownloadsClientInstance = client };
            panel.BuildDownloadsForVerification();
            add = DownloadAddDialog.MakeForVerification(client, profile);
            var view = new DownloadsSettingsView(null, () => client);
            view.LoadCatalogueForVerification(engine);
            List<Bound> signIn = null;
            DownloadsSettingsView.SignInShownForVerification = w => signIn = Walk(w);
            view.AskSignInForVerification();
            // Alt with an arrow, and the question about further links of a page, have no control of their own.
            Bound[] others = [new([.. PerformancePanel.QueueKeysForVerification.Select(w => "change.queue=" + w)], null, false, "Alt with an arrow"), new([MainWindow.GrabDoes], null, false, "Drop all")];
            List<Bound> Page() => [.. Walk([panel.DownloadsPageForVerification, .. panel.CaptchaPanelForVerification.PartsForVerification(), add, view]), .. signIn, .. others];

            var command = DownloadProgramsCommand.FunctionsForVerification(engine);
            var page = Page();
            List<string> drift = [.. Drift(page, command), .. DownloadProgramsCommand.UnevenForVerification()];
            check(drift.Count == 0 && page.Count > 150 && command.Count > 150, $"PROG-26 the window and the command have the same functions, options and choices ({page.Count} controls, {command.Count} members): {string.Join("; ", drift.Take(40))}");

            // The check of the check: what one side lacks is named.
            var fewer = command.Where(c => c.Key != "clear_finished").ToDictionary(c => c.Key, c => c.Value);
            var changed = command.ToDictionary(c => c.Key, c => c.Key == "submit.start" ? new(["now", "later", "paused"]) : c.Value);
            var without = page.Where(b => !b.Does.Contains("change.queue=top")).ToList();
            string one = string.Join("; ", Drift(page, fewer)), two = string.Join("; ", Drift(without, command)), three = string.Join("; ", Drift(page, changed).Order());
            check(one == "only the window has clear_finished" && two == "only a program has change.queue=top" && three == "only a program has submit.start=later; only the window has submit.start=next", $"PROG-26 a function or a choice that one side lacks is named: {one} / {two} / {three}");

            // The same with the real page and the real command.
            var menu = panel.DownloadsListForVerification.ContextMenu.Items;
            var top = menu.OfType<MenuItem>().First(m => (string)m.Header == "Move to top");
            int at = menu.IndexOf(top);
            menu.RemoveAt(at);
            var stray = new MenuItem { Header = "Something new" };
            menu.Add(stray);
            string gone = string.Join("; ", Drift(Page(), command).Order());
            menu.Remove(stray);
            menu.Insert(at, top);
            var order = panel.DetailsPieceOrderForVerification.Items;
            object last = order[^1];
            order.RemoveAt(order.Count - 1);
            string choice = string.Join("; ", Drift(Page(), command));
            order.Add(last);
            var putBack = DownloadProgramsCommand.WithoutHandlerForVerification("clear_finished");
            string request, refused, uneven;
            try
            {
                request = string.Join("; ", Drift(Page(), DownloadProgramsCommand.FunctionsForVerification(engine)));
                uneven = string.Join("; ", DownloadProgramsCommand.UnevenForVerification());
                var asked = await new DownloadProgramsCommand(client, ("functions.exe", @"C:\Made up\functions.exe")).AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["protocol"] = 1, ["request"] = "clear_finished", ["program"] = new JsonObject { ["name"] = "Functions", ["key"] = key }, ["review"] = "never" }));
                refused = (string)JsonNode.Parse(asked.Answer)!["state"];
            }
            finally { putBack(); }
            check(gone == "not registered: MenuItem \"Something new\"; only a program has change.queue=top" && choice == "only a program has change.options.piece_order=" + ((ComboBoxItem)last).Tag && request == "only the window has clear_finished" && uneven == "read but not answered: clear_finished" && refused == "bad_request"
                && Drift(Page(), DownloadProgramsCommand.FunctionsForVerification(engine)).Count == 0 && DownloadProgramsCommand.UnevenForVerification().Length == 0, $"PROG-26 so is a menu entry taken out or added, a choice taken out and the handler of a request taken out: {gone} / {choice} / {request}, {uneven}, {refused}");
        }
        finally
        {
            DownloadsSettingsView.SignInShownForVerification = null;
            DownloadSignIns.Remove("functions.example", client);
            client.UpdateSettings(s => s.Folders = before.Folders);
            programs.Remove(me.Id);
            add?.Close();
        }
    }
}
#endif
