#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

// Audit checks for map, search and typed levels (issues 539, 540, 543, 545, 548, 549), against FakeLightProgram only.
public partial class MainWindow
{
    async Task VerifyAmbientAuditMap(Action<bool, string> check)
    {
        VerifyAmbientAudit549(check);
        VerifyAmbientAudit545(check);
        await VerifyAmbientAuditMapTab(check);
        await VerifyAmbientAudit548(check);
        await VerifyAmbientAudit539(check);
    }

    static void VerifyAmbientAudit549(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var full = fake.Read(s => s);
        var withoutDefaults = full.DeepClone();
        withoutDefaults["default_layout"] = new JsonArray();
        var map = new AmbientMap();
        map.Load(withoutDefaults);
        bool noReset = !map.CanReset;
        map.Pick(2);
        map.Nudge(0, 0.01);
        int edited = 0;
        map.Edited += () => edited++;
        bool loaded = map.Load(full);
        check(noReset && loaded && map.CanReset && map.Changed && map.CanUndo && map.Picked.SetEquals([(2, -1)]) && edited == 1,
            "Audit 549 default_layout refreshes on unchanged layout without dropping draft, history or selection");
    }

    static void VerifyAmbientAudit545(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        var root = fake.Read(s => s);
        root["layout"][2]["groups"][0]["name"] = "Desk strip";
        root["layout"][2]["regions"][0] = new JsonArray(0.100, 0.10, 0.105, 0.20);
        root["layout"][2]["regions"][1] = new JsonArray(0.106, 0.10, 0.111, 0.20);
        var map = new AmbientMap();
        map.Load(root);
        var canvas = new AmbientMapCanvas(map);
        canvas.Measure(new(664, 400));
        canvas.Arrange(new(0, 0, 664, 400));
        void Draw()
        {
            var bmp = new RenderTargetBitmap(664, 400, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(canvas);
        }
        map.PickLed(2, 0);
        Draw();
        bool one = canvas.LabelsForVerification.Any(l => l.Text == "1");
        map.Pick(2);
        Draw();
        var placed = canvas.LabelsForVerification;
        bool noOverlap = placed.Count >= 2 && !placed[0].At.IntersectsWith(placed[1].At);
        var pic = canvas.Picture;
        canvas.MoveTo(new(pic.X + 0.102 * pic.Width, pic.Y + 0.15 * pic.Height));
        bool hover = canvas.Over != null && canvas.Over.Contains("Desk strip");
        check(one && noOverlap && hover, $"Audit 545 small LED numbers stand beside the box without overlap and sole group keeps its hover name: {canvas.Over}");
    }

    Task VerifyAmbientAuditMapTab(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        fake.Change(s => s["settings"]["depth"] = 0.2);
        page.Select(AmbientTab.Map);
        var tab = page.MapForVerification;
        var map = tab.MapForVerification;
        await AmbientUntil(() => map.Lights.Count == 5 && tab.GenerationForVerification == FakeLightProgram.Generation);
        await tab.ReadForVerification();
        await AmbientDrawn();

        // 540: single-group light normalizes to (light, -1) and keeps its list row marked when one LED is picked
        map.Pick(3, 0);
        bool fromPick = map.Picked.SetEquals([(3, -1)]);
        map.PickRange((3, 0), (3, 0));
        bool fromRange = map.Picked.SetEquals([(3, -1)]);
        map.PickLed(3, 1);
        await AmbientDrawn();
        bool fromLed = map.Picked.SetEquals([(3, -1)]);
        var buttons = tab.ListForVerification.Children.OfType<DockPanel>().Select(d => d.Children[1] as Button).Where(b => b != null).ToArray();
        bool marked = buttons.Any(b => Equals(b.Tag, "on") && AutomationProperties.GetItemStatus(b) == "Selected");
        check(fromPick && fromRange && fromLed && marked, "Audit 540 single-group light uses (light, -1) and keeps its row marked when one LED is picked");

        // 543: Place along keeps a depth below 1 percent down to AmbientMap.Smallest
        map.Pick(3);
        map.Along(MapEdge.Top, tab.DepthForVerification);
        check(Near(tab.DepthForVerification, 0.002) && Near(map.Areas()[0].Bottom, 0.002), $"Audit 543 Place along keeps sub-1% depth: {tab.DepthForVerification}");
    });

    Task VerifyAmbientAudit548(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await AmbientDrawn(); }
        await Settled();
        var desk = page.RowForVerification("l1");
        fake.Take();
        AmbientLeave(desk.Value, "42");
        await Settled();
        bool typed = desk.Slider.Value == 42 && desk.Value.Text == "42%" && fake.Take().Any(r => r.Contains("\"value\":42"));
        AmbientLeave(desk.Value, "nope");
        await Settled();
        bool restored = desk.Slider.Value == 42 && desk.Value.Text == "42%";
        AmbientLeave(desk.Value, "150");
        await Settled();
        bool clamped = desk.Slider.Value == 100 && desk.Value.Text == "100%";
        desk.Value.Text = "12";
        desk.Value.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(desk.Value) ?? PresentationSource.FromVisual(this), 0, Key.Escape) { RoutedEvent = UIElement.KeyDownEvent });
        bool escaped = desk.Value.Text == "100%";
        check(typed && restored && clamped && escaped, $"Audit 548 typed levels commit, clamp, restore bad text and handle Escape: {desk.Value.Text}");
    });

    async Task VerifyAmbientAudit539(Action<bool, string> check)
    {
        SettingsWindow.ResetLightsCacheForVerification();
        AmbientDrafts.RenewForVerification();
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var settings = new SettingsWindow(this);
        HiddenTrialPresentation.Prepare(settings);
        try
        {
            settings.Show();
            await settings.LightsOfferForVerification;
            settings.Body.Visibility = Visibility.Visible;
            async Task<bool> Found(string words)
            {
                settings.SettingsSearchBox.Text = words;
                await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Task.Delay(200);
                return settings.SearchResultsForVerification.Any(h => h.Page == SettingsWindow.SettingsPage.Lights);
            }
            bool hiddenBeforeOpen = await Found("Thinnest band") && !await Found("Its brightness"); // the first is told, gray, while it does not count
            settings.SelectLights();
            var page = settings.AmbientForVerification;
            await AmbientUntil(() => page is { IsVisible: true, State: not null });
            await page.RefreshAsync();
            await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool hiddenAfterRefresh = await Found("Thinnest band") && !await Found("Its brightness");
            fake.Change(s => { s["settings"]["strategy"] = "adaptive"; s["settings"]["standby"] = "rotate"; });
            await page.RefreshAsync();
            await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            bool shownWhenEnabled = await Found("Thinnest band") && await Found("Its brightness");
            settings.SettingsSearchBox.Text = "";
            settings.Close();
            settings = new SettingsWindow(this); // the choices are known before the page is first opened
            HiddenTrialPresentation.Prepare(settings);
            settings.Show();
            await settings.LightsOfferForVerification;
            settings.Body.Visibility = Visibility.Visible;
            shownWhenEnabled &= await Found("Thinnest band") && await Found("Its brightness");
            check(hiddenBeforeOpen && hiddenAfterRefresh && shownWhenEnabled,
                $"Audit 539 hidden conditional Lights rows stay out of Settings search until enabled: before={hiddenBeforeOpen}, after={hiddenAfterRefresh}, enabled={shownWhenEnabled}");
        }
        finally
        {
            settings.Close();
            SettingsWindow.ResetLightsCacheForVerification();
            AmbientDrafts.RenewForVerification();
        }
    }
}
#endif
