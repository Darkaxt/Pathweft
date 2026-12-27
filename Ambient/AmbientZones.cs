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
    internal static Task ResizeAsync(this AmbientClient client, AmbientOldLight light, AmbientZone zone, int count)
    {
        if (light.Mapped) throw new InvalidOperationException(Mapped);
        if (!zone.Resizable) throw new InvalidOperationException("The size of this zone is fixed.");
        if (count < zone.Least || count > zone.Most) throw new InvalidOperationException($"{zone.Name} takes {zone.Least} to {zone.Most} LEDs.");
        var request = AmbientHardwareRequests.For(light, "resize");
        (request["zone"], request["count"]) = (zone.Index, count);
        return AmbientHardwareRequests.SendAsync(client, request);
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
