using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Ambient;

namespace FileExplorer.Automations;

// AMB-63 (docs/AMBILIGHT-PARITY.md): the steps for the ambient lights, the warm screen and keep awake.
internal static class AutomationLights
{
    static AmbientControl[] Known => AutomationDevices.Lights;
    static bool Answers() => Known.Length > 1;

    internal static AutomationStepKind[] Kinds() =>
    [
        new("lights.turn", "Lights", "Ambient lights",
            [new("do", "Do", AutomationInput.Choice, () => [.. Turns, ("start", AmbientEnd.Start), ("end", AmbientEnd.End)], "on")],
            () => Answers() || AmbientEnd.Is,
            p => p["do"] is "start" ? AmbientEnd.Start : p["do"] is "end" ? AmbientEnd.End : "Ambient lights: " + Lower(NameOf(Turns, p["do"])),
            false, (p, run, _) => p["do"] is "start" or "end" ? SetAsync(run, AmbientControls.Running, p["do"] == "start" ? "on" : "off") : SetAsync(run, "lights", p["do"])),

        new("lights.level", "Lights", "Level of the lights",
            [new("light", "Light", AutomationInput.Choice, Levels, "level"), new("level", "Level", AutomationInput.Number, null, "50", 0, 100, "%")],
            Answers,
            p => $"{(p["light"] is null or "level" ? "All lights" : NameOf(Levels(), p["light"]))} to {p.Number("level", 50)}%",
            false, (p, run, _) => SetAsync(run, p["light"] ?? "level", p["level"] ?? "50")),

        Listed("lights.ready", "Ready-made light values", "ready_made", "Values"),
        Listed("lights.profile", "Profile of the lights' effects", "profile", "Profile"),

        new("lights.screen", "Lights", "Warm screen",
            [new("do", "Do", AutomationInput.Choice, () => Turns, "on")],
            Answers, p => "Warm screen: " + Lower(NameOf(Turns, p["do"])), false, (p, run, _) => SetAsync(run, "warm_screen", p["do"])),

        new("lights.awake", "Lights", "Keep awake",
            [new("do", "Do", AutomationInput.Choice, Awake, "automatic"), new("time", "Time, like 90, 1:30 or until 23:30", AutomationInput.Text)],
            Answers, p => "Keep the PC awake: " + (p["do"] == Typed ? p["time"] : Lower(AwakeName(p["do"]))), false, (p, run, _) => SetAsync(run, "awake", p["do"] == Typed ? p["time"] : p["do"])),

        new("lights.set", "Lights", "Another light setting",
            [new("name", "Setting", AutomationInput.Choice, Others), new("value", "Value", AutomationInput.Text) { Blank = TakesBlank }],
            Answers, p => $"{LabelOf(p["name"])}: {p["value"]}", false, (p, run, _) => SetAsync(run, p["name"], p["value"])),
    ];

    /// A text of a light's driver can be empty. Of a light that is not there now it is not known.
    static bool TakesBlank(AutomationPart part)
    {
        if (Known.FirstOrDefault(c => c.Name == part["name"]) is not { } control) return part["name"]?.StartsWith("option.", StringComparison.Ordinal) == true;
        try { return control.Plan(part["value"] ?? "") != null; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }

    static AutomationStepKind Listed(string id, string name, string control, string option) => new(id, "Lights", name,
        [new("name", option, AutomationInput.Choice, () => [.. ChoicesOf(control).Select(c => (c, c))])],
        () => ChoicesOf(control).Length > 0, p => $"{name}: {p["name"]}", false, (p, run, _) => SetAsync(run, control, p["name"]));

    static string[] ChoicesOf(string control) => Known.FirstOrDefault(c => c.Name == control)?.Choices ?? [];

    static readonly (string Id, string Name)[] Lengths = [.. AmbientPage.PauseMinutes.Select(m => (m.ToString(CultureInfo.InvariantCulture), AmbientPage.Span(m)))];
    static readonly (string Id, string Name)[] Turns = [("on", "On"), ("off", "Off"), ("toggle", "On or off, whichever it is not"), ("sunrise", "Off until sunrise"), .. Lengths.Select(l => (l.Id, "Off " + Lower(l.Name)))];

    /// The times are those of the page, which can be changed there.
    const string Typed = "time";
    static (string Id, string Name)[] Awake() => [("automatic", "While a program fills the screen"), ("always", "Always"), ("off", "Off"),
        .. (Known.FirstOrDefault(c => c.Name == "awake")?.Lengths ?? []).Select(l => (l.Value, "For " + l.Name)), (Typed, "For or until the time below")];
    static string AwakeName(string id) => Awake().FirstOrDefault(c => c.Id == id).Name ?? (AmbientSettings.Interval(id ?? "") is { } span ? "For " + span.Label : id ?? "");

    internal static string LabelOf(string name) => Known.FirstOrDefault(c => c.Name == name)?.Label ?? name;

    static (string Id, string Name)[] Levels() => [("level", "All lights"), .. Known.Where(c => c.Name.StartsWith("level.", StringComparison.Ordinal)).Select(c => (c.Name, c.Alias["level.".Length..]))];

    /// What has no step of its own.
    static (string Id, string Name)[] Others() => [.. Known.Where(c => c.Takes != "" && c.Name is not (AmbientControls.Running or "lights" or "level" or "ready_made" or "profile" or "warm_screen" or "awake")
        && !c.Name.StartsWith("level.", StringComparison.Ordinal)).Select(c => (c.Name, $"{c.Label} ({(c.Takes.Length > 80 ? c.Takes[..80] + "…" : c.Takes)})"))];

    static string NameOf((string Id, string Name)[] all, string id) => all.FirstOrDefault(c => c.Id == id).Name ?? id ?? "";
    static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    /// Null when done, else why not.
    static async Task<string> SetAsync(AutomationRun run, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Choose a setting of the lights.";
        try
        {
#if DEBUG
            if (AutomationSteps.CallsForVerification is { } calls)
            {
                AmbientControls.Find(Known, name).Plan(value ?? "");
                calls.Add($"lights {name} {value}");
                return null;
            }
#endif
            var control = AmbientControls.Find(await AmbientControls.ReadAsync().ConfigureAwait(false), name);
            var set = await AmbientControls.SetAsync(control, value ?? "").ConfigureAwait(false);
            if (set.Wrong) return $"{control.Label}: {set.Say}";
            if (set.Now == null) run?.Notice($"{control.Label}: {set.Say}");
            return null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return error.Message; }
    }
}
