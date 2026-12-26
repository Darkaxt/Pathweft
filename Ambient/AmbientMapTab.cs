// AMB-26 (docs/AMBILIGHT.md), AMB-40, AMB-41 (docs/AMBILIGHT-PARITY.md): the Light map tab of the Lights page: the lights and their groups, the picture with their areas, and
// what can be done with the selected ones. Everything is a draft until Save.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientMapTab : DockPanel
{
    const string Elsewhere = "The light map was changed elsewhere. Discard your changes to see it.";
    const string Successor = "Another light program runs now than the one these changes were made for. Discard them to see its map.";

    readonly Func<AmbientClient> client;
    readonly AmbientMap map = new();
    readonly AmbientMapCanvas canvas;
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly StackPanel drafts = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly Button save, discard, undo, redo, grid, snap, fit, colours, calibrate, centre;
    readonly TextBox step = new TextBox { Width = 58 }.Styled(true), blurred = new TextBox { Width = 58 }.Styled(true);
    readonly Slider blur = new() { Maximum = 10, TickFrequency = 0.1, IsSnapToTickEnabled = true, SmallChange = 0.1, LargeChange = 1, IsMoveToPointEnabled = true, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel steps, blurs;
    readonly DispatcherTimer blurWait = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly Button[] shown;
    readonly Border listCard, selectionCard;
    readonly ScrollViewer side;
    string generation = "";
    bool reading, saving, filling;
    int saves; // an answer that was asked for before a save says nothing about what is there after it
    string refused, unreachable, picture;
    bool elsewhere, successor;
    double? wantedBlur; // moved here and not saved yet: only the picture on this page has it
    string testing = "";
    AmbientTest test; // this tab's own
    AmbientEndpoint latest; // the light program of the last answer
    AmbientEndpoint source; // the light program whose map is shown; a draft stays with it until it is saved or discarded

    internal AmbientMapTab(Func<AmbientClient> client)
    {
        this.client = client;
        canvas = new(map);
        AutomationProperties.SetName(this, "Light map");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");

        save = Command("Save", () => _ = SaveAsync(), "Save the light map");
        discard = Command("Discard", () => { refused = null; map.Discard(keep: !successor && !elsewhere); _ = ReadAsync(); }, "Discard the changes to the light map");
        drafts.Children.Add(discard); drafts.Children.Add(save);

        shown = [Shown("Selected lights", MapShown.Picked), Shown("Selected groups", MapShown.Groups), Shown("All", MapShown.All)];
        colours = Command("Colours", () => canvas.Colours = !canvas.Colours, "Show the lights' colours over the picture");
        grid = Command("Grid", () => canvas.ShowGrid = !canvas.ShowGrid, "Show a grid");
        snap = Command("Snap", () => map.Snap = !map.Snap, "Move in the steps of the grid");
        fit = Command("Whole picture", canvas.Fit, "Show the whole picture");
        undo = Command("Undo", map.Undo, "Undo"); undo.ToolTip = "Undo (Ctrl+Z)";
        redo = Command("Redo", map.Redo, "Redo"); redo.ToolTip = "Redo (Ctrl+Y)";
        var arrange = Command("Arrange all", map.Arrange, "Place every group as a strip, one under the other"); arrange.ToolTip = "Place every group as a strip, one under the other";
        calibrate = Command("Calibrate", Calibrate, "Show on the lights where each LED is in the picture");
        calibrate.ToolTip = "Red grows to the right and green to the top";
        centre = Command("Middle \u25BE", () => OpenMenu(centre, [.. Middles.Select(m => (m.Text, (Action)(() => SetMiddle(m.At))))]), "Middle of the turning effect");
        centre.ToolTip = "Middle of the turning effect; the cross in the picture can be dragged";
        var animations = Command("Animations", OpenAnimations, "Moving pictures and sound effects to try the lights with, in the browser");
        animations.ToolTip = "Moving pictures and sound effects to try the lights with, in the browser";
        steps = BuildSteps();
        blurs = BuildBlur();
        var tools = new WrapPanel { Margin = new(0, 0, 0, 8) };
        foreach (var part in shown.Concat<FrameworkElement>([colours, grid, snap, steps, undo, redo, fit, arrange, calibrate, animations, centre, blurs])) { part.Margin = new(0, 0, 6, 6); tools.Children.Add(part); }

        BuildSelection();

        (listCard, selectionCard) = (Card(list), Card(selection));
        side = new()
        {
            Width = 252, Margin = new(12, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Content = new StackPanel { Children = { listCard, selectionCard } },
        };
        SetDock(message, Dock.Bottom);
        SetDock(side, Dock.Right);
        var left = new DockPanel();
        SetDock(tools, Dock.Top);
        left.Children.Add(tools); left.Children.Add(canvas);
        Children.Add(message); Children.Add(side); Children.Add(left);

        map.Edited += () => { refused = null; ShowMap(); }; // what was said was about the map before
        canvas.MiddleSet += SetMiddle;
        canvas.TurnRefused += () => { refused = "Turned, it would not fit into the picture. Make it smaller first."; ShowMessage(); };
        LoadLook();
        foreach (var button in shown.Concat([colours, grid, snap])) button.Click += (_, _) => { SaveLook(); ShowMap(); };
        poll.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) _ = ReadAsync(); else EndTest(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { poll.Start(); _ = ReadAsync(); }
            else
            {
                poll.Stop(); canvas.Release(cancel: true);
                EndTest();
            }
        };
        SizeChanged += (_, e) => side.Width = e.NewSize.Width >= 1000 ? 300 : 252;
        ShowMap();
    }

    /// Save and Discard, for the page's heading; there only while there is a draft.
    internal FrameworkElement Drafts => drafts;
    internal bool Changed => map.Changed;
    internal bool Of(AmbientEndpoint at) => source == null || source == at;
    internal event Action DraftChanged;
    bool wasChanged;

#if DEBUG
    internal AmbientMap MapForVerification => map;
    internal AmbientMapCanvas CanvasForVerification => canvas;
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal Panel ListForVerification => list;
    internal FrameworkElement SideForVerification => side;
    internal FrameworkElement SelectionForVerification => selectionCard;
    internal Button SaveForVerification => save;
    internal Button DiscardForVerification => discard;
    internal Button[] ToolsForVerification => [.. shown, colours, grid, snap, undo, redo, fit, calibrate, centre];
    internal Button[] CommandsForVerification => [turn, reverse, along, reset, identify];
    internal TextBox NameForVerification => groupName;
    internal TextBox StepForVerification => step;
    internal TextBlock CountForVerification => counted;
    internal ComboBox LedForVerification => oneLed;
    internal Slider BlurForVerification => blur;
    internal void MiddleForVerification(Point at) => SetMiddle(at);
    internal Action<string> OpenPageForVerification;
    internal void AnimationsForVerification() => OpenAnimations();
    internal TextBox[] NumbersForVerification => numbers;
    internal string GenerationForVerification => generation;
    internal double DepthForVerification => depth;
    internal Task ReadForVerification() => ReadAsync();
#endif

    // ---- parts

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
    double depth = 0.1;

    // ---- the tool row

    static readonly (string Text, Point At)[] Middles = [("Centre", new(0.5, 0.5)), ("Top", new(0.5, 0)), ("Bottom", new(0.5, 1)), ("Left", new(0, 0.5)), ("Right", new(1, 0.5))];

    void Calibrate()
    {
        if (testing == "calibration") { _ = AskAsync(c => c.StopTestAsync()); return; }
        EndTest();
        var mine = test = new();
        _ = AskAsync(mine.CalibrateAsync);
    }

    void EndTest() { test?.Dispose(); test = null; }

    /// The distance of the grid's lines and of the steps of Snap.
    StackPanel BuildSteps()
    {
        AutomationProperties.SetName(step, "Steps of the grid in percent");
        void Taken()
        {
            if (filling) return;
            if (AmbientSettings.Amount(step.Text.Trim()) is { } typed) { map.Grid = Math.Clamp(typed, 0.5, 20) / 100; canvas.InvalidateVisual(); SaveLook(); }
            step.Text = Percent(map.Grid * 100);
        }
        step.LostKeyboardFocus += (_, _) => Taken();
        step.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Taken(); e.Handled = true; } };
        return new() { Orientation = Orientation.Horizontal, Children = { step } };
    }

    /// AMB-40: moved, only the picture here has it; it counts for the lights when it is let go.
    StackPanel BuildBlur()
    {
        AutomationProperties.SetName(blur, "Blur the picture"); AutomationProperties.SetName(blurred, "Blur the picture: value");
        blur.ValueChanged += (_, _) =>
        {
            double v = Math.Round(blur.Value, 1);
            canvas.Reach = v / 100;
            if (!blurred.IsKeyboardFocused || !filling) blurred.Text = Percent(v);
            if (filling) return;
            wantedBlur = v;
            blurWait.Stop(); blurWait.Start();
            _ = ReadAsync();
        };
        blurWait.Tick += (_, _) => { if (!blur.IsMouseCaptureWithin) { blurWait.Stop(); _ = SaveBlurAsync(); } };
        void Taken()
        {
            if (!filling && AmbientSettings.Amount(blurred.Text.Trim()) is { } typed) blur.Value = Math.Clamp(typed, 0, 10);
            blurred.Text = Percent(blur.Value);
        }
        blurred.Text = Percent(0);
        blurred.LostKeyboardFocus += (_, _) => Taken();
        blurred.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Taken(); e.Handled = true; } };
        blurred.Margin = new(6, 0, 0, 0);
        var label = Words("Blur", 12);
        label.Margin = new(6, 0, 8, 0);
        return new() { Orientation = Orientation.Horizontal, Children = { label, blur, blurred } };
    }

    static string Percent(double v) => v.ToString("0.##", CultureInfo.CurrentCulture) + "%";

    async Task SaveBlurAsync()
    {
        if (wantedBlur is not { } value) return;
        await AskAsync(c => c.SaveOutputAsync("blur", value));
        if (wantedBlur == value) wantedBlur = null; // refused or saved: the next state says which
        await ReadAsync();
    }

    void SetMiddle(Point at) => _ = AskAsync(c => c.SaveOutputAsync(s => (s["effect_center_x"], s["effect_center_y"]) = (Math.Round(at.X, 3), Math.Round(at.Y, 3))));

    /// A command to the light program that is shown; the map's draft has nothing to do with it.
    async Task AskAsync(Func<AmbientClient, Task> run)
    {
        saves++;
        try { await run(latest == null ? client() : AmbientClient.For(latest)); refused = null; }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { saves++; }
        ShowMap();
        await ReadAsync();
    }

    /// EDAmbilight's page (vendor/EDAmbilight): it draws in the browser and the lights follow it as they do any program.
    internal static string AnimationsPage => Path.Combine(AppContext.BaseDirectory, "vendor", "EDAmbilight", "preview.html");

    void OpenAnimations()
    {
#if DEBUG
        if (OpenPageForVerification is { } instead) { instead(AnimationsPage); return; }
#endif
        try { using var _ = Process.Start(new ProcessStartInfo(AnimationsPage) { UseShellExecute = true }); refused = null; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { refused = "The page could not be opened: " + error.Message; }
        ShowMessage();
    }

    /// What was shown last time: lights, colours, grid, snap and the steps.
    void LoadLook()
    {
        var parts = Settings.AmbientMap.Split(',');
        if (parts.Length != 5) return;
        if (Enum.TryParse(parts[0], out MapShown what) && Enum.IsDefined(what)) canvas.Shown = what;
        (canvas.Colours, canvas.ShowGrid, map.Snap) = (parts[1] != "0", parts[2] == "1", parts[3] == "1");
        if (double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double each) && each is >= 0.005 and <= 0.2) map.Grid = each;
    }

    void SaveLook()
    {
        Settings.AmbientMap = string.Create(CultureInfo.InvariantCulture, $"{canvas.Shown},{(canvas.Colours ? 1 : 0)},{(canvas.ShowGrid ? 1 : 0)},{(map.Snap ? 1 : 0)},{map.Grid:0.####}");
        Settings.Save();
    }


    // ---- showing

    void ShowMap()
    {
        filling = true;
        try
        {
            ShowList();
            side.Visibility = map.Lights.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowSelection();
            if (!step.IsKeyboardFocused) step.Text = Percent(map.Grid * 100);
        }
        finally { filling = false; }
        undo.IsEnabled = map.CanUndo; redo.IsEnabled = map.CanRedo;
        grid.Tag = canvas.ShowGrid ? "on" : null; snap.Tag = map.Snap ? "on" : null; colours.Tag = canvas.Colours ? "on" : null;
        steps.Visibility = canvas.ShowGrid || map.Snap ? Visibility.Visible : Visibility.Collapsed;
        calibrate.Tag = testing == "calibration" ? "on" : null;
        calibrate.Content = testing == "calibration" ? "Stop calibrating" : "Calibrate";
        centre.Visibility = canvas.Middle != null ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < shown.Length; i++) shown[i].Tag = canvas.Shown == (MapShown)i ? "on" : null;
        drafts.Visibility = map.Changed ? Visibility.Visible : Visibility.Collapsed;
        save.IsEnabled = !saving && !elsewhere;
        discard.IsEnabled = !saving;
        if (wasChanged != map.Changed) { wasChanged = map.Changed; DraftChanged?.Invoke(); }
        ShowMessage();
    }

    void ShowMessage()
    {
        string text = refused ?? unreachable ?? (successor ? Successor : elsewhere ? Elsewhere : null) ?? picture;
        message.Text = text ?? "";
        message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- talking to the engine

    /// The state and the picture, when it is another one than the last.
    async Task ReadAsync()
    {
        if (reading || saving) return;
        reading = true;
        try
        {
            int asked = saves;
            var request = new JsonObject { ["command"] = "snapshot", ["preview"] = true, ["preview_generation"] = generation };
            if (wantedBlur is { } trying) request["preview_blur"] = trying;
            var (root, at) = await client().LookAsync(request);
            if (asked != saves) return;
            unreachable = root == null ? "The light program is not running." : null;
            if (root != null) Show(root, at);
        }
        catch (InvalidOperationException error) { unreachable = error.Message; }
        finally { reading = false; }
        ShowMap();
    }

    void Show(JsonNode root, AmbientEndpoint at)
    {
        (latest, testing) = (at, root.Text("test_mode") ?? "");
        var settings = root.At("settings");
        canvas.Middle = settings.Text("standby") == "rotate" ? new Point(Math.Clamp(settings.Number("effect_center_x", 0.5), 0, 1), Math.Clamp(settings.Number("effect_center_y", 0.5), 0, 1)) : null;
        if (wantedBlur == null)
        {
            filling = true;
            try { blur.Value = Math.Clamp(settings.Number("blur", 0), 0, 10); }
            finally { filling = false; }
        }
        there = [.. (root.At("online") as JsonArray ?? []).Select(o => o is JsonValue v && v.TryGetValue(out bool b) && b)];
        try
        {
            // an equal map of another program says neither that the draft is its own nor that a save has arrived
            successor = map.Changed && source != null && at != source;
            if (!successor)
            {
                elsewhere = !map.Load(root);
                if (!elsewhere) source = at;
            }
            depth = Math.Clamp(settings.Number("depth", 10) / 100, AmbientMap.Smallest, 0.5);
            var shows = (root.At("colors") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(c => Color.FromRgb((byte)c[0], (byte)c[1], (byte)c[2])).ToArray()).ToArray();
            var used = (root.At("effective_regions") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(r => new MapArea((double)r[0], (double)r[1], (double)r[2], (double)r[3])).ToArray()).ToArray();
            canvas.SetLive(shows, used, there);
            PickWanted();
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException)
        {
            unreachable = "The light map could not be read.";
            return;
        }
        picture = root.Text("preview_error") is { Length: > 0 } why ? char.ToUpper(why[0], CultureInfo.CurrentCulture) + why[1..] + "." : null;
        if (root.Text("preview_png") is { Length: > 0 } png && Decode(png) is { } image) canvas.SetPicture(image);
        if (root.Text("preview_generation") is { Length: > 0 } next) generation = next;
        else canvas.SetPicture(null);
    }

    static BitmapSource Decode(string base64)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or IOException or ArgumentException) { return null; }
    }

    async Task SaveAsync()
    {
        if (saving || !map.Changed) return;
        saving = true; refused = null; saves++;
        ShowMap();
        try { map.Accept(await (source == null ? client() : AmbientClient.For(source)).SaveMapAsync(map.Base, map.Send())); }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { saving = false; saves++; }
        ShowMap();
        await ReadAsync();
    }
}
