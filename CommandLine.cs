// MOVE-04 (docs/TOOLKIT.md), AMB-63 (docs/AMBILIGHT-PARITY.md): the laptop's controls, the ambient lights and the automations from a command line, for the signed-in user, through the paths of the
// pages. Off until its switch in Settings, Automation is on. After Lenovo Legion Toolkit's command line
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b, LenovoLegionToolkit.CLI).
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileExplorer.Ambient;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer;

internal static class CommandLine
{
    /// Done; the laptop or a step refused; no such command, name or value; the switch is off; the hardware service or the light program does not answer.
    internal const int Done = 0, Refused = 1, Unknown = 2, SwitchedOff = 3, Unavailable = 4;

    internal const string Usage =
        "Pathweft.exe --laptop list | get <name> | set <name> <value>\n" +
        "Pathweft.exe --lights list | get <name> | set <name> <value>\n" +
        "Pathweft.exe --automation list | run <name>\n" +
        "Exit codes: 0 done, 1 refused or failed, 2 unknown command, name or value, 3 switched off in Settings, 4 no answer from the hardware service or the light program";

    /// The toolkit's commands and names beside Pathweft's, for the page.
    internal static readonly (string Theirs, string Ours)[] Toolkit =
    [
        ("feature --list", "--laptop list"), ("feature get <name>", "--laptop get <name>"), ("feature set <name> <value>", "--laptop set <name> <value>"),
        ("quickAction --list", "--automation list"), ("quickAction <name>", "--automation run <name>"),
        ("spectrum brightness set 5", "--laptop set keyboard_brightness 5"), ("spectrum profile set 2", "--laptop set keyboard_profile 2"), ("rgb set 1", "--laptop set keyboard_preset 1"),
        ("power-mode", "mode"), ("battery", "charging"), ("battery-night-charge", "night_charging"), ("always-on-usb", "usb_power"), ("instant-boot", "instant_boot"), ("flip-to-start", "flip_to_start"),
        ("fn-lock", "fn_lock"), ("win-key", "win_key_lock"), ("touchpad-lock", "touchpad_lock"), ("over-drive", "overdrive"), ("hybrid-mode", "graphics"), ("refresh-rate", "refresh_rate"),
        ("panel-logo-backlight", "logo_light"), ("ports-backlight", "port_lights"), ("white-keyboard-backlight", "keyboard_level"), ("one-level-white-keyboard-backlight", "keyboard_level"),
        ("hdr, resolution, microphone, speaker", "an automation with that step"),
    ];

    internal static bool Handles(string[] args) => args.Length > 0 && args[0] is "--laptop" or "--lights" or "--automation";

    internal static int Run(string[] args)
    {
        Settings.Load();
        using var output = Open(-11, "CONOUT$");
        using var error = Open(-12, "CONOUT$");
        using var stop = new CancellationTokenSource();
        // Ends a running automation or macro in order, so no key it holds stays down.
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        return RunAsync(args, output, error, stop.Token).GetAwaiter().GetResult();
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancel)
    {
        if (!Settings.CommandLine) { error.WriteLine("Turn on Command line in Pathweft's Settings, Automation first."); return SwitchedOff; }
        try
        {
            return args switch
            {
                ["--laptop", "list"] => await LaptopAsync(null, null, output, error, cancel),
                ["--laptop", "get", var name] => await LaptopAsync(name, null, output, error, cancel),
                ["--laptop", "set", var name, var value] => await LaptopAsync(name, value, output, error, cancel),
                ["--lights", "list"] => await LightsAsync(null, null, output, error),
                ["--lights", "get", var name] => await LightsAsync(name, null, output, error),
                ["--lights", "set", var name, var value] => await LightsAsync(name, value, output, error),
                ["--automation", "list"] => ListAutomations(output),
                ["--automation", "run", var name] => await RunAutomationAsync(name, output, error, cancel),
                _ => Say(error, Usage, Unknown),
            };
        }
        catch (OperationCanceledException) { return Say(error, "Stopped.", Refused); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return Say(error, ex.Message, Refused); }
    }

    static int Say(TextWriter to, string text, int code) { to.WriteLine(text); return code; }

    // --- the laptop ---

    /// One name: its value, the values it takes, and how it is set. Set answers null when done, else why not; a note is written beside a done one.
    sealed record Entry(string Name, string Value, string[] Values, Func<string, Task<(string Error, string Note)>> Set);

    static async Task<int> LaptopAsync(string name, string value, TextWriter output, TextWriter error, CancellationToken cancel)
    {
        var now = await LaptopClient.StatusAsync(cancel, fresh: true);
        if (now == null) return Say(error, LaptopClient.Pipe.LastError ?? "The Pathweft hardware service is not running.", Unavailable);
        if (!now.Supported) return Say(error, now.Error ?? "This PC has no Lenovo laptop controls.", Unavailable);
        var entries = Entries(now);
        if (name == null)
        {
            foreach (var e in entries) output.WriteLine($"{e.Name}\t{e.Value ?? "-"}\t{string.Join(", ", e.Values)}");
            return Done;
        }
        if (entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } entry)
            return Say(error, $"Unknown name \"{name}\". It is one of: {string.Join(", ", entries.Select(e => e.Name))}", Unknown);
        if (value == null) return Say(output, entry.Value ?? "-", Done);
        var matches = entry.Values.Where(v => v.Equals(value, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) return Say(error, $"{entry.Name} takes: {string.Join(", ", entry.Values)}", Unknown);
        if (matches.Length > 1) return Say(error, $"More than one is named \"{value}\". Rename one first.", Unknown);
        var (refused, note) = await entry.Set(matches[0]);
        if (refused != null) return Say(error, refused, Refused);
        output.WriteLine(matches[0]);
        if (note != null) error.WriteLine(note);
        return Done;
    }

    static Entry[] Entries(LaptopInfo now)
    {
        var all = new List<Entry> { new("mode", now.Mode, now.Modes, v => Laptop(new { mode = v })) };
        if (now.PresetsSupported)
            all.Add(new("preset", now.Config.ActivePreset?.Name, [.. now.Config.Presets.Select(p => p.Name)], v => PresetAsync(now, v)));
        foreach (var f in now.Features) all.Add(new(f.Id, f.State, f.States, v => Laptop(new { feature = f.Id, value = v })));
        if (now.Keyboard is { } k)
        {
            string N(int n) => n.ToString(CultureInfo.InvariantCulture);
            string[] Range(int from, int to) => [.. Enumerable.Range(from, to - from + 1).Select(N)];
            Entry Light(string id, int value, int from, int to, Func<int, object> fields) => new("keyboard_" + id, N(value), Range(from, to), v => Laptop(new { keyboard = fields(int.Parse(v, CultureInfo.InvariantCulture)) }));
            switch (k.Kind)
            {
                case "keys":
                    all.Add(Light("brightness", k.Brightness, 0, 9, n => new { brightness = n }));
                    all.Add(Light("profile", k.Profile, 1, 6, n => new { profile = n }));
                    if (k.Logo is { } logo) all.Add(new("keyboard_logo", logo ? "on" : "off", ["off", "on"], v => Laptop(new { keyboard = new { logo = v == "on" } })));
                    break;
                case "white": all.Add(Light("level", k.Level, 0, Math.Max(1, k.Levels), n => new { level = n })); break;
                case "zones": all.Add(Light("preset", k.Active, 0, 4, n => new { preset = n })); break;
            }
        }
        if (DisplayActions.Rates() is { } rates)
        {
            bool dynamic = DisplayActions.DynamicRateSupported();
            string[] values = [.. rates.Rates.Select(r => r.ToString(CultureInfo.InvariantCulture)), .. dynamic ? ["dynamic"] : Array.Empty<string>()];
            all.Add(new("refresh_rate", dynamic && DisplayActions.IsDynamicRateActive() ? "dynamic" : rates.Now.ToString(CultureInfo.InvariantCulture), values,
                v => Task.FromResult((v == "dynamic" ? DisplayActions.SetDynamicRate(true) : DisplayActions.SetRate(int.Parse(v, CultureInfo.InvariantCulture)), (string)null))));
        }
        return [.. all];
    }

    static async Task<(string, string)> Laptop(object fields) => Outcome(await LaptopClient.SetAsync(fields, CancellationToken.None));

    /// As the page's Apply: in Custom mode the preset is written to the laptop, else it is only chosen.
    static async Task<(string, string)> PresetAsync(LaptopInfo now, string name)
    {
        var p = now.Config.Presets.First(x => x.Name == name);
        bool live = now.Mode == "custom" && now.Holder == null;
        var answer = await LaptopClient.PresetAsync(live ? (object)new { action = "apply", id = p.Id, revision = p.Revision } : new { action = "choose", id = p.Id, revision = p.Revision, write = false }, CancellationToken.None);
        var (error, note) = Outcome(answer);
        if (error == null && live && answer.Info is { PresetFailed.Length: > 0 } after) return ("Written, except " + string.Join(", ", after.PresetFailed.Select(LaptopClient.LimitName)) + ".", null);
        return (error, error == null && !live ? "Chosen. It is written to the laptop in Custom mode." : note);
    }

    static (string Error, string Note) Outcome(LaptopAnswer answer) =>
        answer == null ? (LaptopClient.Pipe.LastError ?? "The hardware service did not answer.", null)
        : answer.NeedsRestart ? (null, "It applies after Windows restarts.")
        : answer.Done ? (null, null) : (answer.Message ?? "The laptop refused the change.", null);

    // --- the ambient lights, the warm screen and keep awake ---

    static async Task<int> LightsAsync(string name, string value, TextWriter output, TextWriter error)
    {
        AmbientControl[] all;
        try { all = await AmbientControls.ReadAsync(); }
        catch (InvalidOperationException ex) { return Say(error, ex.Message, Unavailable); }
        if (name == null)
        {
            foreach (var c in all) output.WriteLine($"{c.Name}\t{c.Value}\t{c.Takes}\t{c.Label}");
            return Done;
        }
        if (all.Length == 1 && !name.Equals(AmbientControls.Running, StringComparison.OrdinalIgnoreCase)) return Say(error, AmbientEnd.Is ? AmbientEnd.Said : AmbientClient.NotRunning, Unavailable);
        try
        {
            var one = AmbientControls.Find(all, name);
            if (value == null) return Say(output, one.Value, Done);
            var set = await AmbientControls.SetAsync(one, value);
            if (set.Wrong) return Say(error, set.Say, Refused);
            return Say(output, set.Now is { } now && now.Value != AmbientControl.Nothing ? now.Value : set.Say, Done); // as it is now, not as it was asked for
        }
        catch (ArgumentException ex) { return Say(error, ex.Message, Unknown); }
    }

    // --- automations ---

    static int ListAutomations(TextWriter output)
    {
        foreach (var i in AutomationStore.Read().Items) output.WriteLine($"{i.Id}\t{i.Name}");
        return Done;
    }

    static async Task<int> RunAutomationAsync(string name, TextWriter output, TextWriter error, CancellationToken cancel)
    {
        var items = AutomationStore.Read().Items;
        var matches = items.Where(i => i.Id == name).ToArray();
        if (matches.Length == 0) matches = items.Where(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) return Say(error, $"There is no automation \"{name}\".", Unknown);
        if (matches.Length > 1) return Say(error, $"More than one automation is named \"{name}\". Use its id: {string.Join(", ", matches.Select(i => i.Id))}", Unknown);
        var run = await AutomationRunner.RunByHandAsync(matches[0].Id, AutomationSteps.Of, AutomationHost.Notice, cancel, "the command line");
        if (run.Interrupted) return Say(error, "Stopped.", Refused);
        if (run.Failed.Length > 0) return Say(error, string.Join("\n", run.Failed), Refused);
        return Say(output, "Done", Done);
    }

    // --- the console ---

    /// The redirected stream, else the console Pathweft was started from; a program with a window has none by itself.
    internal static TextWriter Open(int which, string console)
    {
        IntPtr handle = GetStdHandle(which);
        if (handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) != 0)
            return new StreamWriter(which == -11 ? Console.OpenStandardOutput() : Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
        AttachConsole(-1); // fails when it is attached already, or there is none
        IntPtr opened = CreateFile(console, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (opened == new IntPtr(-1)) return TextWriter.Null;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int page = (int)GetConsoleOutputCP();
        return new StreamWriter(new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(opened, true), FileAccess.Write), page is 0 or 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(page)) { AutoFlush = true };
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr file);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int process);
    [DllImport("kernel32.dll")] static extern uint GetConsoleOutputCP();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
