#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-65 (docs/AMBILIGHT-PARITY.md): what the old program shows on its first page and Pathweft's first tab has to show too: the groups of a
// light, the bare picture, the values that do not count now, which lights are away; and when the picture is asked for.
public partial class MainWindow
{
    static readonly string[] AmbientIdleTimed = ["Share of the new picture: 35%", "Depth of the band: 10%", "Thinnest band: 3%", "Deepest band: 20%", "Capture: Windows Graphics Capture"];

    static bool AmbientMuted(FrameworkElement part) => part.GetValue(System.Windows.Documents.TextElement.ForegroundProperty) is SolidColorBrush now && part.TryFindResource("Muted") is SolidColorBrush muted && now.Color == muted.Color;

    /// Connects or disconnects a light under the id it has.
    static void AmbientConnect(FakeLightProgram fake, int light, bool there) => fake.Change(s =>
    {
        s["intensity"]["devices"][light]["online"] = there;
        if (s["lights"] is JsonArray lights) (lights[light]["online"], s["online"][light]) = (there, there);
    });

    /// What the rows of the night levels and of the levels by program say of a light: "" or "Not connected", and whether its name is gray.
    static string AmbientAwayRows(AmbientSettings rows, string id)
    {
        List<string> says = [];
        if (rows.ControlForVerification<TextBlock>("night:gone:" + id) is { Parent: Panel { IsVisible: true } names } night) says.Add($"night {(night.IsVisible ? night.Text : "there")} {(AmbientMuted((FrameworkElement)names.Children[0]) ? "gray" : "white")}");
        if (rows.ControlForVerification<CheckBox>("program:use:" + id) is { IsVisible: true } use && rows.ControlForVerification<TextBlock>("program:gone:" + id) is { } program) says.Add($"program {(program.IsVisible ? program.Text : "there")} {(AmbientMuted(use) ? "gray" : "white")}");
        return string.Join(", ", says);
    }

    Task VerifyAmbientShown(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        await AmbientPictured(page);
        await VerifyAmbientBare(fake, page, check);
        await VerifyAmbientIdle(page, check);
        await VerifyAmbientAway(fake, page, check);
        await VerifyAmbientSight(fake, page, check);
        await VerifyAmbientGroups(fake, page, check);
    });

    /// The picture without the lights over it, as only this picture shows it.
    async Task VerifyAmbientBare(FakeLightProgram fake, AmbientPage page, Action<bool, string> check)
    {
        double down = await AmbientTop(page);
        var (canvas, leds, look) = (page.PictureForVerification, page.OverPictureForVerification, Settings.AmbientMap);
        var spot = AmbientSpot(canvas, "l1");
        Color Seen()
        {
            var at = spot + VisualTreeHelper.GetOffset(canvas); // a visual is drawn where it stands in its parent
            var drawn = new RenderTargetBitmap((int)at.X + 2, (int)at.Y + 2, 96, 96, PixelFormats.Pbgra32);
            drawn.Render(canvas);
            var pixel = new byte[4];
            drawn.CopyPixels(new Int32Rect((int)at.X, (int)at.Y, 1, 1), pixel, 4, 0);
            return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
        }
        bool began = leds.IsVisible && leds.IsChecked == true;
        Color with = Seen();
        AmbientTick(leds); await AmbientDrawn();
        Color without = Seen();
        canvas.MoveTo(spot);
        string named = canvas.Over;
        int before = fake.Pictures; await Task.Delay(1200); int asked = fake.Pictures - before;
        page.Select(AmbientTab.Map); await AmbientDrawn();
        bool own = page.MapForVerification.CanvasForVerification.Shown != MapShown.Nothing && Settings.AmbientMap == look && !AmbientDrafts.Shared.Changed;
        page.Select(AmbientTab.Lights); await AmbientDrawn();
        AmbientTick(leds); await AmbientDrawn();
        check(began && with != without && named == null && without != Colors.Black && canvas.HasPicture && asked >= 3 && own && Seen() == with, $"AMB-65 the switch LEDs leaves the bare picture, which goes on, and changes nothing of the light map: {with}, {without}, {asked} pictures; it was {down:0} down");
    }

    /// The values that do not count with what is chosen are told, gray and without a control.
    async Task VerifyAmbientIdle(AmbientPage page, Action<bool, string> check)
    {
        var values = page.ValuesForVerification;
        await AmbientUntil(() => values.State != null); await AmbientDrawn();
        bool Slides(string key) => values.ControlForVerification<Slider>(key).IsVisible;
        async Task<string[]> Told(string strategy, string smoothing)
        {
            AmbientDrafts.Shared.ChangeOutput(o => (o["strategy"], o["smoothing_mode"]) = (strategy, smoothing));
            await AmbientDrawn();
            return values.IdleForVerification;
        }
        string[] mapped = await Told("mapped", "time");
        bool first = mapped.SequenceEqual(AmbientIdleTimed) && Slides("smoothing") && !Slides("ema_alpha") && !Slides("depth");
        string[] band = await Told("fixed", "time");
        bool second = band.SequenceEqual(AmbientIdleTimed.Where(t => !t.StartsWith("Depth", StringComparison.Ordinal))) && Slides("depth");
        string[] fits = await Told("adaptive", "ema");
        bool third = fits.SequenceEqual(["Smooth changes: 140 ms", "Depth of the band: 10%", "Capture: Windows Graphics Capture"]) && Slides("adaptive_min") && Slides("adaptive_max") && Slides("ema_alpha") && !Slides("smoothing");
        var depth = PreviewChildren<TextBlock>(values.ControlForVerification<Panel>("idle")).First(t => t.Text == "Depth of the band");
        bool gray = AmbientMuted(depth) && depth.ToolTip is string hint && hint.Contains("shorter side of the screen") && hint.Contains("Band of a fixed depth");
        AmbientDrafts.Shared.DiscardLights(); await AmbientDrawn();
        check(first && second && third && gray, $"AMB-65 the values that do not count now are told with their units and hints, and how the picture is taken: {string.Join("; ", mapped)} / {string.Join("; ", band)} / {string.Join("; ", fits)}");
    }

    /// A light that goes away and comes back under the same id, in the rows of the first tab and of Day and night.
    async Task VerifyAmbientAway(FakeLightProgram fake, AmbientPage page, Action<bool, string> check)
    {
        page.Select(AmbientTab.Day);
        var (night, output) = (page.DayForVerification.RowsForVerification, page.ValuesForVerification);
        await AmbientUntil(() => night.State != null); await AmbientDrawn();
        async Task<string> Says(string id)
        {
            await page.RefreshAsync();
            page.Select(AmbientTab.Day); await night.RefreshAsync(); await AmbientDrawn();
            string day = AmbientAwayRows(night, id);
            page.Select(AmbientTab.Lights); await output.RefreshAsync(); await AmbientDrawn();
            return day + "; " + AmbientAwayRows(output, id);
        }
        const string Here = "night there white; program there white", Gone = "night Not connected gray; program Not connected gray";
        string there = await Says("l1"), second = await Says("l2");
        AmbientConnect(fake, 0, false);
        string left = await Says("l1");
        bool kept = output.ControlForVerification<Slider>("program:level:l1") is { IsVisible: true, IsEnabled: true, Value: 40 };
        page.Select(AmbientTab.Day); await AmbientDrawn();
        kept &= night.ControlForVerification<Slider>("night:l1") is { IsVisible: true, IsEnabled: true, Value: 25 };
        AmbientConnect(fake, 0, true);
        string back = await Says("l1");
        fake.Change(s => s["layout"][1]["enabled"] = false);
        string unasked = await Says("l2");
        fake.Change(s => s["layout"][1]["enabled"] = true);
        await page.RefreshAsync();
        check(there == Here && second == Gone && left == Gone && back == Here && kept, $"AMB-65 AMB-42 a light that goes away is gray and said to be, with its values kept to be set, until it is back: {there} / {second} / {left} / {back}, {kept}");
        check(unasked == Here, "AMB-65 a network light that is left alone was not asked, so it is not called disconnected: " + unasked);
    }

    /// The picture is asked for only while it is in sight.
    async Task VerifyAmbientSight(FakeLightProgram fake, AmbientPage page, Action<bool, string> check)
    {
        async Task<int> Asks(int ms) { int before = fake.Pictures; await Task.Delay(ms); return fake.Pictures - before; }
        var (width, height) = (Width, Height);
        try
        {
            (Width, Height) = (1000, 700);
            page.Select(AmbientTab.Lights); await AmbientDrawn();
            var scroll = (ScrollViewer)((FrameworkElement)page.FrontForVerification.Parent).Parent;
            scroll.ScrollToEnd(); await AmbientDrawn(); await Task.Delay(300);
            int looks = fake.Snapshots, away = await Asks(1500);
            looks = fake.Snapshots - looks;
            scroll.ScrollToTop(); await AmbientDrawn();
            int back = await Asks(1000);
            check(away == 0 && looks >= 1 && back >= 2, $"AMB-65 AMB-09 a picture that is scrolled out of view is not asked for, the state still is, and it goes on when it is back: {away}, {looks}, {back}");
        }
        finally { (Width, Height) = (width, height); await AmbientDrawn(); }
        await VerifyAmbientHeading(page, check);

        // the answer to a command arrives after its tab was left
        page.Select(AmbientTab.Map);
        var tab = page.MapForVerification;
        await AmbientUntil(() => tab.CanvasForVerification.HasPicture);
        tab.MapForVerification.Pick(0); await AmbientDrawn();
        fake.Take(); fake.AnswerDelay = 400;
        AmbientClick(tab.CommandsForVerification[4]);
        page.Select(AmbientTab.Day);
        await Task.Delay(620); // what was asked for before is answered by now
        int late = await Asks(1800);
        fake.AnswerDelay = 0;
        bool sent = fake.Take().Any(r => r.Contains("identify"));
        page.Select(AmbientTab.Lights); await AmbientDrawn();
        check(sent && late == 0, $"AMB-65 AMB-09 a command of the light map that ends after the tab was left asks for no picture: {late}");
    }

    /// The heading of the picture where two columns only just fit.
    async Task VerifyAmbientHeading(AmbientPage page, Action<bool, string> check)
    {
        var (width, height) = (Width, Height);
        try
        {
            (Width, Height) = (1330, 800);
            page.Select(AmbientTab.Lights); await AmbientDrawn(); await AmbientDrawn();
            var picture = page.PictureForVerification;
            var card = (FrameworkElement)picture.Parent;
            var title = PreviewChildren<TextBlock>(card).First(t => t.Text == "Screen");
            Rect Of(FrameworkElement part) => part.TransformToAncestor(card).TransformBounds(new(part.RenderSize));
            Rect[] parts = [.. new FrameworkElement[] { title, page.OverPictureForVerification, page.ValuesForVerification.ControlForVerification<Slider>("blur"), picture }.Select(Of)];
            var whole = (FrameworkElement)Content;
            LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), "ambient-front-1330x800");
            check(page.FrontForVerification.Wide && title.ActualHeight < 30 && parts.All(p => p.Left >= -0.5 && p.Right <= card.ActualWidth + 0.5 && p.Bottom <= card.ActualHeight + 0.5) && parts[3].Height > 100, $"AMB-65 the heading of the picture has its room in a narrow column: {string.Join(" ", parts.Select(p => $"{p.X:0},{p.Y:0},{p.Width:0}x{p.Height:0}"))} of {card.ActualWidth:0}");

            foreach (int wide in new[] { 1400, 1440 })
            {
                (Width, Height) = (wide, 850);
                await AmbientDrawn(); await AmbientDrawn();
                TextBlock[] names = [.. AmbientDrafts.Shared.Map.Lights.Select(l => page.RowForVerification(l.Id)?.Name).Where(n => n?.IsVisible == true)];
                static double Needs(TextBlock name)
                {
                    var free = new TextBlock { Text = name.Text, FontSize = name.FontSize, FontFamily = name.FontFamily, FontWeight = name.FontWeight };
                    free.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                    return free.DesiredSize.Width;
                }
                check(names.Length > 3 && names.All(n => n.ActualWidth >= Needs(n) - 1), $"AMB-65 the names of the lights are not cut at {wide}: {string.Join(", ", names.Select(n => $"{n.Text} {n.ActualWidth:0} of {Needs(n):0}"))}");
            }
        }
        finally { (Width, Height) = (width, height); await AmbientDrawn(); }
    }

    /// A light with several groups tells how many, and unfolds them with a switch each and the way to the map.
    async Task VerifyAmbientGroups(FakeLightProgram fake, AmbientPage page, Action<bool, string> check)
    {
        fake.MakeDesk();
        await page.RefreshAsync(); await AmbientDrawn();
        var map = AmbientDrafts.Shared.Map;
        var (shelf, single, beside) = (page.RowForVerification("l2"), page.RowForVerification("l6"), page.RowForVerification("l4"));
        bool closed = shelf.Unfold.IsVisible && shelf.Parts.Text == "24 LEDs, 4 groups \u25BE" && !shelf.Groups.IsVisible && !single.Unfold.IsVisible && single.Leds is { IsVisible: true, Text: "40 LEDs" };
        Size before = page.PictureForVerification.RenderSize;
        double low = beside.Root.ActualHeight;
        AmbientClick(shelf.Unfold); await AmbientDrawn();
        DockPanel[] parts = [.. shelf.Groups.Children.OfType<DockPanel>()];
        string names = string.Join(", ", parts.Select(p => string.Join(" ", PreviewChildren<TextBlock>(p).Where(t => t.Text != "\uE707").Select(t => t.Text))));
        check(closed && shelf.Groups.IsVisible && names == "5 LEDs Left, 8 LEDs Top, 5 LEDs Right, 6 LEDs Bottom" && !page.RowForVerification("l3").Groups.IsVisible && low > 0 && page.PictureForVerification.RenderSize == before, $"AMB-65 a light with several groups says how many, and unfolds them by name, with the picture as large as it was: {shelf.Parts.Text}; {names}");
        AmbientTick(parts[1].Children.OfType<CheckBox>().Single()); await AmbientDrawn();
        bool drafted = map.Enabled("l2", map.Lights[1].Groups[1].Id) == false && page.BarForVerification.IsVisible;
        map.Undo(); await AmbientDrawn();
        List<string> led = [];
        for (int i = 0; i < parts.Length; i++)
        {
            AmbientClick(parts[i].Children.OfType<Button>().Single()); await AmbientDrawn();
            if (page.Tab == AmbientTab.Map && map.Picked.SetEquals([(1, i)])) led.Add(map.Lights[1].Groups[i].Name);
            page.Select(AmbientTab.Lights); await AmbientDrawn();
        }
        check(drafted && !AmbientDrafts.Shared.Changed && led.SequenceEqual(["Left", "Top", "Right", "Bottom"]), $"AMB-65 a group has the switch of the light map and leads to its own place there: {drafted}, {string.Join(", ", led)}");
        AmbientClick(shelf.Unfold); await AmbientDrawn();
        check(!shelf.Groups.IsVisible && AutomationProperties.GetItemStatus(shelf.Unfold) == "Folded", "AMB-65 and folds them again");
    }
}
#endif
