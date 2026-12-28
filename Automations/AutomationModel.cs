using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace FileExplorer.Automations;

// AUTO-01 (docs/AUTOMATION.md): what an automation is, its file, and the contract between events, steps and the runner. After Lenovo
// Legion Toolkit's LenovoLegionToolkit.Lib.Automation (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).

/// One event or step: its kind and its choices as text, so what a newer version wrote is kept and written back unchanged.
internal sealed record AutomationPart(string Kind, Dictionary<string, string> Options = null)
{
    internal string this[string option] => Options != null && Options.TryGetValue(option, out var v) ? v : null;
    internal int Number(string option, int fallback) => int.TryParse(this[option], out int n) ? n : fallback;
    internal string[] List(string option) => (this[option] ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// All: every event's condition must hold at that moment; otherwise any one of them starts it. Without events it is run by hand.
internal sealed record AutomationItem(string Id, string Name, bool Enabled, bool All, bool AtSignIn, bool InMenu, AutomationPart[] Events, AutomationPart[] Steps)
{
    [JsonIgnore] internal bool ByHand => Events.Length == 0;
    internal static AutomationItem New(string name) => new(Guid.NewGuid().ToString("N")[..12], name, false, false, false, false, [], []);
}

/// What a choice of an event or step is, so the editor can show it with Pathweft's own controls.
internal enum AutomationInput { Choice, Number, Time, Days, Text, Program, Programs, SoundFile, LightFile, Device, Networks, Automation }

/// Choices is asked when the editor opens (the laptop's modes, the display's rates); Unit stands behind a number.
internal sealed record AutomationOption(string Id, string Name, AutomationInput Input, Func<(string Id, string Name)[]> Choices = null, string Fallback = null, int Min = 0, int Max = 0, string Unit = null)
{
    /// Where what is typed counts as it is, with its spaces: whether nothing but spaces, or nothing at all, is a value too beside the other choices.
    internal Func<AutomationPart, bool> Blank { get; init; }
}

/// Available: whether this PC has it; what is not available is not offered. Text describes a filled-in part in one line.
internal sealed record AutomationEventKind(string Id, string Group, string Name, AutomationOption[] Options, Func<bool> Available, Func<AutomationPart, string> Text);

/// Disturbs: marked when it would run at sign-in with nobody watching (AUTO-06).
internal sealed record AutomationStepKind(string Id, string Group, string Name, AutomationOption[] Options, Func<bool> Available, Func<AutomationPart, string> Text, bool Disturbs,
    Func<AutomationPart, AutomationRun, CancellationToken, Task<string>> RunAsync);

/// The run a step belongs to. A step answers null when done, else in one sentence why not.
internal sealed record AutomationRun(AutomationItem Item, string StartedBy, Action<string> Notice, Func<string, CancellationToken, Task<string>> RunOther)
{
    /// What the last awaited program without a window wrote, for a later notice (MOVE-05, the toolkit's $RUN_OUTPUT$).
    internal string Output { get; set; } = "";
}

/// Something happened: the kind of event and what it was about (percent, mode, program, network, device).
internal sealed record AutomationSignal(string Kind, Dictionary<string, string> About = null)
{
    internal string this[string name] => About != null && About.TryGetValue(name, out var v) ? v : null;
}

/// A source of events. Started only while an enabled automation needs one of its kinds, with exactly those events; it raises from any thread.
internal interface IAutomationSource : IDisposable
{
    string[] Kinds { get; }
    void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise);
    /// Whether this signal is the one the event waits for (its percentage crossed, its program, its network).
    bool Matches(AutomationPart wanted, AutomationSignal signal);
    /// Whether the event's condition is true now, for All and for "Also at sign-in when it already applies"; null when it is only a moment (resume).
    bool? Holds(AutomationPart wanted);
}

/// automations.json: read whole, written whole; the helper and the window each read it again when it changed.
internal static class AutomationStore
{
    internal sealed record Contents(bool On, AutomationItem[] Items);

    internal const int MaxItems = 200;
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    internal static string FilePath => Path.Combine(Settings.Dir, "automations.json");

    /// Damaged: the copy kept beside it; the file itself then counts as empty.
    internal static Contents Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(false, []); }
        try
        {
            var c = JsonSerializer.Deserialize<Contents>(text, Format);
            if (c?.Items != null && c.Items.All(i => i is { Id.Length: > 0, Name: not null, Events: not null, Steps: not null } && i.Events.Concat(i.Steps).All(p => p?.Kind != null)) && c.Items.Select(i => i.Id).Distinct().Count() == c.Items.Length) return c;
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath)) File.Copy(FilePath, damaged, overwrite: true); // once per damaged file
        return new(false, []);
    }

    internal static Contents Read() => Read(out _);

    internal static void Write(Contents contents)
    {
        if (contents.Items.Length > MaxItems) throw new InvalidOperationException($"No more than {MaxItems} automations are kept.");
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(contents, Format));
        File.Move(partial, FilePath, overwrite: true);
    }
}
