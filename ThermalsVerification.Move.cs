#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileExplorer.Automations;
using FileExplorer.Macros;
using FileExplorer.Notices;
using FileExplorer.Overlay;
using FileExplorer.Thermals;

namespace FileExplorer;

// docs/TOOLKIT.md, MOVE-01 to MOVE-04. An invented PC, invented toolkit files and the fake hardware service of the Laptop checks; the real
// programs, services, tasks, start entries and the toolkit's own folder are never read or changed.
public partial class MainWindow
{
    /// A PC with Lenovo's programs as plain values. RefuseTask: Windows does not change that task. StopAfter: the session ends after so many changes.
    sealed class InventedLenovoPc : ILenovoPc
    {
        internal readonly Dictionary<string, string> Services = [], Start = [];
        internal readonly Dictionary<string, bool> TaskList = [];
        internal (string Key, int State)? App;
        internal string RefuseTask;
        internal int StopAfter = int.MaxValue, Open = 2, Changes;

        void Change() { if (++Changes > StopAfter) throw new OperationCanceledException("The session ended."); }
        public string Service(string name) => Services.GetValueOrDefault(name);
        public IEnumerable<string> Drivers(string prefix, string folder) => Services.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        public IEnumerable<(string Path, bool On)> Tasks(string folder) => TaskList.Where(t => Path.GetDirectoryName(t.Key) == folder).Select(t => (t.Key, t.Value)).ToArray();
        public IEnumerable<(string Entry, string Switch)> StartEntries(string[] names, string[] folders) => Start.Where(s => names.Contains(s.Key.Split('|')[^1])).Select(s => (s.Key, s.Value)).ToArray();
        public (string Key, int State)? AppStart(string package, string task) => package == "LenovoUtility" ? App : null;
        public int Running(LenovoProgram program) => program.Id == "vantage" ? Open : 0;
        public void SetService(string name, string state) { Change(); Services[name] = state; }
        public void StopService(string name) => Services[name] = "4/0/stopped";
        public void SetTask(string path, bool on) { if (path == RefuseTask) throw new IOException("Windows kept its state"); Change(); TaskList[path] = on; }
        public void SetStartEntry(string entry, string value) { Change(); Start[entry] = value; }
        public void SetAppStart(string key, int state) { Change(); App = (key, state); }
        public void Close(LenovoProgram program) => Open = 0;
        internal string All() => JsonSerializer.Serialize(new { Services, TaskList, Start, App = App?.State });
    }

    async Task VerifyMove238Async(string root, Action<bool, string> check)
    {
        await VerifyLenovoPrograms238(check);
        await VerifyCommandLine238(check);
        VerifySettingsBackup238(root, check);
        await VerifyToolkitImport238(root, check);
    }

    static async Task VerifyLenovoPrograms238(Action<bool, string> check)
    {
        var pc = new InventedLenovoPc { App = (@"LenovoUtility\LenovoUtilityID", 2) };
        pc.Services["ImControllerService"] = "2/1/running";
        pc.Services["LenovoVantageService"] = "3/0/stopped";
        pc.TaskList[@"\Lenovo\ImController\Update"] = true;
        pc.TaskList[@"\Lenovo\Vantage\Off before"] = false;
        pc.Start["HKLM|Run|LenovoVantage"] = "";
        pc.Start["HKCU|Run|LenovoVantageToolbar"] = "020000000000000000000000";
        LenovoPrograms.PcForVerification = pc;
        try
        {
            string before = pc.All();
            var vantage = LenovoPrograms.Of("vantage");
            var installed = LenovoPrograms.Installed();
            check(installed.Select(s => s.Program.Id).SequenceEqual(["vantage", "hotkeys"]) && installed.All(s => s.On && !s.Noted), "MOVE-01 only the installed programs are listed, each with its state: " + string.Join(",", installed.Select(s => s.Program.Id)));
            var off = await LenovoPrograms.TurnOffAsync(vantage);
            var now = LenovoPrograms.Installed().First(s => s.Program.Id == "vantage");
            bool all = off.Failed.Length == 0 && !now.On && now.Noted && now.Parts.All(LenovoPrograms.IsOff) && pc.App?.State == 2;
            var on = await LenovoPrograms.TurnOnAsync(vantage);
            check(all && on.Failed.Length == 0 && pc.All() == before && !LenovoPrograms.Notes().ContainsKey("vantage"), $"MOVE-01 Turn off stops every part of one program, and Turn on puts back exactly the earlier state: {string.Join("; ", off.Failed)} {pc.All()}");

            // Review Focus: the session ends half way, and Lenovo removes one part before Turn off is pressed again.
            pc.Changes = 0; pc.StopAfter = 2;
            try { await LenovoPrograms.TurnOffAsync(vantage); check(false, "MOVE-01 the interruption did not happen"); } catch (OperationCanceledException) { }
            pc.StopAfter = int.MaxValue;
            bool half = pc.All() != before && LenovoPrograms.Notes()["vantage"].Length == 6;
            await LenovoPrograms.TurnOffAsync(vantage);
            pc.Services.Remove("LenovoVantageService");
            var back = await LenovoPrograms.TurnOnAsync(vantage);
            pc.Services["LenovoVantageService"] = "3/0/stopped";
            check(half && back.Failed is [var gone] && gone.Contains("LenovoVantageService") && gone.Contains("no longer there") && JsonNode.DeepEquals(JsonNode.Parse(pc.All())["TaskList"], JsonNode.Parse(before)["TaskList"]) && pc.Services["ImControllerService"] == "2/1/running" && pc.Start["HKLM|Run|LenovoVantage"] == "" && LenovoPrograms.Notes().Count == 0,
                "MOVE-01 after an interrupted Turn off the first noted state is the one that comes back, and a part Lenovo removed is named: " + string.Join("; ", back.Failed));

            // One part refuses: named, the rest changes, and the note stays until it could be put back.
            pc.RefuseTask = @"\Lenovo\ImController\Update";
            var some = await LenovoPrograms.TurnOffAsync(vantage);
            pc.RefuseTask = null; pc.TaskList[@"\Lenovo\ImController\Update"] = false; pc.RefuseTask = @"\Lenovo\ImController\Update";
            var kept = await LenovoPrograms.TurnOnAsync(vantage);
            bool noted = LenovoPrograms.Notes().ContainsKey("vantage");
            pc.RefuseTask = null;
            var last = await LenovoPrograms.TurnOnAsync(vantage);
            check(some.Failed is [var why] && why.StartsWith("Task Lenovo", StringComparison.Ordinal) && kept.Failed.Length == 1 && noted && last.Failed.Length == 0 && pc.TaskList[@"\Lenovo\ImController\Update"] && LenovoPrograms.Notes().Count == 0,
                "MOVE-01 a part that does not change is named, and Turn on can be pressed again: " + string.Join("; ", some.Failed));
            bool refused = false;
            try { LenovoPrograms.Elevated("off:notepad", null, pc); } catch (ArgumentException) { refused = true; }
            string invented = LenovoPrograms.Elevated("on:vantage", JsonSerializer.Serialize(new[] { new LenovoPart("service", "Spooler", "4/0/stopped") }), pc);
            check(refused && invented.Contains("no longer there") && !pc.Services.ContainsKey("Spooler"), "MOVE-01 the administrator's side takes only the four programs and the parts it finds itself");

            // The page: one row for each, the parts named before anything stops, Cancel changes nothing.
            string asked = null; int answer = 1;
            var view = new LaptopView { ChooseForVerification = (text, _) => { asked = text; return answer; } };
            await view.ShowProgramsForVerification();
            void Press(string id) => view.ProgramForVerification(id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            string was = pc.All();
            Press("vantage"); await view.LastProgramForVerification;
            bool cancelled = pc.All() == was && asked?.Contains("Vantage") == true;
            answer = 0;
            Press("hotkeys"); await view.LastProgramForVerification;
            bool stopped = pc.App?.State == 1 && (string)view.ProgramForVerification("hotkeys").Content == "Turn on" && view.ProgramResultForVerification == "Lenovo Hotkeys is off";
            Press("hotkeys"); await view.LastProgramForVerification;
            check(view.ProgramsShownForVerification && cancelled && stopped && pc.App?.State == 2 && pc.All() == was, "MOVE-01 the page asks first, shows each state and puts it back: " + view.ProgramResultForVerification);
        }
        finally { LenovoPrograms.PcForVerification = null; }
    }

    static async Task VerifyCommandLine238(Action<bool, string> check)
    {
        static async Task<(int Code, string Out, string Err)> Say(params string[] args)
        {
            var output = new StringWriter(); var error = new StringWriter();
            int code = await CommandLine.RunAsync(args, output, error, CancellationToken.None);
            return (code, output.ToString().Trim(), error.ToString().Trim());
        }
        bool before = Settings.CommandLine;
        var calls = AutomationSteps.CallsForVerification;
        var kept = AutomationStore.Read();
        try
        {
            Settings.CommandLine = false;
            var off = await Say("--laptop", "list");
            Settings.CommandLine = true;
            check(off.Code == 3 && off.Out == "" && off.Err.Contains("Settings"), "MOVE-04 nothing answers while the switch is off: " + off.Err);

            var list = await Say("--laptop", "list");
            var names = list.Out.Split('\n').Select(l => l.Split('\t')[0]).ToArray();
            check(list.Code == 0 && new[] { "mode", "preset", "charging", "overdrive", "refresh_rate" }.All(names.Contains) && names.Distinct().Count() == names.Length, "MOVE-04 the list names what this laptop has: " + string.Join(",", names));
            var set = await Say("--laptop", "set", "mode", "Quiet");
            var got = await Say("--laptop", "get", "mode");
            var sw = await Say("--laptop", "set", "win_key_lock", "on");
            var swOn = await Say("--laptop", "get", "win_key_lock");
            await Say("--laptop", "set", "win_key_lock", "off");
            check(set.Code == 0 && got is { Code: 0, Out: "quiet" } && sw.Code == 0 && swOn.Out == "on", $"MOVE-04 set and get go through the hardware service: {set.Err} {got.Out} {sw.Err} {swOn.Out}");
            var preset = await Say("--laptop", "set", "preset", "Evening");
            check(preset.Code == 0 && preset.Err.Contains("Custom mode") && (await Say("--laptop", "get", "preset")).Out == "Evening", "MOVE-04 a preset is chosen outside Custom mode and the answer says so: " + preset.Err);
            await Say("--laptop", "set", "refresh_rate", "120");
            check(DisplayActions.CallsForVerification.Contains("rate 120") && (await Say("--laptop", "get", "refresh_rate")).Out == "120", "MOVE-04 the refresh rate is set");
            var name = await Say("--laptop", "get", "no_such_name"); var value = await Say("--laptop", "set", "mode", "turbo"); var command = await Say("--laptop", "jump");
            check(name.Code == 2 && value.Code == 2 && command.Code == 2 && name.Err.Contains("mode") && value.Err.Contains("quiet") && command.Err.Contains("--automation"), "MOVE-04 an unknown name, value or command answers 2 and what there is");

            AutomationSteps.CallsForVerification = [];
            var wait = AutomationItem.New("Backup") with { Steps = [new("wait", new() { ["seconds"] = "1" })] };
            var twinA = AutomationItem.New("Twin") with { Steps = wait.Steps }; var twinB = AutomationItem.New("Twin") with { Steps = wait.Steps };
            var fails = AutomationItem.New("Fails") with { Steps = [new("program.run", new() { ["file"] = Path.Combine(Settings.Dir, "none.exe") })] };
            AutomationStore.Write(new(false, [wait, twinA, twinB, fails]));
            var items = await Say("--automation", "list"); var ran = await Say("--automation", "run", "backup"); var twice = await Say("--automation", "run", "Twin");
            var byId = await Say("--automation", "run", twinB.Id); var failed = await Say("--automation", "run", "Fails"); var none = await Say("--automation", "run", "Nothing");
            check(items.Code == 0 && items.Out.Split('\n').Length == 4 && ran is { Code: 0, Out: "Done" } && twice.Code == 2 && twice.Err.Contains(twinA.Id) && byId.Code == 0 && failed.Code == 1 && failed.Err.Length > 0 && none.Code == 2 && AutomationSteps.CallsForVerification.Count == 2,
                $"MOVE-04 automations are listed and run by name or id; a name used twice is refused: {ran.Code} {twice.Code} {byId.Code} {failed.Code} {none.Code}");
        }
        finally { Settings.CommandLine = before; AutomationSteps.CallsForVerification = calls; AutomationStore.Write(kept); }
    }

    void VerifySettingsBackup238(string root, Action<bool, string> check)
    {
        string from = Path.Combine(root, "backup-from"), to = Path.Combine(root, "backup-to"), file = Path.Combine(root, "backup.json");
        Directory.CreateDirectory(from); Directory.CreateDirectory(to);
        File.WriteAllLines(Path.Combine(from, "settings.txt"), ["theme=dark", "window=1,2,3,4", "wine=1"]);
        File.WriteAllText(Path.Combine(from, "notices.json"), "{\"on\":true}");
        File.WriteAllText(Path.Combine(from, "macros.json"), "{\"on\":true,\"sequences\":[]}");
        File.WriteAllLines(Path.Combine(to, "settings.txt"), ["theme=light", "window=9,9,9,9", "font=12"]);
        static string Refusal(Action run) { try { run(); return null; } catch (IOException ex) { return ex.Message; } }

        SettingsBackup.Save(from, ["general", "notices", "start"], file);
        var saved = SettingsBackup.Read(file);
        check(saved.Files.Count == 2 && !File.ReadAllText(file).Contains("1,2,3,4") && SettingsBackup.GroupsIn(saved).Select(g => g.Id).SequenceEqual(["general", "notices"]) && !SettingsBackup.Present(from).First(g => g.Id == "macros").Chosen,
            "MOVE-03 a backup holds the chosen groups without what belongs to this PC, and macros are not ticked at first");
        string earlier = SettingsBackup.Apply(to, SettingsBackup.Chosen(saved, ["general", "notices"]));
        string[] lines = File.ReadAllLines(Path.Combine(to, "settings.txt"));
        check(lines.ToHashSet().SetEquals(["theme=dark", "window=9,9,9,9"]) && File.Exists(Path.Combine(to, "notices.json")) && File.ReadAllText(Path.Combine(earlier, "settings.txt")).Contains("font=12") && !Directory.EnumerateFiles(to, "*.restore").Any(),
            "MOVE-03 a restore takes the backup's values, keeps this PC's own and the earlier file: " + string.Join(" ", lines));

        // A file that cannot be written: everything is as before.
        string held = File.ReadAllText(Path.Combine(to, "settings.txt"));
        string stopped;
        using (File.Open(Path.Combine(to, "notices.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            stopped = Refusal(() => SettingsBackup.Apply(to, new() { ["settings.txt"] = "theme=blue", ["notices.json"] = "{}" }));
        check(stopped?.StartsWith("Nothing was changed", StringComparison.Ordinal) == true && File.ReadAllText(Path.Combine(to, "settings.txt")) == held && File.ReadAllText(Path.Combine(to, "notices.json")) == "{\"on\":true}" && !Directory.EnumerateFiles(to, "*.restore").Any(), "MOVE-03 when one file cannot be written, all are put back: " + stopped);

        string Broken(string text) { string path = Path.Combine(root, "broken.json"); File.WriteAllText(path, text); return Refusal(() => SettingsBackup.Read(path)); }
        string whole = File.ReadAllText(file);
        string[] said = [Broken(whole[..(whole.Length / 2)]), Broken("{\"a\":1}"), Broken(whole.Replace("\"Version\": 1", "\"Version\": 99")), Broken(whole.Replace("\"notices.json\"", "\"..\\\\evil.txt\"")), Broken(whole.Replace("\\u0022on\\u0022:true}", "\\u0022on\\u0022:"))];
        check(said.All(s => s != null) && said[2].Contains("newer") && said[3].Contains("does not know") && said[4].Contains("damaged"), "MOVE-03 a damaged, foreign or newer file and one with another file name in it are refused: " + string.Join(" | ", said));

        // The page: the groups to choose, the question, and what would be restored.
        NoticeSettings.Write(new(On: true));
        string pageFile = Path.Combine(root, "page-backup.json"), asked = null;
        Dictionary<string, string> restored = null;
        var page = new SettingsBackupPage(this) { PathForVerification = () => pageFile, ConfirmForVerification = (_, detail) => { asked = detail; return true; }, RestoreForVerification = f => restored = f };
        page.PressForVerification("Back up…");
        var boxes = page.ChoicesForVerification;
        foreach (var b in boxes) b.IsChecked = (string)b.Tag == "notices";
        page.PressForVerification("Save file…");
        bool written = page.StatusForVerification.Contains(pageFile) && page.ChoicesForVerification.Length == 0;
        page.PressForVerification("Restore…");
        page.PressForVerification("Restore and restart…");
        check(boxes.Length > 1 && written && restored?.Keys.SequenceEqual(["notices.json"]) == true && asked.Contains("Notices"), "MOVE-03 the page saves the ticked groups and asks before a restore: " + page.StatusForVerification);
    }

    static async Task VerifyToolkitImport238(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "toolkit"); Directory.CreateDirectory(folder);
        void Put(string name, string text) => File.WriteAllText(Path.Combine(folder, name), text);
        const string first = "11111111-0000-0000-0000-000000000001", second = "11111111-0000-0000-0000-000000000002";
        Put("automation.json", $$"""
            { "IsEnabled": true, "Pipelines": [
              { "Id": "{{first}}", "Name": "Import A", "Steps": [ { "$type": "X.RefreshRateAutomationStep, X", "State": { "Frequency": 0, "IsDynamic": true } }, { "$type": "X.OsdAutomationStep, X", "State": "On" }, { "$type": "X.AIEngineAutomationStep, X", "State": "Off" } ] },
              { "Id": "{{second}}", "Name": "Import B", "Steps": [ { "$type": "X.RunAutomationStep, X", "ScriptPath": "C:\\Tools\\demo.exe", "RunSilently": true, "WaitUntilFinished": true, "CheckInstance": true }, { "$type": "X.NotificationAutomationStep, X", "Text": "Said $RUN_OUTPUT$" }, { "$type": "X.DeactivateGPUAutomationStep, X", "State": "KillApps" } ] } ] }
            """);
        Put("special_key.json", $$"""{ "KeyModes": { "{{SpecialKeys.FnF9}}": "Custom", "{{SpecialKeys.FnN}}": "Custom", "{{SpecialKeys.FnR}}": "Default", "131073": "Custom" }, "KeySinglePressActions": { "{{SpecialKeys.FnF9}}": ["{{first}}", "{{second}}"], "{{SpecialKeys.FnN}}": ["{{second}}"] }, "KeyDoublePressActions": { "{{SpecialKeys.FnF9}}": ["{{second}}"] } }""");
        Put("macro.json", """
            { "IsEnabled": true, "Sequences": {
              "Keyboard,97": { "RepeatCount": 3, "IgnoreDelays": true, "InterruptOnOtherKey": false, "Events": [
                { "Source": "Keyboard", "Direction": "Down", "Key": 65, "Delay": "00:00:00.2500000" }, { "Source": "Keyboard", "Direction": "Up", "Key": 65, "Delay": "00:00:00.0100000" },
                { "Source": "Mouse", "Direction": "Wheel", "Key": 4294967176, "Point": "0, 0", "Delay": "00:00:00" }, { "Source": "Mouse", "Direction": "Down", "Key": 131072, "Delay": "00:00:00" },
                { "Source": "Mouse", "Direction": "Move", "Key": 0, "Point": "-12, 34", "Delay": "00:00:00" }, { "Source": "Gamepad", "Direction": "Down", "Key": 1 } ] },
              "Keyboard,65": { "Events": [ { "Source": "Keyboard", "Direction": "Down", "Key": 66 } ] } } }
            """);
        Put("osd.json", """{ "ShowOsd": true, "SelectedStyleIndex": 1, "Items": ["Fps", "CpuTemperature", "PchTemperature"], "OsdRefreshInterval": 2, "BackgroundOpacity": 0.5, "FontSize": 18, "IsLocked": false, "TempThresholdWarning": 70, "TempThresholdCritical": 90, "ValueColor": "#112233" }""");
        Put("notification_settings.json", """{ "NotificationPosition": "TopRight", "NotificationDuration": "Long", "NotificationOnAllScreens": true, "NotificationAlwaysOnTop": true, "Notifications": { "CapsLock": false, "ACAdapter": true, "PositionOverrides": { "CapsLock": "Center" } } }""");
        Put("rgb_keyboard.json", "{ this is damaged");
        Put("spectrum_keyboard.json", """{ "KeyboardLayout": "Iso" }""");
        Put("settings.json", """{ "ExcludedRefreshRates": [ { "Frequency": 120, "IsDynamic": false } ], "KeepDgpuAwake": true, "PowerModeMappingMode": "WindowsPowerPlan" }""");
        Put("package_downloader.json", """{ "HiddenPackages": ["demo-package"] }""");
        Put("gpu_oc.json", """{ "Enabled": true }""");
        string Digest() => string.Join("|", Directory.GetFiles(folder).Order().Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));

        var kept = AutomationStore.Read();
        AutomationStore.Write(new(true, []));
        SpecialKeyStore.Write(new(true, [new(SpecialKeys.FnN, "none", null)]));
        MacroStore.Write(new(true, [new(5, [new(MacroEventKind.KeyDown, 0, 70)])]));
        NoticeSettings.Write(new(Kinds: new() { ["special_keys"] = false })); // the toolkit's file does not name it, so it stays off
        OsdSettings.Update(c => new());
        AutomationImport.FolderForVerification = folder;
        try
        {
            string before = Digest();
            var view = new LaptopView();
            view.ShowToolkitImportForVerification();
            view.PressToolkitForVerification("Import…");
            await UntilTrue(() => Task.FromResult(view.ToolkitPartsForVerification.Length > 0), 5000);
            var parts = view.ToolkitPartsForVerification;
            check(view.ToolkitImportShownForVerification && parts.Length == 9 && parts.Count(p => p.IsEnabled) == 8 && !parts.First(p => (string)p.Tag == "zones").IsEnabled && parts.First(p => (string)p.Tag == "automations").Content.ToString().Contains("2 automations"),
                "MOVE-02 the page lists what was found, and a damaged file is named and not offered: " + string.Join(", ", parts.Select(p => p.Content)));
            view.PressToolkitForVerification("Import the chosen"); await view.LastImportForVerification;
            string said = string.Join("\n", view.ToolkitLinesForVerification);

            var items = AutomationStore.Read().Items;
            check(items.Length == 2 && items.All(i => !i.Enabled) && items[0].Steps.Select(s => s.Kind).SequenceEqual(["display.rate", "osd.show", "laptop.game_balance"]) && items[0].Steps[0]["rate"] == "dynamic" && items[1].Steps is [{ Kind: "program.run" } run, { Kind: "notice" } note] && run["once"] == "1" && note["text"] == "Said {output}" && said.Contains("DeactivateGPU"),
                "MOVE-02 automations come in switched off with the steps Pathweft has; the others are named: " + said);
            var keys = SpecialKeyStore.Read();
            check(!keys.On && keys.Keys.Length == 2 && keys.Keys.First(k => k.Key == SpecialKeys.FnF9) is var f9 && f9.Single == "automation:" + items[0].Id && f9.Double == "automation:" + items[1].Id && keys.Keys.First(k => k.Key == SpecialKeys.FnN).Single == "none" && said.Contains("#131073") && said.Contains("further actions"),
                "MOVE-02 a special key keeps its automation, one with a choice here stays, a key of another driver is named, and the switch is off");
            var macros = MacroStore.Read(); var one = MacroStore.ForDigit(macros, 1);
            check(!macros.On && one is { Repeat: 3, IgnoreDelays: true, BreakOnKey: false, Steps.Length: 5 } && one.Steps[0] is { Kind: MacroEventKind.KeyDown, Key: 65, DelayMs: 250 } && one.Steps[2].Delta == -120 && one.Steps[3].Button == 5 && one.Steps[4] is { X: -12, Y: 34 } && MacroStore.ForDigit(macros, 5).Steps.Length == 1 && said.Contains("another key than the numpad"),
                "MOVE-02 a macro keeps its keys, waits, wheel and buttons; the Macros switch is off: " + string.Join(", ", one.Steps.Select(s => s.Describe())));
            var osd = OsdSettings.Read(); var notices = NoticeSettings.Read();
            check(osd is { Enabled: false, Style: "bar", RefreshMs: 2000, Opacity: 0.5, FontSize: 18, Locked: false, CpuWarn: 70, GpuHot: 90, NormalColor: "#112233" } && osd.Items.SequenceEqual(["fps", "cpu.temp"]) && said.Contains("PchTemperature")
                && notices is { On: false, Position: NoticePosition.TopRight, DurationSeconds: 3, Display: NoticeDisplay.All, ShowOverFullscreen: true } && !notices.IsKindEnabled("caps_lock") && notices.IsKindEnabled("power_adapter") && !notices.IsKindEnabled("special_keys"),
                "MOVE-02 the on-screen display and the notices take the toolkit's look and stay off");
            check(DisplayActions.LoadExcludedRates().Rates.SetEquals([120]) && LenovoUpdatesSettings.Load().Hidden.Contains(LenovoUpdatesSettings.EveryVersion("demo-package")) && ThermalsSettings.Read().KeyLayout == "iso" && said.Contains("yours to turn on here") && said.Contains("Keep the graphics card awake") && said.Contains("Not taken over") && said.Contains("graphics overclocking"),
                "MOVE-02 left-out rates, hidden updates and the keyboard layout are taken over, and what stays off or behind is named");
            string[] again = await ToolkitImport.TakeAsync(["automations", "keys", "macros", "zones"], CancellationToken.None);
            check(AutomationStore.Read().Items.Length == 2 && SpecialKeyStore.Read().Keys.Length == 2 && again.Any(l => l.StartsWith("Four-zone", StringComparison.Ordinal) && l.Contains("not imported")) && Digest() == before, "MOVE-02 a second import adds nothing, and the toolkit's files are only read: " + string.Join(" | ", again));
        }
        finally
        {
            AutomationImport.FolderForVerification = null;
            AutomationStore.Write(kept);
            SpecialKeyStore.Write(new(false, [])); MacroStore.Write(new(false, [])); NoticeSettings.Write(new()); OsdSettings.Update(c => new());
            DisplayActions.SetExcludedRates([]);
        }
    }
}
#endif
