// AMB-61 (docs/AMBILIGHT-PARITY.md, "Export"): the pictures and export.json of --lights-export. The windows are the real ones, drawn where
// nobody sees them. What is not the program's real state is made in the page only and marked "fixture".
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientPictures(AmbientExportWish wish)
{
    internal const string FileName = "export.json";
    const double Away = -32000;
    static readonly Size[] Sizes = [new(1000, 700), new(1440, 900), new(1920, 1080)];
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    readonly JsonObject told = [];
    MainWindow window;
    AmbientPage page;
    AmbientEndpoint at;
    JsonNode real, hardware;

    internal async Task RunAsync()
    {
        Directory.CreateDirectory(wish.Folder);
        at = AmbientExport.At(wish.State);
        UseReal();
        if (at == null || await AmbientClient.Shared.StateAsync() is null) throw new InvalidOperationException(AmbientClient.NotRunning);
        window = new MainWindow();
        page = await window.OpenForPicturesAsync(w => Hide(w));
        if (!await UntilAsync(() => page.State != null)) throw new InvalidOperationException(AmbientClient.NotAnswering);
        page.Select(AmbientTab.Map);
        var map = page.Map;
        bool seen = await UntilAsync(() => map.HasPicture, wish.Unavailable ? 3 : 20);
        if (!seen && !wish.Unavailable) throw new InvalidOperationException("There is no picture of the screen" + (page.State.Status?.CaptureError is { Length: > 0 } why ? ": " + why : "."));

        var (one, several) = wish.Exercise ? await ExerciseAsync() : (false, false);
        await page.RefreshAsync();
        real = page.State.Root.DeepClone();
        try { hardware = await AmbientClient.Shared.AskAsync(new() { ["command"] = "snapshot", ["hardware"] = true }); }
        catch (InvalidOperationException) { hardware = null; } // Pathweft's engine tells its lights in the state

        Facts(seen);
        (told["editor_save_roundtrip"], told["multi_selection_save_roundtrip"]) = (one, several);
        await ViewsAsync();
        await ScreenAsync();
        await StatesAsync();
        await DialogsAsync();
        await TrayAsync();
        told["caption_controls"] = window.CaptionForPictures();
        await File.WriteAllTextAsync(Path.Combine(wish.Folder, FileName), told.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    void Facts(bool seen)
    {
        var state = page.State;
        told["native_revision"] = state.Revision;
        told["devices"] = state.Layout is JsonArray all ? all.Count : 0;
        told["actual_preview"] = seen;
        told["source_error"] = state.Status?.CaptureError ?? "";
        told["ui_thread"] = Environment.CurrentManagedThreadId;
        told["output_thread"] = state.StatusTold.Whole("output_thread", 0);
        told["process"] = Environment.ProcessId;
        told["light_process"] = at.Pid;
        told["application_model"] = state.Own ? "pathweft-engine" : "openrgb";
        told["font_family"] = window.FontFamily.Source;
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        told["application_icon"] = icon != null;
    }

    // ---- windows and waiting

    /// Off every screen, and never in front.
    static void Hide(Window of)
    {
        (of.WindowStartupLocation, of.ShowActivated, of.ShowInTaskbar, of.Topmost) = (WindowStartupLocation.Manual, false, false, false);
        (of.Left, of.Top) = (Away, Away);
        void Free() => HwndSource.FromHwnd(new WindowInteropHelper(of).Handle)?.AddHook(AnySize);
        if (new WindowInteropHelper(of).Handle != IntPtr.Zero) Free(); else of.SourceInitialized += (_, _) => Free();
    }

    /// Windows lets no window be larger than the screens are; these may.
    internal static IntPtr AnySize(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        const int GetMinMaxInfo = 0x24, Track = 8 * sizeof(int); // after its place for what is reserved, the largest size and its position, and the least
        if (message == GetMinMaxInfo)
        {
            System.Runtime.InteropServices.Marshal.WriteInt32(l, Track, 8000);
            System.Runtime.InteropServices.Marshal.WriteInt32(l, Track + sizeof(int), 6000);
        }
        return IntPtr.Zero;
    }

    static async Task<bool> UntilAsync(Func<bool> done, double seconds = 20)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Task.Delay(50))
            if (clock.Elapsed > TimeSpan.FromSeconds(seconds)) return false;
        return true;
    }

    /// What was changed is laid out, and what fades in has done so.
    static async Task SettleAsync()
    {
        await Task.Delay(250);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    async Task SizeAsync(Window of, Size to)
    {
        (of.Width, of.Height) = (to.Width, to.Height);
        await SettleAsync();
    }

    /// The part itself, whatever stands around it or cuts it off.
    string Save(FrameworkElement part, string name, Color? behind = null)
    {
        part.UpdateLayout();
        var from = VisualTreeHelper.GetOffset(part); // the part is drawn where it lies in what holds it
        int left = Math.Max(0, (int)Math.Floor(from.X)), top = Math.Max(0, (int)Math.Floor(from.Y));
        int width = Math.Max(1, (int)Math.Ceiling(part.ActualWidth)), height = Math.Max(1, (int)Math.Ceiling(part.ActualHeight));
        var back = new DrawingVisual();
        using (var draw = back.RenderOpen()) draw.DrawRectangle(new SolidColorBrush(Opaque(behind ?? Appearance.Background)), null, new(0, 0, left + width, top + height));
        var bitmap = new RenderTargetBitmap(left + width, top + height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(back); bitmap.Render(part);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, new(left, top, width, height))));
        string path = Path.Combine(wish.Folder, name + ".png");
        using var file = File.Create(path);
        png.Save(file);
        return path;
    }

    static Color Opaque(Color of) => Color.FromRgb(of.R, of.G, of.B);

    static JsonArray List(JsonObject of, string name) => (JsonArray)(of[name] ??= new JsonArray());

    static JsonArray Columns(FrameworkElement whole, IEnumerable<FrameworkElement> columns)
        => new([.. columns.Where(c => c.IsVisible).Select(c => (JsonNode)new JsonObject { ["x"] = Math.Round(c.TranslatePoint(new(), whole).X), ["width"] = Math.Round(c.ActualWidth) })]);

    // ---- the pages at each size

    async Task ViewsAsync()
    {
        var views = List(told, "views");
        int lights = page.State.Layout is JsonArray all ? all.Count : 0;
        for (int size = 0; size < Sizes.Length; size++)
        {
            string at = $"{Sizes[size].Width}x{Sizes[size].Height}";
            await SizeAsync(window, Sizes[size]);
            var body = (FrameworkElement)window.Content;
            foreach (var tab in Enum.GetValues<AmbientTab>())
            {
                page.Select(tab);
                if (tab == AmbientTab.Map && lights > 0) AmbientDrafts.Shared.Map.Pick(size % lights, 0);
                await page.ReadyAsync();
                await SettleAsync();
                Add(tab.ToString().ToLowerInvariant(), page.Title, body, page.Columns, page.SaveShown, null);
            }
            var settings = await SettingsAsync(Sizes[size]);
            var rows = settings.LightsRows;
            Add("settings", "Settings, Lights", (FrameworkElement)settings.Content, [rows], AmbientDrafts.Shared.Changed, null);
            if (size == Sizes.Length - 1) List(told, "screen_views").Add(new JsonObject { ["part"] = "settings", ["path"] = Save(rows, "settings-rows") });
            settings.Close();
            await QuickAsync(at, Add);

            void Add(string which, string title, FrameworkElement whole, IEnumerable<FrameworkElement> columns, bool save, Color? behind) => views.Add(new JsonObject
            {
                ["path"] = Save(whole, $"{at}-{which}", behind), ["size"] = at, ["page"] = which, ["page_title"] = title,
                ["width"] = Math.Round(whole.ActualWidth), ["height"] = Math.Round(whole.ActualHeight), ["columns"] = Columns(whole, columns), ["save_visible"] = save,
            });
        }
    }

    async Task<SettingsWindow> SettingsAsync(Size size)
    {
        var settings = new SettingsWindow(window);
        Hide(settings);
        settings.Show();
        settings.SelectLights();
        await SizeAsync(settings, size);
        await UntilAsync(() => settings.LightsRows is { IsVisible: true, ActualHeight: > 0 }, 8);
        await SettleAsync();
        return settings;
    }

    async Task QuickAsync(string at, Action<string, string, FrameworkElement, IEnumerable<FrameworkElement>, bool, Color?> add)
    {
        var quick = new QuickControlsWindow(null);
        Hide(quick);
        await quick.RefreshAsync();
        foreach (bool levels in new[] { false, true })
        {
            if (levels && !quick.ShowLightsForPictures()) break;
            if (!levels) quick.ShowTilesForPictures();
            if (!quick.IsVisible) quick.Show();
            await SettleAsync();
            var body = (FrameworkElement)quick.Content;
            add(levels ? "quick-lights" : "quick", quick.Title, body, [body], false, quick.Chrome.Skin.Tint);
        }
        quick.Close();
    }

    // ---- the day

    async Task ScreenAsync()
    {
        await SizeAsync(window, Sizes[1]);
        page.Select(AmbientTab.Day);
        await page.RefreshAsync();
        await SettleAsync();
        foreach (var (name, part) in new[] { "day", "warm-screen", "night-levels" }.Zip(page.Columns)) List(told, "screen_views").Add(new JsonObject { ["part"] = name, ["path"] = Save(part, "screen-" + name) });
        foreach (var (state, seconds) in new[] { ("day", 43200), ("night", 0), ("transition", 64800), ("paused", 43200), ("disabled", 43200) })
        {
            await PretendAsync(root =>
            {
                var screen = (JsonObject)root["screen"];
                (screen["cycle_state"], screen["cycle_seconds"], screen["preview"]) = (state, seconds, false);
                if (state == "disabled") screen["managed"] = false;
            }, () => List(told, "screen_cycle_views").Add(new JsonObject
            {
                ["state"] = state, ["path"] = Save((FrameworkElement)window.Content, "screen-cycle-" + state), ["fixture"] = true,
                ["marker_seconds"] = page.Dial.Marker, ["marker"] = new JsonArray(Math.Round(page.Dial.MarkerAt.X, 1), Math.Round(page.Dial.MarkerAt.Y, 1)),
            }));
        }
    }

    // ---- states that are not there now

    void UseReal() => AmbientClient.Use(() => at);

    /// The page is shown another answer than the program's; nothing it asks meanwhile leaves this process. change null: nobody answers.
    async Task PretendAsync(Action<JsonNode> change, Action take)
    {
        var root = change == null ? null : real.DeepClone();
        change?.Invoke(root);
        AmbientClient.Pretend(at, request => request.Text("command") != "snapshot" ? throw new InvalidOperationException("This is only a picture.")
            : root == null ? null : (request.Yes("hardware") ? hardware ?? root : root).DeepClone());
        try { await page.ReadyAsync(); await SettleAsync(); take(); }
        finally { UseReal(); await page.ReadyAsync(); }
    }

    static void Unplug(JsonNode root)
    {
        if (root["online"] is JsonArray online) for (int i = 0; i < online.Count; i++) online[i] = false;
        foreach (var light in (root["intensity"].At("devices") as JsonArray ?? []).Concat(root["lights"] as JsonArray ?? [])) light["online"] = false;
    }

    async Task StatesAsync()
    {
        void Take(string name, bool fixture) => List(told, "states").Add(new JsonObject { ["state"] = name, ["path"] = Save((FrameworkElement)window.Content, "state-" + name), ["fixture"] = fixture });
        var settings = await SettingsAsync(Sizes[1]);
        List(told, "states").Add(new JsonObject { ["state"] = "advanced", ["path"] = Save(settings.LightsRows, "state-advanced"), ["fixture"] = false });
        settings.Close();

        var map = AmbientDrafts.Shared.Map;
        var canvas = page.Map.Canvas;
        var before = canvas.Shown;
        page.Select(AmbientTab.Map);
        if (map.Lights.Count > 0)
        {
            Turn(map);
            await SettleAsync();
            Take("rotation-quarter-turn", true);
            AmbientDrafts.Shared.DiscardLights();
            int most = Enumerable.Range(0, map.Lights.Count).MaxBy(i => map.Lights[i].Groups.Length);
            canvas.Shown = MapShown.Picked;
            map.Pick(most);
            await SettleAsync();
            Take("selected-device", false);
            if (map.Lights[most].Groups.Length > 1) { map.Pick(most, 0); map.Pick(most, 1, more: true); }
            canvas.Shown = MapShown.Groups;
            await SettleAsync();
            Take("selected-zones", false);
            canvas.Shown = MapShown.All;
            await SettleAsync();
            Take("all-devices", false);
            canvas.Shown = before;
        }
        page.Select(AmbientTab.Devices);
        await PretendAsync(Unplug, () => Take("offline", true));
        await PretendAsync(root =>
        {
            foreach (string name in new[] { "layout", "default_layout", "online", "colors", "effective_regions" }) root[name] = new JsonArray();
            root["intensity"]["devices"] = new JsonArray();
            if (root["lights"] != null) root["lights"] = new JsonArray();
        }, () => Take("empty", true));
        await PretendAsync(null, () => Take("unavailable", true));
    }

    /// The first area by a quarter. One that would not fit when it is turned is made smaller first.
    static void Turn(AmbientMap map)
    {
        map.Pick(0, 0);
        if (map.Turn()) return;
        var box = map.Box ?? throw new InvalidOperationException("The light map has no areas.");
        if (!map.Place(new(box.Left, box.Top, box.Left + box.Width / 3, box.Top + box.Height / 3)) || !map.Turn()) throw new InvalidOperationException("The first area could not be turned.");
    }
}
