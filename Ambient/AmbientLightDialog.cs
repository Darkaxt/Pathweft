// AMB-44, AMB-45, AMB-59, AMB-62 (docs/AMBILIGHT-PARITY.md): the window of a light with Device, Effect, Zones and Driver. What it asks and
// writes is in AmbientDevicesTab.Window.cs, its zones and its driver in AmbientLightDialog.Hardware.cs.
// After OfficeControl.cpp hardwareDialog and OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 61e5113.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientLightDialog : Window
{
    internal const int DeviceTab = 0, EffectTab = 1, ZonesTab = 2, DriverTab = 3;
    static readonly string[] TabNames = ["Device", "Effect", "Zones", "Driver"];

    enum Asked { No, NotNow, Waits, Failed, None, Shown }

    readonly AmbientDevicesTab.LightWork work;
    readonly Button[] tabButtons = new Button[4];
    readonly UIElement[] tabViews = new UIElement[4];
    readonly ContentControl deviceHost = new() { Focusable = false }, editorHost = new() { Focusable = false };
    readonly TextBlock owner = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) }, line = ShortLine("");
    readonly TextBlock said = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly Button follow, again, keep, close, apply;
    (string Label, string Value)[] facts;
    LightEffectPart[] parts = [];
    LightEffectEditor editor;
    Asked asked;
    string failure;
    int activeTab;
    bool busy, closed;

    /// Why the light's effects could not be read or the last effect was refused, while that was not done since.
    internal string Refusal { get; private set; }
    /// What goes on in it.
    internal Task Working { get; private set; } = Task.CompletedTask;

    internal AmbientLightDialog(Window owner, AmbientDevicesTab.LightWork work, int initialTab)
    {
        this.work = work;
        (Owner, Title, Width, Height, ResizeMode, ShowInTaskbar) = (owner, work.Name, 500, 520, ResizeMode.NoResize, false);
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        said.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 12) };
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            tabs.Children.Add(tabButtons[i] = Command(TabNames[i], TabNames[i], () => SelectTab(index)));
            tabButtons[i].Margin = new(0, 0, 6, 0);
        }

        follow = Command("Follow the screen", "Follow the screen", () => Start(FollowAsync));
        again = Command("Try again", "Ask for the effects again", () => { asked = Asked.No; Update(); });
        (again.HorizontalAlignment, again.Margin) = (HorizontalAlignment.Left, new(0, 6, 0, 0));
        var whose = new DockPanel { Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(follow, Dock.Right);
        whose.Children.Add(follow); whose.Children.Add(this.owner);
        tabViews[DeviceTab] = deviceHost;
        tabViews[EffectTab] = new StackPanel { Children = { whose, line, again, editorHost } };
        tabViews[ZonesTab] = zonesPanel;
        tabViews[DriverTab] = driverPanel;
        ShowHardware();

        var host = new Grid();
        foreach (var view in tabViews) host.Children.Add(view);
        var scroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        keep = Command("Keep in the light", "Keep in the light", () => Start(KeepAsync));
        keep.ToolTip = "Writes the effect into the light's own memory";
        close = Command("Close", "Close", () => { });
        close.IsCancel = true;
        apply = Command("Apply", "Apply", () => Start(ApplyAsync));
        (apply.IsDefault, apply.Tag) = (true, "on");
        close.Margin = apply.Margin = new(8, 0, 0, 0);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0), Children = { keep, close, apply } };

        var all = new DockPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        DockPanel.SetDock(tabs, Dock.Top); DockPanel.SetDock(footer, Dock.Bottom); DockPanel.SetDock(said, Dock.Bottom);
        foreach (UIElement part in new UIElement[] { tabs, footer, said, scroll }) all.Children.Add(part);
        var root = new Grid { Background = MainWindow.Tint(), Children = { all } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);

        work.Changed += Update;
        Closed += (_, _) => { closed = true; work.Changed -= Update; work.End(); };
        SelectTab(Math.Clamp(initialTab, 0, TabNames.Length - 1));
    }

    static Button Command(string text, string name, Action run)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(12, 4, 12, 4) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    static TextBlock ShortLine(string text)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return line;
    }

    static void Shown(UIElement part, bool shown) => part.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    internal void SelectTab(int index)
    {
        activeTab = index;
        for (int i = 0; i < TabNames.Length; i++)
        {
            tabButtons[i].Tag = i == index ? "on" : null;
            Shown(tabViews[i], i == index);
        }
        Update();
    }

    /// The tab's lights are new, or something was done here.
    void Update()
    {
        if (closed) return;
        if (work.Facts() is { } now && (facts == null || !now.SequenceEqual(facts))) deviceHost.Content = DeviceView(facts = now);
        if (work.Found()) ShowHardware();
        else UpdateHardware();
        // the light is asked only here: when Effect is chosen first, when that was not possible and is now, and when it is tried again
        if (activeTab == EffectTab && !busy && (asked == Asked.No || asked == Asked.NotNow && work.NoEffects() == null)) { Start(LoadAsync); return; }

        owner.Text = work.Says;
        Shown(follow, work.CanFollow);
        follow.IsEnabled = keep.IsEnabled = editorHost.IsEnabled = !busy;
        string not = work.NoEffects();
        line.Text = asked switch
        {
            Asked.Waits => "Asking the light for its effects\u2026",
            Asked.Failed => failure,
            Asked.None => "This light has no effects to choose here.",
            Asked.NotNow or Asked.Shown => not ?? "",
            _ => "",
        };
        Shown(line, line.Text != "");
        Shown(again, asked == Asked.Failed);
        apply.IsEnabled = !busy && not == null;
        Shown(apply, activeTab == EffectTab && editor != null);
        Shown(keep, activeTab == EffectTab && work.CanKeep);
    }

    void Say(string words)
    {
        said.Text = words ?? "";
        Shown(said, words != null);
    }

    /// One thing at a time. The page and the light are read again after each.
    void Start(Func<Task> what)
    {
        if (!busy) Working = RunAsync(what);
    }

    async Task RunAsync(Func<Task> what)
    {
        busy = true;
        Say(null);
        Update();
        try { await what(); }
        finally { busy = false; Update(); }
    }

    // ---- its effects

    async Task LoadAsync()
    {
        if (work.NoEffects() != null) { asked = Asked.NotNow; return; }
        asked = Asked.Waits;
        Update();
        try
        {
            var read = await work.ReadAsync();
            Refusal = null;
            ShowEffects(read, 0);
            Say(work.Notice);
        }
        catch (InvalidOperationException error) { (asked, failure, Refusal) = (Asked.Failed, error.Message, error.Message); }
    }

    void ShowEffects(LightEffectPart[] read, int first)
    {
        if (work.Notice != null) ShowHardware();
        parts = read;
        asked = read.Length == 0 ? Asked.None : Asked.Shown;
        editorHost.Content = editor = read.Length == 0 ? null : new LightEffectEditor(this, read, first);
        if (editor != null) editor.Edited += () => { work.Withdraw(); Update(); };
    }

    /// AMB-62: what was refused is said, and what was chosen stays to be tried again.
    async Task ApplyAsync()
    {
        if (editor == null) return;
        int part = editor.SelectedPart;
        var choice = editor.BuildResult();
        try
        {
            await work.ApplyAsync(part, choice);
            Refusal = null;
            await TakenAsync(part, choice);
        }
        catch (InvalidOperationException error)
        {
            string called = parts[part].Kinds.FirstOrDefault(k => k.Id == choice.Type)?.Name;
            Refusal = error.Message;
            parts[part] = parts[part] with { Now = choice };
            if (work.Rereads(error)) await ReadAgainAsync(part, choice, called);
            Say(Refusal);
        }
        await work.AfterAsync();
    }

    /// The light has it: the choice of this part begins with it from now on, and the others with what they show since.
    async Task TakenAsync(int part, LightEffectChoice choice)
    {
        parts[part] = parts[part] with { Now = choice };
        if (parts.Length == 1) return;
        try
        {
            var read = await work.ReadAsync();
            if (work.Notice != null || read.Length != parts.Length)
            {
                ShowEffects(read, part);
                Say(work.Notice);
                return;
            }
            for (int i = 0; i < read.Length; i++) if (i != part) parts[i] = read[i]; // the editor has the same array
        }
        catch (InvalidOperationException) { } // the light has the effect all the same
    }

    async Task ReadAgainAsync(int part, LightEffectChoice choice, string called)
    {
        try
        {
            var read = await work.ReadAsync();
            if (part >= read.Length) return; // the choice stays, and is refused again while it does not fit
            // the same effect, also where it has another number now
            var kinds = read[part].Kinds;
            var same = kinds.FirstOrDefault(k => k.Id == choice.Type && k.Name == called) ?? kinds.FirstOrDefault(k => k.Name == called) ?? kinds.FirstOrDefault(k => k.Id == choice.Type);
            read[part] = read[part] with { Now = choice with { Type = same?.Id ?? choice.Type } };
            ShowEffects(read, part);
        }
        catch (InvalidOperationException) { } // the refusal is said
    }

    async Task FollowAsync()
    {
        try { await work.FollowAsync(); }
        catch (InvalidOperationException error) { Say(error.Message); }
        await work.AfterAsync();
    }

    async Task KeepAsync()
    {
        try
        {
            await work.KeepAsync();
            Say("The effect is kept in the light.");
        }
        catch (InvalidOperationException error) { Say(error.Message); }
        await work.AfterAsync();
    }

    // ---- what it is

    static FrameworkElement DeviceView((string Label, string Value)[] facts)
    {
        if (facts.Length == 0) return ShortLine("This light does not report device details.");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < facts.Length; i++)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = new TextBlock { Text = facts[i].Label, FontSize = 11.5, Margin = new(0, 3, 14, 3) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var value = new TextBox { Text = facts[i].Value, FontSize = 11.5, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(0), Margin = new(0, 3, 0, 3) };
            value.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(value, facts[i].Label);
            Grid.SetRow(label, i); Grid.SetRow(value, i); Grid.SetColumn(value, 1);
            grid.Children.Add(label); grid.Children.Add(value);
        }
        return grid;
    }

    /// For its picture: with its effects, where it has any.
    internal async Task<bool> ReadyAsync()
    {
        await Working;
        return editor != null;
    }

#if DEBUG
    internal int ActiveTabForVerification => activeTab;
    internal Button[] TabButtonsForVerification => tabButtons;
    internal LightEffectEditor EditorForVerification => editor;
    internal LightEffectPart[] PartsForVerification => parts;
    internal Panel ZonesForVerification => zonesPanel;
    internal Panel DriverForVerification => driverPanel;
    internal string SaidForVerification => said.Visibility == Visibility.Visible ? said.Text : null;
    internal bool BusyForVerification => busy;
    internal string OwnerForVerification => owner.Text;
    internal string LineForVerification => line.Visibility == Visibility.Visible ? line.Text : null;
    internal (Button Follow, Button Again, Button Keep, Button Apply) CommandsForVerification => (follow, again, keep, apply);

    /// Chooses what `pick` says, by the same way as the buttons, until the light takes it or null is said. Its arguments: the light, what
    /// can be chosen, and why the last choice was refused.
    internal async Task DriveForVerification(Func<string, LightEffectPart[], string, (int Part, LightEffectChoice Choice)?> pick)
    {
        SelectTab(EffectTab);
        await Working;
        string why = null;
        while (editor != null && pick(Title, [.. parts], why) is { } picked)
        {
            editor.Put(picked.Part, picked.Choice);
            Start(ApplyAsync);
            await Working;
            if (Refusal == null) return;
            why = Refusal;
        }
    }
#endif
}
