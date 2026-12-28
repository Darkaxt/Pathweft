using System.Globalization;
using System.Text.Json;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-63 (docs/AMBILIGHT-PARITY.md): the ambient lights, the warm screen and keep awake through Pathweft's MCP. get_lights reads them; set_lights
// asks for one change in the review window DL-08 uses, and changes nothing unless the owner presses Apply.
internal static partial class McpTools
{
    static readonly string[] LightsTools = ["get_lights", "set_lights"];
    const string NotTold = "not told to agents";
    const int MostLightsValue = 2000;

    static object LightsDefinition(string name) => name switch
    {
        "get_lights" => new
        {
            name,
            description = "The ambient lights that follow the screen, the warm screen at night and keep awake: every control by name, with its value now and what it takes: the lights on or off, levels, each light's own level and effect, profiles, how the colours are made, the screen's warmth and times, and how long the PC stays awake. Reads only.",
            inputSchema = new { type = "object", properties = new { }, additionalProperties = false },
            annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true, openWorldHint = false }
        },
        "set_lights" => new
        {
            name,
            description = "Asks the owner for one change to the ambient lights, the warm screen or keep awake: a name from get_lights and one of the values it takes. Pathweft shows the change in its review window; nothing changes unless the owner presses Apply.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string", maxLength = 300, description = "A control's name from get_lights" },
                    value = new { type = "string", maxLength = MostLightsValue, description = "A value it takes, like off, 60 or 2026-12-31 23:30" }
                },
                required = new[] { "name", "value" },
                additionalProperties = false
            },
            annotations = new { readOnlyHint = false, destructiveHint = true, idempotentHint = false, openWorldHint = false }
        },
        _ => null
    };

    static async Task<object> QueryLights(string tool, JsonElement value, CancellationToken cancel)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid arguments");
        if (value.EnumerateObject().Select(x => x.Name).FirstOrDefault(x => tool == "get_lights" || x is not ("name" or "value")) is { } unknown) throw new ArgumentException("Unknown argument: " + unknown);
        var all = await AmbientControls.ReadAsync();
        if (tool == "get_lights") return LightsView(all);
        var arguments = new Arguments(value);
        var control = AmbientControls.Find(all, arguments.Text("name", max: 300) ?? throw new ArgumentException("Give name."));
        string wanted = arguments.Text("value", max: MostLightsValue) ?? throw new ArgumentException("Give value."); // as it is: a driver's text may begin or end with a space, or be empty
        var change = control.Plan(wanted);
        string row = LightsRow(control, wanted);
        // only of what is stored; and that a private value is the one asked about would tell it
        if (NothingToDo(control, wanted)) return McpReview.Answer("Nothing to change", "It is already so.", new[] { row }, null);
        var (outcome, timedOut) = await McpReview.Show(token => AskLights(control, wanted, change, token), cancel);
        return outcome == null ? McpReview.Answer("Declined", Unanswered(timedOut, cancel), new[] { row }, null) : McpReview.Answer(outcome.State, outcome.Detail, new[] { row }, outcome.After);
    }

    internal static object LightsView(AmbientControl[] all) => new
    {
        running = all.Length > 1,
        controls = all.Select(c => new { name = c.Name, label = c.Label, value = Told(c), takes = c.Takes }).ToArray()
    };

    internal static bool NothingToDo(AmbientControl c, string wanted) => c is { Settled: true, Private: false } && AmbientControls.Is(c, wanted);
    static string Told(AmbientControl c) => c.Private ? NotTold : c.Value;
    static string LightsRow(AmbientControl c, string wanted)
    {
        if (wanted != wanted.Trim() || wanted == "") wanted = $"\u201C{wanted}\u201D"; // to be seen
        return Told(c) == AmbientControl.Nothing ? $"{c.Label}: {wanted}" : $"{c.Label}: {Told(c)} \u2192 {wanted}";
    }

    internal static Task<DownloadChangeWindow.Outcome> AskLights(AmbientControl control, string wanted, Func<Task> change, CancellationToken cancel) =>
        DownloadChangeWindow.Ask("Change the lights — Pathweft", "Change the ambient lights?", [LightsRow(control, wanted)], async _ =>
        {
            AmbientControls.Outcome done;
            try { done = await AmbientControls.SetAsync(control, wanted, change); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return new("Not applied", error.Message, null); }
            object after = done.Now == null ? null : new { name = done.Now.Name, value = Told(done.Now) };
            // whether a private value is the one that was asked for is not told either
            return done.Now is { Private: true } ? new("Accepted", AmbientControls.Outcome.Taken + ".", after) : new(done.Held ? "Confirmed" : "Accepted", done.Say, after);
        }, cancel);
}
