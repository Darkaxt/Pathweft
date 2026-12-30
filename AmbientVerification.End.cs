#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FileExplorer.Ambient;
using FileExplorer.Thermals;
using Forms = System.Windows.Forms;

namespace FileExplorer;

// AMB-52 to AMB-54, AMB-56 (docs/AMBILIGHT-PARITY.md): the end of the lights, the notification area, the levels in quick controls and the
// question about a draft. No program, task or engine is touched: the steps are made up.
public partial class MainWindow
{
    sealed class EndSteps : AmbientMoveSteps
    {
        readonly List<string> done = [];
        internal int? Pid = 7;
        internal bool Known = true;
        internal string Fails = "";
        void Do(string what)
        {
            lock (done) done.Add(what);
            if (Fails == what) throw new InvalidOperationException("Not now.");
        }
        /// Written down before anything is ended.
        void Ending(string what) => Do(AmbientEnd.Is ? what : what + " without a note");
        internal string Take() { lock (done) { string all = string.Join(", ", done); done.Clear(); return all; } }
        internal override int? Program() => Pid;
        internal override bool Elsewhere => false;
        internal override AmbientOld Find() => Known ? new(7, "old", new("\\Lights at sign-in", "as found")) : null;
        internal override Task EndEngineAsync() { Ending("engine ends"); return Task.CompletedTask; }
        internal override Task EndAsync(int pid) { Ending("program ends"); Pid = null; return Task.CompletedTask; }
        internal override void Start(AmbientTask task) { Do("start " + task.Path); Pid = 7; }
        internal override Task ReturnedAsync() { Do("it answers"); return Task.CompletedTask; }
        internal override Task EngineStartedAsync() { Do("engine starts"); return Task.CompletedTask; }
    }

    /// Made-up steps and sign-in; the settings and the note are put back.
    static async Task WithEnd(Func<EndSteps, Task> run)
    {
        var steps = new EndSteps();
        var before = ThermalsSettings.Read();
        try
        {
            AmbientEnd.SessionForVerification = () => 1234;
            AmbientEnd.UseForVerification(steps);
            AmbientEnd.Forget();
            await run(steps);
        }
        finally
        {
            AmbientEnd.Forget();
            AmbientEnd.UseForVerification(null);
            AmbientEnd.SessionForVerification = null;
            AmbientTray.ForgetForVerification();
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, before.Ambient);
            ThermalsSettings.Set(ThermalsSettings.LightsWindowKey, before.LightsWindow);
        }
    }

    static Task VerifyAmbientEndSteps(Action<bool, string> check) => WithEnd(async steps =>
    {
        ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
        steps.Pid = null;
        check(await AmbientError(() => AmbientEnd.EndAsync()) == AmbientClient.NotRunning && !AmbientEnd.Is, "AMB-53 without a light program there is nothing to end");

        ThermalsSettings.Set(ThermalsSettings.AmbientKey, true); steps.Pid = 7;
        await AmbientEnd.EndAsync(); await AmbientEnd.EndAsync();
        string ended = steps.Take();
        bool noted = AmbientEnd.Is && File.Exists(Path.Combine(Settings.Dir, AmbientEnd.FileName));
        await AmbientEnd.StartAsync();
        string back = steps.Take();
        check(ended == "engine ends, program ends" && noted && back == "start \\Lights at sign-in, it answers" && !AmbientEnd.Is, $"AMB-53 the end is written down first and ends both programs once, and the start brings back the one that drove the lights: {ended}; {back}");

        steps.Pid = null;
        await AmbientEnd.EndAsync(); await AmbientEnd.StartAsync();
        string own = steps.Take();
        check(own == "engine ends, engine starts" && !AmbientEnd.Is, "AMB-53 Pathweft's own engine alone is ended and started: " + own);

        (steps.Pid, steps.Known) = (7, false);
        await AmbientEnd.EndAsync(); steps.Take();
        string unknown = await AmbientError(AmbientEnd.StartAsync);
        check(unknown == "Pathweft does not know the task that starts the OpenRGB light program. Start it yourself." && !AmbientEnd.Is && steps.Take() == "", "AMB-53 a program that no known task starts is left to the user: " + unknown);

        (steps.Pid, steps.Known) = (7, true);
        await AmbientEnd.EndAsync(); steps.Take();
        AmbientEnd.SessionForVerification = () => 5678;
        bool next = !AmbientEnd.Is;
        AmbientEnd.SessionForVerification = () => 1234;
        AmbientEnd.Forget();
        check(next, "AMB-53 the next sign-in has its lights again");

        (steps.Pid, steps.Fails) = (7, "program ends");
        string failed = await AmbientError(() => AmbientEnd.EndAsync());
        steps.Fails = "";
        check(failed == "Not now." && !AmbientEnd.Is, "AMB-53 an end that fails says why and holds nothing back: " + failed);
        AmbientEnd.SessionForVerification = () => 0;
        steps.Take();
        check(await AmbientError(() => AmbientEnd.EndAsync()) is { } nosession && nosession.Contains("signed in") && steps.Take() == "", "AMB-53 without the time of the sign-in nothing is ended");
        AmbientEnd.SessionForVerification = () => 1234;

        // with Pathweft's window
        ThermalsSettings.Set(ThermalsSettings.LightsWindowKey, false); steps.Pid = null; steps.Take();
        await AmbientEnd.WindowAsync(false);
        bool stay = !AmbientEnd.Is;
        ThermalsSettings.Set(ThermalsSettings.LightsWindowKey, true);
        await AmbientEnd.WindowAsync(false);
        bool gone = AmbientEnd.Is;
        await AmbientEnd.WindowAsync(true);
        string with = steps.Take();
        check(stay && gone && !AmbientEnd.Is && with == "engine ends, engine starts", "AMB-53 the lights end and start with the window only when that was chosen: " + with);
        await AmbientEnd.EndAsync(); await AmbientEnd.WindowAsync(true);
        check(AmbientEnd.Is, "AMB-53 an end that was asked for by hand outlasts the window");
        await AmbientEnd.StartAsync();
    });

    /// The same end from the page, quick controls and the notification area, and what each says of it.
    Task VerifyAmbientEndShown(Action<bool, string> check) => WithOldLights((fake, page) => WithEnd(async steps =>
    {
        ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
        AmbientClient.UseForVerification(() => steps.Pid == null ? null : fake.Endpoint);
        async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await AmbientDrawn(); }
        AmbientTray.ForgetForVerification();
        await AmbientTray.LookAsync(null);
        string lit = AmbientTray.Tip("Pathweft");
        string[] Entries() { using var menu = new Forms.ContextMenuStrip(); AmbientTray.AddTo(menu, () => { }); return [.. menu.Items.Cast<Forms.ToolStripItem>().Select(i => i.Text)]; }
        check(lit == "Pathweft\nLights: on, 80%\nWarm screen: on, 5200 K, 95%" && Entries().SequenceEqual(["Lights", "Warm screen", "Keep awake"]), $"AMB-54 the icon tells of the lights and its menu has Lights, Warm screen and Keep awake without duplicate End: {lit.Replace('\n', '/')}; {string.Join(", ", Entries())}");
        using (var trayMenu = new Forms.ContextMenuStrip())
        {
            AmbientTray.AddTo(trayMenu, () => { });
            var lightsSub = trayMenu.Items.Cast<Forms.ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Lights");
            var screenSub = trayMenu.Items.Cast<Forms.ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Warm screen");
            var awakeSub = trayMenu.Items.Cast<Forms.ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Keep awake");
            string[] lightsItems = [.. (lightsSub?.DropDownItems.Cast<Forms.ToolStripItem>().Select(i => i.Text) ?? [])];
            check(lightsItems.FirstOrDefault() == "Open the Lights page" && lightsItems.LastOrDefault() == AmbientEnd.End && screenSub?.DropDownItems.Count > 0 && awakeSub?.DropDownItems.Cast<Forms.ToolStripItem>().OfType<Forms.ToolStripMenuItem>().Any(i => i.Checked) == true, "AMB-54 tray Lights submenu starts with Open the Lights page, ends with End the lights, and ticks present choices");
        }
        AmbientTray.ForgetForVerification();
        ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);
        using (var coldMenu = new Forms.ContextMenuStrip())
        {
            AmbientTray.AddTo(coldMenu, () => { });
            await AmbientUntil(() => coldMenu.Items.Cast<Forms.ToolStripItem>().Select(i => i.Text).SequenceEqual(["Lights", "Warm screen", "Keep awake"]));
            check(coldMenu.Items.Cast<Forms.ToolStripItem>().Select(i => i.Text).SequenceEqual(["Lights", "Warm screen", "Keep awake"]), "AMB-54 tray menu fills submenus when state arrives after opening");
        }
        ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
        fake.Change(s => s["screen"]["managed"] = false);
        AmbientTray.ForgetForVerification(); await AmbientTray.LookAsync(null);
        string cold = AmbientTray.Tip("Pathweft");
        fake.Change(s => s["screen"]["managed"] = true);
        check(cold.EndsWith("Warm screen: not used (5200 K, 95%)", StringComparison.Ordinal) && AmbientTray.Tip(new string('x', 200)).Length == 127, "AMB-54 a warm screen that is not used says so, and the text is cut to what Windows takes: " + cold.Replace('\n', '/'));

        AmbientChoose(AmbientItem(page.LightsMenu(), AmbientEnd.End));
        await AmbientUntil(() => AmbientEnd.Is); await Settled();
        check(steps.Take() == "program ends" && page.State == null && AmbientShown(page.StartForVerification) && !page.ControlsShownForVerification && page.MessageForVerification == AmbientEnd.Said, "AMB-53 the page says that the lights have ended, and offers only their start: " + page.MessageForVerification);
        LaptopPicture(page, (int)page.ActualWidth, (int)page.ActualHeight, "ambient-ended");
        AmbientTray.ForgetForVerification(); await AmbientTray.LookAsync(null);
        check(AmbientTray.Tip("Pathweft") == "Pathweft\nLights: ended" && Entries().SequenceEqual(["Lights", AmbientEnd.Start]), "AMB-54 the icon says that they have ended, and its menu starts them");
        await VerifyAmbientEndedTile(check);
        await ToggleMode(SpecialMode.Lights);
        await LookForLightsForVerification();
        check(LightsLitForVerification == false && (string)LightsCommand.ToolTip == "Lights: ended", "AMB-53 the light bulb stays, dark, and says so: " + LightsCommand.ToolTip);
        await ToggleMode(SpecialMode.Lights); await Settled();
        AmbientClick(page.StartForVerification);
        await AmbientUntil(() => !AmbientEnd.Is); await Settled(); await AmbientUntil(() => page.State != null);
        check(steps.Take() == "start \\Lights at sign-in, it answers" && page.State != null && !AmbientShown(page.StartForVerification) && page.ControlsShownForVerification, "AMB-53 the button on the page starts them again");
    }));

    /// The menus of both icons: opened while the light program is still being asked, the line of Keep awake, and a time that is refused.
    Task VerifyAmbientTrayMenus(Action<bool, string> check) => WithEnd(async _ =>
    {
        using var fake = new FakeLightProgram();
        static Forms.ToolStripItem[] Items(Forms.ToolStripItemCollection of) => [.. of.Cast<Forms.ToolStripItem>()];
        static string Texts(Forms.ContextMenuStrip menu) => string.Join(", ", Items(menu.Items).Select(i => i.Text + (i.Enabled ? "" : " (gray)")));
        static Forms.ToolStripItem[] Under(Forms.ContextMenuStrip menu, string name) => Items(menu.Items).OfType<Forms.ToolStripMenuItem>().FirstOrDefault(i => i.Text == name) is { HasDropDownItems: true } item ? Items(item.DropDownItems) : [];
        static bool Filled(Forms.ContextMenuStrip menu) => new[] { "Lights", "Warm screen", "Keep awake" }.All(name => Under(menu, name).Length > 0) && !Texts(menu).Contains(AmbientTray.Waiting);
        (string Host, Forms.ContextMenuStrip Menu)[] Both() => [("window", TrayForPictures()), ("helper", ThermalsHost.MenuForPictures())];
        AmbientClient.UseForVerification(() => fake.Endpoint);
        foreach (bool own in new[] { true, false }) // without Pathweft's own lights nothing stands there until the answer
        {
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, own);
            AmbientTray.ForgetForVerification();
            int asked = fake.Snapshots;
            (fake.Hold, fake.Holding) = (new(TaskCreationOptions.RunContinuationsAsynchronously), false);
            var tooltip = AmbientTray.LookAsync(null);
            await AmbientUntil(() => fake.Holding);
            var open = Both();
            string[] waiting = [.. open.Select(o => Texts(o.Menu))];
            int looks = fake.Snapshots - asked;
            var hold = fake.Hold; fake.Hold = null; hold.SetResult();
            await tooltip;
            bool filled = await AmbientUntil(() => open.All(o => Filled(o.Menu)));
            check(waiting.All(w => w.Contains("Lights, " + AmbientTray.Waiting + " (gray)") == own) && filled && open.All(o => Items(o.Menu.Items).Count(i => i.Text == "Lights") == 1),
                $"AMB-54 a menu that is opened while the lights are being asked {(own ? "says so" : "without Pathweft's own lights")} and gets its three submenus from the same answer, without being opened again: {looks} asked; {string.Join(" / ", waiting)}; {string.Join(" / ", open.Select(o => Texts(o.Menu)))}");
            foreach (var (_, menu) in open) menu.Dispose();
        }

        ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);
        AmbientTray.ForgetForVerification();
        var wait = AmbientClient.ReplyTimeout;
        AmbientClient.ReplyTimeout = TimeSpan.FromMilliseconds(400);
        fake.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var silent = TrayForPictures())
        {
            bool said = await AmbientUntil(() => Texts(silent).Contains("Lights, " + AmbientClient.NotAnswering + " (gray)"));
            check(said, "AMB-54 without an answer the open menu says so: " + Texts(silent));
        }
        AmbientClient.ReplyTimeout = wait;
        var held = fake.Hold; fake.Hold = null; held.SetResult();

        // AMB-43: what is kept on and until when, or the error
        var until = DateTime.Today.AddDays(2).AddHours(18.5);
        async Task<string[]> Lines(Action<JsonObject> change)
        {
            fake.Change(s => change((JsonObject)s["status"]["awake"]));
            AmbientTray.ForgetForVerification(); await AmbientTray.LookAsync(null);
            return [.. Both().Select(o => { using (o.Menu) return Under(o.Menu, "Keep awake")[^1] is { Enabled: false } line ? line.Text : "none"; })];
        }
        string[] dated = await Lines(a => (a["mode"], a["until_ms"], a["system_required"]) = ("expiration", new DateTimeOffset(until).ToUnixTimeMilliseconds(), true));
        string[] wrong = await Lines(a => a["error"] = "Windows refused to keep the PC awake.");
        await Lines(a => a["error"] = "");
        check(dated.All(l => l == "Until " + AmbientState.When(until) + ": the PC stays on") && wrong.All(l => l == "Windows refused to keep the PC awake."), $"AMB-54 Keep awake in both menus ends with what is kept on and until when, or with its error: {string.Join(" / ", dated)}; {string.Join(" / ", wrong)}");
        foreach (var (host, menu) in Both())
            using (menu)
            {
                foreach (bool light in new[] { false, true })
                {
                    TrayLink.Dress(menu, light);
                    var (told, chosen, arrows, lines) = TrayPicture(menu, $"tray-awake-{host}-{(light ? "light" : "dark")}");
                    check(lines > 0 && told >= 4.5 && chosen > told + 1, $"AMB-54 the {lines} gray lines of the {host}'s menu can be read on the {(light ? "light" : "dark")} look, and differ from those that can be chosen: contrast {told:0.0} at least, against {chosen:0.0}");
                    check(arrows >= 4.5, $"AMB-54 the arrows beside the submenus of the {host}'s menu can be seen on the {(light ? "light" : "dark")} look: contrast {arrows:0.0} at least");
                }
                var next = until.AddDays(host == "window" ? 1 : 2);
                string retried = AmbientRefusedTime(fake, next, Under(menu, "Keep awake").First(i => i.Text.StartsWith("Until a time", StringComparison.Ordinal)).PerformClick);
                bool taken = fake.Read(s => s["status"]["awake"]).Whole("until_ms", 0) == new DateTimeOffset(next).ToUnixTimeMilliseconds();
                check(retried == AmbientRetried(next) && taken, $"AMB-55 from the menu of the {host}'s icon a refused time stays in its window with the reason, and can be tried again: {retried}");
            }
        AmbientClient.UseForVerification(() => null);
    });

    /// The menu with its Keep awake beside it. Told, Chosen: the least contrast of the text as it is drawn, of the lines that only tell something and of the others. Arrows: that of the arrows.
    static (double Told, double Chosen, double Arrows, int Lines) TrayPicture(Forms.ContextMenuStrip menu, string name)
    {
        var item = menu.Items.OfType<Forms.ToolStripMenuItem>().First(i => i.Text == "Keep awake");
        foreach (var part in new Forms.ToolStripDropDown[] { menu, item.DropDown }) { part.CreateControl(); part.Size = part.GetPreferredSize(System.Drawing.Size.Empty); part.PerformLayout(); }
        using var bitmap = new System.Drawing.Bitmap(menu.Width + item.DropDown.Width, Math.Max(menu.Height, item.Bounds.Top + item.DropDown.Height));
        menu.DrawToBitmap(bitmap, new(System.Drawing.Point.Empty, menu.Size));
        item.DropDown.DrawToBitmap(bitmap, new(new(menu.Width, item.Bounds.Top), item.DropDown.Size));
        if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 } folder) bitmap.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);

        static double Light(System.Drawing.Color c)
        {
            static double Part(byte v) => v / 255.0 is var p && p <= 0.04045 ? p / 12.92 : Math.Pow((p + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        // the pixel of a line that differs most from its background
        double Contrast(System.Drawing.Rectangle at)
        {
            double back = Light(bitmap.GetPixel(at.Right - 4, at.Top + 3)), most = 1;
            for (int y = at.Top + 2; y < at.Bottom - 2; y++)
                for (int x = at.Left + 2; x < at.Right - 2; x++)
                    if (Light(bitmap.GetPixel(x, y)) is var here) most = Math.Max(most, (Math.Max(here, back) + 0.05) / (Math.Min(here, back) + 0.05));
            return most;
        }
        var lines = menu.Items.OfType<Forms.ToolStripMenuItem>().Select(i => (i.Enabled, i.HasDropDownItems, At: i.Bounds))
            .Concat(item.DropDownItems.OfType<Forms.ToolStripMenuItem>().Select(i => (i.Enabled, i.HasDropDownItems, At: new System.Drawing.Rectangle(i.Bounds.X + menu.Width, i.Bounds.Y + item.Bounds.Top, i.Bounds.Width, i.Bounds.Height))))
            .Select(i => (i.Enabled, Contrast: Contrast(i.At), Arrow: i.HasDropDownItems ? Contrast(new(i.At.Right - 20, i.At.Top, 20, i.At.Height)) : double.MaxValue)).ToArray();
        return (lines.Where(l => !l.Enabled).Min(l => l.Contrast), lines.Where(l => l.Enabled).Min(l => l.Contrast), lines.Min(l => l.Arrow), lines.Count(l => !l.Enabled));
    }

    static async Task VerifyAmbientEndedTile(Action<bool, string> check)
    {
        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null), ProtectStatusAsync = _ => Task.FromResult<bool?>(null),
            ControlDHasTokenProvider = () => false, ReadingProvider = () => HardwareReading.Empty, BatteryProvider = () => (null, false),
        };
        var panel = new QuickControlsWindow(null, controller);
        HiddenTrialPresentation.Prepare(panel);
        var patience = QuickControlsController.AmbientPatience;
        try
        {
            QuickControlsController.AmbientPatience = TimeSpan.FromSeconds(5);
            await panel.RefreshAsync();
            var tiles = panel.VisibleTiles.Where(t => t.Id.StartsWith("ambient.", StringComparison.Ordinal)).ToArray();
            check(tiles is [{ Id: "ambient.lights", Subtitle: "Ended", Active: false }] && tiles[0].Choices.Select(c => c.Label).SequenceEqual([AmbientEnd.Start]), "AMB-53 quick controls keep one tile that starts them: " + string.Join(", ", tiles.Select(t => t.Id + " " + t.Subtitle)));
        }
        finally { QuickControlsController.AmbientPatience = patience; panel.Close(); }
    }

    /// Quick controls that open with the levels of the lights.
    static async Task VerifyAmbientLevels(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var before = ThermalsSettings.Read();
        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null), ProtectStatusAsync = _ => Task.FromResult<bool?>(null),
            ControlDHasTokenProvider = () => false, ReadingProvider = () => HardwareReading.Empty, BatteryProvider = () => (null, false),
        };
        var patience = QuickControlsController.AmbientPatience;
        ThermalsSettings.Set(ThermalsSettings.LightsLevelsKey, true); ThermalsSettings.Set(ThermalsSettings.LightsFoldedKey, false);
        var panel = new QuickControlsWindow(null, controller);
        HiddenTrialPresentation.Prepare(panel);
        try
        {
            QuickControlsController.AmbientPatience = TimeSpan.FromSeconds(5);
            panel.Chrome.WorkForVerification = new(0, 0, 1920, 1032);
            await panel.RefreshAsync();
            panel.Chrome.Show(new(1500, 1036, 220, 40));
            T[] All<T>() where T : DependencyObject => PreviewChildren<T>(panel.Content as DependencyObject).ToArray();
            Button Named(string name) => All<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == name);
            string[] Levels() => [.. All<Slider>().Select(AutomationProperties.GetName).Where(n => n.EndsWith(" level", StringComparison.Ordinal))];
            void Laid() => panel.UpdateLayout();
            panel.OpenWithLevelsForVerification(); Laid();
            check(panel.ActiveChevronTileId == "ambient.lights" && Levels().Length == 3 && Named(AmbientEnd.End) != null, "AMB-54 quick controls open with the levels when that was chosen: " + string.Join(", ", Levels()));
            AmbientClick(Named("Show only the level of all lights")); Laid();
            bool one = Levels().SequenceEqual(["All lights level"]) && ThermalsSettings.Read().LightsFolded;
            LaptopPicture((FrameworkElement)panel.Content, (int)panel.ActualWidth, (int)Math.Ceiling(panel.ActualHeight), "quick-ambient-folded", panel.Chrome.Skin.Tint);
            AmbientClick(Named("Show the level of each light")); Laid();
            check(one && Levels().Length == 3 && !ThermalsSettings.Read().LightsFolded, "AMB-54 the levels of the single lights fold away, and that is remembered");
            panel.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            check(!panel.IsVisible, "AMB-54 Esc closes what opened with the levels");
            ThermalsSettings.Set(ThermalsSettings.LightsLevelsKey, false);
            await panel.RefreshAsync();
            AmbientClient.UseForVerification(() => null);
        }
        finally
        {
            QuickControlsController.AmbientPatience = patience;
            ThermalsSettings.Set(ThermalsSettings.LightsLevelsKey, before.LightsLevels); ThermalsSettings.Set(ThermalsSettings.LightsFoldedKey, before.LightsFolded);
            panel.Close();
        }
    }

    /// Closing Pathweft with a draft.
    Task VerifyAmbientLeave(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var drafts = AmbientDrafts.Shared;
        await AmbientUntil(() => drafts.Map.Lights.Count > 0);
        void Move() { drafts.Map.Pick(0, 1); drafts.Map.Nudge(0.05, 0); }
        int asked = 0, closing = 0;
        bool last = false; // a window that fades out closes twice: the first time is put off by the fading itself
        string told = "";
        void Stay(object s, System.ComponentModel.CancelEventArgs e) { closing++; last |= !e.Cancel; told += $" asked {asked}, draft {drafts.LightsChanged}/{drafts.ScreenChanged}, canceled {e.Cancel};"; e.Cancel = true; }
        try
        {
            LeaveForVerification = () => { asked++; return 2; };
            check(LeaveLightsDraft() && asked == 0 && LightsBlocker == null, "AMB-52 without a draft nothing is asked");
            Move();
            check(!LeaveLightsDraft() && asked == 1 && drafts.Changed && LightsBlocker == "Save or discard the changes to the lights first.", "AMB-52 a draft is asked about, and Cancel keeps the window and the draft");
            LeaveForVerification = () => 1;
            check(LeaveLightsDraft(), "AMB-52 Discard lets the window go");
            fake.Take();
            LeaveForVerification = () => { asked++; return 0; };
            Closing += Stay; // the window of the checks has to stay
            bool held = !LeaveLightsDraft();
            await AmbientUntil(() => last, 20000); // else the second one would close it for good after this
            check(held && last && asked == 2 &&
                 !drafts.Changed && fake.Take().Count(r => r.Contains("\"command\":\"save\"")) == 1, $"AMB-52 Save saves first and closes the window afterwards: {closing}{told}");
        }
        finally { Closing -= Stay; LeaveForVerification = null; }
    });

    /// Help leads to the pages it speaks of, and what the light program tells of itself is judged.
    Task VerifyAmbientHelp(string root, Action<bool, string> check) => WithOwnLights(async (_, page) =>
    {
        check(HelpRowsLights.Pages.Keys.All(k => HelpWindow.TextForVerification(k) is { Length: > 0 }), "AMB-56 every topic with a way to a page is there: " + string.Join(", ", HelpRowsLights.Pages.Keys.Where(k => HelpWindow.TextForVerification(k) == null)));
        AmbientTab Open() => (AmbientTab)Array.FindIndex(page.CardsForVerification, c => Equals(c.Root.Tag, "on"));
        List<string> wrong = [];
        foreach (var (what, tab) in new[] { ("map", AmbientTab.Map), ("day", AmbientTab.Day), ("devices", AmbientTab.Devices) })
        {
            page.Select(AmbientTab.Lights);
            OpenPath(active, LightsRequestFor + what);
            if (!await AmbientUntil(() => Mode == SpecialMode.Lights && Open() == tab)) wrong.Add(what);
        }
        OpenPath(active, LightsRequestFor + "settings");
        if (!await AmbientUntil(() => settingsWindow?.LightsRows is { IsVisible: true })) wrong.Add("settings");
        check(wrong.Count == 0, "AMB-56 Help leads to the light map, the day, the devices and the settings: " + string.Join(", ", wrong));
        settingsWindow?.Close();

        string file = Path.Combine(root, "ambient", "told.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.Delete(file);
        string none = AmbientPlace.Trouble(file);
        string Told(string text) { File.WriteAllText(file, text); return AmbientPlace.Trouble(file); }
        const string Unread = "What the light program tells of itself cannot be read. Start it again.";
        check(none == null && Told("{\"endpoint\":") == Unread && Told("[]") == Unread && Told("""{"endpoint":"x","protocol":1}""") == Unread
            && Told("""{"endpoint":"x","pid":5,"protocol":2}""") == "The light program is of another version than this Pathweft expects." && Told("""{"endpoint":"x","pid":5,"protocol":1}""") == null, "AMB-56 the page tells apart why no light program answers");
    });
}
#endif
