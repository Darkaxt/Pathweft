#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-31, AMB-32 (docs/AMBILIGHT.md): the change-over from the OpenRGB light program and the way back, with pretended steps: no task,
// process or setting of this PC is touched.
public partial class MainWindow
{
    sealed class MoveSteps : AmbientMoveSteps
    {
        internal readonly List<string> Done = [];
        internal string Fails = "";
        internal bool Settled, Task = true, Ended;
        /// The task takes the start, but the program does not begin, or begins and does not answer.
        internal bool Returns = true, Answers = true;
        internal Func<bool> Noted;
        void Do(string what)
        {
            lock (Done) Done.Add(what);
            if (Noted?.Invoke() == false) lock (Done) Done.Add("without a note");
            if (Fails.Split('|').Contains(what)) throw new InvalidOperationException("Not now.");
        }
        internal string Take() { lock (Done) { string all = string.Join(", ", Done); Done.Clear(); return all; } }
        internal int Pid = 7;
        internal override AmbientOld Find() => new(Pid, "old", new("\\Lights at sign-in", "as found"));
        internal override bool HasTask(AmbientTask task) => Task && task == new AmbientTask("\\Lights at sign-in", "as found");
        internal override bool Runs(int pid) => !Ended;
        internal override void Enable(AmbientTask task, bool on) => Do(on ? "task on" : "task off");
        internal override bool Runs() => !Ended;
        internal override void Start(AmbientTask task) { Do("start"); if (Returns) Ended = false; }
        internal override Task ReturnedAsync() => !Ended && Answers ? System.Threading.Tasks.Task.CompletedTask : System.Threading.Tasks.Task.FromException(new InvalidOperationException(Ended ? "It did not start." : "It does not answer."));
        internal override Task EndAsync(int pid) { Do("end " + pid); Ended = true; return System.Threading.Tasks.Task.CompletedTask; }
        internal string Left, Seal = "";
        internal JsonNode Lights = new JsonObject();
        internal AmbientReview Agreed;
        internal override Task<AmbientSame> SameAsync(AmbientOld old) => Fails == "same" ? System.Threading.Tasks.Task.FromException<AmbientSame>(new InvalidOperationException("Not now.")) : System.Threading.Tasks.Task.FromResult(AmbientSame.Parse(Lights));
        internal override Task<AmbientReview> ImportCheckAsync(AmbientOld old, AmbientSame same) => System.Threading.Tasks.Task.FromResult(new AmbientReview(old, same, Seal, Left));
        internal override Task ImportAsync(AmbientReview agreed) { Agreed = agreed; Do("import " + agreed.Old.Folder); return System.Threading.Tasks.Task.CompletedTask; }
        internal override bool HasSettings => Settled;
        internal override Task UseAsync(bool on)
        {
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, on);
            Do(on ? "engine on" : "engine off");
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    static bool Whole(System.Windows.Controls.Button button)
    {
        var words = new System.Windows.Controls.TextBlock { Text = (string)button.Content, FontSize = button.FontSize, FontFamily = button.FontFamily };
        words.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return button.ActualWidth >= words.DesiredSize.Width + button.Padding.Left + button.Padding.Right;
    }

    /// The start task and what the import says; gives the lights of the old program that were read.
    static JsonNode VerifyAmbientMoveRead(Action<bool, string> check)
    {
        const string task = """<Task><Triggers><LogonTrigger><Enabled>true</Enabled><UserId>PC\me</UserId></LogonTrigger></Triggers><Principals><Principal><UserId>S-1-5-21-7</UserId></Principal></Principals><Settings><Enabled>true</Enabled></Settings><Actions><Exec><Command>wscript.exe</Command><Arguments>//B //Nologo "C:\Tools\OpenRGB\automation\Start-AtLogon.vbs"</Arguments></Exec></Actions></Task>""";
        const string script = "\"C:\\Tools\\OpenRGB\\automation\\Start-AtLogon.vbs\"", exec = "<Command>wscript.exe</Command>";
        bool Starts(string xml) => AmbientStartTask.Starts(xml, "c:\\tools\\openrgb\\app", ["S-1-5-21-7", "pc\\ME", "me"]);
        string plain = task.Replace(exec, "<Command>\"C:\\Tools\\OpenRGB\\app\\OpenRGB.exe\"</Command>").Replace("//B //Nologo " + script, "--startminimized");
        check(Starts(task) && Starts(plain), "AMB-32 the start task is the one that starts the light program itself at the user's sign-in");
        string[] others =
        [
            task.Replace("Logon", "Time"), task.Replace("<LogonTrigger><Enabled>true", "<LogonTrigger><Enabled>false"), task.Replace("PC\\me", "PC\\other"), task.Replace("S-1-5-21-7", "S-1-5-18"),
            task.Replace("<UserId>PC\\me</UserId>", ""), task.Replace("automation\\Start-AtLogon.vbs", "backup\\copy.vbs"), task.Replace(script, script + " " + script), task.Replace(exec, "<Command>robocopy.exe</Command>"),
            task.Replace("</Exec>", "</Exec><Exec><Command>other.exe</Command></Exec>"), "<Task",
            task.Replace("</LogonTrigger>", "</LogonTrigger><TimeTrigger><StartBoundary>2026-01-01T03:00:00</StartBoundary></TimeTrigger>"),
            task.Replace("</LogonTrigger>", "</LogonTrigger><LogonTrigger />"),
            task.Replace("<LogonTrigger>", "<LogonTrigger><Repetition><Interval>PT1H</Interval></Repetition>"),
            plain.Replace("--startminimized", "--startminimized --autostart-disable"), plain.Replace("--startminimized", "--profile night"), task.Replace("//Nologo", "//Job:other"),
        ];
        check(!others.Any(Starts), "AMB-32 a task that only names the program's folder, does something more, or is another user's is not taken for it");
        check(AmbientStartTask.Definition(task) == AmbientStartTask.Definition(task.Replace("<Settings><Enabled>true", "<Settings><Enabled>false")) && AmbientStartTask.Definition(task) != AmbientStartTask.Definition(task.Replace("//B", "//I")),
            "AMB-32 a task that was replaced under its name is another one; switched off it is the same");
        check(AmbientEngine.ImportError("""{"lights":4}""") == null && AmbientEngine.ImportError("""{"error":"a lamp does not answer"}""") == "A lamp does not answer." && AmbientEngine.ImportError("") != null && AmbientEngine.ImportError("{}") != null,
            "AMB-31 what the import says is read, and silence is no success");
        var lights = JsonNode.Parse("""{"hardware":{"devices":[{"id":"One","name":"A keyboard","identity":"a","selection":{"identity":"a"}},{"id":"Two","name":"A mouse","identity":"b","selection":{"identity":"c"}},{"id":"Three","name":"A strip","identity":"d","selection":{}}]}}""");
        var known = AmbientSame.Parse(lights);
        check(known.Ids.SequenceEqual(["One"]) && AmbientSame.Parse(null).Ids.Length == 0, "AMB-51 only a light that is still the one its effect was chosen for keeps it");
        check(AmbientEngine.ImportLeft("""{"lights":4,"left":[]}""", known) == null
            && AmbientEngine.ImportLeft("""{"lights":4,"left":[{"light":"One","effect":"Direct","other":false},{"light":"Two","effect":"Rain","other":true},{"light":"native-1f","effect":""},{"light":"Four","effect":"Ice","other":true}]}""", known)
                == "the effect Direct of A keyboard, the effect Rain of A mouse (the light it was chosen for is not there), the effect of a light that is not there, the effect Ice of Four (the light it was chosen for is not there)",
            "AMB-51 each effect that is not taken over is named, with the light");
        return lights;
    }

    async Task VerifyAmbientMove(Action<bool, string> check)
    {
        var lights = VerifyAmbientMoveRead(check);
        var steps = new MoveSteps();
        AmbientMove.UseForVerification(steps);
        AmbientEngine.ThereForVerification = () => (true, []);
        using var fake = new FakeLightProgram();
        var running = AmbientState.Parse(fake.Read(s => s));
        var part = new AmbientSwitch(() => { });
        async Task<string> Failing(string step)
        {
            steps.Fails = step;
            steps.Ended = false;
            await part.OverAsync(import: true);
            steps.Fails = "";
            return steps.Take();
        }
        string note = Path.Combine(AmbientEngine.Folder, "before.json");
        steps.Noted = () => File.Exists(note);
        try
        {
            await part.OfferAsync(running);
            bool Offers(UIElement one) => one.Visibility == Visibility.Visible;
            check(part.Offered && Offers(part.OverForVerification) && !Offers(part.BoxForVerification) && !Offers(part.BackForVerification), "AMB-32 while the OpenRGB light program runs, the change-over is offered in place of the switch");
            string first = await Failing("task off"), second = await Failing("end 7"), third = await Failing("import old"), fourth = await Failing("engine on");
            check((first, second, third, fourth) == ("task off, task on", "task off, end 7, task on", "task off, end 7, import old, task on, start", "task off, end 7, import old, engine on, engine off, task on, start")
                && part.SaidForVerification == "Not now." && !ThermalsSettings.Read().Ambient && !File.Exists(note), $"AMB-32 when a step fails everything is as before, and why is said: {first}; {second}; {third}; {fourth}");

            // putting back fails too: each other step is still done, and the way back stays
            string stuck = await Failing("engine on|engine off");
            bool kept = File.Exists(note) && part.SaidForVerification?.Contains("Not everything could be put back") == true;
            await part.OfferAsync(null);
            check(stuck == "task off, end 7, import old, engine on, engine off, task on" && kept && Offers(part.BackForVerification), "AMB-32 when putting back fails as well, the rest is put back, no second program begins, and the way back stays: " + stuck);
            await part.OfferAsync(running);
            stuck = await Failing("import old|task on");
            check(stuck == "task off, end 7, import old, task on, start" && File.Exists(note), "AMB-32 a task that cannot be switched on again does not keep the old program from starting: " + stuck);
            steps.Returns = false;
            stuck = await Failing("import old");
            steps.Returns = true;
            check(stuck == "task off, end 7, import old, task on, start" && File.Exists(note) && part.SaidForVerification?.Contains("It did not start.") == true, "AMB-32 a start that was only accepted is not taken for the old program running, and the way back stays: " + part.SaidForVerification);
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            File.Delete(note);
            await part.OfferAsync(running);

            RenderThemeCaptures(part, 560, 110, "settings-ambient-over");
            check(Whole(part.OverForVerification), "AMB-32 the caption of the change-over is shown whole");

            string unread = await Failing("same");
            check(unread == "" && !File.Exists(note) && part.SaidForVerification == "Not now.", "AMB-51 when the old program does not say which lights are there, nothing is changed");
            async Task Click() { AmbientClick(part.OverForVerification); await AmbientUntil(() => part.IsEnabled); }
            bool Asks() => part.SaidForVerification == "These would not be taken over: the effect Rain of A mouse. Nothing has been changed yet." && (string)part.OverForVerification.Content == "Change over without these effects";
            (steps.Lights, steps.Left) = (lights, "the effect Rain of A mouse");
            await Click();
            await part.OfferAsync(running);
            check(steps.Take() == "" && !File.Exists(note) && !ThermalsSettings.Read().Ambient && Asks(),
                "AMB-51 what cannot be taken over is named before anything is changed: " + part.SaidForVerification);
            RenderThemeCaptures(part, 560, 140, "settings-ambient-over-without");
            check(Whole(part.OverForVerification), "AMB-51 the caption that agrees to it is shown whole");
            // the words are the same, but it is another light or another effect
            steps.Seal = "another";
            await Click();
            await part.OfferAsync(running);
            check(steps.Take() == "" && Asks(), "AMB-51 when something else would be lost meanwhile, it is asked again, also when the words are the same");
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);
            await part.OfferAsync(running);
            check(Asks(), "AMB-51 what the next click agrees to stays in sight while both programs are on");
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            steps.Pid = 8;
            await part.OfferAsync(running);
            bool dropped = !Asks() && part.SaidForVerification == null;
            steps.Pid = 7;
            await part.OfferAsync(running);
            check(dropped && !Asks(), "AMB-51 a program that was started anew is looked at anew");
            await Click();
            string refusing = await Failing("import old");
            check(refusing == "task off, end 7, import old, task on, start" && part.SaidForVerification == "Not now." && !File.Exists(note) && !ThermalsSettings.Read().Ambient, "AMB-51 when the effects were changed after they were agreed to, the old program goes on: " + refusing);
            await Click();
            bool again = steps.Take() == "" && Asks();
            await Click();
            string agreed = steps.Take();
            check(again && agreed == "task off, end 7, import old, engine on" && steps.Agreed.Same.Ids.SequenceEqual(["One"]) && steps.Agreed.Seal == "another" && part.SaidForVerification == "Not taken over: the effect Rain of A mouse. Choose another under Lights.", "AMB-51 the second click changes over, and says once more what is missing: " + agreed);
            (steps.Lights, steps.Left, steps.Seal, steps.Ended) = (new JsonObject(), null, "", false);
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            File.Delete(note);
            await part.OfferAsync(running);

            AmbientClick(part.OverForVerification);
            bool moved = await AmbientUntil(() => part.IsEnabled && ThermalsSettings.Read().Ambient);
            string done = steps.Take();
            await part.OfferAsync(null);
            check(moved && done == "task off, end 7, import old, engine on" && part.SaidForVerification == null && Offers(part.BoxForVerification) && part.BoxForVerification.IsChecked == true && Offers(part.BackForVerification) && !Offers(part.OverForVerification),
                "AMB-31 AMB-32 the old program ends before its settings are read, and only then the engine begins: " + done);
            await part.OfferAsync(running);
            check(part.SaidForVerification?.Contains("begin when it ends") == true && Offers(part.OverForVerification), "AMB-32 when the old program is started by hand, the page says that the engine waits");

            await part.OfferAsync(null);
            RenderThemeCaptures(part, 560, 110, "settings-ambient-back");
            check(Whole(part.BackForVerification), "AMB-32 the caption of the way back is shown whole");
            steps.Fails = "start";
            AmbientClick(part.BackForVerification);
            bool stays = await AmbientUntil(() => part.IsEnabled && part.SaidForVerification != null);
            string returned = steps.Take();
            steps.Fails = "";
            check(stays && returned == "engine off, task on, start, task off, engine on" && ThermalsSettings.Read().Ambient && File.Exists(note), "AMB-32 when the old program cannot be started, the lights go on as they were and the way back stays: " + returned);

            async Task<string> Back()
            {
                await part.OfferAsync(null);
                AmbientClick(part.BackForVerification);
                await AmbientUntil(() => part.IsEnabled && part.SaidForVerification != null);
                return steps.Take();
            }
            steps.Returns = false;
            returned = await Back();
            steps.Returns = true;
            check(returned == "engine off, task on, start, task off, engine on" && ThermalsSettings.Read().Ambient && File.Exists(note) && part.SaidForVerification == "It did not start.", "AMB-32 so also when its task starts and the program does not: " + returned);
            steps.Answers = false;
            returned = await Back();
            steps.Answers = true;
            check(returned == "engine off, task on, start" && !ThermalsSettings.Read().Ambient && File.Exists(note) && part.SaidForVerification?.Contains("stay off") == true, "AMB-32 when it runs and does not answer, no second writer begins beside it, and the way back stays: " + returned);
            steps.Ended = true;
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);

            await part.OfferAsync(null);
            AmbientClick(part.BackForVerification);
            bool back = await AmbientUntil(() => part.IsEnabled && !ThermalsSettings.Read().Ambient && !File.Exists(note));
            done = steps.Take();
            check(back && part.SaidForVerification == null && done == "engine off, task on, start", "AMB-32 and back: the engine has ended before the old program starts: " + done);

            steps.Settled = true;
            await part.OfferAsync(running);
            AmbientClick(part.OverForVerification); await Task.Delay(100);
            bool asked = steps.Take() == "";
            await part.OverAsync(import: false);
            check(asked && steps.Take() == "task off, end 7, engine on", "AMB-31 settings Pathweft has already are not replaced without being asked");
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            await part.OfferAsync(null);
            bool off = Offers(part.BackForVerification);
            steps.Task = false;
            await part.OfferAsync(null);
            check(off && !Offers(part.BackForVerification), "AMB-32 the way back is there also while the engine is off, until the old program is removed");
        }
        finally
        {
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            File.Delete(note);
            AmbientMove.UseForVerification(null);
            AmbientEngine.ThereForVerification = null;
        }
    }
}
#endif
