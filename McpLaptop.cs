using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-10 (docs/LENOVO.md): the laptop's controls through Pathweft's MCP. get_laptop reads laptop_status; set_laptop asks for one change in
// the review window DL-08 uses, and changes nothing unless the owner presses Apply. No model, machine type or serial is given.
internal static partial class McpTools
{
    static readonly string[] LaptopTools = ["get_laptop", "set_laptop"];
    static readonly string[] LaptopArguments = ["mode", "switch", "value", "preset"];

    static object LaptopDefinition(string name) => name switch
    {
        "get_laptop" => new
        {
            name,
            description = "A Lenovo gaming laptop's own controls from the Pathweft hardware service: the power mode and the ones it has, the power source, each device switch with its state and choices (charging, graphics mode, overdrive, locks, lights), the Custom presets with their limits, and other tools that control the same hardware and are running. supported is false on any other PC. Read-only.",
            inputSchema = new { type = "object", properties = new { }, additionalProperties = false },
            annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true, openWorldHint = false }
        },
        "set_laptop" => new
        {
            name,
            description = "Asks the owner for one change to the laptop: mode (a power mode from get_laptop), switch with value (a device switch and one of its choices), or preset (a Custom preset by name, which is chosen and, in Custom mode, written to the laptop). Pathweft shows its own review window; nothing changes until Apply. A graphics mode can need a restart, which the owner does.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    mode = new { type = "string", maxLength = 20, description = "quiet, balance, performance, extreme or custom, as listed in modes" },
                    @switch = new { type = "string", maxLength = 40, description = "A switch id from get_laptop" },
                    value = new { type = "string", maxLength = 20, description = "One of that switch's states" },
                    preset = new { type = "string", maxLength = 60, description = "A Custom preset's name" }
                },
                additionalProperties = false
            },
            annotations = new { readOnlyHint = false, destructiveHint = true, idempotentHint = false, openWorldHint = false }
        },
        _ => null
    };

    static async Task<object> QueryLaptop(string tool, JsonElement value, CancellationToken cancel)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid arguments");
        if (value.EnumerateObject().Select(x => x.Name).FirstOrDefault(x => tool == "get_laptop" || !LaptopArguments.Contains(x)) is { } unknown) throw new ArgumentException("Unknown argument: " + unknown);
        var now = await LaptopClient.StatusAsync(cancel, fresh: true) ?? throw new InvalidOperationException(LaptopClient.Pipe.LastError ?? "The Pathweft hardware service is not running");
        return tool == "get_laptop" ? LaptopView(now) : await SetLaptop(new Arguments(value), now, cancel);
    }

    static object LaptopView(LaptopInfo l) => !l.Supported ? new { supported = false, status = l.Error ?? "This PC has no Lenovo laptop controls." } : new
    {
        supported = true,
        mode = l.Mode, modes = l.Modes, power_source = l.Source, other_tools = l.Tools,
        switches = l.Features.Select(f => new { id = f.Id, name = LaptopClient.Of(f.Id)?.Name ?? f.Id, state = f.State, states = f.States, restart_pending = f.Restart }).ToArray(),
        presets = l.Config.Presets.Select(p => new { name = p.Name, chosen = p.Id == l.Config.ActivePreset?.Id, limits = p.Values, fan_table = p.FanTable, full_speed = p.FullSpeed }).ToArray(),
        preset_state = l.PresetState, preset_failed = l.PresetFailed, preset_unverified = l.PresetUnverified ?? [], keep_preset = l.Config.KeepPreset, allow_on_battery = l.Config.AllowOnBattery,
        limits = l.Limits.Select(x => new { id = x.Id, name = LaptopClient.LimitName(x.Id), value = x.Value, min = x.Steps.Length > 0 ? x.Steps[0] : x.Min, max = x.Steps.Length > 0 ? x.Steps[^1] : x.Max }).ToArray(),
        last_error = l.Error
    };

    static async Task<object> SetLaptop(Arguments arguments, LaptopInfo now, CancellationToken cancel)
    {
        if (!now.Supported) throw new InvalidOperationException(now.Error ?? "This PC has no Lenovo laptop controls.");
        string mode = arguments.Text("mode", max: 20), id = arguments.Text("switch", max: 40), value = arguments.Text("value", max: 20), preset = arguments.Text("preset", max: 60);
        if (new[] { mode, id, preset }.Count(x => x != null) != 1 || (id == null) != (value == null)) throw new ArgumentException("Give mode, or switch with value, or preset.");
        string setting, before, after;
        Func<Task<LaptopAnswer>> send;
        Func<LaptopInfo, bool> done;
        bool wroteHardware = true;
        if (mode != null)
        {
            if (!now.Modes.Contains(mode)) throw new ArgumentException("mode must be one of " + string.Join(", ", now.Modes));
            (setting, before, after) = ("Power mode", LaptopClient.ModeName(now.Mode), LaptopClient.ModeName(mode));
            send = () => LaptopClient.SetAsync(new { mode }, CancellationToken.None);
            done = l => l.Mode == mode;
        }
        else if (id != null)
        {
            var f = now.Feature(id) ?? throw new ArgumentException("switch must be one of " + string.Join(", ", now.Features.Select(x => x.Id)));
            if (!f.States.Contains(value)) throw new ArgumentException("value must be one of " + string.Join(", ", f.States));
            (setting, before, after) = (LaptopClient.Of(id)?.Name ?? id, LaptopClient.StateName(id, f.State), LaptopClient.StateName(id, value));
            send = () => LaptopClient.SetAsync(new { feature = id, value }, CancellationToken.None);
            done = l => l.Feature(id)?.State == value;
        }
        else
        {
            var matches = now.Config.Presets.Where(x => string.Equals(x.Name, preset, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) throw new ArgumentException("preset must be one of " + string.Join(", ", now.Config.Presets.Select(x => x.Name)));
            if (matches.Length > 1) throw new ArgumentException($"More than one preset is named \"{preset}\" (ids: {string.Join(", ", matches.Select(x => x.Id))}). Rename one first.");
            var p = matches[0];
            bool live = now.Mode == "custom" && now.Holder == null;
            wroteHardware = live;
            (setting, before, after) = (live ? "Custom preset, written to the laptop" : "Custom preset", now.Config.ActivePreset?.Name ?? "none", p.Name);
            send = () => LaptopClient.PresetAsync(live
                ? (object)new { action = "apply", id = p.Id, revision = p.Revision }
                : new { action = "choose", id = p.Id, revision = p.Revision, write = false }, CancellationToken.None);
            done = l => l.Config.Active == p.Id && (!live || l.PresetState == "applied");
            if (live) before += now.PresetState == "applied" ? " (in the laptop)" : " (not in the laptop)";
        }
        string row = $"{setting}: {before} → {after}";
        if (before == after) return McpReview.Answer("Nothing to change", "The laptop is already set like this.", new[] { row }, null);
        var (outcome, timedOut) = await McpReview.Show(token => DownloadChangeWindow.Ask("Change the laptop — Pathweft", "Change the laptop's settings?", [row], async _ =>
        {
            try
            {
                var answer = await send();
                if (answer == null) return new("Unknown", LaptopClient.Pipe.LastError ?? "The hardware service did not answer.", null);
                var l = answer.Info ?? await LaptopClient.StatusAsync(CancellationToken.None, fresh: true);
                object state = l is { Supported: true } ? new { mode = l.Mode, switches = l.Features.ToDictionary(f => f.Id, f => f.State), preset = l.Config.ActivePreset?.Name, preset_state = l.PresetState, preset_failed = l.PresetFailed, preset_unverified = l.PresetUnverified ?? [] } : null;
                if (answer.NeedsRestart) return new("Accepted", "The change applies after a restart, which the owner does.", state);
                if (!answer.Done)
                {
                    if (answer.Outcome == "failed" && l?.PresetState == "partial" && l.PresetFailed.Length > 0)
                        return new("Partly applied", "In the laptop, except " + string.Join(", ", l.PresetFailed.Select(LaptopClient.LimitName)) + ".", state);
                    return new(answer.Outcome == "failed" && l?.PresetState == "partial" ? "Partly applied" : "Not applied", answer.Message ?? "The laptop refused the change.", state);
                }
                if (preset != null && !wroteHardware)
                    return new("Confirmed", "Saved as the active Custom preset.", state);
                if (preset != null && l?.PresetState == "partial")
                {
                    if (l.PresetFailed.Length > 0) return new("Partly applied", "In the laptop, except " + string.Join(", ", l.PresetFailed.Select(LaptopClient.LimitName)) + ".", state);
                    if (l.PresetUnverified is { Length: > 0 } unv) return new("Accepted", "Set; " + string.Join(", ", unv.Select(LaptopClient.LimitName)) + " could not be checked.", state);
                }
                return l is { Supported: true } && done(l) ? new("Confirmed", answer.Message ?? (preset != null ? "In the laptop." : "Read back from the laptop."), state) : new("Accepted", "The laptop took the change; it could not be read back.", state);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { return new("Unknown", ex.Message, null); }
        }, token), cancel);
        return outcome == null ? McpReview.Answer("Declined", Unanswered(timedOut, cancel), new[] { row }, null) : McpReview.Answer(outcome.State, outcome.Detail, new[] { row }, outcome.After);
    }
}
