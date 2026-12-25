#if DEBUG
using System.IO;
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
        internal bool Settled, Task = true;
        void Do(string what)
        {
            lock (Done) Done.Add(what);
            if (what == Fails) throw new InvalidOperationException("Not now.");
        }
        internal string Take() { lock (Done) { string all = string.Join(", ", Done); Done.Clear(); return all; } }
        internal override AmbientOld Find() => new(7, "old", "\\Lights at sign-in");
        internal override bool HasTask(string task) => Task && task == "\\Lights at sign-in";
        internal override void Enable(string task, bool on) => Do(on ? "task on" : "task off");
        internal override void Start(string task) => Do("start");
        internal override Task EndAsync(int pid) { Do("end " + pid); return System.Threading.Tasks.Task.CompletedTask; }
        internal override Task ImportAsync(string from) { Do("import " + from); return System.Threading.Tasks.Task.CompletedTask; }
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

    async Task VerifyAmbientMove(Action<bool, string> check)
    {
        const string task = """<Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>wscript.exe</Command><Arguments>"C:\Tools\OpenRGB\start\run.vbs"</Arguments></Exec></Actions></Task>""";
        check(AmbientMoveSteps.Starts(task, "c:\\tools\\openrgb") && !AmbientMoveSteps.Starts(task, "C:\\Tools\\Open") && !AmbientMoveSteps.Starts(task.Replace("Logon", "Time"), "C:\\Tools\\OpenRGB") && !AmbientMoveSteps.Starts("<Task", "C:\\"),
            "AMB-32 the start task is the one that starts something in the light program's own folder at sign-in");
        check(AmbientEngine.ImportError("""{"lights":4}""") == null && AmbientEngine.ImportError("""{"error":"a lamp does not answer"}""") == "A lamp does not answer." && AmbientEngine.ImportError("") != null && AmbientEngine.ImportError("{}") != null,
            "AMB-31 what the import says is read, and silence is no success");

        var steps = new MoveSteps();
        AmbientMove.UseForVerification(steps);
        AmbientEngine.ThereForVerification = () => (true, []);
        using var fake = new FakeLightProgram();
        var running = AmbientState.Parse(fake.Read(s => s));
        var part = new AmbientSwitch(() => { });
        async Task<string> Failing(string step)
        {
            steps.Fails = step;
            await part.OverAsync(import: true);
            steps.Fails = "";
            return steps.Take();
        }
        string note = Path.Combine(AmbientEngine.Folder, "before.json");
        try
        {
            await part.OfferAsync(running);
            bool Offers(UIElement one) => one.Visibility == Visibility.Visible;
            check(part.Offered && Offers(part.OverForVerification) && !Offers(part.BoxForVerification) && !Offers(part.BackForVerification), "AMB-32 while the OpenRGB light program runs, the change-over is offered in place of the switch");
            string first = await Failing("task off"), second = await Failing("end 7"), third = await Failing("import old"), fourth = await Failing("engine on");
            check((first, second, third, fourth) == ("task off", "task off, end 7, task on", "task off, end 7, import old, task on, start", "task off, end 7, import old, engine on, engine off, task on, start")
                && part.SaidForVerification == "Not now." && !ThermalsSettings.Read().Ambient && !File.Exists(note), $"AMB-32 when a step fails everything is as before, and why is said: {first}; {second}; {third}; {fourth}");

            RenderThemeCaptures(part, 560, 110, "settings-ambient-over");
            check(Whole(part.OverForVerification), "AMB-32 the caption of the change-over is shown whole");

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
