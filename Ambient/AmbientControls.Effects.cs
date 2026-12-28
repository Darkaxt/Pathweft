// AMB-63 (docs/AMBILIGHT-PARITY.md): a light's own effects by name, with everything the effect dialog has for them but a colour for each LED.
using System.Text;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal static partial class AmbientControls
{
    const int MostSaid = 200; // colours in a value that is read

    /// Of the whole light and of each zone that can have one.
    static IEnumerable<AmbientControl> OldEffects(AmbientClient client, AmbientOldLight light, string name, string called)
    {
        if (light.Kinds.Length > 0) yield return OldEffect(client, light, "effect." + light.Id, called) with { Alias = "effect." + name };
        foreach (var zone in light.ZonesWithEffects)
            yield return OldEffect(client, light.Part(zone), $"effect.{light.Id}.{zone.Index}", $"{called}, {zone.Name}") with { Alias = $"effect.{name}.{zone.Name}" };
        if (light.Keepable != null)
            yield return Of("keep_effect." + light.Id, called + ": keep the effect in the light's own memory", null, ("now", () => client.KeepAsync(light))) with { Alias = "keep_effect." + name };
    }

    const string EffectTakes = "the name of an effect it has, then what that takes, with ; between: Name: FF0000, 00FF00; speed 2; brightness 80; direction left. Random colours: Name; random";

    static string It(LightEffectKind[] kinds) => ". It has: " + string.Join("; ", ByName(kinds).Select(Describe));

    /// A name and what can be chosen for it.
    static string Describe(LightEffectKind kind)
    {
        List<string> parts = [];
        if (kind.MostColours > 0) parts.Add(kind.LeastColours == kind.MostColours ? $"{kind.MostColours} colours" : $"{kind.LeastColours} to {kind.MostColours} colours");
        if (kind.Random) parts.Add("random");
        if (kind.Steps > 1) parts.Add($"speed 1 to {kind.Steps}");
        if (kind.Brightness > 0) parts.Add($"brightness {Math.Max(0, kind.Dimmest)} to {kind.Brightness}");
        if (kind.Directions is { Length: > 0 } ways) parts.Add("direction " + string.Join(", ", ways.Select(w => w.Id)));
        return parts.Count == 0 ? kind.Name : $"{kind.Name} ({string.Join("; ", parts)})";
    }

    /// As it is written to choose the same again.
    static string Say(string name, LightEffectChoice now, bool colours, bool level)
    {
        var text = new StringBuilder(name);
        if (now.Random) text.Append("; random");
        else if (colours && now.Colours.Length > MostSaid) text.Append($"; {now.Colours.Length} colours");
        else if (colours && now.Colours.Length > 0) text.Append(": ").AppendJoin(", ", now.Colours);
        if (now.Speed > 0) text.Append($"; speed {now.Speed}");
        if (level) text.Append($"; brightness {now.Brightness}");
        if (now.Direction != null) text.Append("; direction " + now.Direction);
        return text.ToString();
    }

    /// kinds: null until the light was open once.
    static string SayOwn(JsonNode effect, LightEffectKind[] kinds)
    {
        if (AmbientEffects.Choice(effect) is not { } now) return AmbientControl.Nothing;
        var kind = kinds?.FirstOrDefault(k => k.Id == now.Type);
        return Say(kind?.Name ?? now.Type, now with { Random = kind == null ? effect.Yes("random") : kind.Random && now.Colours.Length == 0 }, true, now.Brightness > 0);
    }

    static AmbientControl OwnEffect(AmbientClient client, AmbientState state, AmbientDevice device, string called) => new("effect." + device.Id, called + ": effect of its own",
        state.Follows(device.Id) ? AmbientControl.Nothing : SayOwn(device.Effect, device.Kinds), EffectTakes + (device.Kinds is { Length: > 0 } can ? It(can) : ""), text =>
        {
            NotEmpty("effect." + device.Id, text);
            if (device.Kinds is { Length: > 0 } has) Choose(has, null, text); // what it cannot show is said before anything is asked
            return async () =>
            {
                // the light is opened for this, which takes a moment
                var now = await AmbientDevicesTab.UntilAsync(client, device.Id, e => e.Kinds != null).ConfigureAwait(false);
                if (now.Kinds is not { Length: > 0 } kinds) throw new InvalidOperationException(now.Error is { Length: > 0 } why ? AmbientClient.Sentence(why) : "The light does not answer.");
                var choice = Choose(kinds, AmbientEffects.Choice(now.Chosen), text);
                var fresh = await NowAsync(client).ConfigureAwait(false);
                string there = fresh.Device(device.Id)?.Identity;
                if (there != null && device.Identity != null && there != device.Identity) throw new InvalidOperationException("Another light is there now than the one this was chosen for. Nothing was changed.");
                await AmbientOwner.TakeAsync(fresh, [device.Id]).ConfigureAwait(false); // AMB-22: one writer
                await client.EffectsAsync(device.Id, AmbientEffects.Write(choice), device.Identity ?? there).ConfigureAwait(false);
                bool dark = !fresh.Lit || fresh.Status?.RestSay != null; // it is kept then, and shown when they come back
                var after = await AmbientDevicesTab.UntilAsync(client, device.Id, e => !e.Busy || dark).ConfigureAwait(false);
                if (after.Error is { Length: > 0 } error) throw new InvalidOperationException(AmbientClient.Sentence(error));
                if (after.Busy && !dark) throw new InvalidOperationException("The light has not taken the effect yet.");
            };
        });

    static string SayOld(AmbientOldLight light)
        => light.Now is { } now && light.Kinds.FirstOrDefault(k => k.Id == now.Type) is { } kind ? Say(kind.Name, now, kind.MostColours > 0, kind.Brightness > 0) : light.ShownName ?? AmbientControl.Nothing;

    static AmbientControl OldEffect(AmbientClient client, AmbientOldLight light, string name, string called) => new(name, called + ": effect of its own", SayOld(light), EffectTakes + It(light.Kinds), text =>
    {
        NotEmpty(name, text);
        var choice = Choose(light.Kinds, light.Now, text);
        return () => client.ShowOldAsync(light, choice);
    });

    static void NotEmpty(string name, string text) { if (text.Trim().Length == 0) throw new ArgumentException($"{name} takes: {EffectTakes}"); }

    /// A colour for each LED is chosen by eye on the page, and kept there in a profile, which has a name.
    static IEnumerable<LightEffectKind> ByName(LightEffectKind[] kinds) => kinds.Where(k => k.Leds == 0);

    /// As the page's dialog begins with an effect: the last choice of the same one, else a middle speed, full brightness, and random colours
    /// where it has them. What the text says is changed in that.
    internal static LightEffectChoice Choose(LightEffectKind[] kinds, LightEffectChoice now, string text)
    {
        var (kind, colours, options) = Read(kinds, text);
        var start = now?.Type == kind.Id ? now : new(kind.Id, (kind.Steps + 1) / 2, kind.Directions?.FirstOrDefault().Id, [], kind.Random, false, kind.Brightness);
        if (colours.Length > 0) start = start with { Colours = colours, Random = false };
        foreach (string option in options) start = With(kind, start, option, colours.Length > 0);
        if (start.Random || start.Colours.Length >= kind.LeastColours) return start;
        return start with { Colours = [.. start.Colours, .. Enumerable.Repeat(start.Colours.LastOrDefault() ?? "FFFFFF", kind.LeastColours - start.Colours.Length)] };
    }

    /// A name may have the signs in it that part it from what follows, so the longest one counts.
    static (LightEffectKind Kind, string[] Colours, string[] Options) Read(LightEffectKind[] kinds, string text)
    {
        string[] parts = text.Split(';');
        for (int n = parts.Length; n > 0; n--)
        {
            string head = string.Join(';', parts[..n]);
            if (Kind(head) is { } plain) return (plain, [], parts[n..]);
            if (head.LastIndexOf(':') is > 0 and var at && !head[at..].Contains(';') && Kind(head[..at]) is { } kind) return (kind, Colours(kind, head[(at + 1)..]), parts[n..]);
        }
        throw new ArgumentException("The light has no such effect" + It(kinds));

        LightEffectKind Kind(string name)
        {
            var all = ByName(kinds).ToArray();
            return all.FirstOrDefault(k => k.Name == name.Trim() || k.Id == name.Trim()) ?? all.FirstOrDefault(k => k.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) || k.Id.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    static string[] Colours(LightEffectKind kind, string text)
    {
        string[] all = [.. text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(c => c.TrimStart('#').ToUpperInvariant())];
        if (all.Length == 0 || all.Any(c => c.Length != 6 || !c.All(char.IsAsciiHexDigit))) throw new ArgumentException("A colour is six digits like FF8000.");
        if (all.Length > kind.MostColours) throw new ArgumentException(kind.MostColours == 0 ? $"{kind.Name} takes no colours." : $"{kind.Name} takes at most {kind.MostColours} colours.");
        return all;
    }

    static LightEffectChoice With(LightEffectKind kind, LightEffectChoice choice, string option, bool coloured)
    {
        var words = option.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string value = words.Length > 1 ? words[1] : "";
        switch (words.FirstOrDefault()?.ToLowerInvariant())
        {
            case "random" when kind.Random && !coloured && value == "": return choice with { Colours = [], Random = true };
            case "speed" when kind.Steps > 1 && Amount(value, 1, kind.Steps, true) is { } speed: return choice with { Speed = (int)speed };
            case "brightness" when kind.Brightness > 0 && Amount(value, Math.Max(0, kind.Dimmest), kind.Brightness, true) is { } level: return choice with { Brightness = (int)level };
            case "direction" when kind.Directions?.FirstOrDefault(d => d.Id.Equals(value, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(value, StringComparison.OrdinalIgnoreCase)).Id is { } way: return choice with { Direction = way };
            case "random" when coloured && kind.Random: throw new ArgumentException("Give colours or random, not both.");
            default: throw new ArgumentException($"\u201C{option.Trim()}\u201D is nothing this effect takes: {Describe(kind)}");
        }
    }
}
