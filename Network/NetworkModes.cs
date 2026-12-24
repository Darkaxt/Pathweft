using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FileExplorer;

// NET-98: how Protect treats programs: Click to block (as always), Ask to connect, Block all; and named sets of blocks.
internal sealed record NetworkModes(string Mode, string Before, bool Walled, NetworkAsk[] Asks, NetworkProfile[] Profiles, string Profile, NetworkProfileJob Job, string Problem)
{
    internal static readonly (string Id, string Label, string About)[] All =
    [
        ("click", "Click to block", "A program uses the network until you block it"),
        ("ask", "Ask to connect", "A new program is blocked until you allow it; the programs known now are not touched"),
        ("block_all", "Block all", "Everything is blocked, except Pathweft, its services, Tailscale, DHCP and DNS"),
    ];
    internal string Label => All.FirstOrDefault(m => m.Id == Mode).Label ?? Mode;

    internal static NetworkModes Parse(JsonElement e)
    {
        static JsonElement[] List(JsonElement x, string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToArray() : [];
        static bool Yes(JsonElement x, string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        var job = e.TryGetProperty("job", out var j) && j.ValueKind == JsonValueKind.Object
            ? new NetworkProfileJob(NetworkEvent.Text(j, "name"), NetworkTraffic.Long(j, "done"), NetworkTraffic.Long(j, "total"), Yes(j, "running"), List(j, "failures").Select(f => f.ToString()).ToArray()) : null;
        return new(NetworkEvent.Text(e, "mode") ?? "click", NetworkEvent.Text(e, "before") ?? "click", Yes(e, "walled"),
            List(e, "asks").Select(a => new NetworkAsk(NetworkTraffic.Long(a, "app"), NetworkEvent.Text(a, "name") ?? "A program", NetworkEvent.Text(a, "path"), NetworkEvent.Text(a, "publisher"), DateTimeOffset.FromUnixTimeSeconds(NetworkTraffic.Long(a, "t")))).ToArray(),
            List(e, "profiles").Select(p => new NetworkProfile(NetworkEvent.Text(p, "name") ?? "", NetworkEvent.Text(p, "mode"), NetworkTraffic.Long(p, "blocks"), NetworkTraffic.Long(p, "allows"), Yes(p, "in_force"))).ToArray(),
            NetworkEvent.Text(e, "profile"), job, NetworkEvent.Text(e, "problem"));
    }
}
internal sealed record NetworkAsk(long App, string Name, string Path, string Publisher, DateTimeOffset Time);
internal sealed record NetworkProfile(string Name, string Mode, long Blocks, long Allows, bool InForce);
internal sealed record NetworkProfileJob(string Name, long Done, long Total, bool Running, string[] Failures);

internal sealed partial class PerformancePanel
{
    NetworkModes networkModes;
    readonly Button networkModeButton = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock networkModeText = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Border networkAskCard = new() { CornerRadius = new(8), BorderThickness = new(1), Padding = new(14, 10, 14, 10), Margin = new(0, 6, 0, 6), Visibility = Visibility.Collapsed };
    readonly StackPanel networkAskRows = new();
    string networkAskShown;
    bool networkModeBusy;
    Task networkModeChange = Task.CompletedTask;
#if DEBUG
    // Answers the questions of this file in checks: the question, then what was chosen (or the name).
    internal Func<string, bool> NetworkModeAskForVerification;
    internal Func<string> NetworkProfileNameForVerification;
#endif

    void BuildNetworkModes(DockPanel bar, StackPanel cards)
    {
        NetworkToggle(networkModeButton, "Mode", "How Protect treats programs, and saved profiles", "\uE945");
        networkModeButton.Margin = new(8, 0, 0, 6); networkModeButton.VerticalAlignment = VerticalAlignment.Bottom;
        if (networkModeButton.Content is StackPanel content && content.Children.OfType<TextBlock>().LastOrDefault() is { } label) { content.Children.Remove(label); content.Children.Add(networkModeText); }
        networkModeButton.Click += (_, _) => { var menu = NetworkModeMenu(); menu.PlacementTarget = networkModeButton; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; };
        DockPanel.SetDock(networkModeButton, Dock.Left); bar.Children.Insert(bar.Children.Count - 1, networkModeButton);
        networkAskCard.SetResourceReference(Border.BackgroundProperty, "CardBackground"); networkAskCard.SetResourceReference(Border.BorderBrushProperty, "RiskCaution");
        AutomationProperties.SetName(networkAskCard, "Programs waiting for an answer"); networkAskCard.Child = new ScrollViewer { Content = networkAskRows, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        cards.Children.Insert(0, networkAskCard);
    }

    async Task ReadNetworkModesAsync(CancellationToken token)
    {
        if (networkModeBusy) return;
        if (await AlertsReader.RequestAsync("protect_modes", null, token) is { } answer && !token.IsCancellationRequested && !networkModeBusy) { networkModes = NetworkModes.Parse(answer); ShowNetworkModes(); }
    }

    void ShowNetworkModes()
    {
        networkModeButton.Visibility = networkModes == null ? Visibility.Collapsed : Visibility.Visible;
        ShowNetworkHeading();
        if (networkModes is not { } m) { networkAskCard.Visibility = Visibility.Collapsed; networkAskShown = null; return; }
        string profile = m.Profiles.FirstOrDefault(p => p.InForce)?.Name;
        networkModeText.Text = m.Label + (profile == null ? "" : " · " + profile) + " ▾";
        networkModeButton.Tag = m.Mode == "click" ? null : "on"; networkModeButton.IsEnabled = !networkModeBusy;
        networkModeText.ClearValue(TextBlock.ForegroundProperty); if (m.Mode == "block_all") networkModeText.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
        string name = "Mode: " + m.Label + (profile == null ? "" : ", profile " + profile) + (m.Problem == null ? "" : "\n" + m.Problem); networkModeButton.ToolTip = name; AutomationProperties.SetName(networkModeButton, name);
        networkAskCard.Visibility = m.Asks.Length > 0 || m.Problem != null ? Visibility.Visible : Visibility.Collapsed;
        // Built again only when somebody else waits: a button must not vanish under the pointer.
        string shown = string.Join(",", m.Asks.Select(a => a.App)) + networkModeBusy + m.Problem;
        if (shown == networkAskShown) return;
        networkAskShown = shown; networkAskRows.Children.Clear();
        if (m.Problem != null)
        {
            var problem = new TextBlock { Text = m.Problem, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, m.Asks.Length > 0 ? 8 : 0) };
            problem.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh"); networkAskRows.Children.Add(problem);
        }
        if (m.Asks.Length == 0) return;
        networkAskRows.Children.Add(new TextBlock { Text = m.Asks.Length == 1 ? "A new program waits for an answer" : $"{m.Asks.Length:N0} new programs wait for an answer", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) });
        foreach (var ask in m.Asks)
        {
            var row = new DockPanel { Margin = new(0, 3, 0, 3), ToolTip = ask.Path };
            Button Answer(string text, bool allow)
            {
                var button = Action(text, () => AnswerNetworkAsk(ask, allow)); button.Margin = new(6, 0, 0, 0); button.IsEnabled = !networkModeBusy;
                AutomationProperties.SetName(button, $"{text}: {ask.Name}"); DockPanel.SetDock(button, Dock.Right); return button;
            }
            row.Children.Add(Answer("Keep blocked", false)); row.Children.Add(Answer("Allow", true));
            var publisher = new TextBlock { Text = $"{(string.IsNullOrEmpty(ask.Publisher) ? "Unsigned" : ask.Publisher)} · {ask.Time.ToLocalTime():g}", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            publisher.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var program = new TextBlock { Text = ask.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 }; DockPanel.SetDock(program, Dock.Left);
            row.Children.Add(program); row.Children.Add(publisher); networkAskRows.Children.Add(row);
        }
    }

    ContextMenu NetworkModeMenu()
    {
        var menu = new ContextMenu(); var m = networkModes;
        if (m == null) return menu;
        foreach (var (id, label, about) in NetworkModes.All)
        {
            var item = new MenuItem { Header = label, ToolTip = about, IsCheckable = true, IsChecked = m.Mode == id };
            item.Click += (_, _) => { if (m.Mode != id) ChangeNetworkMode(id); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        foreach (var p in m.Profiles)
        {
            var item = new MenuItem { Header = p.Name.Replace("_", "__"), IsChecked = p.InForce, ToolTip = $"{p.Blocks:N0} blocked, {p.Allows:N0} allowed · {NetworkModes.All.FirstOrDefault(x => x.Id == p.Mode).Label}" };
            var apply = new MenuItem { Header = "Apply" }; apply.Click += (_, _) => ApplyNetworkProfile(p.Name); item.Items.Add(apply);
            var remove = new MenuItem { Header = "Remove" }; remove.Click += (_, _) => { if (AskNetworkMode($"Remove the profile “{p.Name}”?", "Programs keep what they have now.", "Remove")) ChangeNetworkModes("protect_profile", new { action = "remove", name = p.Name }, $"Profile {p.Name} removed"); };
            item.Items.Add(remove); menu.Items.Add(item);
        }
        var save = new MenuItem { Header = "Save as profile…" }; save.Click += (_, _) => SaveNetworkProfile(); menu.Items.Add(save);
        return menu;
    }

    bool AskNetworkMode(string question, string detail, string yes)
    {
#if DEBUG
        if (NetworkModeAskForVerification != null) return NetworkModeAskForVerification(question);
#endif
        return PromptDialog.Choose(Window.GetWindow(this), question, detail, yes, "Cancel") == 0;
    }

    void ChangeNetworkMode(string mode)
    {
        if (networkModeBusy) return;
        if (mode == "block_all" && !AskNetworkMode("Block everything?", "Every program loses the network, except Pathweft, its services, Tailscale, DHCP and DNS. A Remote Desktop session to this PC ends, and a DNS-over-HTTPS program on this PC is blocked too. It ends with End, or when Windows restarts.", "Block all")) return;
        string left = networkModes?.Asks.Length > 0 && mode == "click" ? " The programs that waited are allowed." : "";
        ChangeNetworkModes("protect_mode", new { mode }, (NetworkModes.All.FirstOrDefault(m => m.Id == mode).Label ?? mode) + " is on." + left);
    }
    void AnswerNetworkAsk(NetworkAsk ask, bool allow) => ChangeNetworkModes("protect_ask", new { app = ask.App, allow }, $"{ask.Name}: {(allow ? "allowed" : "stays blocked")}.");

    void SaveNetworkProfile()
    {
        string name;
#if DEBUG
        if (NetworkProfileNameForVerification != null) name = NetworkProfileNameForVerification(); else
#endif
        name = PromptDialog.Ask(Window.GetWindow(this), "Save as profile", "Name for the blocks and the mode in force now", networkModes?.Profile ?? "", "Save", selectAll: true);
        if (name == null) return;
        if (name.Length > 60) name = name[..60].Trim();
        if (networkModes?.Profiles.Any(p => p.Name == name) == true && !AskNetworkMode($"Replace the profile “{name}”?", "It then holds the blocks and the mode in force now.", "Replace")) return;
        ChangeNetworkModes("protect_profile", new { action = "save", name }, $"Profile {name} saved.");
    }
    void ApplyNetworkProfile(string name) => ChangeNetworkModes("protect_profile", new { action = "apply", name }, $"Profile {name} is in force.");

    void ChangeNetworkModes(string op, object change, string done)
    {
        if (networkModeBusy || disposed) return;
        networkModeBusy = true; ShowNetworkModes(); networkModeChange = ChangeNetworkModesAsync(op, change, done, networkAlertsStop.Token);
    }

    async Task ChangeNetworkModesAsync(string op, object change, string done, CancellationToken token)
    {
        string problem = null;
        try
        {
            var answer = await AlertsReader.RequestAsync(op, change, token);
            if (answer == null) problem = AlertsReader.LastError ?? "The network monitor service is not running.";
            else networkModes = NetworkModes.Parse(answer.Value);
            // A profile is applied in the background, rule by rule.
            while (problem == null && networkModes.Job is { Running: true } job)
            {
                ProtectSay($"Applying profile {job.Name}: {job.Done:N0} of {job.Total:N0}", "", Said($"Applying {job.Name}: {job.Done:N0} of {job.Total:N0}", "Accent"));
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                if (await AlertsReader.RequestAsync("protect_modes", null, token) is { } next) networkModes = NetworkModes.Parse(next); else problem = AlertsReader.LastError ?? "The network monitor service stopped.";
            }
            if (problem == null && op == "protect_profile" && change.GetType().GetProperty("action")?.GetValue(change) as string == "apply" && networkModes.Job is { Failures.Length: > 0 } failed)
                problem = $"{failed.Failures.Length:N0} change{(failed.Failures.Length == 1 ? "" : "s")} failed: {failed.Failures[0]}";
        }
        catch (InvalidOperationException error) { problem = error.Message; }
        catch (OperationCanceledException) { return; }
        finally { networkModeBusy = false; }
        if (disposed) return;
        networkAskShown = null; ShowNetworkModes();
        if (problem != null) ProtectSay(problem, problem, Said("Failed", "RiskHigh"));
        else ProtectSay(done, "", Said(done, networkModes.Mode == "block_all" && op == "protect_mode" ? "RiskHigh" : "NetworkAllowed"));
        CheckNetworkAlertsSoon();
        await ReloadProtectKeepingStatus();
    }

    // NET-99: how long a program's notices are held back.
    static readonly (string Label, Func<DateTimeOffset, DateTimeOffset> Until)[] SnoozeChoices =
    [
        ("1 hour", t => t.AddHours(1)), ("3 hours", t => t.AddHours(3)), ("12 hours", t => t.AddHours(12)),
        ("1 day", t => t.AddDays(1)), ("7 days", t => t.AddDays(7)), ("1 month", t => t.AddMonths(1)),
    ];
    MenuItem SnoozeMenu(string target, bool muted, DateTimeOffset? until)
    {
        var menu = new MenuItem { Header = until is { } end ? "Notices snoozed until " + end.ToLocalTime().ToString("g") : "Snooze notices", IsEnabled = !muted };
        foreach (var (label, then) in SnoozeChoices)
        {
            var item = new MenuItem { Header = label }; item.Click += (_, _) => SnoozeNetwork(target, then(DateTimeOffset.UtcNow)); menu.Items.Add(item);
        }
        if (until != null)
        {
            var end2 = new MenuItem { Header = "End now" }; end2.Click += (_, _) => SnoozeNetwork(target, null); menu.Items.Add(new Separator()); menu.Items.Add(end2);
        }
        return menu;
    }

#if DEBUG
    internal NetworkModes NetworkModesForVerification => networkModes;
    internal Button NetworkModeButtonForVerification => networkModeButton;
    internal ContextMenu NetworkModeMenuForVerification() => NetworkModeMenu();
    internal Task NetworkModeChangeForVerification => networkModeChange;
    internal Button[] NetworkAskButtonsForVerification => networkAskCard.Visibility != Visibility.Visible ? [] : networkAskRows.Children.OfType<DockPanel>().SelectMany(r => r.Children.OfType<Button>()).ToArray();
    internal string NetworkModeProblemForVerification => networkAskCard.Visibility != Visibility.Visible || networkModes?.Problem == null ? null : ((TextBlock)networkAskRows.Children[0]).Text;
#endif
}
