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
    static async Task<bool> AmbientPictured(AmbientPage page, string generation = FakeLightProgram.Generation) => await AmbientUntil(() => page.PictureForVerification.HasPicture && page.FeedForVerification.Generation == generation && AmbientDrafts.Shared.Map.Lights.Count == page.State.Levels.Lights.Length);

    /// Back to the top of the first tab, where the picture is; gives how far down an earlier check had left it.
    async Task<double> AmbientTop(AmbientPage page)
    {
        var scroll = (ScrollViewer)((FrameworkElement)page.FrontForVerification.Parent).Parent;
        double down = scroll.VerticalOffset;
        scroll.ScrollToTop(); await AmbientDrawn();
        return down;
    }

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
        bool listed = desk.Follows.IsChecked == true && desk.Slider.IsVisible && desk.Leds.Text == "8 LEDs" && gone.Root.IsVisible && gone.Follows.IsVisible && gone.Map.IsVisible && !gone.Slider.IsVisible && gone.Leds.Text == "8 LEDs" && page.GoneForVerification.IsVisible;
        AmbientTick(desk.Follows); await AmbientDrawn();
        bool drafted = map.Enabled("l1") == false && page.BarForVerification.IsVisible && fake.Read(s => s["layout"][0]).Yes("enabled", true);
        map.Undo(); await AmbientDrawn();
        check(listed && drafted && desk.Follows.IsChecked == true && !AmbientDrafts.Shared.Changed, "AMB-65 every light is listed with its switch, which is the draft's, and those that are away without a level: " + gone.Leds.Text);

        // who asks for the picture
        async Task<int> Asks(int ms) { int before = fake.Pictures; await Task.Delay(ms); return fake.Pictures - before; }
        double down = await AmbientTop(page);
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
        check(seen >= 3 && other == 0 && onMap is >= 3 and <= 8 && minimized == 0, $"AMB-65 AMB-09 the picture is asked for only while it is seen, by one tab: {seen}, {other}, {onMap}, {minimized}; it was {down:0} down");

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
    async Task AmbientMapSizes(AmbientPage page, string desk, int wide, int high, Action<bool, string> check)
    {
        page.Select(AmbientTab.Map);
        var tab = page.MapForVerification;
        await AmbientUntil(() => tab.CanvasForVerification.HasPicture);
        AmbientDrafts.Shared.Map.Pick(desk == "" ? 0 : 2, desk == "" ? 1 : 0);
        await AmbientDrawn(); await AmbientDrawn();
        Rect Of(FrameworkElement part) => part.TransformToAncestor(tab).TransformBounds(new(part.RenderSize));
        Rect list = Of(tab.ListForVerification), picture = Of(tab.CanvasForVerification), inspector = Of(tab.SelectionForVerification);
        var tools = tab.ToolsForVerification.Where(t => t.Content is not ("Grid" or "Snap") && t.Content is string words && !words.StartsWith("Middle", StringComparison.Ordinal)).Select(Of).ToArray();
        string places = $"list {list}, picture {picture}, inspector {inspector}, tools {tools.Min(t => t.Top):0} to {tools.Max(t => t.Top):0}, of {tab.RenderSize}";
        bool seen = inspector.Top >= 0 && inspector.Bottom <= tab.ActualHeight + 0.5 && inspector.Right <= tab.ActualWidth + 0.5;
        if (wide == 1000) check(seen && inspector.Bottom <= list.Top && picture.Width >= 300, $"AMB-65 {desk}in a narrow window the inspector stands over the lights: " + places);
        else check(seen && list.Right <= picture.Left && picture.Right <= inspector.Left && picture.Width > list.Width + inspector.Width && tools.Max(t => t.Top) - tools.Min(t => t.Top) < 2 && CompleteView(tab.StepsForVerification) && CompleteView(tab.BlurForVerification) && tab.MiddleFieldsForVerification.All(CompleteView),
            $"AMB-65 {desk}at {wide} x {high} the lights, the picture and the inspector are seen together, under one row of tools: {places}");
        var whole = (FrameworkElement)Content;
        LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-map-{desk}{wide}x{high}");
        page.Select(AmbientTab.Lights);
        await AmbientDrawn();

        bool CompleteView(FrameworkElement part) => Of(part) is var at && at.Top >= 0 && at.Bottom <= tab.ActualHeight;
    }

    /// The first tab at the three sizes of the export.
    Task VerifyAmbientFrontSizes(Action<bool, string> check) => WithOwnLights((fake, page) => AmbientFrontSizes(fake, page, "", check));

    /// The same with the lights of a whole desk and a wide screen.
    Task VerifyAmbientDesk(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        fake.MakeDesk();
        await page.RefreshAsync();
        await AmbientFrontSizes(fake, page, "desk-", check);
    });

    /// One click turns the lights or the warm screen off and on, with one request as the menu sends it.
    Task VerifyAmbientTurns(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var (lights, screen) = (page.SwitchesForVerification[0], page.SwitchesForVerification[1]);
        async Task<string> Turn(CheckBox box)
        {
            fake.Take();
            AmbientTick(box);
            await AmbientUntil(() => page.QuietForVerification && !fake.Requests.IsEmpty);
            await page.RefreshAsync(); await AmbientDrawn();
            return string.Join(" ", fake.Take());
        }
        static string Asks(string what, string mode) => $$"""{"command":"screen","action":"pause","target":"{{what}}","mode":"{{mode}}"}""";
        foreach (var (row, what) in new[] { (lights, "lighting"), (screen, "screen") })
        {
            bool began = row.Turn.IsChecked == true;
            string off = await Turn(row.Turn);
            bool dark = row.Turn.IsChecked == false && row.State.Text == "Off";
            string on = await Turn(row.Turn);
            check(began && dark && off == Asks(what, "forever") && on == Asks(what, "enable") && row.Turn.IsChecked == true && row.State.Text != "Off", $"AMB-65 one click turns it off until it is turned on again, and one turns it on: {off} {on}");
        }
        fake.Refuse = "not now";
        await Turn(lights.Turn);
        check(lights.Turn.IsChecked == true && page.MessageForVerification != null, "AMB-65 a switch that was refused stands as it was, and why is said: " + page.MessageForVerification);
        fake.Change(s => s["settings"]["enabled"] = false);
        await page.RefreshAsync(); await AmbientDrawn();
        bool shown = lights.Turn.IsChecked == false;
        await Turn(lights.Turn);
        check(shown && lights.Turn.IsChecked == true && fake.Read(s => s["settings"]).Yes("enabled"), "AMB-65 the switch turns on lights that are off in Settings");
        fake.Change(s => s["screen"]["managed"] = false);
        await page.RefreshAsync(); await AmbientDrawn();
        shown = screen.Turn.IsChecked == false;
        await Turn(screen.Turn);
        check(shown && screen.Turn.IsChecked == true && fake.Read(s => s["screen"]).Yes("managed"), "AMB-65 the switch takes the warm screen into use");
        check(page.SwitchesForVerification[2].Turn == null, "AMB-65 Keep awake has its menu only");
        string[] menu = [.. page.LightsMenu().Items.OfType<MenuItem>().Select(i => i.Header.ToString())];
        check(menu.Length > 2 && menu.All(t => !t.Contains("Lights page")), "AMB-54 the page's own menu does not offer to open the page: " + string.Join(", ", menu));
    });

    async Task AmbientFrontSizes(FakeLightProgram fake, AmbientPage page, string desk, Action<bool, string> check)
    {
        var (width, height) = (Width, Height);
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source.AddHook(AmbientPictures.AnySize); // larger than the screen too
        try
        {
            foreach (var (wide, high) in new[] { (1000, 700), (1440, 900), (1920, 1080) })
            {
                (Width, Height) = (wide, high);
                await AmbientDrawn(); bool pictured = await AmbientPictured(page, fake.Pictured);
                await page.RefreshAsync(); await AmbientDrawn(); await AmbientDrawn();
                var front = page.FrontForVerification;
                var scroll = (ScrollViewer)((FrameworkElement)front.Parent).Parent;
                scroll.ScrollToTop(); await AmbientDrawn(); // an earlier check can have left it further down
                Rect Of(FrameworkElement card) => card.TransformToAncestor(scroll).TransformBounds(new(card.RenderSize));
                var cards = front.Children.OfType<FrameworkElement>().ToArray();
                await AmbientMapSizes(page, desk, wide, high, check);
                Rect[] at = [.. cards.Select(Of)];
                string places = string.Join(" ", at.Select(r => $"{r.X:0},{r.Y:0},{r.Width:0}x{r.Height:0}"));
                var whole = (FrameworkElement)Content;
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{desk}{wide}x{high}");
                bool sized = pictured && Math.Abs(ActualWidth - wide) < 1 && Math.Abs(ActualHeight - high) < 1;
                if (wide == 1000)
                {
                    check(sized && !front.Wide && at.All(r => Math.Abs(r.X - at[0].X) < 1) && at.Zip(at.Skip(1)).All(p => p.Second.Top >= p.First.Bottom), $"AMB-65 {desk}in a narrow window the cards stand one under the other: " + places);
                    scroll.ScrollToEnd(); await AmbientDrawn();
                    LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{desk}{wide}x{high}-end");
                    scroll.ScrollToTop();
                    continue;
                }
                bool fits = at[..3].All(r => r.Top >= -0.5 && r.Bottom <= scroll.ActualHeight + 0.5), largest = at.Skip(1).Where(r => r.Bottom <= scroll.ActualHeight + 0.5).All(r => r.Width * r.Height < at[0].Width * at[0].Height);
                double[] ends = [.. at.GroupBy(r => r.X).Select(g => g.Max(r => r.Bottom))];
                check(sized && front.Wide && fits && largest, $"AMB-65 {desk}at {wide} x {high} the picture is the largest card in sight and is seen with the levels and State: {places} in {scroll.ActualHeight:0}");
                check(ends.Length == 2 && ends.All(e => e >= scroll.ActualHeight - 60), $"AMB-65 {desk}at {wide} x {high} neither column leaves a large empty place: {string.Join(", ", ends.Select(e => e.ToString("0")))} of {scroll.ActualHeight:0}");
                bool Seen(FrameworkElement part) => part is { IsVisible: true } && Of(part) is var r && r.Top >= -0.5 && r.Bottom <= scroll.ActualHeight + 0.5;
                FrameworkElement Row(string key) => page.ValuesForVerification.ControlForVerification<FrameworkElement>(key);
                string[] first = ["fps", "strategy", "black_bar_detect", "saturation", "fullscreen", "smoothing_mode", "smoothing", "scene_cut"];
                string[] below = [.. first.Append("idle").Where(k => !Seen(Row(k)))];
                double[] tops = [.. first.Select(k => Row(k) is { } row ? Of(row).Top : 0)];
                var all = page.State.Levels.Lights.Select(l => page.RowForVerification(l.Id)).ToArray();
                bool rowsSeen = all.All(r => Seen(r.Root)) && page.SwitchesForVerification.All(s => Seen(s.Root)) && Seen(page.ToProgramsForVerification);
                check(below.Length == 0 && rowsSeen && tops.SequenceEqual(tops.Order()) && Of(Row("brightness")).Top > tops[^1], $"AMB-65 {desk}at {wide} x {high} what the old program shows at once is seen at once, with all {all.Length} lights: {string.Join(", ", below)}");
                AmbientDrafts.Shared.ChangeOutput(o => o["strategy"] = "adaptive"); await AmbientDrawn();
                string[] band = [.. first.Append("adaptive_min").Append("adaptive_max").Append("idle").Where(k => !Seen(Row(k)))];
                AmbientDrafts.Shared.DiscardLights(); await AmbientDrawn();
                check(band.Length == 0, $"AMB-65 {desk}at {wide} x {high} the rows for a band that fits the picture are seen too: {string.Join(", ", band)}");
                AmbientClick(page.ToProgramsForVerification); await AmbientDrawn();
                check(Seen(cards[^1]), $"AMB-65 {desk}at {wide} x {high} the button leads to the levels by program");
                scroll.ScrollToEnd(); await AmbientDrawn();
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{desk}{wide}x{high}-end");
                scroll.ScrollToTop();
                if (desk == "") continue;
                foreach (string id in new[] { "l2", "l5" }) AmbientClick(page.RowForVerification(id).Unfold);
                await AmbientDrawn(); await AmbientDrawn();
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), $"ambient-front-{desk}{wide}x{high}-groups");
                foreach (string id in new[] { "l2", "l5" }) AmbientClick(page.RowForVerification(id).Unfold);
                await AmbientDrawn(); await AmbientDrawn();
            }
        }
        finally { source.RemoveHook(AmbientPictures.AnySize); (Width, Height) = (width, height); await AmbientDrawn(); }
    }
}
#endif
