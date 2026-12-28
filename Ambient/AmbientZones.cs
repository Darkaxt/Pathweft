// AMB-59 (docs/AMBILIGHT-PARITY.md, "Hardware"): the zones of a light of the OpenRGB program, and the requests about them and its driver.
// After OfficeHardware.h and OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

/// A part of a zone.
internal sealed record AmbientSegment(string Name, int First, int Count);

/// One zone. Resizable: its number of LEDs is set by hand, from Least to Most.
internal sealed record AmbientZone(int Index, string Name, string Kind, int First, int Count, int Least, int Most, bool Resizable, int Width, int Height, AmbientSegment[] Parts, JsonObject[] Modes, int Active, JsonNode Schema, JsonNode Configuration)
{
    const long SizeByHand = 1 << 0 | 1 << 1; // ZONE_FLAG_MANUALLY_CONFIGURABLE_SIZE and its _EFFECTS_ONLY
    static readonly string[] Kinds = ["Single", "Line", "Grid", "Ring", "Grid, closed sideways", "Grid, closed upwards", "Parts"];

    internal static AmbientZone Parse(JsonNode of, int at)
    {
        int Number(string key, int otherwise = 0) => (int)Math.Clamp(of.Whole(key, otherwise), int.MinValue, int.MaxValue);
        int type = Number("type", -1), index = Number("index", at);
        return new(index, of.Text("name") is { Length: > 0 } name ? name : $"Zone {index + 1}", type >= 0 && type < Kinds.Length ? Kinds[type] : "Not known", Number("first"), Number("count"), Number("min"), Number("max"),
            (of.Whole("flags", 0) & SizeByHand) != 0, Number("matrix_width"), Number("matrix_height"),
            [.. (of.At("segments") as JsonArray ?? []).Select(s => new AmbientSegment(s.Text("name") ?? "", (int)s.Whole("first", 0), (int)s.Whole("count", 0)))],
            [.. (of.At("modes") as JsonArray ?? []).OfType<JsonObject>()], Number("active_mode", -1), of.At("schema"), of.At("configuration"));
    }

    /// Its rows and columns, or nothing where it has none.
    internal string Grid => Width > 0 && Height > 0 ? $"{Width} \u00D7 {Height}" : "";
}

internal static class AmbientZoneRequests
{
    const string Mapped = "The light is in the light map, whose areas belong to its present size.";

    /// How many LEDs a zone has, for a light that is not in the light map.
    internal static async Task ResizeAsync(this AmbientClient client, AmbientOldLight light, AmbientZone zone, int count)
    {
        if (light.Mapped) throw new InvalidOperationException(Mapped);
        if (!zone.Resizable) throw new InvalidOperationException("The size of this zone is fixed.");
        if (count < zone.Least || count > zone.Most) throw new InvalidOperationException($"{zone.Name} takes {zone.Least} to {zone.Most} LEDs.");
        var request = AmbientHardwareRequests.For(await client.ThereAsync(light).ConfigureAwait(false), "resize");
        (request["zone"], request["count"]) = (zone.Index, count);
        await AmbientHardwareRequests.SendAsync(client, request).ConfigureAwait(false);
    }

    /// The options of the light, or of the zone of that number.
    internal static AmbientOptions Options(this AmbientOldLight light, int zone)
        => zone < 0 ? AmbientOptions.Read(light.Schema, light.Configuration) : light.Zones.FirstOrDefault(z => z.Index == zone) is { } one ? AmbientOptions.Read(one.Schema, one.Configuration) : null;

    /// AMB-62: sets only the chosen options, in what the light has by then. Seen: the value it was chosen on; wanted: the new values;
    /// zone: its number, or -1 for the light. All that were changed elsewhere meanwhile are said, and nothing is set.
    internal static async Task ChangeOptionsAsync(this AmbientClient client, AmbientOldLight light, int zone, (AmbientOption Option, JsonNode Seen)[] chosen, AmbientOptions wanted)
    {
        if (light.Mapped) throw new InvalidOperationException(Mapped);
        if (wanted.Wrong() is { } why) throw new InvalidOperationException(why);
        var there = await client.ThereAsync(light).ConfigureAwait(false);
        var now = there.Options(zone);
        AmbientOption In(AmbientOption option) => now is { Known: true } ? now.All.FirstOrDefault(o => o.Key == option.Key && JsonNode.DeepEquals(o.Schema, option.Schema)) : null;
        if (now is not { Known: true } || chosen.Any(c => In(c.Option) == null)) throw new AmbientChangedException("The light has other options now. Nothing was changed.", there, again: false);
        var other = chosen.Where(c => !AmbientOptions.Same(c.Seen, now.Value(In(c.Option)))).Select(c => c.Option).ToArray();
        if (other.Length > 0)
            throw new AmbientChangedException($"{string.Join(", ", other.Select(o => o.Name))} {(other.Length == 1 ? "was" : "were")} changed meanwhile. Nothing was changed.", there, [.. other.Select(o => (o.Key, now.Value(In(o))?.DeepClone()))]);
        foreach (var (option, _) in chosen) now.Set(In(option), wanted.Value(option));
        await client.ConfigureAsync(there, zone < 0 ? null : there.Zones.First(z => z.Index == zone), now).ConfigureAwait(false);
    }

    /// The driver's options, of the light or of one zone, for a light that is not in the light map.
    internal static Task ConfigureAsync(this AmbientClient client, AmbientOldLight light, AmbientZone zone, AmbientOptions options)
    {
        if (light.Mapped) throw new InvalidOperationException(Mapped);
        if (options.Wrong() is { } why) throw new InvalidOperationException(why);
        var request = AmbientHardwareRequests.For(light, "configuration");
        if (zone != null) request["zone"] = zone.Index;
        request["configuration"] = options.Values.DeepClone();
        return AmbientHardwareRequests.SendAsync(client, request);
    }
}
