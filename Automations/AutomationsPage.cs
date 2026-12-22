using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Automations;

// AUTO-06 (docs/AUTOMATION.md): Settings, Automation: the switch, and the automations as Settings, Actions lists its actions.
internal sealed class AutomationsPage : ContentControl
{
    readonly CheckBox on = new() { Content = "Automations", Margin = new(0, 2, 0, 8), ToolTip = "Runs your automations when their events happen, also while Pathweft's window is closed" };
    readonly StackPanel list = new(), shown = new();
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly HashSet<string> running = [];
    readonly CancellationTokenSource closed = new();
    AutomationStore.Contents contents = new(false, []);
    (DateTime Items, DateTime Runs) seen;
    bool filling;

#if DEBUG
    internal Func<AutomationItem, AutomationItem> EditForVerification;
    internal Func<string, bool> ConfirmForVerification;
    internal string[] RowsForVerification => list.Children.OfType<Grid>().Select(r => string.Join(" | ", ((StackPanel)r.Children[1]).Children.OfType<TextBlock>().Select(t => t.Text))).ToArray();
    internal bool ListShownForVerification => shown.Visibility == Visibility.Visible;
    internal string StatusForVerification => status.Text;
    internal void SwitchForVerification(bool to) { on.IsChecked = to; Save(contents with { On = to }); }
#endif

    internal AutomationsPage()
    {
        Focusable = false;
        AutomationProperties.SetName(this, "Automation");
        AutomationProperties.SetName(list, "Automations");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        status.Margin = new(0, 4, 0, 4);
        on.Click += (_, _) => { if (!filling) Save(contents with { On = on.IsChecked == true }); };
        var bar = new WrapPanel { Margin = new(0, 2, 0, 0) };
        bar.Children.Add(Wide("Add automation…", () => _ = EditAsync(null)));
        if (AutomationImport.Source != null) bar.Children.Add(Wide("Import from Lenovo Legion Toolkit…", Import));
        shown.Children.Add(list); shown.Children.Add(bar);
        Content = new StackPanel { Children = { on, shown, status } };
        timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => { if (IsVisible) { Refresh(); timer.Start(); _ = KnowDevices(); } else timer.Stop(); };
    }

    /// The window closes: a run started here ends with it.
    internal void Leave() { timer.Stop(); closed.Cancel(); }

    /// What the laptop and the cooler offer is asked once, before an editor needs it.
    Task known;
    Task KnowDevices() => known ??= AutomationDevices.RefreshAsync(closed.Token);

    void Refresh(bool always = false)
    {
        var stamp = (File.GetLastWriteTimeUtc(AutomationStore.FilePath), File.GetLastWriteTimeUtc(AutomationRuns.FilePath));
        if (!always && stamp == seen) return;
        seen = stamp;
        string damaged = null;
        try { contents = AutomationStore.Read(out damaged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "The automations could not be read: " + ex.Message; return; }
        filling = true;
        on.IsChecked = contents.On;
        filling = false;
        shown.Visibility = contents.On ? Visibility.Visible : Visibility.Collapsed;
        status.Text = damaged != null ? $"The saved automations could not be read. A copy is kept as {Path.GetFileName(damaged)}." : contents.On && contents.Items.Length == 0 ? "No automations yet." : "";
        var runs = AutomationRuns.Read();
        list.Children.Clear();
        for (int i = 0; i < contents.Items.Length; i++) list.Children.Add(RowOf(contents.Items[i], i, runs.GetValueOrDefault(contents.Items[i].Id)));
    }

    Grid RowOf(AutomationItem item, int at, AutomationOutcome last)
    {
        var row = new Grid { Margin = new(0, 0, 0, 6) };
        foreach (var w in new[] { new GridLength(52), new GridLength(1, GridUnitType.Star), new GridLength(34), new GridLength(34), new GridLength(34) }) row.ColumnDefinitions.Add(new() { Width = w });
        // One run by hand has nothing to switch off.
        var enabled = new CheckBox { IsChecked = item.Enabled, VerticalAlignment = VerticalAlignment.Center, Visibility = item.ByHand ? Visibility.Hidden : Visibility.Visible };
        AutomationProperties.SetName(enabled, item.Name);
        enabled.Click += (_, _) => Replace(item with { Enabled = enabled.IsChecked == true });
        row.Children.Add(enabled);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        string what = AutomationText.OfEvents(item), does = string.Join(", then ", item.Steps.Select(AutomationText.OfStep));
        text.Children.Add(Small(what, what + "\n" + does));
        if (running.Contains(item.Id)) text.Children.Add(Small("Running…"));
        else if (last != null)
        {
            var line = Small(LastRun(last), last.Failed.Length > 0 ? string.Join("\n", last.Failed) : null);
            if (last.Failed.Length > 0) line.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
            text.Children.Add(line);
        }
        Grid.SetColumn(text, 1); row.Children.Add(text);

        Icon(2, "", "Run now", () => _ = RunAsync(item));
        Icon(3, "", "Edit", () => _ = EditAsync(item));
        var more = Icon(4, "", "More", null);
        var menu = new ContextMenu { PlacementTarget = more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        Entry("Duplicate", true, () => Save(contents with { Items = [.. contents.Items[..(at + 1)], item with { Id = AutomationItem.New("").Id, Name = item.Name + " (copy)", Enabled = false }, .. contents.Items[(at + 1)..]] }));
        Entry("Move up", at > 0, () => Move(at, at - 1));
        Entry("Move down", at < contents.Items.Length - 1, () => Move(at, at + 1));
        Entry("Delete…", true, () => Delete(item));
        more.Click += (_, _) => menu.IsOpen = true;
        return row;

        void Entry(string name, bool can, Action run) { var m = new MenuItem { Header = name, IsEnabled = can }; m.Click += (_, _) => run(); menu.Items.Add(m); }
        Button Icon(int column, string glyph, string tip, Action run)
        {
            var b = new Button { Content = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new(7, 5, 7, 5), ToolTip = tip };
            b.SetResourceReference(StyleProperty, "Ghost");
            AutomationProperties.SetName(b, tip + " " + item.Name);
            if (run != null) b.Click += (_, _) => run();
            Grid.SetColumn(b, column); row.Children.Add(b);
            return b;
        }
    }

    internal static string LastRun(AutomationOutcome last)
    {
        var when = last.Started.ToLocalTime();
        string at = when.Date == DateTime.Today ? when.ToString("t") : when.ToString("g");
        string how = last.Failed.Length > 0 ? $"{last.Failed.Length} step{(last.Failed.Length == 1 ? "" : "s")} failed" : last.Interrupted ? "stopped by a newer event" : last.Ended == null ? "did not finish" : "done";
        return $"Last run {at} ({last.By}): {how}";
    }

    async Task RunAsync(AutomationItem item)
    {
        if (!running.Add(item.Id)) return;
        Refresh(always: true);
        try
        {
            var outcome = await AutomationRunner.RunByHandAsync(item.Id, AutomationSteps.Of, AutomationHost.Notice, closed.Token);
            running.Remove(item.Id);
            Refresh(always: true);
            if (outcome.Failed.Length > 0) status.Text = $"{item.Name}. {string.Join(" ", outcome.Failed)}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { running.Remove(item.Id); Refresh(always: true); status.Text = ex.Message; }
    }

    async Task EditAsync(AutomationItem item)
    {
        await KnowDevices();
        if (closed.IsCancellationRequested) return;
        var from = item ?? AutomationItem.New("") with { Enabled = true };
#if DEBUG
        var changed = EditForVerification != null ? EditForVerification(from) : AutomationEditor.Ask(Window.GetWindow(this), from, contents.Items);
#else
        var changed = AutomationEditor.Ask(Window.GetWindow(this), from, contents.Items);
#endif
        if (changed == null) return;
        if (item == null) Save(contents with { Items = [.. contents.Items, changed] }); else Replace(changed);
    }

    void Delete(AutomationItem item)
    {
        string question = $"Delete \"{item.Name}\"?";
        string users = string.Join(", ", contents.Items.Where(i => i.Steps.Any(s => s.Kind == "automation.run" && s["automation"] == item.Id)).Select(i => i.Name));
        string detail = users.Length > 0 ? "It is a step of: " + users : "It cannot be brought back.";
#if DEBUG
        bool yes = ConfirmForVerification != null ? ConfirmForVerification(question + " " + detail) : PromptDialog.Choose(Window.GetWindow(this), question, detail, "Delete", "Cancel") == 0;
#else
        bool yes = PromptDialog.Choose(Window.GetWindow(this), question, detail, "Delete", "Cancel") == 0;
#endif
        if (yes) Save(contents with { Items = [.. contents.Items.Where(i => i.Id != item.Id)] });
    }

    void Import()
    {
        try
        {
            var (added, without) = AutomationImport.Read(AutomationImport.Source);
            if (added.Length > 0) Save(contents with { Items = [.. contents.Items, .. added] });
            status.Text = $"{added.Length} automation{(added.Length == 1 ? "" : "s")} added, switched off." + (without.Length > 0 ? " Left out, because Pathweft has nothing like it: " + string.Join(", ", without) + "." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { status.Text = "The toolkit's automations could not be read: " + ex.Message; }
    }

    void Move(int from, int to)
    {
        var items = contents.Items.ToList();
        var item = items[from];
        items.RemoveAt(from); items.Insert(to, item);
        Save(contents with { Items = [.. items] });
    }

    void Replace(AutomationItem changed) => Save(contents with { Items = [.. contents.Items.Select(i => i.Id == changed.Id ? changed : i)] });

    void Save(AutomationStore.Contents to)
    {
        try { AutomationStore.Write(to); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Refresh(always: true); status.Text = "This could not be saved: " + ex.Message; return; }
        contents = to;
        Refresh(always: true);
        _ = HelperAsync();
    }

    /// The running helper follows the file by itself; it only has to be started when it is needed now, or ended when nothing needs it.
    async Task HelperAsync()
    {
        if (Settings.Profile != null) return;
        try { if (AutomationHost.Wanted ? !Agent.IsReady : Agent.IsReady && !Agent.Wanted) await Agent.ApplyAsync(Environment.ProcessPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception) { status.Text = ex.Message; }
    }

    static TextBlock Small(string text, string tip = null)
    {
        var t = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = tip ?? text };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        t.FontSize = 11;
        return t;
    }

    static Button Wide(string text, Action run)
    {
        var b = new Button { Content = text };
        b.SetResourceReference(StyleProperty, "Tab");
        b.Click += (_, _) => run();
        return b;
    }
}
