// LN-12 (docs/LENOVO.md): per-key keyboard pipe requests (laptop_lights and write_profile).
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

internal sealed partial class LaptopControl
{
    private object Lights(JsonElement r)
    {
        Detect();
        if (has == null || keyboard?.Kind != "keys") throw new RequestException("This laptop has no per-key keyboard.");
        string get = Text(r, "get");
        switch (get)
        {
            case "map":
                var m = keyboard.Map();
                return new { ok = true, layout = m.Layout, keys = m.Keys, grid = m.Grid, extra = m.Extra, types = m.Types };
            case "profile":
                if (!r.TryGetProperty("profile", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out int profile) || profile is < 1 or > 6)
                    throw new RequestException("profile is 1 to 6");
                var (effects, revision) = keyboard.ReadProfile(profile);
                return new { ok = true, profile, effects = effects.Select(SpectrumEffects.ToJson).ToArray(), revision };
            case "active":
                return new { ok = true, profile = keyboard.ActiveProfile(), brightness = keyboard.Brightness() };
            case "state":
                return new { ok = true, colours = keyboard.ReadState() };
            default:
                throw new RequestException("get is map, profile, active or state");
        }
    }

    private string WriteBlocker()
    {
        Holder();
        return tools.FirstOrDefault(t => !string.Equals(t, "Lenovo Legion Toolkit", StringComparison.OrdinalIgnoreCase));
    }

    private (string, string) WriteKeyboardProfile(JsonElement wp)
    {
        if (keyboard?.Kind != "keys") throw new LaptopException("This laptop has no per-key keyboard.");
        if (WriteBlocker() is string blocker) throw new LaptopException($"{blocker} is running. Close it first.");
        if (!wp.TryGetProperty("profile", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out int profile) || profile is < 1 or > 6)
            throw new LaptopException("Profile is 1 to 6.");
        if (!wp.TryGetProperty("effects", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new LaptopException("effects must be a list.");
        var effects = list.EnumerateArray().Select(SpectrumEffects.Parse).ToArray();
        string revision = Text(wp, "revision");

        StopScreenIfRunning();
        var (_, _, mismatched) = keyboard.WriteProfile(profile, effects, revision);
        RefreshScreenWantedNow();

        if (mismatched.Length > 0)
        {
            string msg = "The keyboard did not take " + string.Join(", ", mismatched);
            log.Write("Laptop: " + msg + ".");
            return ("failed", msg);
        }
        log.Write($"Laptop: keyboard profile {profile} was written.");
        return ("applied", null);
    }
}
