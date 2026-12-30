#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-25, AMB-27 (docs/AMBILIGHT.md): the Lights page's tabs, the day, and the page's look, against FakeLightProgram. The Devices tab is
// in AmbientVerification.Devices.cs.
public partial class MainWindow
{
    /// The Lights page over a made-up engine; everything is put back afterwards.
    async Task WithOwnLights(Func<FakeLightProgram, AmbientPage, Task> run)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientDrafts.RenewForVerification();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        AmbientOwner.LampsForVerification = () => [];
        await LookForLightsForVerification();
        if (Mode != SpecialMode.None) await ToggleMode(Mode);
        await ToggleMode(SpecialMode.Lights);
        var page = LightsPageForVerification;
        try { await AmbientUntil(() => page.State is { Own: true }); await run(fake, page); }
        finally
        {
            page.Select(AmbientTab.Lights);
            if (Mode == SpecialMode.Lights) await ToggleMode(SpecialMode.Lights);
            (AmbientOwner.LampsForVerification, AmbientOwner.OffForVerification) = (null, null);
            AmbientDrafts.RenewForVerification();
        }
    }

    async Task AmbientDrawn() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);

    Task VerifyAmbientTabs(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var cards = page.CardsForVerification;
        string Says(AmbientTab tab) => cards[(int)tab].Value.Text + "|" + cards[(int)tab].Line.Text;
        await page.RefreshAsync(); await AmbientDrawn();
        check(page.Cards.IsVisible && cards.All(c => c.Root.IsVisible && c.Root.IsEnabled) && Equals(cards[0].Root.Tag, "on"), "AMB-25 four cards under the page are its tabs, and the first is open");
        check(Says(AmbientTab.Lights) == "80%|All lights" && Says(AmbientTab.Map) == "5|lights follow the screen" && Says(AmbientTab.Day) == "5200 K|95% brightness" && Says(AmbientTab.Devices) == "4 of 5|connected",
            "AMB-25 each card says how its part stands: " + string.Join("; ", Enum.GetValues<AmbientTab>().Select(Says)));

        AmbientClick(cards[(int)AmbientTab.Day].Root); await AmbientDrawn();
        var day = page.DayForVerification;
        await page.RefreshAsync();
        var (dial, rows) = (day.DialForVerification, day.RowsForVerification);
        bool filled = await AmbientUntil(() => rows is { IsVisible: true, State: not null });
        await AmbientDrawn();
        check(page.Tab == AmbientTab.Day && day.IsVisible && page.RowForVerification(null).Slider.IsVisible == false && dial.TimeForChecks == 75600 && dial.SaysForChecks.EndsWith("95%; Night", StringComparison.Ordinal), "AMB-27 the day is a ring with the time, the temperature and the level of now: " + dial.SaysForChecks);
        T Get<T>(string key) where T : FrameworkElement => rows.ControlForVerification<T>(key);
        string[] here = ["managed", "DayT", "NightT", "NightB", "night:l1", "night:l2"], elsewhere = ["enabled", "awake", "display", "preview"];
        check(filled && day.SubjectButtonsForVerification.Length == 3 && here.All(k => Get<FrameworkElement>(k) is { IsVisible: true }) && elsewhere.All(k => Get<FrameworkElement>(k) is not { IsVisible: true }), "AMB-27 beside the ring are the three choices, with Day and night and Lights shown first");
        check(Get<FrameworkElement>("night:l1") is { IsVisible: true, IsEnabled: true } && Get<FrameworkElement>("night:l2") is { IsVisible: true, IsEnabled: false }, "AMB-27 Lights shows every light's level in one row, disabled when it follows the screen");
        day.SelectSubjectForVerification(1); await AmbientDrawn();
        check(Get<FrameworkElement>("transition") is { IsVisible: true } && Get<FrameworkElement>("lead") is { IsVisible: true } && Get<FrameworkElement>("IsGammaPollingEnabled") is { IsVisible: true }, "AMB-27 Schedule and behaviour shows schedule and behaviour options together");
        day.SelectSubjectForVerification(2); await AmbientDrawn();
        check(Get<FrameworkElement>("ToggleHotKey") is { IsVisible: true }, "AMB-27 Shortcuts shows warm screen shortcuts");
        day.SelectSubjectForVerification(0); await AmbientDrawn();
        Get<Slider>("NightT").Value = 3300;
        await page.RefreshAsync(); await AmbientDrawn();
        bool draft = fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature") != 3300 && cards[(int)AmbientTab.Day].Line.Text == "Unsaved changes" && !page.BarForVerification.IsVisible;
        AmbientClick(day.ScreenBarForVerification.SaveForVerification);
        check(draft && await AmbientUntil(() => fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature") == 3300), "AMB-27 AMB-52 a value is changed here as in Settings, and saved on this tab");
        fake.Change(s => { s["screen"]["managed"] = false; s["screen"]["cycle_state"] = "off"; });
        await page.RefreshAsync(); await page.RefreshAsync();
        check(dial.SaysForChecks.EndsWith("Not used", StringComparison.Ordinal) && Says(AmbientTab.Day) == "Off|Warm screen", "AMB-27 a warm screen that is off is shown as such");
        int asked = fake.Snapshots;
        await ToggleMode(SpecialMode.Lights); await Task.Delay(1500);
        check(fake.Snapshots - asked <= 2 && !page.Cards.IsVisible, $"AMB-25 a closed page asks nothing, whatever tab it had, and takes its cards along: {fake.Snapshots - asked}");

        // AMB-29: the shortcut for the page.
        OpenPath(active, LightsRequest);
        bool opened = await AmbientUntil(() => Mode == SpecialMode.Lights && page.IsVisible);
        OpenPath(active, LightsRequest); await AmbientDrawn(); await Task.Delay(200);
        check(opened && Mode == SpecialMode.Lights, "AMB-29 the shortcut opens the page and does not close it again");
        check(AmbientEngine.ReadThere("1133 mouse\r\n6940 keyboard\n\njunk\nx y\n").SequenceEqual([(1133, "mouse"), (6940, "keyboard")]), "AMB-24 what the engine finds is read, and odd lines are passed over");
    });

    /// Every tab in every theme, wide and narrow; twenty lights and none.
    Task VerifyAmbientLooks(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var (native, mode, width, height) = (Settings.NativeTheme, Settings.NativeMode, Width, Height);
        var area = (Grid)StatsRow.Parent;
        async Task Picture(string name, bool light = false)
        {
            await AmbientDrawn();
            var whole = (FrameworkElement)Content; // the page with the cards under it, as the window shows them
            LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), name, light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : null);
        }
        async Task Ready(AmbientTab tab)
        {
            page.Select(tab);
            await AmbientUntil(() => tab switch
            {
                AmbientTab.Lights => page.FeedForVerification.Generation == FakeLightProgram.Generation,
                AmbientTab.Map => page.MapForVerification.GenerationForVerification == FakeLightProgram.Generation && page.MapForVerification.MapForVerification.Lights.Count == page.State.Levels.Lights.Length,
                AmbientTab.Day => page.DayForVerification.RowsForVerification.State != null && page.DayForVerification.DialForVerification.TimeForChecks > 0,
                _ => true,
            });
            await AmbientDrawn();
        }
        void CheckNightRows(string where)
        {
            var rows = page.DayForVerification.RowsForVerification;
            string wrong = AmbientNightRows(rows, page.State.Levels.Lights, oneRow: true);
            check(wrong == "", $"AMB-42 {where} each light's level has the room between its name and its switch: {wrong}");
        }
        string Outside()
        {
            var all = page.CardsForVerification.Select(c => (FrameworkElement)c.Root).Append(page);
            return string.Join(", ", all.Where(c => c.TransformToAncestor(area).TransformBounds(new Rect(c.RenderSize)) is var r && (r.Left < -0.5 || r.Right > area.ActualWidth + 0.5 || r.Bottom > area.ActualHeight + 0.5 || r.Width < 1)).Select(System.Windows.Automation.AutomationProperties.GetName));
        }
        try
        {
            foreach (var (theme, now, name) in new[] { (true, "dark", "dark"), (true, "light", "light"), (false, "dark", "original") })
            {
                (Settings.NativeTheme, Settings.NativeMode) = (theme, now);
                ApplyAppearance();
                foreach (int wide in new[] { 1400, 900 })
                {
                    (Width, Height) = (wide, wide == 900 ? 620 : 850);
                    await AmbientDrawn();
                    foreach (var tab in Enum.GetValues<AmbientTab>())
                    {
                        await Ready(tab);
                        string bad = Outside();
                        check(bad == "", $"AMB-25 {tab} fits in {name} at {wide}: {bad}");
                        await Picture($"ambient-tab-{tab}-{name}-{wide}".ToLowerInvariant(), now == "light");
                    }
                }
            }
            // the desk, as on the first tab
            (Settings.NativeTheme, Settings.NativeMode) = (true, "dark");
            ApplyAppearance();
            fake.MakeDesk();
            await page.RefreshAsync();
            foreach (var (w, h) in new[] { (1000, 700), (1440, 900), (1920, 1080) })
            {
                (Width, Height) = (w, h);
                await Ready(AmbientTab.Day);
                for (int c = 0; c < 3; c++)
                {
                    page.DayForVerification.SelectSubjectForVerification(c);
                    await AmbientDrawn();
                    if (c == 0) CheckNightRows($"at {w} x {h}");
                    if (w == 1440 && c == 0) check(page.DayForVerification.ScrollableHeight <= 1, $"AMB-27 Day and night with 7 lights fits at 1440x900 without scrolling: scrollable={page.DayForVerification.ScrollableHeight:0}");
                    await Picture($"ambient-desk-day-c{c}-{w}x{h}");
                }
                page.DayForVerification.SelectSubjectForVerification(0);
                await Ready(AmbientTab.Devices);
                await Picture($"ambient-desk-devices-{w}x{h}");
            }

            foreach (var (part, dialog) in await page.DevicesForVerification.DialogsAsync("l5"))
            {
                HiddenTrialPresentation.Prepare(dialog);
                dialog.Show(); await AmbientDrawn();
                string state = PreviewChildren<TextBox>(dialog).FirstOrDefault(b => AutomationProperties.GetName(b) == "State")?.Text, leds = PreviewChildren<TextBox>(dialog).FirstOrDefault(b => AutomationProperties.GetName(b) == "LEDs")?.Text;
                if (part == "Device") check(state == "Shows the screen's colours" && leds == "38", $"AMB-44 the window of a light says its number of LEDs once: {state}; {leds}");
                var whole = (FrameworkElement)dialog.Content;
                LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), "ambient-desk-dialog-" + part.ToLowerInvariant());
                dialog.Close();
            }

            (Settings.NativeTheme, Settings.NativeMode, Width, Height) = (native, mode, 1100, 700);
            ApplyAppearance();
            fake.MakeOwn(20);
            await page.RefreshAsync();
            await Ready(AmbientTab.Map); await Picture("ambient-map-20");
            await Ready(AmbientTab.Devices);
            var last = page.DevicesForVerification.CardForVerification("l20").Root;
            last.BringIntoView(); await AmbientDrawn();
            check(last.TransformToAncestor(page).Transform(new Point(0, last.ActualHeight)).Y <= page.ActualHeight, "AMB-28 with twenty lights the page scrolls to the last one");
            await Picture("ambient-devices-20");
            fake.MakeOwn(0);
            await page.RefreshAsync();
            await Ready(AmbientTab.Map);
            check(page.CardsForVerification[(int)AmbientTab.Devices].Value.Text == "0 of 0" && page.MapForVerification.ListForVerification.Children.Count == 0 && page.MapForVerification.MessageForVerification == null && !page.MapForVerification.SideForVerification.IsVisible, "AMB-25 an engine without lights is no fault, and leaves no empty cards");
            await Picture("ambient-map-0");
        }
        finally
        {
            (Settings.NativeTheme, Settings.NativeMode, Width, Height) = (native, mode, width, height);
            ApplyAppearance();
        }
    });

    /// What is wrong with the night rows, or nothing: name, slider, value and switch stand in this order, or the name above the rest.
    static string AmbientNightRows(AmbientSettings rows, AmbientLight[] lights, bool oneRow)
    {
        List<string> wrong = [];
        List<double> begins = [];
        foreach (var light in lights)
        {
            var slider = rows.ControlForVerification<Slider>("night:" + light.Id);
            if (slider?.Parent is not Grid row) { wrong.Add(light.Name + " has no row"); continue; }
            Rect Of(UIElement part) => part.TransformToAncestor(row).TransformBounds(new(part.RenderSize));
            Rect[] at = [.. row.Children.Cast<UIElement>().Select(Of)];
            bool above = at[0].Bottom <= at[1].Top + 0.5, order = at[1].Right <= at[2].Left + 0.5 && at[2].Right <= at[3].Left + 0.5 && at[3].Right <= row.ActualWidth + 0.5;
            if (above == oneRow || oneRow && at[0].Right > at[1].Left + 0.5 || !order || at[1].Width < 100) wrong.Add($"{light.Name} {string.Join(" ", at.Select(r => $"{r.X:0},{r.Y:0},{r.Width:0}"))} of {row.ActualWidth:0}");
            begins.Add(at[1].X);
        }
        if (begins.Count > 0 && begins.Max() - begins.Min() > 1) wrong.Add("the sliders do not begin under each other");
        return string.Join("; ", wrong);
    }
}
#endif
