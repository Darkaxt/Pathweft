// AMB-23, AMB-28 (docs/AMBILIGHT.md): the light engine's answers about a light's own effects and about lights on the network, and
// the effects as Pathweft's effect dialog knows them.
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// Kinds: null while the light has not told them yet. Busy: a chosen effect is on its way.
internal sealed record AmbientEffects(bool Online, LightEffectKind[] Kinds, JsonNode Chosen, bool Busy, string Error)
{
    static readonly (string Id, string Name)[] Directions =
        [("right", "Left to right"), ("left", "Right to left"), ("down", "Top to bottom"), ("up", "Bottom to top"), ("out", "From the middle"), ("in", "To the middle")];

    internal static AmbientEffects Parse(JsonNode root) => new(root.Yes("online"), root.At("effects") is JsonArray all ? [.. all.Where(e => e.Text("id") is { Length: > 0 }).Select(Kind)] : null,
        root.At("chosen"), root.Yes("busy"), root.Text("error"));

    static LightEffectKind Kind(JsonNode of)
    {
        var directions = (of.At("directions") as JsonArray ?? []).Select(d => (string)d).Select(id => Directions.FirstOrDefault(d => d.Id == id) is { Id: not null } known ? known : (id, id)).ToArray();
        return new(of.Text("id"), of.Text("name") ?? of.Text("id"), of.Whole("colours", 0) switch { <= 0 => LightColours.None, 1 => LightColours.One, _ => LightColours.Two },
            Speed: of.Yes("speed"), Directions: directions.Length == 0 ? null : directions, Random: of.Yes("random"), Brightness: (int)Math.Clamp(of.Whole("brightness", 0), 0, 100));
    }

    /// The stored choice as the dialog begins with it, or null.
    internal static LightEffectChoice Choice(JsonNode of) => of.Text("id") is not { Length: > 0 } id ? null
        : new(id, (int)of.Whole("speed", 2), of.Text("direction") is { Length: > 0 } way ? way : null, Colours(of), Colours(of).Length == 0, false, (int)of.Whole("brightness", 0));

    static string[] Colours(JsonNode of) => [.. (of.At("colours") as JsonArray ?? []).Select(c => (string)c)];

    internal static JsonObject Write(LightEffectChoice choice) => new()
    {
        ["id"] = choice.Type, ["speed"] = choice.Speed == 0 ? 2 : choice.Speed, ["brightness"] = choice.Brightness, ["direction"] = choice.Direction ?? "",
        ["colours"] = new JsonArray([.. (choice.Colours ?? []).Select(c => (JsonNode)c)]),
    };
}

/// A light the network search has met.
internal sealed record AmbientFound(string Kind, string Address, string Model, bool Usable, bool Added)
{
    internal static AmbientFound[] Parse(JsonNode root) => [.. (root.At("found") as JsonArray ?? []).Where(f => f.Text("address") is { Length: > 0 })
        .Select(f => new AmbientFound(f.Text("kind") ?? "", f.Text("address"), f.Text("model") ?? "", f.Yes("usable"), f.Yes("added")))];

    internal static string KindName(string kind) => kind switch { "govee" => "Govee", "nanoleaf" => "Nanoleaf", _ => kind };
    internal string Say => (KindName(Kind) + " " + Model).Trim();
}
