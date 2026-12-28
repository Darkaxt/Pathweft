// AMB-23, AMB-28 (docs/AMBILIGHT.md), AMB-45 (docs/AMBILIGHT-PARITY.md): the light engine's answers about a light's own effects and about lights on the network, and
// the effects as Pathweft's effect dialog knows them.
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// Kinds: null while the light has not told them yet. Busy: a chosen effect is on its way.
internal sealed record AmbientEffects(bool Online, LightEffectKind[] Kinds, JsonNode Chosen, bool Busy, string Error)
{
    internal const string EachLed = "A colour for each LED";

    /// Of both light programs; the words for a direction are the same whichever answers.
    static readonly (string Id, string Name)[] Directions =
        [("right", "Left to right"), ("left", "Right to left"), ("down", "Top to bottom"), ("up", "Bottom to top"), ("out", "From the middle"), ("in", "To the middle"),
         ("horizontal", "Horizontal"), ("vertical", "Vertical"), ("up_left", "To the upper left"), ("up_right", "To the upper right"), ("down_left", "To the lower left"), ("down_right", "To the lower right")];

    internal static (string Id, string Name) Direction(string id) => Directions.FirstOrDefault(d => d.Id == id) is { Id: not null } known ? known : (id, id);

    internal static AmbientEffects Parse(JsonNode root) => new(root.Yes("online"), KindsOf(root.At("effects")),
        root.At("chosen"), root.Yes("busy"), root.Text("error"));

    internal static LightEffectKind[] KindsOf(JsonNode of) => of is JsonArray all ? [.. all.Where(e => e.Text("id") is { Length: > 0 }).Select(Kind)] : null;

    static LightEffectKind Kind(JsonNode of)
    {
        var directions = Texts(of, "directions").Select(Direction).ToArray();
        int colours = (int)Math.Clamp(of.Whole("colours", 0), 0, 1000);
        return new(of.Text("id"), of.Text("name") ?? of.Text("id"), colours switch { 0 => LightColours.None, 1 => LightColours.One, _ => LightColours.Exactly },
            Speed: of.Yes("speed"), Directions: directions.Length == 0 ? null : directions, Random: of.Yes("random"), Brightness: (int)Math.Clamp(of.Whole("brightness", 0), 0, 100),
            Speeds: (int)Math.Clamp(of.Whole("speeds", 0), 0, 1_000_000), Count: colours, Leds: (int)Math.Clamp(of.Whole("leds", 0), 0, 100_000));
    }

    /// The stored choice as the dialog begins with it, or null.
    internal static LightEffectChoice Choice(JsonNode of) => of.Text("id") is not { Length: > 0 } id ? null
        : new(id, (int)Math.Clamp(of.Whole("speed", 2), 0, 1_000_000), of.Text("direction") is { Length: > 0 } way ? way : null, Texts(of, "colours"), Texts(of, "colours").Length == 0, false,
            (int)Math.Clamp(of.Whole("brightness", 0), 0, 1000), Texts(of, "leds") is { Length: > 0 } leds ? leds : null);

    static string[] Texts(JsonNode of, string key) => [.. (of.At(key) as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue(out string s) ? s : null).OfType<string>()];

    internal static JsonObject Write(LightEffectChoice choice)
    {
        var effect = new JsonObject
        {
            ["id"] = choice.Type, ["speed"] = choice.Speed == 0 ? 2 : choice.Speed, ["brightness"] = choice.Brightness, ["direction"] = choice.Direction ?? "",
            ["colours"] = List(choice.Colours ?? []),
        };
        if (choice.Leds != null) effect["leds"] = List(choice.Leds);
        return effect;
    }

    static JsonArray List(string[] texts) => new([.. texts.Select(t => (JsonNode)t)]);
}

/// A light the network search has met. Again: it is this one of the settings, which has to be paired on this PC, with so many sections.
internal sealed record AmbientFound(string Kind, string Address, string Model, bool Usable, bool Added, string Again = null, int Sections = 0)
{
    internal static AmbientFound[] Parse(JsonNode root) => [.. (root.At("found") as JsonArray ?? []).Where(f => f.Text("address") is { Length: > 0 })
        .Select(f => new AmbientFound(f.Text("kind") ?? "", f.Text("address"), f.Text("model") ?? "", f.Yes("usable"), f.Yes("added"), f.Text("again"), (int)Math.Clamp(f.Whole("sections", 0), 0, 255)))];

    internal static string KindName(string kind) => kind switch { "govee" => "Govee", "nanoleaf" => "Nanoleaf", _ => kind };
    internal string Say => (KindName(Kind) + " " + Model).Trim();
}
