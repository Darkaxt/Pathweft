#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

// QUICK-01 verification: quick controls panel capability filtering, single-request toggles, chevron choices,
// edit-mode persistence, live footer updates, THRM-owned unavailable state, and off-by-default hotkey.
public partial class MainWindow
{
    internal async Task VerifyQuickControlsAsync(Action<bool, string> check)
    {
        var requests = new List<string>();
        bool thrmRunning = false;
        bool coolerConnected = false;
        bool laptopSupported = false;
        string coolerModel = "BS2 Pro";
        int protectReads = 0;
        bool protectOn = true;
        string mode = "curve";
        string activeProfile = "p1";
        string gear = "standard";
        string lights = "smart_temp";
        string smartStop = "off";
        bool laptopFollow = false;
        int currentRpm = 2400;
        double cpuTemp = 64;
        double gpuTemp = 58;
        int? batteryPct = 82;

        CoolerInfo BuildCooler()
        {
            var profiles = new[]
            {
                new CoolerCurveInfo("p1", "Balanced", CoolerClient.DefaultCurve, []),
                new CoolerCurveInfo("p2", "Quiet", CoolerClient.DefaultCurve, []),
            };
            var levels = new Dictionary<string, string> { ["quiet"] = "medium", ["standard"] = "medium", ["performance"] = "medium", ["extreme"] = "medium" };
            var cfg = new CoolerConfigInfo(
                Enabled: coolerConnected || thrmRunning,
                Mode: mode,
                ActiveProfile: activeProfile,
                Profiles: profiles,
                Gear: gear,
                GearLevels: levels,
                GearRpm: CoolerClient.DefaultGearRpm,
                FixedRpm: 2500,
                TempSource: "max",
                Lights: lights,
                LightSpeed: "medium",
                Brightness: 100,
                Colours: [],
                Bands: [],
                GearLight: true,
                PowerOnStart: true,
                SmartStartStop: smartStop,
                SuspendTurnOff: true,
                Imported: null,
                LaptopFollow: laptopFollow,
                Learning: true,
                LearningBias: "balanced",
                Raw: default);
            var laptop = laptopSupported ? new CoolerLaptopInfo(true, "following", 5, 255, false, null) : null;
            return new CoolerInfo(
                Enabled: cfg.Enabled,
                State: thrmRunning ? "thrm_running" : coolerConnected ? "connected" : "no_device",
                Error: null,
                ThrmRunning: thrmRunning,
                Model: coolerConnected || thrmRunning ? coolerModel : null,
                Firmware: "1.0",
                Tier: 3,
                CurrentRpm: coolerConnected ? currentRpm : null,
                TargetRpm: coolerConnected ? currentRpm : null,
                Realtime: true,
                Gear: gear,
                ControlTemp: 64,
                CommandedRpm: currentRpm,
                LightBand: 2,
                GearTable: [1700, 2400, 3000, 3700],
                Config: cfg,
                Laptop: laptop,
                LearnedAt: null,
                Raw: default,
                TopRpm: 4000,
                GearLimit: 4);
        }

        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult(BuildCooler()),
            CoolerSetAsync = (fields, _) =>
            {
                string json = JsonSerializer.Serialize(fields);
                requests.Add(json);
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                if (r.TryGetProperty("mode", out var m)) mode = m.GetString() ?? mode;
                if (r.TryGetProperty("profile", out var p)) activeProfile = p.GetString() ?? activeProfile;
                if (r.TryGetProperty("gear", out var g)) gear = g.GetString() ?? gear;
                if (r.TryGetProperty("lights", out var l)) lights = l.GetString() ?? lights;
                if (r.TryGetProperty("smart_start_stop", out var s)) smartStop = s.GetString() ?? smartStop;
                if (r.TryGetProperty("laptop_follow", out var lf)) laptopFollow = lf.GetBoolean();
                return Task.FromResult(new CoolerAnswer("applied", activeProfile, BuildCooler().Config));
            },
            ProtectStatusAsync = _ => { protectReads++; return Task.FromResult<bool?>(protectOn); },
            ProtectEnableAsync = (next, _) => { protectOn = next; return Task.FromResult(true); },
            ControlDHasTokenProvider = () => false,
            ReadingProvider = () => HardwareReading.Empty with { CpuTemp = cpuTemp, GpuTemp = gpuTemp },
            BatteryProvider = () => (batteryPct, false),
        };

        // Never show the window on the desktop; instantiate and exercise its state/render directly.
        var panel = new QuickControlsWindow(null, controller);

        // 1. Opening/refreshing changes nothing and hides absent hardware/features.
        await panel.RefreshAsync();
        check(requests.Count == 0, "QUICK-01 opening the panel sends no cooler_set requests");
        check(!panel.VisibleTiles.Any(t => t.Id.StartsWith("cooler.", StringComparison.Ordinal)),
            "QUICK-01 cooler tiles hidden when no cooler is present");
        check(!panel.VisibleTiles.Any(t => t.Id == "pathweft.controld"),
            "QUICK-01 Control D tile hidden when no token and setting off");
        check(panel.VisibleTiles.Any(t => t.Id == "pathweft.readout") && panel.VisibleTiles.Any(t => t.Id == "pathweft.alerts") && panel.VisibleTiles.Any(t => t.Id == "pathweft.protect"),
            "QUICK-01 available Pathweft tiles are shown");

        // 2. Cooler connected (without laptop support): cooler tiles appear, laptop tile stays hidden.
        coolerConnected = true;
        await panel.RefreshAsync();
        check(panel.VisibleTiles.Any(t => t.Id == "cooler.auto") && panel.VisibleTiles.Any(t => t.Id == "cooler.mode") && panel.VisibleTiles.Any(t => t.Id == "cooler.lights"),
            "QUICK-01 cooler tiles shown when cooler is connected");
        check(!panel.VisibleTiles.Any(t => t.Id == "cooler.laptop"),
            "QUICK-01 laptop fans tile hidden when laptop fan control is unsupported");

        coolerModel = "BS1";
        await panel.RefreshAsync();
        check(!panel.VisibleTiles.Any(t => t.Id is "cooler.smart" or "cooler.lights"), "QUICK-01 BS1 omits unsupported cooler tiles");
        coolerModel = "BS2";
        await panel.RefreshAsync();
        check(panel.VisibleTiles.Any(t => t.Id == "cooler.smart") && !panel.VisibleTiles.Any(t => t.Id == "cooler.lights"),
            "QUICK-01 standard cooler shows smart stop but omits strip lighting");
        coolerModel = "BS2 Pro";
        await panel.RefreshAsync();
        var heldBody = panel.BodyForVerification;
        var pending = new TaskCompletionSource<CoolerInfo>();
        int currentReads = 0;
        controller.CoolerStatusAsync = _ => { currentReads++; return pending.Task; };
        var firstRefresh = panel.RefreshAsync();
        var secondRefresh = panel.RefreshAsync();
        pending.SetResult(BuildCooler());
        await Task.WhenAll(firstRefresh, secondRefresh);
        check(currentReads == 1 && ReferenceEquals(heldBody, panel.BodyForVerification) && protectReads == 1,
            "QUICK-01 overlapping ticks share one read, retain the tile grid and reuse Protect state");
        controller.CoolerStatusAsync = _ => Task.FromResult(BuildCooler());
        await panel.VisibleTiles.First(t => t.Id == "pathweft.protect").ToggleAsync(CancellationToken.None);
        await panel.RefreshAsync();
        check(protectReads == 2 && !panel.VisibleTiles.First(t => t.Id == "pathweft.protect").Active,
            "QUICK-01 toggling Protect invalidates the cache for immediate readback");

        // Laptop supported: laptop tile appears.
        laptopSupported = true;
        await panel.RefreshAsync();
        check(panel.VisibleTiles.Any(t => t.Id == "cooler.laptop"),
            "QUICK-01 laptop fans tile shown when supported");

        // 3. Toggle sends exactly one request and shows read-back state.
        requests.Clear();
        var autoTile = panel.VisibleTiles.First(t => t.Id == "cooler.auto");
        check(autoTile.Active, "QUICK-01 Auto cooler starts active in curve mode");
        await autoTile.ToggleAsync(CancellationToken.None);
        await panel.RefreshAsync();
        check(requests.Count == 1, "QUICK-01 toggling a tile sends exactly one request");
        check(!panel.VisibleTiles.First(t => t.Id == "cooler.auto").Active,
            "QUICK-01 Auto cooler reflects read-back state after toggle");

        // 4. Chevron lists choices and applies a choice.
        var lightsTile = panel.VisibleTiles.First(t => t.Id == "cooler.lights");
        check(lightsTile.HasChevron && lightsTile.Choices.Length == CoolerClient.Lights.Length,
            "QUICK-01 lights tile chevron lists all light modes");
        requests.Clear();
        var flowChoice = lightsTile.Choices.First(c => c.Id == "flow");
        await flowChoice.ApplyAsync(CancellationToken.None);
        await panel.RefreshAsync();
        check(requests.Count == 1 && panel.VisibleTiles.First(t => t.Id == "cooler.lights").Subtitle == "Flow",
            "QUICK-01 selecting a chevron choice sends one request and updates read-back");

        // The arrows at the ends of the page dots, as in Windows' quick settings: only where a page follows.
        Button PageArrow(string name) => PreviewChildren<Button>(panel.Content as DependencyObject).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
        check(PageArrow("Previous page").Visibility == Visibility.Hidden && PageArrow("Next page").Visibility == Visibility.Visible, "QUICK-01 the first page has only the arrow down");
        var firstPage = panel.BodyForVerification;
        PageArrow("Next page").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        check(!ReferenceEquals(firstPage, panel.BodyForVerification) && PageArrow("Previous page").Visibility == Visibility.Visible, "QUICK-01 the arrow down turns to the next page");
        PageArrow("Previous page").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        check(PageArrow("Previous page").Visibility == Visibility.Hidden, "QUICK-01 the arrow up turns back");

        // 5. Edit mode order and hidden state persist to thermals.txt.
        QuickControlsConfig.SaveLayout(["pathweft.alerts", "cooler.auto", "cooler.mode"], ["cooler.rtss"]);
        await panel.RefreshAsync();
        check(panel.VisibleTiles[0].Id == "pathweft.alerts" && panel.VisibleTiles[1].Id == "cooler.auto",
            "QUICK-01 edit mode tile order persists and reloads");
        check(!panel.VisibleTiles.Any(t => t.Id == "cooler.rtss"),
            "QUICK-01 hidden tile stays hidden after reload");
        QuickControlsConfig.SaveLayout(QuickControlsConfig.DefaultOrder, []);

        // 6. Footer updates with live readings.
        check(panel.FooterText.Contains("2,400 RPM") && panel.FooterText.Contains("64°C") && panel.FooterText.Contains("58°C") && panel.FooterText.Contains("82%"),
            "QUICK-01 footer shows cooler RPM, CPU/GPU temp and battery");
        currentRpm = 3100; cpuTemp = 72; batteryPct = null;
        await panel.RefreshAsync();
        check(panel.FooterText.Contains("3,100 RPM") && panel.FooterText.Contains("72°C") && !panel.FooterText.Contains("Battery"),
            "QUICK-01 footer updates live readings and omits battery when absent");

        // 7. THRM-owned cooler shows unavailable.
        thrmRunning = true;
        await panel.RefreshAsync();
        var thrmAuto = panel.VisibleTiles.First(t => t.Id == "cooler.auto");
        check(thrmAuto.Unavailable && !thrmAuto.Active,
            "QUICK-01 THRM-owned cooler tiles show unavailable");

        // QUICK-02: opened almost empty over the readout, the panel grows upwards as its tiles arrive and never covers the taskbar;
        // it wears the Start menu's skin.
        thrmRunning = false; coolerConnected = false;
        await controller.RefreshAsync(null, CancellationToken.None);
        var open = new QuickControlsWindow(null, controller); HiddenTrialPresentation.Prepare(open);
        try
        {
            var chrome = open.Chrome; chrome.WorkForVerification = new(0, 0, 1920, 1032);
            open.Render(); chrome.Show(new(1500, 1036, 220, 40));
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            double Scale() => VisualTreeHelper.GetDpi(open).DpiScaleY;
            double Bottom() => chrome.PlacedForVerification.Y + open.ActualHeight * Scale();
            double small = open.ActualHeight, first = Bottom();
            coolerConnected = true; mode = "fixed";
            await open.RefreshAsync(); await Dispatcher.InvokeAsync(open.UpdateLayout, DispatcherPriority.ApplicationIdle);
            double limit = 1032 - FlyoutChrome.Gap * Scale(), then = Bottom();
            check(open.ActualHeight > small + 20 && Math.Abs(first - limit) < 1.5 && Math.Abs(then - limit) < 1.5,
                $"QUICK-02 the panel's bottom stays above the taskbar as its tiles arrive: {small:0} to {open.ActualHeight:0} tall, bottom {first:0} then {then:0} of {limit:0}");
            var corner = FlyoutChrome.Above(new(0, 0, 1920, 1032), System.Drawing.Rectangle.Empty, 360, 400, 8);
            var edge = FlyoutChrome.Above(new(0, 48, 1920, 984), new(1890, 0, 1, 1), 360, 400, 8);
            check(corner == new Point(1552, 624) && edge == new Point(1552, 56), $"QUICK-02 without a place clicked it opens by the clock, and under a taskbar at the top: {corner}, {edge}");
            var skin = chrome.Skin;
            var fill = (open.FindResource("Flyout.On") as SolidColorBrush)?.Color;
            check(open.Background == Brushes.Transparent && (open.FindResource("Palette.1C2029") as SolidColorBrush)?.Color == skin.Tint && fill == FlyoutChrome.AccentShade(skin.Dark),
                $"QUICK-02 the panel wears the Start menu's glass and tint, active tiles in the accent's {(skin.Dark ? "light" : "dark")} shade");
            // Readable over the glass in every style and mode (audit issue 257).
            var ink = (open.FindResource("Palette.E8EEF6") as SolidColorBrush)?.Color;
            check(ink == (skin.Dark ? Colors.White : Colors.Black), $"QUICK-02 the panel's text is {(skin.Dark ? "white on dark" : "black on light")} glass whatever the Start menu's style: {ink}");
            var contrasts = FlyoutChrome.StatusColours.Select(key => (Key: key, Ratio: FlyoutChrome.Contrast(((SolidColorBrush)open.FindResource(key)).Color, chrome.Surface))).ToArray();
            check(contrasts.All(c => c.Ratio >= 4.45), "QUICK-02 the warning colours are readable on the panel's inset: " + string.Join(", ", contrasts.Select(c => $"{c.Key} {c.Ratio:0.0}")));
            LaptopPicture((FrameworkElement)open.Content, (int)open.ActualWidth, (int)Math.Ceiling(open.ActualHeight), "quick-controls", skin.Tint);
            var grid = (UniformGrid)open.BodyForVerification;
            Button Arrow(int cell) => ((Grid)((Border)((StackPanel)grid.Children[cell]).Children[0]).Child).Children.OfType<Button>().ElementAtOrDefault(1);
            var arrow = Enumerable.Range(0, grid.Children.Count).Select(i => grid.Children[i] is StackPanel ? Arrow(i) : null).First(b => b != null);
            arrow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await Dispatcher.InvokeAsync(open.UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(open.ActiveChevronTileId != null && open.BodyForVerification is ScrollViewer && Math.Abs(Bottom() - limit) < 1.5, "QUICK-02 a tile's arrow opens its choices in place, still above the taskbar");
            LaptopPicture((FrameworkElement)open.Content, (int)open.ActualWidth, (int)Math.Ceiling(open.ActualHeight), "quick-controls-choices", skin.Tint);
        }
        finally { open.Close(); }

        // 8. Global hotkey is not registered while off (default).
        ThermalsSettings.Set((QuickControlsConfig.HotkeyOnKey, "0"));
        int registerCalls = 0;
        using var hotkeys = new QuickControlsHotkeys
        {
            RegisterForVerification = (_, _) => { registerCalls++; return true; },
        };
        hotkeys.Bind();
        check(registerCalls == 0 && !hotkeys.IsRegistered,
            "QUICK-01 global hotkey is not registered while off");
    }
}
#endif
