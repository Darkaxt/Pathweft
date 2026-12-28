// AMB-59 (docs/AMBILIGHT-PARITY.md, "Hardware"): the options of a light's driver in the OpenRGB program, read from the driver's own
// description of them. After schemaFields and validateHardwareConfiguration of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileExplorer.Ambient;

/// List: shown and sent back as it is; there is no control for one, as in the original.
internal enum AmbientOptionKind { Choice, Switch, Whole, Number, Text, List }

/// One option as a page draws it. Path: the names from the outermost group to it; Group: what the groups around it are called.
internal sealed record AmbientOption(string[] Path, string Group, string Name, AmbientOptionKind Kind, JsonNode Schema, bool Hidden)
{
    internal string Key => string.Join("/", Path);
    internal JsonNode[] Choices => [.. (Schema.At("enum") as JsonArray ?? [])];
    internal double Least => Schema.Number("minimum", Kind == AmbientOptionKind.Whole ? int.MinValue : double.MinValue);
    internal double Most => Schema.Number("maximum", Kind == AmbientOptionKind.Whole ? int.MaxValue : double.MaxValue);
    internal static string Say(JsonNode value) => value is JsonValue v && v.TryGetValue(out string text) ? text : value?.ToJsonString() ?? "";
}

/// The options of a light or of one of its zones, with the values that are being chosen.
internal sealed class AmbientOptions
{
    /// Parts of a description this version cannot keep to: nothing is offered then.
    static readonly string[] Unknown = ["oneOf", "anyOf", "allOf", "not", "if", "$ref", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "uniqueItems"];
    static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(200);
    internal const string Foreign = "These options need the maker's own program.";

    readonly JsonNode schema;
    internal JsonObject Values { get; }
    internal AmbientOption[] All { get; }
    /// It can be drawn and checked whole.
    internal bool Known { get; }

    AmbientOptions(JsonNode schema, JsonNode values)
    {
        this.schema = schema;
        Values = values?.DeepClone() as JsonObject ?? [];
        Known = Understood(schema) && schema.Text("type") is "object" or null && schema.At("properties") is JsonObject;
        List<AmbientOption> all = [];
        if (Known) Collect(schema, Values, [], "", all);
        All = [.. all];
    }

    /// Null: the driver has no options.
    internal static AmbientOptions Read(JsonNode schema, JsonNode values) => schema is JsonObject { Count: > 0 } ? new(schema, values) : null;

    static bool Understood(JsonNode of)
    {
        if (of is not JsonObject one || Unknown.Any(one.ContainsKey)) return false;
        if (one.At("properties") is JsonObject parts && !parts.All(p => Understood(p.Value))) return false;
        if (one.At("items") is { } items && !Understood(items)) return false;
        return one.Text("type") switch
        {
            "object" or "boolean" or "integer" or "number" or "string" or "array" => true,
            null => one.ContainsKey("enum") || one.ContainsKey("properties"),
            _ => false,
        };
    }

    static void Collect(JsonNode schema, JsonObject values, string[] path, string group, List<AmbientOption> all)
    {
        foreach (var (key, of) in (JsonObject)schema.At("properties"))
        {
            string name = of.Text("title") is { Length: > 0 } title ? title : key;
            string[] here = [.. path, key];
            if (of.At("properties") is JsonObject || of.Text("type") == "object")
            {
                if (values[key] is not JsonObject) values[key] = of.At("default") as JsonObject is { } usual ? usual.DeepClone() : new JsonObject();
                if (of.At("properties") is JsonObject) Collect(of, (JsonObject)values[key], here, group.Length == 0 ? name : group + ", " + name, all);
                continue;
            }
            var kind = of.At("enum") is JsonArray ? AmbientOptionKind.Choice : of.Text("type") switch
            {
                "boolean" => AmbientOptionKind.Switch, "integer" => AmbientOptionKind.Whole, "number" => AmbientOptionKind.Number, "array" => AmbientOptionKind.List, _ => AmbientOptionKind.Text,
            };
            if (!values.ContainsKey(key) && of.At("default") is { } start) values[key] = start.DeepClone();
            bool hidden = of.Text("format") == "password" || new[] { "token", "password" }.Any(w => key.Contains(w, StringComparison.OrdinalIgnoreCase));
            all.Add(new(here, group, name, kind, of, hidden));
        }
    }

    /// 1, 1.0 and 1e0 are one number; anything else is the same only as it is written.
    internal static bool Same(JsonNode one, JsonNode other) => JsonNode.DeepEquals(one, other)
        || one?.GetValueKind() == JsonValueKind.Number && other?.GetValueKind() == JsonValueKind.Number && double.Parse(one.ToJsonString(), CultureInfo.InvariantCulture) == double.Parse(other.ToJsonString(), CultureInfo.InvariantCulture);

    internal JsonNode Value(AmbientOption of) => of.Path.Aggregate((JsonNode)Values, (at, key) => at.At(key));

    internal void Set(AmbientOption of, JsonNode value)
    {
        var at = Values;
        foreach (string key in of.Path[..^1]) at = (JsonObject)at[key];
        if (value == null) at.Remove(of.Path[^1]); else at[of.Path[^1]] = value.DeepClone();
    }

    /// What was typed as the option's value; null: it is no such value.
    internal static JsonNode Typed(AmbientOption of, string text) => of.Kind switch
    {
        AmbientOptionKind.Whole => long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out long whole) ? JsonValue.Create(whole) : null,
        AmbientOptionKind.Number => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? JsonValue.Create(number) : null,
        _ => JsonValue.Create(text),
    };

    /// Why the values cannot be sent, or null. The program checks them again.
    internal string Wrong() => Known ? Wrong(schema, Values, "") : Foreign;

    static string Wrong(JsonNode schema, JsonNode value, string name)
    {
        if (schema.At("enum") is JsonArray choices && !choices.Any(c => JsonNode.DeepEquals(c, value))) return $"{name}: choose one of the values.";
        switch (schema.Text("type") ?? (schema.At("properties") is JsonObject ? "object" : null))
        {
            case "object":
                if (value is not JsonObject all) return $"{name}: a value is missing.";
                var parts = schema.At("properties") as JsonObject ?? [];
                string Called(string key) => parts[key].Text("title") is { Length: > 0 } title ? title : key;
                foreach (string key in (schema.At("required") as JsonArray ?? []).Select(k => (string)k))
                    if (!all.ContainsKey(key)) return $"{Called(key)}: a value is missing.";
                foreach (var (key, one) in all)
                    if (!parts.ContainsKey(key)) return $"The light has the option {key}, which its driver does not describe.";
                    else if (Wrong(parts[key], one, Called(key)) is { } why) return why;
                return null;
            case "boolean": return value is JsonValue b && b.TryGetValue(out bool _) ? null : $"{name}: on or off.";
            case "integer" or "number":
                if (value?.GetValueKind() != JsonValueKind.Number) return $"{name}: a number.";
                double n = double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
                if (schema.Text("type") == "integer" && n != Math.Truncate(n)) return $"{name}: a whole number.";
                var (least, most) = (schema.Number("minimum"), schema.Number("maximum"));
                return n < least || n > most ? $"{name}: {(least != null && most != null ? $"from {least} to {most}" : least != null ? $"{least} or more" : $"{most} or less")}." : null;
            case "string":
                if (value is not JsonValue s || !s.TryGetValue(out string text)) return $"{name}: a text.";
                if (text.Length < schema.Whole("minLength", 0)) return $"{name}: at least {schema.Whole("minLength", 0)} letters.";
                if (text.Length > schema.Whole("maxLength", 65536)) return $"{name}: at most {schema.Whole("maxLength", 65536)} letters.";
                try { return schema.Text("pattern") is { } pattern && !Regex.IsMatch(text, pattern, RegexOptions.None, Patience) ? $"{name}: not in the form the light takes." : null; }
                catch (Exception error) when (error is ArgumentException or RegexMatchTimeoutException) { return $"{name}: its form cannot be checked here."; }
            case "array":
                if (value is not JsonArray list || list.Count < schema.Whole("minItems", 0) || list.Count > schema.Whole("maxItems", 65536)) return $"{name}: a list of another length.";
                return schema.At("items") is { } items ? list.Select(one => Wrong(items, one, name)).FirstOrDefault(why => why != null) : null;
            default: return null; // a choice alone, checked above
        }
    }
}
