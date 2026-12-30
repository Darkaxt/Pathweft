#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-01 to AMB-09 (docs/AMBIENT.md): part of the "lights" scenario, against FakeLightProgram only.
public partial class MainWindow
{
    async Task VerifyAmbientAsync(string root, Action<bool, string> check)
    {
        var (connect, reply) = (AmbientClient.ConnectTimeout, AmbientClient.ReplyTimeout);
        // every part runs, also after one that broke off
        async Task Part(Func<Task> run)
        {
            try { await run(); }
            catch (Exception error) { check(false, "a part of the light checks broke off: " + error); }
            (AmbientClient.ConnectTimeout, AmbientClient.ReplyTimeout) = (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));
        }
        try
        {
            await Part(() => VerifyAmbientFinding(root, check));
            await Part(() => VerifyAmbientBulb(check));
            await Part(() => VerifyAmbientPage(check));
            await Part(() => VerifyAmbientSettings(check));
            await Part(() => VerifyAmbientTiles(check));
            await Part(() => { VerifyAmbientMapModel(check); return Task.CompletedTask; });
            await Part(() => VerifyAmbientDraftModel(check));
            await Part(() => VerifyAmbientHardwareModel(check));
            await Part(() => { VerifyAmbientCanvas(check); return Task.CompletedTask; });
            await Part(() => VerifyAmbientMapTab(check));
            await Part(() => VerifyAmbientTabs(check));
            await Part(() => VerifyAmbientFront(check));
            await Part(() => VerifyAmbientShown(check));
            await Part(() => VerifyAmbientFrontSizes(check));
            await Part(() => VerifyAmbientDesk(check));
            await Part(() => VerifyAmbientOrdinaryDesk(check));
            await Part(() => VerifyAmbientTurns(check));
            await Part(() => VerifyAmbientDoing(check));
            await Part(() => VerifyAmbientDay(check));
            await Part(() => VerifyAmbientMapTools(check));
            await Part(() => { VerifyAmbientTimes(check); return Task.CompletedTask; });
            await Part(() => VerifyAmbientDevices(check));
            await Part(() => VerifyAmbientDeviceParity(check));
            await Part(() => VerifyAmbientDeviceDraft(check));
            await Part(() => VerifyAmbientHandOver(check));
            await Part(() => VerifyAmbientTests(check));
            await Part(() => VerifyAmbientOlderEngine(check));
            await Part(() => VerifyAmbientOwnDark(check));
            await Part(() => VerifyAmbientOldDraft(check));
            await Part(() => VerifyAmbientOldModes(check));
            await Part(() => VerifyAmbientOldDevices(check));
            await Part(() => VerifyAmbientSigns(check));
            await Part(() => { VerifyAmbientEffectDialog(check); return Task.CompletedTask; });
            await Part(() => VerifyAmbientLooks(check));
            await Part(() => VerifyAmbientLists(check));
            await Part(() => VerifyAmbientSwitch(check));
            await Part(() => VerifyAmbientMove(check));
            await Part(() => VerifyAmbientOwners(root, check));
            await Part(() => VerifyAmbientEngine(root, check));
            await Part(() => VerifyAmbientAuditMap(check));
            await Part(() => { VerifyAmbientCanvasMore(check); return Task.CompletedTask; });
            await Part(() => VerifyAmbientEndSteps(check));
            await Part(() => VerifyAmbientEndShown(check));
            await Part(() => VerifyAmbientTrayMenus(check));
            await Part(() => VerifyAmbientLevels(check));
            await Part(() => VerifyAmbientLeave(check));
            await Part(() => VerifyAmbientOutside(check));
            await Part(() => VerifyAmbientOwnWindow(check));
            await Part(() => VerifyAmbientOldWindow(check));
            await Part(() => VerifyAmbientHelp(root, check));
            await Part(() => VerifyAmbientExport(root, check));
            await Part(() => VerifyAmbientCommandLine(check));
            await Part(() => VerifyAmbientWaysOld(check));
            await Part(() => VerifyAmbientAutomations(check));
            await Part(() => VerifyAmbientNames(check));
            await Part(() => VerifyAmbientEffectNames(check));
            await Part(() => VerifyAmbientLateApply(check));
            await Part(() => VerifyAmbientLateOld(check));
            await Part(() => VerifyAmbientChanged(check));
            await Part(() => VerifyAmbientOptionNames(check));
            await Part(() => VerifyAmbientAfter(check));
            await Part(() => VerifyAmbientTold(check));
            await Part(() => VerifyAmbientAgents(check));
            await Part(() => { VerifyAmbientBackup(root, check); return Task.CompletedTask; });
        }
        finally
        {
            AmbientClient.UseForVerification(null);
            (AmbientClient.ConnectTimeout, AmbientClient.ReplyTimeout) = (connect, reply);
            SettingsWindow.ResetLightsCacheForVerification();
            await LookForLightsForVerification();
        }
    }

    /// Save, as with the mouse, for each draft of these rows that is there and can be saved. False: nothing could be pressed.
    static async Task<bool> AmbientSaved(AmbientSettings page)
    {
        bool pressed = false;
        foreach (var bar in new[] { page.LightsBarForVerification, page.ScreenBarForVerification })
            if (bar.Press()) { pressed = true; await AmbientUntil(() => !AmbientDrafts.Shared.Saving); }
        return pressed;
    }

    static Task<bool> AmbientUntil(Func<bool> done, int ms = 5000) => UntilTrue(() => Task.FromResult(done()), ms);

    static async Task<string> AmbientError(Func<Task> run)
    {
        try { await run(); return null; } catch (InvalidOperationException error) { return error.Message; }
    }

    static async Task VerifyAmbientFinding(string root, Action<bool, string> check)
    {
        string program = Path.Combine(root, "ambient", "app"), state = Path.Combine(root, "ambient", "state");
        Directory.CreateDirectory(program); Directory.CreateDirectory(state);
        AmbientEndpoint Find(string record)
        {
            File.WriteAllText(Path.Combine(state, "office-control.json"), record);
            return AmbientClient.FindRecord(program, 4242);
        }
        const string good = """{"endpoint":"OpenRGBOffice-4242-ab","token":"made-up-token","pid":4242,"protocol":1}""";
        var found = Find(good);
        check(found is { Pid: 4242, Pipe: "OpenRGBOffice-4242-ab", Token: "made-up-token" } && !found.ToString().Contains("made-up"), "AMB-01 the record beside the program is found, and its text form leaves the token out");
        string[] bad = [good.Replace("\"pid\":4242", "\"pid\":4243"), good.Replace("\"protocol\":1", "\"protocol\":2"), good.Replace("Office-4242", "Office-4243"), good.Replace("made-up-token", ""), "{\"endpoint\":", "[]", "null", ""];
        check(bad.All(b => Find(b) == null), "AMB-01 a crash's record, another protocol, another program's pipe, no token and a damaged record count as nothing found");
        check(await AmbientClient.Shared.StateAsync() == null && !AmbientClient.Shared.Running, "AMB-01 a test copy never finds the real light program");

        using var fake = new FakeLightProgram();
        var stranger = new AmbientClient(() => fake.Endpoint with { Pid = Environment.ProcessId + 1 });
        check(await stranger.StateAsync() == null && fake.Snapshots == 0 && fake.Strangers == 0, "AMB-01 a pipe of another process than the record's is told nothing, the token neither");
        AmbientClient.ConnectTimeout = TimeSpan.FromMilliseconds(300); AmbientClient.ReplyTimeout = TimeSpan.FromMilliseconds(600);
        var missing = new AmbientClient(() => new("OpenRGBOffice-none-" + Guid.NewGuid().ToString("N"), "t", Environment.ProcessId));
        check(await AmbientError(() => missing.StateAsync()) == AmbientClient.NotAnswering, "AMB-05 a pipe that is not there is said in words");
        var client = new AmbientClient(() => fake.Endpoint);
        fake.Silent = true;
        string lost = await AmbientError(() => client.ScreenAsync("offset_reset"));
        check(lost?.Contains("not known whether") == true && fake.Requests.Count == 1, "Ruling: a change whose answer is lost is reported and not sent again: " + lost);
        AmbientClient.ConnectTimeout = TimeSpan.FromSeconds(2); AmbientClient.ReplyTimeout = TimeSpan.FromSeconds(10);

        // AMB-07: one key only, also when another panel saved in between.
        fake.Take();
        var before = (JsonObject)fake.Read(s => s["settings"]);
        fake.Meanwhile = s => { s["settings"]["fps"] = 30; s["revision"] = 8; };
        await client.SaveOutputAsync("standby", "aurora");
        before["fps"] = 30; before["standby"] = "aurora";
        check(JsonNode.DeepEquals(before, fake.Read(s => s["settings"])) && JsonNode.DeepEquals(fake.Read(s => s["layout"]), JsonNode.Parse("""[{"id":"l1","x":0.125,"y":0.5}]""")) && fake.Requests.Count == 2,
            "AMB-07 one key changes; another panel's change of a moment before, the light map, the levels per program and unknown values stay");
        var screen = (JsonObject)fake.Read(s => s["screen"]["settings"]);
        await client.SaveScreenAsync(j => j["IsPauseWhenFullScreenEnabled"] = true);
        screen["IsPauseWhenFullScreenEnabled"] = true;
        check(JsonNode.DeepEquals(screen, fake.Read(s => s["screen"]["settings"])), "AMB-07 the screen's shortcuts and excluded programs stay when one of its values changes");
        fake.Refuse = "invalid screen option";
        check(await AmbientError(() => client.SaveScreenAsync(j => j["IsPauseWhenFullScreenEnabled"] = 3)) == "Invalid screen option.", "AMB-05 a refusal is shown as a sentence");
        var levels = await client.LevelAsync("l3", 33);
        check(levels.Lights.First(l => l.Id == "l3").Level == 33 && AmbientState.Parse(JsonNode.Parse("""{"intensity":{"devices":[{"id":5},{"id":"x"}]},"status":3}""")) is { Levels.Lights.Length: 1, Awake.Mode: "off" },
            "AMB-03 an answer with missing or odd values is still read");
    }

    async Task VerifyAmbientBulb(Action<bool, string> check)
    {
        await LookForLightsForVerification();
        check(LightsLitForVerification == null, "AMB-02 no light program, no light bulb");
        using var fake = new FakeLightProgram();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await LookForLightsForVerification();
        var lit = LightsImage.Source;
        check(LightsLitForVerification == true && (string)LightsCommand.ToolTip == "Lights: on" && AutomationProperties.GetName(LightsCommand) == "Lights: on", "AMB-02 the bulb appears lit without a restart");
        LightsCommand.UpdateLayout();
        AmbientBulbPicture("ambient-bulb-on");
        await AmbientClient.Shared.PauseAsync("lighting", "duration", 60);
        await LookForLightsForVerification();
        check(LightsLitForVerification == false && ((string)LightsCommand.ToolTip).StartsWith("Lights: off until ", StringComparison.Ordinal) && !ReferenceEquals(lit, LightsImage.Source), "AMB-02 the bulb is plain while the lights are off, and says until when: " + LightsCommand.ToolTip);
        AmbientBulbPicture("ambient-bulb-off");
        fake.Dispose();
        await LookForLightsForVerification();
        check(LightsLitForVerification == null, "AMB-02 the bulb goes when the light program has ended");
    }

    void AmbientBulbPicture(string name)
    {
        var view = new Image { Source = LightsImage.Source, Width = 128, Height = 128 };
        view.Measure(new(128, 128)); view.Arrange(new(0, 0, 128, 128));
        LaptopPicture(view, 128, 128, name);
    }

    static MenuItem AmbientItem(ItemsControl menu, string text) => menu.Items.OfType<MenuItem>().First(i => (string)i.Header == text);

    async Task VerifyAmbientPage(Action<bool, string> check)
    {
        var fake = new FakeLightProgram();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await LookForLightsForVerification();
        int windows = Application.Current.Windows.Count;
        if (Mode != SpecialMode.None) await ToggleMode(Mode);
        await ToggleMode(SpecialMode.Lights); await ToggleMode(SpecialMode.Lights); // made, then closed again
        var panel = LightsPageForVerification;
        void Picture(string name) => LaptopPicture(panel, (int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), name);
        async Task Settled() { await AmbientUntil(() => panel.QuietForVerification); await panel.RefreshAsync(); await Dispatcher.InvokeAsync(panel.UpdateLayout, DispatcherPriority.ApplicationIdle); }
        void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        async Task<string> Choose(ItemsControl menu, params string[] path)
        {
            foreach (string step in path[..^1]) menu = AmbientItem(menu, step);
            fake.Take();
            AmbientItem(menu, path[^1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settled();
            return string.Join(" ", fake.Take());
        }
        try
        {
            await Settled();
            int before = fake.Snapshots;
            await Task.Delay(1300);
            check(fake.Snapshots == before && !panel.IsVisible && PaneArea.IsVisible, "AMB-09 a closed page asks nothing");
            await ToggleMode(SpecialMode.Performance);
            Click(LightsCommand); await paneModeWork;
            check(panel.ControlsShownForVerification && panel.RowForVerification("l1") != null && panel.MessageForVerification == null, "AMB-02 the page opens with the state the bulb knows");
            check(panel.IsVisible && !PaneArea.IsVisible && !PerformanceMode && Equals(LightsCommand.Tag, "on") && LightsCommand.IsEnabled && (string)LightsCommand.ToolTip == "Back to files" && !TerminalCommand.IsEnabled && !NetworkCommand.IsEnabled
                && AutomationProperties.GetName(HistoryButton) == "Back to files" && Application.Current.Windows.Count == windows && Window.GetWindow(panel) == this, "AMB-02 the bulb opens a page of the main window in place of the files, as the buttons beside it do, and no window of its own");
            check(await AmbientUntil(() => fake.Snapshots >= before + 3), "AMB-09 an open page asks about once a second");
            await Settled();
            var (all, desk, keys) = (panel.RowForVerification(null), panel.RowForVerification("l1"), panel.RowForVerification("l3"));
            check(all.Slider.Value == 80 && desk.Value.Text == "90%" && keys.Name.Text == "Keyboard" && panel.RowForVerification("l2") is { Slider.Visibility: Visibility.Collapsed, Root.IsVisible: true } && panel.GoneForVerification.IsVisible, "AMB-03 AMB-65 one slider for all lights and one for each connected light, with its level; the others are listed without one");
            check(panel.SwitchesForVerification.All(s => s.State.Foreground is System.Windows.Media.SolidColorBrush { Color: { R: > 120, G: > 120, B: > 120 } }), "AMB-04 the states are readable on the dark page");
            Picture("ambient-page");

            fake.Take(); fake.AnswerDelay = 120;
            for (int v = 90; v >= 10; v -= 2) { desk.Slider.Value = v; if (v % 20 == 0) { _ = panel.RefreshAsync(); await Task.Delay(30); } }
            double lowest = desk.Slider.Value, back = 0;
            desk.Slider.ValueChanged += (_, e) => back = Math.Max(back, e.NewValue);
            await Settled(); fake.AnswerDelay = 0;
            var sent = fake.Take();
            check(lowest == 10 && back == 0 && sent.Length is > 0 and < 12 && sent[^1].Contains("\"value\":10") && sent.All(s => s.Contains("\"l1\"")) && desk.Value.Text == "10%",
                $"AMB-03 a fast drag sends only the newest values, ends on the last and is never moved back: {sent.Length} requests, highest afterwards {back}");
            Click(desk.Mute); await Settled();
            bool dark = desk.Slider.Value == 0 && fake.Take().Single().Contains("\"value\":0");
            Click(desk.Mute); await Settled();
            check(dark && desk.Slider.Value == 10 && fake.Take().Single().Contains("\"value\":10"), "AMB-03 the icon turns a light to 0 and back to its level");
            all.Slider.Value = 64; await Settled();
            check(fake.Take().Single() == """{"command":"intensity","target":"master","value":64}""", "AMB-03 the first slider sets all lights");
            fake.Refuse = "device is busy"; keys.Slider.Value = 5; await Settled();
            check(keys.Slider.Value == 70 && panel.MessageForVerification == "Device is busy.", $"AMB-05 after a refusal the page says why and shows the true level: {keys.Slider.Value}, {panel.MessageForVerification}");

            string pause = await Choose(panel.LightsMenu(), "Turn off for a time", "For 30 minutes");
            check(pause == """{"command":"screen","action":"pause","target":"lighting","mode":"duration","minutes":30}""" && panel.SwitchesForVerification[0].State.Text.StartsWith("Off until ", StringComparison.Ordinal) && panel.MessageForVerification == null,
                "AMB-04 lights off for a time, with the end shown: " + pause);
            check(((ItemsControl)AmbientItem(panel.ScreenMenu(), "Turn off for a time")).Items.Count == 9 && AmbientEntry(panel.LightsMenu(), "Turn on") != null && AmbientEntry(panel.LightsMenu(), "Turn off until sunrise") is { IsChecked: false }, "AMB-04 AMB-48 nine spans; while off another pause can be chosen, and Turn on");
            string changed = await Choose(panel.LightsMenu(), "Turn off until sunrise");
            check(changed.Contains("\"sunrise\"") && AmbientEntry(panel.LightsMenu(), "Turn off until sunrise").IsChecked, "AMB-48 a pause is changed into another without turning on in between: " + changed);
            string on = await Choose(panel.LightsMenu(), "Turn on");
            string sunrise = await Choose(panel.LightsMenu(), "Turn off until sunrise"), on2 = await Choose(panel.LightsMenu(), "Turn on"), forever = await Choose(panel.ScreenMenu(), "Turn off until turned on again");
            check(on.Contains("\"enable\"") && sunrise.Contains("\"sunrise\"") && on2.Contains("\"enable\"") && forever == """{"command":"screen","action":"pause","target":"screen","mode":"forever"}""" && panel.SwitchesForVerification[1].State.Text == "Off", "AMB-04 on again, until sunrise, and the warm screen by itself");
            await Choose(panel.ScreenMenu(), "Turn on");
            bool still = !AmbientItem(panel.ScreenMenu(), "Back to the schedule").IsEnabled;
            string warmer = await Choose(panel.ScreenMenu(), "Warmer"), brighter = await Choose(panel.ScreenMenu(), "Brighter");
            string reset = await Choose(panel.ScreenMenu(), "Back to the schedule");
            check(still && warmer.Contains("temperature_offset") && warmer.Contains("-100") && brighter.Contains("0.05") && reset.Contains("offset_reset") && !panel.State.Screen.Adjusted, $"AMB-04 warmer, brighter and back to the schedule: {warmer} {brighter} {reset}");
            string span = await Choose(panel.AwakeMenu(), "For a time", "2 hours");
            string kept = await Choose(panel.AwakeMenu(), "Keep the screen on too");
            check(span.Contains("\"seconds\":7200") && panel.SwitchesForVerification[2].State.Text.StartsWith("Until ", StringComparison.Ordinal) && kept.Contains("\"display\"") && panel.State.Awake.KeepDisplay, $"AMB-04 keep awake for one of its intervals, and the screen too: {span} {kept}");
            string off = await Choose(panel.AwakeMenu(), "Off (Windows' power plan decides)");
            check(off.Contains("\"off\"") && !AmbientItem(panel.AwakeMenu(), "Keep the screen on too").IsEnabled && AmbientItem(panel.AwakeMenu(), "Off (Windows' power plan decides)").IsChecked, "AMB-04 keep awake off; its mode is marked in the menu");

            // Review focus: twenty lights, then none.
            fake.SetLights(20); await Settled();
            var last = panel.RowForVerification("l20");
            last?.Slider.BringIntoView(); await Settled();
            double edge = last == null ? double.MaxValue : last.Slider.TransformToAncestor(panel).Transform(new Point(last.Slider.ActualWidth, last.Slider.ActualHeight)) is var p && p.X <= panel.ActualWidth ? p.Y : double.MaxValue;
            check(edge <= panel.ActualHeight, $"AMB-03 with twenty lights the page scrolls to the last one: {edge:0} of {panel.ActualHeight:0}");
            Picture("ambient-page-20");
            fake.SetLights(0); await Settled();
            check(panel.RowForVerification("l1") == null && panel.RowForVerification(null) != null && panel.ControlsShownForVerification, "AMB-03 no light connected leaves the slider for all and the switches");

            // Review focus: the light program restarts while the page is open.
            fake.Dispose(); fake = new FakeLightProgram();
            check(await UntilTrue(async () => { await Settled(); return panel.RowForVerification("l3") is { } again && again.Slider.Value == 70 && panel.MessageForVerification == null; }, 5000), "AMB-05 after a restart of the light program the page goes on with its new pipe");
            fake.Dispose(); await Settled();
            check(!panel.ControlsShownForVerification && panel.MessageForVerification == "The light program is not running.", "AMB-05 when the light program ends the page says so and offers nothing to change");
            Picture("ambient-page-gone");
            bool waits = LightsCommand.IsVisible;
            Click(HistoryButton); await paneModeWork;
            check(waits && !panel.IsVisible && PaneArea.IsVisible && Mode == SpecialMode.None && TerminalCommand.IsEnabled && LightsLitForVerification == null && AutomationProperties.GetName(HistoryButton) == "History",
                "AMB-05 Back to files leads back, and the bulb goes with the light program only then");
            int asked = fake.Snapshots; await Task.Delay(1300);
            check(fake.Snapshots == asked, "AMB-09 a page left again asks nothing");
        }
        finally { if (Mode == SpecialMode.Lights) await ToggleMode(SpecialMode.Lights); fake.Dispose(); }
    }

    async Task VerifyAmbientSettings(Action<bool, string> check)
    {
        SettingsWindow.ResetLightsCacheForVerification();
        AmbientDrafts.RenewForVerification();
        using var fake = new FakeLightProgram();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var settings = new SettingsWindow(this);
        HiddenTrialPresentation.Prepare(settings);
        try
        {
            settings.Show(); await settings.LightsOfferForVerification; settings.Body.Visibility = Visibility.Visible;
            bool listed = settings.LightsListedForVerification;
            settings.SelectLights();
            var page = settings.AmbientForVerification;
            AmbientOwner.LampsForVerification = () => [new("d1", "Desk mouse", "mouse", 8, true, true, null, 0x1234)];
            settings.ShowPage(SettingsWindow.SettingsPage.Appearance); settings.SelectLights(); // looked at once each time the page opens
            async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle); }
            bool filled = await AmbientUntil(() => page is { IsVisible: true, State: not null });
            await Settled();
            check(listed && filled && settings.LightsHost.Visibility == Visibility.Collapsed, $"AMB-06 Lights is listed for the light program alone, without a Dynamic Lighting device: listed {listed}, filled {filled}");
            T Get<T>(string key) where T : FrameworkElement => page.ControlForVerification<T>(key);
            string[] keys = ["enabled", "fullscreen", "saturation", "brightness", "smoothing", "fps", "strategy", "standby", "black_bar_detect", "follow_display_brightness", "follow:l1", "night:l1", "managed",
                "DayT", "DayB", "NightT", "NightB", "IsManualSunriseSunsetEnabled", "ManualSunriseTime", "ManualSunsetTime", "Latitude", "Longitude", "transition", "IsConfigurationSmoothingEnabled", "IsPauseWhenFullScreenEnabled", "preview", "awake", "display"];
            var hidden = keys.Where(k => Get<FrameworkElement>(k) is not { IsVisible: true, ActualWidth: > 0 }).ToArray();
            check(hidden.Length == 0, "AMB-06 every setting is on the page: missing " + string.Join(", ", hidden));
            check(Get<Slider>("NightT").Value == 3900 && Get<Slider>("saturation").Value == 120 && Get<Slider>("fullscreen").Value == 60 && Get<TextBox>("ManualSunsetTime").Text == "16:30" && Get<Slider>("transition").Value == 40
                && ((AmbientSettings.Choice)Get<ComboBox>("standby").SelectedItem).Id == "hold" && Get<Slider>("night:l3") is { IsVisible: true, IsEnabled: false } && Get<Slider>("night:l1").Value == 25, "AMB-06 the page shows the stored values");
            double edge = keys.Max(k => { var c = Get<FrameworkElement>(k); return c.TransformToAncestor(page).Transform(new Point(c.ActualWidth, 0)).X; });
            check(edge <= page.ActualWidth + 0.5, $"AMB-06 nothing runs past the edge of the page: {edge:0} of {page.ActualWidth:0}");
            WholePagePicture(settings, "settings-ambient");
            string usual = AmbientNightRows(page, page.State.Levels.Lights, oneRow: true);
            double before = settings.Width;
            settings.Width = settings.MinWidth;
            await AmbientDrawn(); settings.UpdateLayout();
            string small = AmbientNightRows(page, page.State.Levels.Lights, oneRow: false);
            WholePagePicture(settings, "settings-ambient-narrow");
            settings.Width = before;
            await AmbientDrawn(); settings.UpdateLayout();
            string away = AmbientAwayRows(page, "l2"), here = AmbientAwayRows(page, "l1");
            AmbientConnect(fake, 1, true); await Settled();
            string back = AmbientAwayRows(page, "l2");
            AmbientConnect(fake, 1, false); await Settled();
            check(away.StartsWith("night Not connected gray", StringComparison.Ordinal) && here.StartsWith("night there white", StringComparison.Ordinal) && back.StartsWith("night there white", StringComparison.Ordinal) && AmbientAwayRows(page, "l2") == away, $"AMB-42 Settings says which lights are not connected, also when that changes: {away} / {here} / {back}");
            check(usual == "" && small == "", $"AMB-42 the levels at night can be read and set in Settings at its usual and its smallest width: {usual} / {small}");

            void Tick(string key) { var box = Get<CheckBox>(key); box.IsChecked = box.IsChecked != true; box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
            void Type(string key, string text) { var box = Get<TextBox>(key); box.Text = text; box.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = UIElement.LostKeyboardFocusEvent }); }
            fake.Take();
            foreach (int k in new[] { 3800, 3600, 3300 }) Get<Slider>("NightT").Value = k;
            await Settled();
            bool waits = fake.Take().Length == 0 && page.ScreenBarForVerification.IsVisible && !page.LightsBarForVerification.IsVisible;
            await AmbientSaved(page); await Settled();
            var saves = fake.Take();
            check(waits && saves.Length == 1 && !page.ScreenBarForVerification.IsVisible && fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature") == 3300 && fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Brightness") == 0.85, $"AMB-52 a slider's value waits for Save, and is written once: {waits}, {saves.Length}");
            Get<Slider>("saturation").Value = 150; Tick("enabled"); Get<ComboBox>("strategy").SelectedIndex = 4;
            await Settled();
            check(!fake.Read(s => s["settings"]).Yes("enabled", true) && fake.Read(s => s["settings"]).Number("saturation") == 1.2 && Get<Slider>("saturation").Value == 150, "AMB-52 the switch counts at once, and the values beside it wait for Save");
            await AmbientSaved(page); await Settled();
            check(fake.Read(s => s["settings"]) is { } o && o.Number("saturation") == 1.5 && !o.Yes("enabled", true) && o.Text("strategy") == "dominant" && o.At("a_later_setting") != null, "AMB-07 three settings changed at once all arrive");
            await VerifyAmbientSuccessor(page, fake, check);
            Tick("enabled"); Tick("follow:l3"); await Settled();
            bool own = Get<Slider>("night:l3").IsVisible && Get<Slider>("night:l3").Value == 85;
            Get<Slider>("night:l3").Value = 15; await Settled();
            bool fifteen = fake.Read(s => s["intensity"]["devices"][2]).Number("night") == 15;
            Tick("follow:l3"); await Settled();
            check(own && fifteen && fake.Read(s => s["intensity"]["devices"][2]).At("night") == null, $"AMB-06 a light's own night level starts where the screen is and can follow it again: {own}, {fifteen}");
            Type("ManualSunriseTime", "6:05"); await Settled();
            Type("ManualSunsetTime", "late"); await Settled();
            await AmbientSaved(page); await Settled();
            check(fake.Read(s => s["screen"]["settings"]).Text("ManualSunriseTime") == "06:05:00" && fake.Read(s => s["screen"]["settings"]).Text("ManualSunsetTime") == "16:30:00" && Get<TextBox>("ManualSunsetTime").Text == "16:30", "AMB-06 a time is taken when the field is left; a text that is no time is put back");
            Tick("IsManualSunriseSunsetEnabled"); await Settled();
            bool asks = page.ScreenBarForVerification.ReasonForVerification?.Contains("latitude") == true && !await AmbientSaved(page) && fake.Read(s => s["screen"]["settings"]).Yes("IsManualSunriseSunsetEnabled");
            Type("Latitude", 12.5.ToString()); await Settled(); Type("Longitude", (-7).ToString()); await Settled();
            await AmbientSaved(page); await Settled();
            check(asks && fake.Read(s => s["screen"]["settings"]) is { } place && !place.Yes("IsManualSunriseSunsetEnabled", true) && place.At("Location").Number("Latitude") == 12.5 && place.At("Location").Number("Longitude") == -7 && Get<TextBox>("ManualSunriseTime").IsVisible,
                $"AMB-57 sunrise by the place is not saved without the place, and both ways stay in sight: asks {asks}");

            var wanted = DateTime.Today.AddDays(1).AddHours(23).AddMinutes(59);
            AmbientWhen.AskForVerification = _ => wanted; Get<ComboBox>("awake").SelectedIndex = 2; await Settled();
            var until = DateTimeOffset.FromUnixTimeMilliseconds(fake.Read(s => s["status"]["awake"]).Whole("until_ms", 0)).LocalDateTime;
            check(until == wanted, "AMB-06 keep awake until a day and a time: " + until);
            AmbientWhen.AskForVerification = _ => null; Get<ComboBox>("awake").SelectedIndex = 1; await Settled(); fake.Take();
            Get<ComboBox>("awake").SelectedIndex = 2; await Settled();
            check(fake.Take().Length == 0 && Get<ComboBox>("awake").SelectedIndex == 1, "AMB-06 a cancelled question leaves the mode as it was");
            AmbientWhen.AskForVerification = null;
            string retried = AmbientRefusedTime(fake, wanted, () => Get<ComboBox>("awake").SelectedIndex = 2); await Settled();
            check(retried == AmbientRetried(wanted) && Get<ComboBox>("awake").SelectedIndex == 2 && page.State.Awake.Until == wanted, "AMB-55 in Settings a refused time stays in its window with the reason, and can be tried again: " + retried);
            check(page.NotesForVerification.Any(n => n.Contains("flickers")), "AMB-08 the page warns while Pathweft's own effects are on too");
            Tick("managed"); await Settled();
            check(Get<Slider>("NightT").IsVisible && !Get<Button>("preview").IsVisible && Get<TextBlock>("night_needs").IsVisible && !fake.Read(s => s["screen"]).Yes("managed"), "AMB-57 while the warm screen is off its settings can be seen and set, the preview goes, and the night levels say that they need it");
            WholePagePicture(settings, "settings-ambient-warm-off");

            settings.SettingsSearchBox.Text = "standby effect";
            await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle); await Task.Delay(300);
            check(settings.SearchResultsForVerification.Any(h => h.Page == SettingsWindow.SettingsPage.Lights), "AMB-06 Settings search finds the light program's settings");
            settings.SettingsSearchBox.Text = "";
            settings.ShowPage(SettingsWindow.SettingsPage.Appearance); await Settled();
            int asked = fake.Snapshots; await Task.Delay(1500);
            check(fake.Snapshots == asked, "AMB-09 the page asks nothing while another page is shown");
            settings.SelectLights(); fake.Dispose(); await Settled();
            check(await AmbientUntil(() => !page.IsVisible), "AMB-06 the part goes when the light program has ended");
        }
        finally { AmbientWhen.AskForVerification = null; AmbientOwner.LampsForVerification = null; settings.Close(); AmbientDrafts.RenewForVerification(); }
    }

    /// Another light program takes the place of the one that is shown: a level that is on its way, and a draft that waits.
    async Task VerifyAmbientSuccessor(AmbientSettings page, FakeLightProgram fake, Action<bool, string> check)
    {
        async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await AmbientDrawn(); }
        T Get<T>(string key) where T : FrameworkElement => page.ControlForVerification<T>(key);
        static double? Night(FakeLightProgram of) => of.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature");
        static double? Level(FakeLightProgram of) => of.Read(s => s["intensity"]["devices"][0]).Number("night");
        using var other = new FakeLightProgram();
        var bar = page.ScreenBarForVerification;
        fake.Take();
        Get<Slider>("night:l1").Value = 40; Get<Slider>("NightT").Value = 3450;
        AmbientClient.UseForVerification(() => other.Endpoint);
        await page.RefreshAsync(); await Settled();
        check(Level(fake) == 40 && Level(other) == 25 && other.Take().Length == 0, "AMB-07 a level that was on its way goes to the light program it was made for, not to its successor");
        check(bar.ReasonForVerification?.StartsWith("Another light program", StringComparison.Ordinal) == true && !await AmbientSaved(page) && Get<Slider>("NightT").Value == 3450 && Night(fake) == 3300 && Night(other) == 3900,
            "AMB-52 a draft is not saved to the successor, and says so: " + bar.ReasonForVerification);
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await Settled();
        await AmbientSaved(page); await Settled();
        check(Night(fake) == 3450 && Night(other) == 3900, "AMB-52 when its own light program is back, the draft can be saved");

        AmbientClient.UseForVerification(() => other.Endpoint);
        Get<Slider>("NightT").Value = 3700; await Settled();
        string asked = null;
        AmbientDraftBar.AskForVerification = question => { asked = question; return true; };
        AmbientClick(bar.DiscardForVerification); await Settled();
        AmbientDraftBar.AskForVerification = null;
        check(asked != null && Get<Slider>("NightT").Value == 3900 && !bar.IsVisible, "AMB-52 Discard asks first, and then shows what the program has that runs now: " + asked);
        fake.Take();
        Get<Slider>("night:l1").Value = 60;
        other.Dispose();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await Settled();
        check(Level(fake) == 40 && fake.Take().Length == 0 && page.NotesForVerification.Contains(AmbientClient.NotAnswering), "AMB-07 when that program is gone, the change is refused in words and nobody else gets it: " + string.Join(" | ", page.NotesForVerification));
        await AmbientUntil(() => Get<Slider>("night:l1").Value == 40);
    }
}
#endif
