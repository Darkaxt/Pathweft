#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-65 (docs/AMBILIGHT-PARITY.md): the first tab of the Lights page, its picture, its values and how they stand at each size, against
// FakeLightProgram.
public partial class MainWindow
{
    static async Task<bool> AmbientPictured(AmbientPage page) => await AmbientUntil(() => page.PictureForVerification.HasPicture && page.FeedForVerification.Generation == FakeLightProgram.Generation && AmbientDrafts.Shared.Map.Lights.Count == page.State.Levels.Lights.Length);

    /// Where the light's first LED is in the picture.
    static Point AmbientSpot(AmbientMapCanvas canvas, string light)
    {
        var area = AmbientDrafts.Shared.Map.Lights.First(l => l.Id == light).Areas[0];
        var picture = canvas.Picture;
        return new(picture.X + (area.Left + area.Width / 2) * picture.Width, picture.Y + (area.Top + area.Height / 2) * picture.Height);
    }

    Task VerifyAmbientFront(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var canvas = page.PictureForVerification;
        var map = AmbientDrafts.Shared.Map;
        bool pictured = await AmbientPictured(page);
        await AmbientDrawn();
        check(pictured && canvas.IsVisible && page.PictureSaysForVerification == null, "AMB-65 the first tab shows the picture of the screen");

        string Name(string light) { canvas.MoveTo(AmbientSpot(canvas, light)); return canvas.Over; }
        string lamp = Name("l1"), away = Name("l2"), keys = Name("l3");
        check(lamp == "Desk lamp" && away == null && keys == "Keyboard" && canvas.Shown == MapShown.All, $"AMB-65 a light that is connected is there and named, one that is not is left out: {lamp}, {away ?? "none"}, {keys}");
        var (picked, spot) = (map.Picked.ToArray(), AmbientSpot(canvas, "l1"));
        canvas.Press(spot, ModifierKeys.None); canvas.MoveTo(spot + new Vector(60, 40)); canvas.Let(spot + new Vector(60, 200));
        bool keyed = canvas.HandleKey(Key.Left, ModifierKeys.None);
        check(!map.Changed && !keyed && !canvas.Focusable && canvas.Zoom == 1 && map.Picked.SetEquals(picked) && page.Tab == AmbientTab.Lights, "AMB-65 nothing is picked or moved in it, with the mouse or with keys");

        // a value here is the draft of Settings, saved once
        var values = page.ValuesForVerification;
        T Get<T>(string key) where T : FrameworkElement => values.ControlForVerification<T>(key);
        await AmbientUntil(() => values.State != null); await AmbientDrawn();
        string[] all = ["fps", "strategy", "black_bar_detect", "blur", "saturation", "brightness", "min_luminance", "smoothing_mode", "smoothing", "scene_cut", "standby", "standby_preview", "fullscreen", "follow_display_brightness", "ready", "program", "program_add", "program:use:l1"];
        string[] missing = [.. all.Where(k => Get<FrameworkElement>(k) is not { IsVisible: true })];
        check(missing.Length == 0 && Get<FrameworkElement>("night:l1") == null, "AMB-65 the values of the output are on the tab: " + string.Join(", ", missing));
        var settings = new AmbientSettings();
        settings.Know(page.State);
        fake.Take();
        Get<Slider>("saturation").Value = 150;
        Get<ComboBox>("strategy").SelectedItem = AmbientSettings.Strategies.First(s => s.Id == "fixed");
        await page.RefreshAsync(); await AmbientDrawn();
        bool depth = Get<Slider>("depth").IsVisible && !Get<Slider>("adaptive_min").IsVisible;
        bool same = settings.State.Settings.Number("saturation") == 1.5 && settings.State.Settings.Text("strategy") == "fixed";
        bool waits = fake.Take().Length == 0 && page.BarForVerification.IsVisible;
        bool pressed = page.BarForVerification.Press();
        await AmbientUntil(() => !AmbientDrafts.Shared.Saving);
        string[] sent = [.. fake.Take().Where(r => r.Contains("\"save\""))];
        check(depth && same && waits && pressed && sent.Length == 1 && fake.Read(s => s["settings"]).Number("saturation") == 1.5 && !AmbientDrafts.Shared.Changed, $"AMB-65 AMB-52 a value changed here is the draft that Settings shows, and is saved once: {sent.Length}");

        // every light with its switch, its LEDs and the way to the map
        var (desk, gone) = (page.RowForVerification("l1"), page.RowForVerification("l2"));
        bool listed = desk.Follows.IsChecked == true && desk.Slider.IsVisible && desk.Leds.Text == "8 LEDs" && gone.Root.IsVisible && gone.Follows.IsVisible && gone.Map.IsVisible && !gone.Slider.IsVisible && gone.Leds.Text == "8 LEDs, not connected";
        AmbientTick(desk.Follows); await AmbientDrawn();
        bool drafted = map.Enabled("l1") == false && page.BarForVerification.IsVisible && fake.Read(s => s["layout"][0]).Yes("enabled", true);
        map.Undo(); await AmbientDrawn();
        check(listed && drafted && desk.Follows.IsChecked == true && !AmbientDrafts.Shared.Changed, "AMB-65 every light is listed with its switch, which is the draft's, and those that are away without a level: " + gone.Leds.Text);

        // who asks for the picture
        async Task<int> Asks(int ms) { int before = fake.Pictures; await Task.Delay(ms); return fake.Pictures - before; }
        int seen = await Asks(1200);
        page.Select(AmbientTab.Day); await Task.Delay(300);
        int other = await Asks(1200);
        page.Select(AmbientTab.Map); await Task.Delay(300);
        int onMap = await Asks(1200);
        page.Select(AmbientTab.Lights); await AmbientDrawn();
        var state = WindowState;
        WindowState = WindowState.Minimized; await Task.Delay(300);
        int minimized = await Asks(1200);
        WindowState = state; await AmbientDrawn();
        check(seen >= 3 && other == 0 && onMap is >= 3 and <= 8 && minimized == 0, $"AMB-65 AMB-09 the picture is asked for only while it is seen, by one tab: {seen}, {other}, {onMap}, {minimized}");

        fake.Change(s => s["preview_error"] = "no picture yet");
        await page.FeedForVerification.ReadyAsync();
        check(page.PictureSaysForVerification == "No picture yet." && page.ControlsShownForVerification, "AMB-65 why there is no picture is said under it: " + page.PictureSaysForVerification);
        fake.Change(s => s.Remove("preview_error"));
        await page.FeedForVerification.ReadyAsync(); await AmbientDrawn();

        canvas.Press(AmbientSpot(canvas, "l3"), ModifierKeys.None); canvas.Let(AmbientSpot(canvas, "l3"));
        await AmbientDrawn();
        check(page.Tab == AmbientTab.Map && page.MapForVerification.IsVisible && map.Picked.All(p => map.Lights[p.Light].Id == "l3") && map.Picked.Count > 0, "AMB-65 a click on a light opens the light map with it selected");
        page.Select(AmbientTab.Lights);
        AmbientClick(gone.Map); await AmbientDrawn();
        check(page.Tab == AmbientTab.Map && map.Picked.All(p => map.Lights[p.Light].Id == "l2"), "AMB-65 the button in a light's row leads there too");
        page.Select(AmbientTab.Lights);
    });

    /// What of the light map is seen at once.
    async Task AmbientMapSizes(AmbientPage page, int wide, int high, Action<bool, string> check)
    {
        page.Select(AmbientTab.Map);
        var tab = page.MapForVerification;
        await AmbientUntil(() => tab.CanvasForVerification.HasPicture);
        AmbientDrafts.Shared.Map.Pick(0, 1);
        await AmbientDrawn(); await AmbientDrawn();
        Rect Of(FrameworkElement part) => part.TransformToAncestor(tab).TransformBounds(new(part.RenderSize));
        Rect list = Of(tab.ListForVerification), picture = Of(tab.CanvasForVerification), inspector = Of(tab.SelectionForVerification);
        var tools = tab.ToolsForVerification.Where(t => t.Content is not ("Grid" or "Snap")).Select(Of).ToArray();
        string places = $"list {list}, picture {picture}, inspector {inspector}, tools {tools.Min(t => t.Top):0} to {tools.Max(t => t.Top):0}, of {tab.RenderSize}";
        bool seen = inspector.Top >= 0 && inspector.Bottom <= tab.ActualHeight + 0.5 && inspector.Right <= tab.ActualWidth + 0.5;
        if (wide == 1000) check(seen && inspector.Bottom <= list.Top && picture.Width >= 300, "AMB-65 in a narrow window the inspector stands over the lights: " + places);
        else check(seen && list.Right <= picture.Left && picture.Right <= inspector.Left && picture.Width > list.Width + inspector.Width && tools.Max(t => t.Top) - tools.Min(t => t.Top) < 2 && CompleteView(tab.StepsForVerification) && CompleteView(tab.BlurForVerification),
            $"AMB-65 at {wide} x {high} the lights, the picture and the inspector are seen together, under one row of tools: {places}");
        var whole = (FrameworkElement)Content;
        LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-map-{wide}x{high}");
        page.Select(AmbientTab.Lights);
        await AmbientDrawn();

        bool CompleteView(FrameworkElement part) => Of(part) is var at && at.Top >= 0 && at.Bottom <= tab.ActualHeight;
    }

    /// The first tab at the three sizes of the export.
    Task VerifyAmbientFrontSizes(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var (width, height) = (Width, Height);
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source.AddHook(AmbientPictures.AnySize); // larger than the screen too
        try
        {
            foreach (var (wide, high) in new[] { (1000, 700), (1440, 900), (1920, 1080) })
            {
                (Width, Height) = (wide, high);
                await AmbientDrawn(); await AmbientPictured(page);
                await page.RefreshAsync(); await AmbientDrawn(); await AmbientDrawn();
                var front = page.FrontForVerification;
                var scroll = (ScrollViewer)((FrameworkElement)front.Parent).Parent;
                scroll.ScrollToTop(); await AmbientDrawn(); // an earlier check can have left it further down
                Rect Of(FrameworkElement card) => card.TransformToAncestor(scroll).TransformBounds(new(card.RenderSize));
                var cards = front.Children.OfType<FrameworkElement>().ToArray();
                await AmbientMapSizes(page, wide, high, check);
                Rect[] at = [.. cards.Select(Of)];
                string places = string.Join(" ", at.Select(r => $"{r.X:0},{r.Y:0},{r.Width:0}x{r.Height:0}"));
                var whole = (FrameworkElement)Content;
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{wide}x{high}");
                bool sized = Math.Abs(ActualWidth - wide) < 1 && Math.Abs(ActualHeight - high) < 1;
                if (wide == 1000)
                {
                    check(sized && !front.Wide && at.All(r => Math.Abs(r.X - at[0].X) < 1) && at.Zip(at.Skip(1)).All(p => p.Second.Top >= p.First.Bottom), "AMB-65 in a narrow window the cards stand one under the other: " + places);
                    scroll.ScrollToEnd(); await AmbientDrawn();
                    LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{wide}x{high}-end");
                    scroll.ScrollToTop();
                    continue;
                }
                bool fits = at[..4].All(r => r.Top >= -0.5 && r.Bottom <= scroll.ActualHeight + 0.5), largest = at.Skip(1).All(r => r.Width * r.Height < at[0].Width * at[0].Height);
                double[] ends = [.. at.GroupBy(r => r.X).Select(g => g.Max(r => r.Bottom))];
                check(sized && front.Wide && fits && largest, $"AMB-65 at {wide} x {high} the picture is the largest card and is seen with the levels, State, and On and off: {places} in {scroll.ActualHeight:0}");
                check(ends.Length == 2 && ends.All(e => e >= scroll.ActualHeight - 60), $"AMB-65 at {wide} x {high} neither column leaves a large empty place: {string.Join(", ", ends.Select(e => e.ToString("0")))} of {scroll.ActualHeight:0}");
                scroll.ScrollToEnd(); await AmbientDrawn();
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{wide}x{high}-end");
                scroll.ScrollToTop();
            }
        }
        finally { source.RemoveHook(AmbientPictures.AnySize); (Width, Height) = (width, height); await AmbientDrawn(); }
    });
}
#endif
