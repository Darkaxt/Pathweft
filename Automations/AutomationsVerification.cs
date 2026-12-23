#if DEBUG
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer.Automations
{
    // AUTO-01, AUTO-04 and AUTO-09 (docs/AUTOMATION.md) with made-up events and steps: nothing here reaches the desktop, sound, network or laptop.
    internal static partial class AutomationsVerification
    {
        sealed class FakeSource : IAutomationSource
        {
            internal Action<AutomationSignal> Raise;
            internal int Starts;
            internal readonly HashSet<string> True = [];
            public string[] Kinds => ["fake.a", "fake.b", "fake.on"];
            public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise) { Starts++; Raise = wanted.Count == 0 ? null : raise; }
            public bool Matches(AutomationPart wanted, AutomationSignal signal) => wanted["which"] == signal["which"];
            public bool? Holds(AutomationPart wanted) => True.Contains(wanted.Kind);
            public void Dispose() => Raise = null;
        }

        static async Task<bool> Until(Func<bool> done, int ms = 6000)
        {
            for (long end = Environment.TickCount64 + ms; Environment.TickCount64 < end; await Task.Delay(20)) if (done()) return true;
            return done();
        }

        /// Lets an event count again at once: after the run that holds the lock file, it says the last step was long ago.
        static async Task ForgetStepsAsync()
        {
            using (await AutomationGate.EnterAsync(CancellationToken.None)) { }
            File.WriteAllBytes(Path.Combine(Settings.Dir, "automations.lock"), new byte[8]);
        }

        internal static void CheckStore(Action<bool, string> check)
        {
            var kept = new AutomationItem("id1", "Quiet evenings", true, true, true, false, [new("time.range", new() { ["start"] = "22:00" }), new("future.event", new() { ["x"] = "1" })], [new("future.step"), new("wait", new() { ["seconds"] = "3" })]);
            AutomationStore.Write(new(true, [kept]));
            var back = AutomationStore.Read(out string damaged);
            check(damaged == null && back.On && JsonSerializer.Serialize(back.Items[0]) == JsonSerializer.Serialize(kept) && AutomationText.OfEvents(back.Items[0]).Contains("unknown event (future.event)") && AutomationText.OfStep(back.Items[0].Steps[0]).Contains("Unknown"),
                "AUTO-01 a round trip keeps everything, also what a newer version wrote, which is named as unknown: " + AutomationText.OfEvents(back.Items[0]));
            File.WriteAllText(AutomationStore.FilePath, "{ \"on\": true, \"items\": [ {");
            var empty = AutomationStore.Read(out damaged);
            check(!empty.On && empty.Items.Length == 0 && damaged != null && File.ReadAllText(damaged).Contains("items"), "AUTO-01 a damaged file runs nothing and its copy is kept beside it");
            AutomationStore.Write(new(false, []));
        }

        internal static async Task CheckRunnerAsync(Action<bool, string> check)
        {
            var ran = new List<string>();
            var notices = new List<string>();
            var hold = new TaskCompletionSource();
            AutomationSignal raisedByStep = null;
            var source = new FakeSource();
            AutomationStepKind Step(string id) => id switch
            {
                "say" => new(id, "", "Say", [], () => true, _ => "say", false, (p, _, _) => { lock (ran) ran.Add(p["what"]); if (raisedByStep != null) source.Raise?.Invoke(raisedByStep); return Task.FromResult<string>(null); }),
                "fail" => new(id, "", "Fail", [], () => true, _ => "fail", false, (_, _, _) => throw new IOException("it broke")),
                "hold" => new(id, "", "Hold", [], () => true, _ => "hold", false, async (_, _, ct) => { lock (ran) ran.Add("holding"); await hold.Task.WaitAsync(ct); return null; }),
                "other" => new(id, "", "Other", [], () => true, _ => "other", false, (p, run, ct) => run.RunOther(p["automation"], ct)),
                "unseen" => new(id, "", "Unseen", [], () => false, _ => "unseen", false, (_, _, _) => { lock (ran) ran.Add("unseen"); return Task.FromResult<string>(null); }),
                _ => null,
            };
            static AutomationPart Say(string what) => new("say", new() { ["what"] = what });
            static AutomationPart On(string kind, string which = "1") => new(kind, new() { ["which"] = which });
            static AutomationSignal Signal(string kind, string which = "1") => new(kind, new() { ["which"] = which });
            static AutomationItem Item(string id, bool all, AutomationPart[] events, params AutomationPart[] steps) => new(id, id, true, all, false, false, events, steps);
            string[] Ran() { lock (ran) return [.. ran]; }

            using var runner = new AutomationRunner([source], Step, notices.Add);
            async Task Use(params AutomationItem[] items)
            {
                var c = new AutomationStore.Contents(true, items);
                AutomationStore.Write(c); runner.Use(c);
                await ForgetStepsAsync();
                lock (ran) ran.Clear();
            }

            await Use(Item("order", false, [On("fake.a")], Say("1"), new("fail"), new("unknown.kind"), Say("2")), Item("not", false, [On("fake.a", "2")], Say("no")), Item("off", false, [On("fake.a")], Say("off")) with { Enabled = false });
            source.Raise(Signal("fake.a"));
            await Until(() => AutomationRuns.Read().GetValueOrDefault("order")?.Ended != null);
            var last = AutomationRuns.Read()["order"];
            check(Ran().SequenceEqual(["1", "2"]) && last.Failed.Length == 2 && last.Failed[0] == "Fail: it broke" && last.Failed[1].StartsWith("unknown.kind", StringComparison.Ordinal),
                "AUTO-04 steps run in order past the ones that fail, which are named; an event that does not match and one switched off start nothing: " + string.Join(", ", Ran()) + "; " + string.Join("; ", last.Failed));

            await Use(Item("both", true, [On("fake.a"), On("fake.on")], Say("both")));
            source.Raise(Signal("fake.a")); await Task.Delay(300);
            bool waited = Ran().Length == 0;
            source.True.Add("fake.on"); await Task.Delay(2100); source.Raise(Signal("fake.a"));
            check(waited && await Until(() => Ran().SequenceEqual(["both"])), "AUTO-02 All needs every condition true at that moment");

            await Use(Item("long", false, [On("fake.a")], new("hold"), Say("after")), Item("next", false, [On("fake.b")], Say("next")));
            source.Raise(Signal("fake.a")); await Until(() => Ran().Contains("holding"));
            // An event right after a step would count as caused by it: wait that out.
            await Task.Delay(AutomationRunner.OwnEffect + TimeSpan.FromMilliseconds(300));
            source.Raise(Signal("fake.b"));
            bool cut = await Until(() => Ran().Contains("next")) && !Ran().Contains("after") && AutomationRuns.Read()["long"].Interrupted;
            check(cut, "AUTO-04 a new event ends what is left of the run before it: " + string.Join(", ", Ran()));

            await Use(Item("hand", false, [], new("hold"), Say("hand done")), Item("event", false, [On("fake.a")], Say("event")));
            hold = new();
            var byHand = AutomationRunner.RunByHandAsync("hand", Step, notices.Add, CancellationToken.None);
            await Until(() => Ran().Contains("holding")); await Task.Delay(AutomationRunner.OwnEffect + TimeSpan.FromMilliseconds(300));
            source.Raise(Signal("fake.a")); await Task.Delay(400);
            bool queued = !Ran().Contains("event");
            hold.SetResult();
            var handed = await byHand;
            check(queued && !handed.Interrupted && await Until(() => Ran().SequenceEqual(["holding", "hand done", "event"])), "AUTO-04 a run started by hand is not interrupted; the event's comes after it: " + string.Join(", ", Ran()));

            // Each step makes the event the other one waits for.
            await Use(Item("ping", false, [On("fake.a")], Say("ping")), Item("pong", false, [On("fake.b")], Say("pong")));
            raisedByStep = Signal("fake.b");
            source.Raise(Signal("fake.a")); await Task.Delay(1500);
            raisedByStep = null;
            check(Ran().SequenceEqual(["ping"]), "AUTO-04 an event that a step causes starts nothing, so two automations cannot switch each other for ever: " + string.Join(", ", Ran()));

            await Use(Item("a", false, [], Say("a"), new("other", new() { ["automation"] = "b" })), Item("b", false, [], Say("b"), new("other", new() { ["automation"] = "a" })));
            var circle = await AutomationRunner.RunByHandAsync("a", Step, notices.Add, CancellationToken.None);
            check(Ran().SequenceEqual(["a", "b"]) && circle.Failed.Length == 1 && circle.Failed[0].Contains("already part of this run"), "AUTO-03 an automation runs another one inside itself, and a circle ends: " + string.Join("; ", circle.Failed));

            await Use(Item("signin", false, [On("fake.on")], Say("applies")) with { AtSignIn = true }, Item("plain", false, [On("fake.on")], Say("plain")), Item("own", false, [new(AutomationRunner.SignIn)], Say("own")));
            runner.SignedIn();
            check(await Until(() => Ran().Length == 2) && Ran().SequenceEqual(["applies", "own"]), "AUTO-02 a sign-in starts its own event and what already applies and asks for it: " + string.Join(", ", Ran()));

            await Use(Item("tile", false, [], new AutomationPart("unseen")));
            var tile = await AutomationRunner.RunByHandAsync("tile", Step, notices.Add, CancellationToken.None);
            check(tile.Failed.Length == 0 && Ran().SequenceEqual(["unseen"]), "AUTO-07 a run asks the device itself: what the editor last knew of it does not stop a step");

            await Use(Item("sleep", false, [On("fake.a")], new("hold"), Say("after sleep")));
            hold = new();
            source.Raise(Signal("fake.a")); await Until(() => Ran().Contains("holding"));
            runner.DropEventRun();
            check(await Until(() => AutomationRuns.Read().GetValueOrDefault("sleep") is { Interrupted: true }) && !Ran().Contains("after sleep"), "AUTO-04 what is left of an event's run is dropped when the PC goes to sleep");

            await Use(Item("edit", false, [On("fake.b")], Say("1")));
            int starts = source.Starts;
            await Use(Item("edit", false, [On("fake.b")], Say("2")));
            bool left = source.Starts == starts;
            await Use(Item("edit", false, [On("fake.a")], Say("2")));
            check(left && source.Starts == starts + 1, "AUTO-04 changing a step leaves the sources running; changing an event starts them again");
            AutomationStore.Write(new(false, []));
        }

        internal static void CheckImport(string root, Action<bool, string> check)
        {
            string folder = Path.Combine(root, "toolkit");
            Directory.CreateDirectory(folder);
            static string T(string name) => $"\"$type\":\"LenovoLegionToolkit.Lib.Automation.Pipeline.Triggers.{name}AutomationPipelineTrigger, LenovoLegionToolkit.Lib.Automation\"";
            static string S(string name) => $"\"$type\":\"LenovoLegionToolkit.Lib.Automation.Steps.{name}AutomationStep, LenovoLegionToolkit.Lib.Automation\"";
            var nine = DateTime.Today.AddHours(9).AddMinutes(5).ToUniversalTime(); // the toolkit saves 09:05 in UTC
            File.WriteAllText(Path.Combine(folder, "automation.json"), $$"""
            {"IsEnabled":true,"Pipelines":[
              {"Id":"11111111-1111-1111-1111-111111111111","Name":null,"Trigger":{ {{T("ACAdapterDisconnected")}} },"Steps":[{ {{S("PowerMode")}},"State":"Quiet"},{ {{S("RefreshRate")}},"State":{"Frequency":60,"IsDynamic":false,"BaseFrequency":0} }],"RunOnStartup":true},
              {"Id":"22222222-2222-2222-2222-222222222222","Name":"Backup","Trigger":null,"Steps":[{ {{S("Run")}},"ScriptPath":"C:\\Tools\\demo.exe","ScriptArguments":"--all","RunSilently":true,"WaitUntilFinished":true},{ {{S("DeactivateGPU")}},"State":"KillApps"},{ {{S("RGBKeyboardBacklight")}},"State":"Two"},{ {{S("SpectrumKeyboardBacklightImportProfile")}},"Path":"C:\\Lights\\red.json"}]},
              {"Id":"33333333-3333-3333-3333-333333333333","Name":"Weekday","Trigger":{ {{T("And")}},"Triggers":[{ {{T("Time")}},"IsSunrise":false,"IsSunset":false,"Time":{"Hour":{{nine.Hour}},"Minute":{{nine.Minute}},"Second":0},"Days":["Monday","Friday"]},{ {{T("SessionUnlock")}} }]},"Steps":[{ {{S("QuickAction")}},"PipelineId":"22222222-2222-2222-2222-222222222222"},{ {{S("Delay")}},"State":{"DelaySeconds":5} }]},
              {"Id":"44444444-4444-4444-4444-444444444444","Name":"Other mode","Trigger":{ {{T("ITSMode")}} },"Steps":[{ {{S("PowerMode")}},"State":"Balance"}]}
            ]}
            """);
            AutomationImport.FolderForVerification = folder;
            try
            {
                var (added, without) = AutomationImport.Read(AutomationImport.Source);
                check(added.Length == 3 && added.All(a => !a.Enabled) && added[0] is { AtSignIn: true, Events: [{ Kind: "power.battery" }], Steps: [{ Kind: "laptop.mode" }, { Kind: "display.rate" }] } && added[0].Steps[1]["rate"] == "60"
                    && added[1] is { ByHand: true, InMenu: false, Steps: [{ Kind: "program.run" }, { Kind: "laptop.keyboard" }, { Kind: "laptop.light_file" }] } && added[1].Steps[1]["level"] == "z2" && added[1].Steps[2]["file"] == @"C:\Lights\red.json" && AutomationText.OfSteps(added[1]).Contains(@"C:\Tools\demo.exe --all") && added[1].Steps[0]["arguments"] == "--all"
                    && added[2] is { All: true, Events.Length: 2 } && added[2].Events[0]["time"] == "09:05" && added[2].Events[0]["days"] == "1|5" && added[2].Steps[0]["automation"] == added[1].Id && added[2].Steps[1]["seconds"] == "5"
                    && without.Length == 2 && without[0].Contains("DeactivateGPU") && without[1].Contains("ITSMode"),
                    "AUTO-09 the toolkit's automations come in switched off with their events, steps and links; what has no counterpart is named: " + string.Join("; ", without));
            }
            finally { AutomationImport.FolderForVerification = null; }
        }
    }
}

namespace FileExplorer
{
    public partial class MainWindow
    {
        /// Specialist scenario "automations".
        async Task VerifyAutomations232(string root, Action<bool, string> check)
        {
            if (Settings.Profile == null) throw new InvalidOperationException("Automations are only checked in a scratch profile.");
            AutomationsVerification.CheckStore(check);
            AutomationsVerification.CheckEvents(check);
            await AutomationsVerification.CheckStepsAsync(check);
            AutomationsVerification.CheckImport(root, check);
            await AutomationsVerification.CheckRunnerAsync(check);
            await AutomationsVerification.CheckMacrosAsync(check);
            await VerifyAutomationsPage(root, check);
            await VerifyAutomationsMcp(check);
        }

        async Task VerifyAutomationsPage(string root, Action<bool, string> check)
        {
            string chime = Path.Combine(root, "chime.wav");
            File.WriteAllBytes(chime, [1]);
            var evening = AutomationItem.New("Quiet evenings") with { Enabled = true, AtSignIn = true, All = true, Events = [new("time.range", new() { ["edge"] = "entered", ["start"] = "22:00", ["end"] = "07:00", ["days"] = "1|2|3|4|5" }), new("power.battery")], Steps = [new("sound.volume", new() { ["level"] = "20" }), new("display.off")] };
            var hand = AutomationItem.New("Focus") with { InMenu = true, Steps = [new("notice", new() { ["text"] = "Focus" }), new("wait", new() { ["seconds"] = "1" })] };
            var settings = new SettingsWindow(this);
            settings.Show();
            try
            {
                var page = settings.AutomationsPageForVerification;
                await Pump();
                check(!page.ListShownForVerification, "AUTO-06 automations are off by default and the page shows only its switch");
                page.SwitchForVerification(true);
                await Pump();
                check(page.ListShownForVerification && page.StatusForVerification == "No automations yet.", "AUTO-06 switched on it shows the list");
                AutomationStore.Write(new(true, [evening, hand]));
                AutomationRuns.Save(evening.Id, new(DateTime.UtcNow, DateTime.UtcNow, "Power adapter disconnected", false, ["Volume: no speakers"]));
                AutomationRuns.Save(hand.Id, new(DateTime.UtcNow, DateTime.UtcNow, "you", false, []));
                await WaitFor(() => page.RowsForVerification.Length == 2);
                string[] rows = page.RowsForVerification;
                check(rows.Length == 2 && rows[0].StartsWith("Quiet evenings | Entered 22:00 to 07:00 (Mon, Tue, Wed, Thu, Fri) and Power adapter disconnected | Set volume to 20%, then Turn off displays | Last run ", StringComparison.Ordinal) && rows[0].EndsWith("1 step failed", StringComparison.Ordinal) && rows[1].StartsWith("Focus | By hand | Show notice: Focus, then Wait 1 s | Last run ", StringComparison.Ordinal),
                    "AUTO-06 each row says what starts it and how its last run went: " + string.Join(" // ", rows));
                CaptureNetwork("settings-automation", settings.Content as FrameworkElement);

                var editor = AutomationEditor.MakeForVerification(evening, hand);
                editor.Show(); await Pump();
                bool same = editor.TakeForVerification() && JsonSerializer.Serialize(editor.Result) == JsonSerializer.Serialize(evening);
                CaptureNetwork("automation-editor", editor.Content as FrameworkElement);
                var shown = editor.ShownForVerification;
                editor.Close();
                check(same && shown is { Combine: true, AtSignIn: true, InMenu: false }, "AUTO-06 opening and saving an automation changes nothing in it, and only the choices that apply are shown");

                var fresh = AutomationEditor.MakeForVerification(AutomationItem.New("") with { Enabled = true });
                fresh.Show(); await Pump();
                bool unnamed = !fresh.TakeForVerification() && fresh.ProblemForVerification == "Give it a name.";
                fresh.AddForVerification("program.started", step: false);
                check(unnamed && fresh.ShownForVerification is { Combine: false, AtSignIn: true, InMenu: false }, "AUTO-06 an automation without a name or steps is not saved, and says why");
                fresh.Close();

                var controller = new QuickControlsController();
                var tiles = controller.BuildTiles(new QuickControlsSnapshot(null, ThermalsSettings.Read(), false, false, false, false, null, null, false), QuickControlsConfig.Read(), false).Where(t => t.Id.StartsWith("automation.", StringComparison.Ordinal)).ToArray();
                check(tiles.Length == 1 && tiles[0].Label == "Focus", "AUTO-07 an automation run by hand that asks for it is a tile: " + string.Join(", ", tiles.Select(t => t.Label)));
                AutomationStore.Write(new(false, [evening, hand]));
                check(AutomationText.ForMenus().Length == 0, "AUTO-07 with automations off there are no tiles or menu lines");
            }
            finally { settings.Close(); }

            async Task Pump() => await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            async Task WaitFor(Func<bool> done) { for (int i = 0; i < 100 && !done(); i++) await Task.Delay(50); }
        }

        /// In the MCP server's own process, as an agent's client starts it; its reviews answer themselves with the given mode.
        async Task VerifyAutomationsMcp(Action<bool, string> check)
        {
            var item = AutomationItem.New("Night copy") with { Events = [new("session.lock")], Steps = [new("program.run", new() { ["file"] = @"C:\Tools\demo.exe", ["arguments"] = "--secret 1" })] };
            var hand = AutomationItem.New("Pause") with { Steps = [new("wait", new() { ["seconds"] = "1" })] };
            AutomationStore.Write(new(true, [item, hand]));
            string listed = await AskMcp("apply", "get_automations", new { });
            string declined = await AskMcp("decline", "set_automation", new { automation = "Night copy", action = "on" });
            bool stayed = !AutomationStore.Read().Items[0].Enabled;
            string applied = await AskMcp("apply", "set_automation", new { automation = "Night copy", action = "on" });
            check(listed.Contains("Night copy") && stayed && declined.Contains("Declined") && AutomationStore.Read().Items[0].Enabled && applied.Contains("Confirmed") && !(listed + declined + applied).Contains("--secret")
                && McpTools.AutomationReview(item, "on").Any(r => r.Contains(@"C:\Tools\demo.exe --secret 1")),
                "AUTO-08 an agent's change waits for Apply; the review shows a program's whole command line and the answers never do");
            string ran = await AskMcp("apply", "set_automation", new { automation = "Pause", action = "run" });
            check(ran.Contains("Confirmed") && AutomationRuns.Read().GetValueOrDefault(hand.Id) is { By: "an agent", Failed.Length: 0 }, "AUTO-08 an agent can have one run after Apply, and the list says who started it");
            AutomationStore.Write(new(false, []));
        }

        static async Task<string> AskMcp(string answer, string tool, object arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo(Program.Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("--performance-mcp");
            start.Environment["PATHWEFT_PROFILE"] = Settings.Profile;
            start.Environment["PATHWEFT_VERIFY_MCP_REVIEW"] = answer;
            using var child = System.Diagnostics.Process.Start(start)!;
            var errors = child.StandardError.ReadToEndAsync();
            async Task<string> Call(int id, string method, object parameters)
            {
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
                await child.StandardInput.FlushAsync();
                return await child.StandardOutput.ReadLineAsync() ?? "";
            }
            await Call(1, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "Pathweft AUTO-08 check", version = "1" } });
            await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            string said = await Call(2, "tools/call", new { name = tool, arguments });
            child.StandardInput.Close(); await child.WaitForExitAsync();
            if (child.ExitCode != 0 || (await errors).Length > 0) throw new InvalidOperationException("The MCP server of the check did not exit cleanly.");
            return said;
        }
    }
}
#endif
