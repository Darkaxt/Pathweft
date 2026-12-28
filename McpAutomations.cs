using System.IO;
using System.Text.Json;
using FileExplorer.Automations;

namespace FileExplorer;

// AUTO-08 (docs/AUTOMATION.md): automations through Pathweft's MCP. get_automations lists them; set_automation asks for one change or one
// run in the review window, and does nothing unless the owner presses Apply. A program's arguments are shown there and never answered.
internal static partial class McpTools
{
    static readonly string[] AutomationTools = ["get_automations", "set_automation"];

    static object AutomationDefinition(string name) => name switch
    {
        "get_automations" => new
        {
            name,
            description = "The owner's automations: whether automations are on, and each one's name, state, events, steps and last run. Changes nothing.",
            inputSchema = new { type = "object", properties = new { }, additionalProperties = false },
            annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true, openWorldHint = false }
        },
        "set_automation" => new
        {
            name,
            description = "Asks the owner to turn one automation on or off, or to run it once. Nothing happens unless the owner presses Apply in Pathweft's review window, which shows every step.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    automation = new { type = "string", maxLength = 200, description = "Its name or id from get_automations" },
                    action = new { type = "string", @enum = new[] { "on", "off", "run" } }
                },
                required = new[] { "automation", "action" },
                additionalProperties = false
            },
            annotations = new { readOnlyHint = false, destructiveHint = true, idempotentHint = false, openWorldHint = false }
        },
        _ => null
    };

    static async Task<object> QueryAutomation(string tool, JsonElement value, CancellationToken cancel)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid arguments");
        if (value.EnumerateObject().Select(x => x.Name).FirstOrDefault(x => tool == "get_automations" || x is not ("automation" or "action")) is { } unknown) throw new ArgumentException("Unknown argument: " + unknown);
        var contents = AutomationStore.Read();
        if (tool == "get_automations")
        {
            var runs = AutomationRuns.Read();
            return new { on = contents.On, automations = contents.Items.Select(i => AutomationView(i, runs.GetValueOrDefault(i.Id))).ToArray() };
        }
        var arguments = new Arguments(value);
        string which = arguments.Text("automation", max: 200) ?? throw new ArgumentException("Give automation."), action = arguments.Text("action", max: 10);
        if (action is not ("on" or "off" or "run")) throw new ArgumentException("action must be one of on, off, run");
        var matches = contents.Items.Where(i => i.Id == which).ToArray();
        if (matches.Length == 0) matches = contents.Items.Where(i => string.Equals(i.Name, which, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) throw new ArgumentException("automation must be one of " + string.Join(", ", contents.Items.Select(i => i.Name)));
        if (matches.Length > 1) throw new ArgumentException($"More than one automation is named \"{which}\". Give its id: {string.Join(", ", matches.Select(i => i.Id))}.");
        var item = matches[0];
        if (action != "run" && item.ByHand) throw new ArgumentException("This one has no events: it only runs when it is started.");
        if (action != "run" && item.Enabled == (action == "on")) return McpReview.Answer("Nothing to change", "It is already " + action + ".", new[] { item.Name }, null);

        string[] rows = AutomationReview(item, action);
        string[] shown = [rows[0]];
        var (outcome, timedOut) = await McpReview.Show(token => DownloadChangeWindow.Ask("Automations — Pathweft", action == "run" ? "Run this automation?" : "Change this automation?", rows, async _ =>
        {
            try
            {
                if (action == "run")
                {
                    if (AutomationStore.Read().Items.FirstOrDefault(i => i.Id == item.Id) is not { } still || !AutomationReview(still, action).SequenceEqual(rows)) return new("Not applied", "The automation was changed meanwhile.", null);
                    var run = await AutomationRunner.RunByHandAsync(item.Id, AutomationSteps.Of, AutomationHost.Notice, token, "an agent");
                    return new(run.Failed.Length > 0 ? "Partly applied" : "Confirmed", run.Failed.Length > 0 ? string.Join(" ", run.Failed) : "It ran.", AutomationView(item, run));
                }
                // Read again: the owner may have changed the list while this waited.
                var now = AutomationStore.Read();
                var there = now.Items.FirstOrDefault(i => i.Id == item.Id);
                if (there == null) return new("Not applied", "The automation is no longer there.", null);
                if (!AutomationReview(there, action).SequenceEqual(rows)) return new("Not applied", "The automation was changed meanwhile.", null);
                var changed = there with { Enabled = action == "on" };
                AutomationStore.Write(now with { Items = [.. now.Items.Select(i => i.Id == item.Id ? changed : i)] });
                await AutomationHost.SettleHelperAsync();
                return new("Confirmed", now.On ? "Saved." : "Saved. Automations as a whole are off in Settings, so it does not run yet.", AutomationView(changed, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException) { return new("Unknown", ex.Message, null); }
        }, token), cancel);
        return outcome == null ? McpReview.Answer("Declined", Unanswered(timedOut, cancel), shown, null) : McpReview.Answer(outcome.State, outcome.Detail, shown, outcome.After);
    }

    /// What the owner sees before Apply, with a program's whole command line; only the first line goes back to the agent.
    internal static string[] AutomationReview(AutomationItem item, string action) =>
        [(action switch { "on" => "Turn on: ", "off" => "Turn off: ", _ => "Run now: " }) + item.Name, "When: " + AutomationText.OfEvents(item), .. ReviewSteps(item, [item.Id])];

    /// The steps of an automation it runs are shown under it, so no command line stays unseen.
    static IEnumerable<string> ReviewSteps(AutomationItem item, HashSet<string> shown)
    {
        foreach (var s in item.Steps)
        {
            yield return AutomationText.OfStep(s) + AutomationText.CommandLine(s);
            if (s.Kind == "automation.run" && shown.Add(s["automation"] ?? "") && AutomationStore.Read().Items.FirstOrDefault(i => i.Id == s["automation"]) is { } other)
                foreach (string inner in ReviewSteps(other, shown)) yield return "    " + inner;
        }
    }

    internal static object AutomationView(AutomationItem i, AutomationOutcome last) => new
    {
        id = i.Id, name = i.Name, on = i.ByHand ? (bool?)null : i.Enabled, when = AutomationText.OfEvents(i), steps = i.Steps.Select(AutomationText.Told).ToArray(),
        last_run = last == null ? null : new { started = last.Started, ended = last.Ended, by = last.By, interrupted = last.Interrupted, failed = last.Failed }
    };
}
