// AMB-27 (docs/AMBILIGHT.md), AMB-42 (docs/AMBILIGHT-PARITY.md): the Day and night tab of the Lights page: the day as a ring with what
// can be done about the screen now, and beside it three choices (Day and night with Lights, Schedule and behaviour, Shortcuts) sharing Settings rows.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FileExplorer.Ambient;

internal sealed class AmbientDayTab : ScrollViewer
{
    static readonly string[] Choices = ["Day and night", "Schedule and behaviour", "Shortcuts"];

    readonly Func<Func<AmbientClient, Task>, Task> run;
    readonly Func<string> refused;
    readonly AmbientSundial dial = new() { HorizontalAlignment = HorizontalAlignment.Center };
    readonly AmbientSettings settings = new(AmbientParts.Screen | AmbientParts.Night, apart: true);
    readonly AmbientDraftBar screenBar = new(screen: true, asks: true);
    readonly StackPanel[] panels = new StackPanel[Choices.Length];
    readonly Button[] subjectButtons = new Button[Choices.Length];
    readonly Grid subjectsHost = new();
    readonly TextBlock firstHeading = new() { Margin = new(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly TextBlock secondHeading = new() { Margin = new(16, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly StackPanel commands = new() { Margin = new(0, 10, 0, 0) };
    readonly Grid facts = new() { Margin = new(0, 10, 0, 0) };
    readonly TextBlock problem = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    readonly Dictionary<string, TextBlock> offsets = [];
    readonly Button pause, preview, reset;
    readonly List<Button> steps = [];
    int activeSubject;
    bool twoSubjects;

    internal AmbientDayTab(Func<Func<AmbientClient, Task>, Task> run, Func<ContextMenu> pauses, Func<string> refused)
    {
        (this.run, this.refused) = (run, refused);
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        AutomationProperties.SetName(this, "Day and night");
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        foreach (var h in new[] { firstHeading, secondHeading }) h.SetResourceReference(StyleProperty, "AuxiliaryHeading");

        foreach (var pair in AmbientPage.ScreenSteps.Chunk(2))
        {
            var row = new Grid { Margin = new(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new()); row.ColumnDefinitions.Add(new() { Width = new GridLength(78) }); row.ColumnDefinitions.Add(new());
            var value = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(value, pair[0].Name == "temperature_offset" ? "Colour temperature beside the schedule" : "Brightness beside the schedule");
            offsets[pair[0].Name] = value;
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            for (int i = 0; i < pair.Length; i++)
            {
                var (label, name, delta) = pair[i];
                var step = Command(label, () => _ = this.run(c => c.OffsetAsync(name, delta)));
                Grid.SetColumn(step, i * 2);
                row.Children.Add(step);
                steps.Add(step);
            }
            commands.Children.Add(row);
        }
        pause = Command("Pause \u25BE", () => { });
        AutomationProperties.SetName(pause, "Warm screen: pause");
        pause.Click += (_, _) =>
        {
            var menu = pauses();
            (menu.PlacementTarget, menu.Placement) = (pause, PlacementMode.Bottom);
            menu.IsOpen = true;
        };
        preview = Command("Preview a day", () => _ = this.run(c => c.ScreenAsync("preview")));
        reset = Command("Reset", () => _ = this.run(c => c.ScreenAsync("offset_reset")));
        reset.ToolTip = "Back to the schedule";
        ToolTipService.SetShowOnDisabled(reset, true);
        commands.Children.Add(new UniformGrid { Rows = 1, Children = { pause, preview, reset } });
        foreach (var button in new[] { pause, preview }) button.Margin = new(0, 0, 6, 0);
        facts.ColumnDefinitions.Add(new() { Width = new GridLength(72) }); facts.ColumnDefinitions.Add(new());

        var tabsBar = new WrapPanel { Margin = new(0, 0, 0, 8) };
        for (int i = 0; i < Choices.Length; i++)
        {
            int idx = i;
            var btn = new Button { Content = Choices[i], MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(0, 0, 6, 4) };
            btn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(btn, Choices[i]);
            btn.Click += (_, _) => SelectSubject(idx);
            subjectButtons[i] = btn;
            tabsBar.Children.Add(btn);
        }

        StackPanel TakeFit(string key) { var p = settings.Take(key); AmbientSettings.Fit(p); return p; }
        TextBlock SubHeading(string text)
        {
            var h = new TextBlock { Text = text, Margin = new(0, 12, 0, 4) };
            h.SetResourceReference(StyleProperty, "AuxiliaryHeading");
            return h;
        }
        panels[0] = new StackPanel { Children = { TakeFit("screen"), SubHeading("Lights"), TakeFit("night") } };
        panels[1] = new StackPanel { Children = { TakeFit("schedule"), SubHeading("Behaviour"), TakeFit("behaviour") } };
        panels[2] = TakeFit("shortcuts");

        var head = new DockPanel();
        DockPanel.SetDock(screenBar, Dock.Right);
        head.Children.Add(screenBar);
        head.Children.Add(tabsBar);

        subjectsHost.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        subjectsHost.ColumnDefinitions.Add(new() { Width = new GridLength(0) });
        subjectsHost.RowDefinitions.Add(new() { Height = GridLength.Auto });
        subjectsHost.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(firstHeading, 0); Grid.SetColumn(secondHeading, 1);
        subjectsHost.Children.Add(firstHeading); subjectsHost.Children.Add(secondHeading);
        foreach (var panel in panels) subjectsHost.Children.Add(panel);

        Border ring = Card(new StackPanel { Children = { dial, commands, facts, problem } });
        Border subjectsCard = Card(new StackPanel { Children = { head, screenBar.Reason, settings, subjectsHost } });
        var body = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { ring, subjectsCard } };
        body.ColumnDefinitions.Add(new()); body.ColumnDefinitions.Add(new());
        body.RowDefinitions.Add(new() { Height = GridLength.Auto }); body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        SizeChanged += (_, e) =>
        {
            double room = Math.Max(0, e.NewSize.Width - 14);
            bool sideBySide = room >= 800;
            bool pair = room >= 1320;
            body.Width = Math.Min(sideBySide ? 1680 : 620, room);
            body.ColumnDefinitions[0].Width = sideBySide ? new(350) : new(1, GridUnitType.Star);
            body.ColumnDefinitions[1].Width = sideBySide ? new(1, GridUnitType.Star) : new(0);
            Grid.SetColumn(subjectsCard, sideBySide ? 1 : 0);
            Grid.SetRow(subjectsCard, sideBySide ? 0 : 1);
            if (twoSubjects != pair) { twoSubjects = pair; LayoutSubjects(); }
        };
        Content = body;
        SelectSubject(0);
    }

    internal AmbientSundial Dial => dial;
    internal FrameworkElement[] Columns => [.. ((Grid)Content).Children.OfType<FrameworkElement>()];

#if DEBUG
    internal AmbientSundial DialForVerification => dial;
    internal AmbientSettings RowsForVerification => settings;
    internal AmbientSettings NightForVerification => settings;
    internal AmbientDraftBar ScreenBarForVerification => screenBar;
    internal Button[] SubjectButtonsForVerification => subjectButtons;
    internal void SelectSubjectForVerification(int index) => SelectSubject(index);
    internal Button[] CommandsForVerification => [.. steps, pause, preview, reset];
    internal string[] OffsetsForVerification => [.. offsets.Values.Select(v => v.Text)];
    internal string[] FactsForVerification => [.. facts.Children.OfType<TextBlock>().Chunk(2).Select(p => p[0].Text + ": " + p[1].Text)];
#endif

    void SelectSubject(int index)
    {
        activeSubject = Math.Clamp(index, 0, Choices.Length - 1);
        LayoutSubjects();
    }

    void LayoutSubjects()
    {
        int companion = (activeSubject + 1) % Choices.Length;
        subjectsHost.ColumnDefinitions[1].Width = twoSubjects ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        firstHeading.Text = Choices[activeSubject];
        secondHeading.Text = Choices[companion];
        firstHeading.Visibility = secondHeading.Visibility = twoSubjects ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < Choices.Length; i++)
        {
            subjectButtons[i].Tag = i == activeSubject ? "on" : null;
            if (i == activeSubject)
            {
                panels[i].Visibility = Visibility.Visible;
                panels[i].Margin = new(0);
                Grid.SetColumn(panels[i], 0);
                Grid.SetRow(panels[i], 1);
            }
            else if (twoSubjects && i == companion)
            {
                panels[i].Visibility = Visibility.Visible;
                panels[i].Margin = new(16, 0, 0, 0);
                Grid.SetColumn(panels[i], 1);
                Grid.SetRow(panels[i], 1);
            }
            else panels[i].Visibility = Visibility.Collapsed;
        }
    }

    static Button Command(string text, Action click)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(6, 3, 6, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    static Border Card(UIElement part)
    {
        var card = new Border { Child = part, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 12, 12) };
        card.SetResourceReference(StyleProperty, "AuxiliaryCard");
        return card;
    }

    internal void Show(AmbientState state)
    {
        if (state?.Screen is not { } screen) return;
        dial.Show(screen.Told);
        commands.IsEnabled = screen.Managed;
        offsets["temperature_offset"].Text = screen.TemperatureOffset == 0 ? "0 K" : screen.TemperatureOffset.ToString("+0;\u22120", CultureInfo.CurrentCulture) + " K";
        offsets["brightness_offset"].Text = screen.BrightnessOffset == 0 ? "0%" : (screen.BrightnessOffset * 100).ToString("+0;\u22120", CultureInfo.CurrentCulture) + "%";
        reset.IsEnabled = screen.Adjusted;
        pause.Content = screen.Pause.Active ? "Paused \u25BE" : "Pause \u25BE";
        preview.Content = screen.Preview ? "Stop" : "Preview a day";
        AutomationProperties.SetName(preview, screen.Preview ? "Stop the preview" : "Preview a day");
        ShowFacts(screen);
        problem.Text = refused() ?? "";
        problem.Visibility = problem.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    void ShowFacts(AmbientScreen screen)
    {
        static string Are(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";
        string[] displays = [screen.Displays == 0 ? null : screen.Displays.ToString(CultureInfo.CurrentCulture),
            screen.Hdr == 0 ? null : Are(screen.Hdr, "shows HDR and takes the brightness only", "show HDR and take the brightness only"),
            screen.HdrFixed == 0 ? null : Are(screen.HdrFixed, "built in follows its own backlight", "built in follow their own backlight")];
        (string Label, string Value)[] all =
        [
            ("Night", screen.Night is { } share ? share <= 0 ? "Not begun" : share >= 1 ? "Fully" : $"{share * 100:0}% of the way" : null),
            ("Displays", string.Join("\n", displays.Where(d => d != null))),
            ("Colours", screen.Pause.Active || screen.PausedBy != "" ? null : screen.ColoursSet switch { true => "Set, and read back from the displays", false => "Not confirmed by the displays yet", _ => null }),
        ];
        var shown = all.Where(f => !string.IsNullOrEmpty(f.Value)).ToArray();
        string now = string.Join("|", shown.Select(f => f.Label + f.Value));
        if (facts.Tag as string == now) return;
        facts.Tag = now;
        facts.Children.Clear(); facts.RowDefinitions.Clear();
        for (int i = 0; i < shown.Length; i++)
        {
            facts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            foreach (var (text, column) in new[] { (shown[i].Label, 0), (shown[i].Value, 1) })
            {
                var words = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 2) };
                words.SetResourceReference(TextBlock.ForegroundProperty, column == 0 ? "Muted" : "Palette.E8EEF6");
                Grid.SetRow(words, i); Grid.SetColumn(words, column);
                facts.Children.Add(words);
            }
        }
    }
}
