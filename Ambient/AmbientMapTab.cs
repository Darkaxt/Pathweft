// AMB-26 (docs/AMBILIGHT.md), AMB-40, AMB-41 (docs/AMBILIGHT-PARITY.md): the Light map tab of the Lights page: the lights and their groups, the picture with their areas, and
// what can be done with the selected ones. Everything is a draft until Save.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientMapTab : DockPanel
{
    readonly Func<AmbientClient> client;
    readonly AmbientDrafts drafts = AmbientDrafts.Shared;
    readonly AmbientMap map = AmbientDrafts.Shared.Map;
    readonly AmbientMapCanvas canvas;
    readonly AmbientFeed feed;
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly Button undo, redo, grid, snap, fit, colours, calibrate, centre;
    readonly TextBox step = new TextBox { Width = 58 }.Styled(true), blurred = new TextBox { Width = 58 }.Styled(true);
    readonly Slider blur = new() { Maximum = 10, TickFrequency = 0.1, IsSnapToTickEnabled = true, SmallChange = 0.1, LargeChange = 1, IsMoveToPointEnabled = true, Width = 90, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider stepping = new() { Minimum = 0.5, Maximum = 20, TickFrequency = 0.1, IsSnapToTickEnabled = true, SmallChange = 0.1, LargeChange = 1, IsMoveToPointEnabled = true, Width = 90, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox[] middles = new TextBox[2]; // from the left, from the top
    readonly DockPanel steps, blurs;
    readonly Button[] shown;
    readonly Border listCard, selectionCard, viewCard;
    readonly ScrollViewer side, listSide; // the inspector right of the picture, and the lights left of it where there is room
    bool filling, handle; // handle: the middle of the turning effect can be dragged in the picture
    string refused;
    AmbientTest test; // this tab's own

    internal AmbientMapTab(Func<AmbientClient> client)
    {
        this.client = client;
        canvas = new(map);
        AutomationProperties.SetName(this, "Light map");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");

        shown = [Shown("Selected lights", MapShown.Picked), Shown("Selected groups", MapShown.Groups), Shown("All", MapShown.All), Shown("Nothing", MapShown.Nothing)];
        colours = Command("Colours", () => canvas.Colours = !canvas.Colours, "Show the lights' colours over the picture");
        grid = Command("Grid", () => canvas.ShowGrid = !canvas.ShowGrid, "Show a grid");
        snap = Command("Snap", () => map.Snap = !map.Snap, "Move in the steps of the grid");
        fit = Command("Whole picture", canvas.Fit, "Show the whole picture");
        undo = Command("Undo", map.Undo, "Undo"); undo.ToolTip = "Undo (Ctrl+Z)";
        redo = Command("Redo", map.Redo, "Redo"); redo.ToolTip = "Redo (Ctrl+Y)";
        var arrange = Command("Arrange all", map.Arrange, "Place every group as a strip, one under the other"); arrange.ToolTip = "Place every group as a strip, one under the other";
        calibrate = Command("Calibrate", Calibrate, "Show on the lights where each LED is in the picture");
        calibrate.ToolTip = "Red grows to the right and green to the top";
        centre = Command(MiddleName + " \u25BE", () => MiddleMenu().IsOpen = true, MiddleName);
        centre.ToolTip = "Five places, and a cross to drag in the picture";
        var animations = Command("Animations", OpenAnimations, "Moving pictures and sound effects to try the lights with, in the browser");
        animations.ToolTip = "Moving pictures and sound effects to try the lights with, in the browser";
        steps = BuildSteps();
        blurs = BuildBlur();
        var tools = new WrapPanel { Margin = new(0, 0, 0, 8) };
        foreach (var part in shown.Concat<FrameworkElement>([colours, undo, redo, fit, arrange, calibrate, animations])) { part.Margin = new(0, 0, 6, 6); tools.Children.Add(part); }

        BuildSelection();

        (listCard, selectionCard) = (Card(list), Card(selection));
        snap.Margin = new(6, 0, 0, 0); grid.Margin = new(0);
        viewCard = Card(new StackPanel { Children = { new UniformGrid { Rows = 1, Children = { grid, snap } }, steps, blurs, BuildMiddle() } });
        static ScrollViewer Beside(Thickness margin) => new() { Margin = margin, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = new StackPanel() };
        (side, listSide) = (Beside(new(12, 0, 0, 0)), Beside(new(0, 0, 12, 0)));
        Stand(false);
        SetDock(message, Dock.Bottom); SetDock(tools, Dock.Top); SetDock(listSide, Dock.Left); SetDock(side, Dock.Right);
        foreach (var part in new UIElement[] { message, tools, listSide, side, canvas }) Children.Add(part);

        void Edited() { refused = null; ShowMap(); } // what was said was about the map before
        Loaded += (_, _) => { drafts.Edited -= Edited; drafts.Edited += Edited; ShowMap(); };
        Unloaded += (_, _) => drafts.Edited -= Edited;
        canvas.MiddleSet += SetMiddle;
        canvas.TurnRefused += () => { refused = "Turned, it would not fit into the picture. Make it smaller first."; ShowMessage(); };
        LoadLook();
        foreach (var button in shown.Concat([colours, grid, snap])) button.Click += (_, _) => { SaveLook(); ShowMap(); };
        feed = new(client, canvas, this, () => { if (!IsVisible) canvas.Release(cancel: true); EndTest(); });
        feed.Read += () => { PickWanted(); ShowMap(); };
        SizeChanged += (_, e) =>
        {
            bool three = e.NewSize.Width >= 980;
            if (three != (listSide.Tag != null)) Stand(three);
            side.Width = e.NewSize.Width >= 1300 ? 300 : 284;
            listSide.Width = e.NewSize.Width >= 1300 ? 300 : 236;
        };
        ShowMap();
    }

#if DEBUG
    internal AmbientMap MapForVerification => map;
    internal AmbientMapCanvas CanvasForVerification => canvas;
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal Panel ListForVerification => list;
    internal FrameworkElement SideForVerification => side;
    internal FrameworkElement SelectionForVerification => selectionCard;
    internal Button[] ToolsForVerification => [.. shown, colours, grid, snap, undo, redo, fit, calibrate, centre];
    internal Button[] CommandsForVerification => [turn, reverse, along, reset, identify];
    internal TextBox NameForVerification => groupName;
    internal TextBox StepForVerification => step;
    internal TextBlock CountForVerification => counted;
    internal ComboBox LedForVerification => oneLed;
    internal Slider BlurForVerification => blur;
    internal Slider StepsForVerification => stepping;
    internal TextBox[] MiddleFieldsForVerification => middles;
    internal ContextMenu MiddlesForVerification() => MiddleMenu();
    internal void MiddleForVerification(Point at) => SetMiddle(at);
    internal static Action<string> OpenPageForVerification;
    internal void AnimationsForVerification() => OpenAnimations();
    internal TextBox[] NumbersForVerification => numbers;
    internal string GenerationForVerification => feed.Generation;
    internal double DepthForVerification => depth;
    internal Task ReadForVerification() => feed.ReadAsync();
#endif

    // ---- parts

    /// three: the lights, the picture and the inspector side by side; else the inspector stands over the lights, so that it is seen first.
    void Stand(bool three)
    {
        var (right, left) = ((StackPanel)side.Content, (StackPanel)listSide.Content);
        right.Children.Clear(); left.Children.Clear();
        foreach (var card in three ? new[] { selectionCard, viewCard } : [selectionCard, listCard, viewCard]) right.Children.Add(card);
        if (three) left.Children.Add(listCard);
        listSide.Tag = three ? "beside" : null;
        ShowSides();
    }

    void ShowSides()
    {
        bool any = map.Lights.Count > 0;
        side.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        listSide.Visibility = any && listSide.Tag != null ? Visibility.Visible : Visibility.Collapsed;
    }

    static DockPanel Setting(string text, UIElement control)
    {
        var words = Words(text, 12);
        SetDock(control, Dock.Right);
        return new() { Margin = new(0, 8, 0, 0), Children = { control, words } };
    }

    static TextBlock Words(string text, double size)
    {
        var words = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    static Border Card(UIElement part)
    {
        var card = new Border { Child = part, Padding = new(10), Margin = new(0, 0, 0, 10) };
        card.SetResourceReference(StyleProperty, "AuxiliaryCard");
        return card;
    }

    static Button Command(string text, Action run, string name)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(6, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    Button Shown(string text, MapShown what) => Command(text, () => canvas.Shown = what, "Show: " + text);

    /// As deep as the engine looks into the picture for a strip at its edge.
    double depth => Math.Clamp(drafts.Output.Now.Number("depth", 10) / 100, AmbientMap.Smallest, 0.5);

    // ---- the tool row

    static readonly (string Text, Point At)[] Middles = [("Centre", new(0.5, 0.5)), ("Top", new(0.5, 0)), ("Bottom", new(0.5, 1)), ("Left", new(0, 0.5)), ("Right", new(1, 0.5))];

    void Calibrate()
    {
        if (feed.Testing == "calibration") { _ = AskAsync(c => c.StopTestAsync()); return; }
        EndTest();
        var mine = test = new();
        _ = AskAsync(mine.CalibrateAsync);
    }

    void EndTest() { test?.Dispose(); test = null; }

    readonly DispatcherTimer lookWait = new() { Interval = TimeSpan.FromMilliseconds(600) }; // the settings are written once the slider rests

    /// The distance of the grid's lines and of the steps of Snap.
    DockPanel BuildSteps()
    {
        AutomationProperties.SetName(step, "Steps of the grid in percent"); AutomationProperties.SetName(stepping, "Steps of the grid");
        void Set(double percent)
        {
            map.Grid = Math.Clamp(percent, 0.5, 20) / 100;
            canvas.InvalidateVisual();
        }
        stepping.ValueChanged += (_, _) =>
        {
            if (filling) return;
            Set(Math.Round(stepping.Value, 1));
            step.Text = Percent(map.Grid * 100);
            lookWait.Stop(); lookWait.Start();
        };
        lookWait.Tick += (_, _) => { lookWait.Stop(); SaveLook(); };
        void Taken()
        {
            if (filling) return;
            if (AmbientSettings.Amount(step.Text.Trim()) is { } typed) { Set(typed); SaveLook(); }
            step.Text = Percent(map.Grid * 100);
            filling = true;
            try { stepping.Value = map.Grid * 100; } finally { filling = false; }
        }
        step.LostKeyboardFocus += (_, _) => Taken();
        step.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Taken(); e.Handled = true; } };
        stepping.Margin = new(0, 0, 6, 0);
        return Setting("Steps", new StackPanel { Orientation = Orientation.Horizontal, Children = { stepping, AmbientSteps.Beside(step, "Steps of the grid", stepping, Taken) } });
    }

    /// AMB-40, AMB-52: until it is saved only the picture here has it.
    DockPanel BuildBlur()
    {
        AutomationProperties.SetName(blur, "Blur the picture"); AutomationProperties.SetName(blurred, "Blur the picture: value");
        blur.ValueChanged += (_, _) =>
        {
            double v = Math.Round(blur.Value, 1);
            canvas.Reach = v / 100;
            if (!blurred.IsKeyboardFocused || !filling) blurred.Text = Percent(v);
            if (filling) return;
            drafts.ChangeOutput("blur", v);
            _ = feed.ReadAsync();
        };
        void Taken()
        {
            if (!filling && AmbientSettings.Amount(blurred.Text.Trim()) is { } typed) blur.Value = Math.Clamp(typed, 0, 10);
            blurred.Text = Percent(blur.Value);
        }
        blurred.Text = Percent(0);
        blurred.LostKeyboardFocus += (_, _) => Taken();
        blurred.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Taken(); e.Handled = true; } };
        blur.Margin = new(0, 0, 6, 0);
        return Setting("Blur", new StackPanel { Orientation = Orientation.Horizontal, Children = { blur, AmbientSteps.Beside(blurred, "Blur the picture", blur, Taken) } });
    }

    static string Percent(double v) => v.ToString("0.##", CultureInfo.CurrentCulture) + "%";

    Point Middle => new(Math.Clamp(drafts.Output.Now.Number("effect_center_x", 0.5), 0, 1), Math.Clamp(drafts.Output.Now.Number("effect_center_y", 0.5), 0, 1));

    void SetMiddle(Point at) => drafts.ChangeOutput(s => (s["effect_center_x"], s["effect_center_y"]) = (Math.Round(at.X, 3), Math.Round(at.Y, 3)));

    const string MiddleName = "Middle of the turning colours";
    static string Tenths(double share) => (share * 100).ToString("0.#", CultureInfo.CurrentCulture) + "%";

    /// The same two values as in Settings, beside the picture that shows the place.
    StackPanel BuildMiddle()
    {
        (centre.Margin, centre.HorizontalAlignment) = (new(-10, 8, 0, 0), HorizontalAlignment.Left);
        var fields = new UniformGrid { Columns = 2, Margin = new(0, 2, 0, 0) };
        for (int i = 0; i < 2; i++)
        {
            bool down = i == 1;
            double Now() => down ? Middle.Y : Middle.X;
            void Put(double percent)
            {
                double share = Math.Clamp(Math.Round(percent, 1), 0, 100) / 100;
                SetMiddle(down ? new(Middle.X, share) : new(share, Middle.Y));
            }
            var box = middles[i] = new TextBox { Width = 54 }.Styled(true);
            string name = MiddleName + (down ? ", from the top" : ", from the left");
            AutomationProperties.SetName(box, name + " in percent");
            void Taken()
            {
                if (filling) return;
                if (box.Text.Trim() != Tenths(Now()) && AmbientSettings.Amount(box.Text.Trim()) is { } typed) Put(typed);
                box.Text = Tenths(Now());
            }
            box.LostKeyboardFocus += (_, _) => Taken();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Taken(); e.Handled = true; } };
            var stepped = AmbientSteps.Beside(box, name, by => { Taken(); Put(Now() * 100 + by * 0.1); box.Text = Tenths(Now()); });
            SetDock(stepped, Dock.Right);
            stepped.HorizontalAlignment = HorizontalAlignment.Right;
            fields.Children.Add(new DockPanel { Margin = new(down ? 6 : 0, 2, 0, 2), Children = { stepped, Words(down ? "Top" : "Left", 12) } });
        }
        return new() { Children = { centre, fields } };
    }

    /// The five places whichever standby effect is chosen, and the cross in the picture for any other.
    ContextMenu MiddleMenu()
    {
        var menu = new ContextMenu { PlacementTarget = centre, Placement = PlacementMode.Bottom };
        foreach (var (text, at) in Middles)
        {
            var item = new MenuItem { Header = text, IsChecked = (Middle - at).Length < 0.0005 };
            item.Click += (_, _) => SetMiddle(at);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var drag = new MenuItem { Header = "Drag it in the picture", IsChecked = handle };
        drag.Click += (_, _) => { handle = !handle; SaveLook(); ShowMap(); };
        menu.Items.Add(drag);
        return menu;
    }

    /// A command to the light program that is shown; the map's draft has nothing to do with it.
    async Task AskAsync(Func<AmbientClient, Task> run)
    {
        feed.Changing();
        try { await run(feed.Latest == null ? client() : AmbientClient.For(feed.Latest)); refused = null; }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { feed.Changing(); }
        ShowMap();
        await feed.ReadAsync();
    }

    /// EDAmbilight's page (vendor/EDAmbilight): it draws in the browser and the lights follow it as they do any program.
    internal static string AnimationsPage => Path.Combine(AppContext.BaseDirectory, "vendor", "EDAmbilight", "index.html");

    void OpenAnimations() { refused = ShowAnimations(); ShowMessage(); }

    /// Why it could not be opened, or null.
    internal static string ShowAnimations()
    {
#if DEBUG
        if (OpenPageForVerification is { } instead) { instead(AnimationsPage); return null; }
#endif
        try { using var _ = Process.Start(new ProcessStartInfo(AnimationsPage) { UseShellExecute = true }); return null; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return "The page could not be opened: " + error.Message; }
    }

    /// What was shown last time: lights, colours, grid, snap, the steps, and the middle's handle.
    void LoadLook()
    {
        var parts = Settings.AmbientMap.Split(',');
        if (parts.Length is not (5 or 6)) { canvas.ShowGrid = true; return; }
        handle = parts.Length == 6 && parts[5] == "1";
        if (Enum.TryParse(parts[0], out MapShown what) && Enum.IsDefined(what)) canvas.Shown = what;
        (canvas.Colours, canvas.ShowGrid, map.Snap) = (parts[1] != "0", parts[2] == "1", parts[3] == "1");
        if (double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double each) && each is >= 0.005 and <= 0.2) map.Grid = each;
    }

    void SaveLook()
    {
        Settings.AmbientMap = string.Create(CultureInfo.InvariantCulture, $"{canvas.Shown},{(canvas.Colours ? 1 : 0)},{(canvas.ShowGrid ? 1 : 0)},{(map.Snap ? 1 : 0)},{map.Grid:0.####},{(handle ? 1 : 0)}");
        Settings.Save();
    }

    // ---- showing

    void ShowMap()
    {
        filling = true;
        try
        {
            ShowList();
            ShowSides();
            ShowSelection();
            if (!step.IsKeyboardFocused) step.Text = Percent(map.Grid * 100);
            if (!stepping.IsMouseCaptureWithin) stepping.Value = map.Grid * 100;
            for (int i = 0; i < 2; i++) if (!middles[i].IsKeyboardFocused) middles[i].Text = Tenths(i == 0 ? Middle.X : Middle.Y);
            if (!blur.IsMouseCaptureWithin) blur.Value = Math.Clamp(drafts.Output.Now.Number("blur", 0), 0, 10);
        }
        finally { filling = false; }
        undo.IsEnabled = map.CanUndo; redo.IsEnabled = map.CanRedo;
        grid.Tag = canvas.ShowGrid ? "on" : null; snap.Tag = map.Snap ? "on" : null; colours.Tag = canvas.Colours ? "on" : null;
        calibrate.Tag = feed.Testing == "calibration" ? "on" : null;
        calibrate.Content = feed.Testing == "calibration" ? "Stop calibrating" : "Calibrate";
        canvas.Middle = handle ? Middle : null;
        for (int i = 0; i < shown.Length; i++) shown[i].Tag = canvas.Shown == (MapShown)i ? "on" : null;
        ShowMessage();
    }

    void ShowMessage()
    {
        string text = refused ?? feed.Unreachable ?? feed.Trouble;
        message.Text = text ?? "";
        message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }
}
