// AMB-63 (docs/AMBILIGHT-PARITY.md): what the page keeps in lists, by name: profiles, programs with levels of their own, programs the warm screen
// leaves out, shortcuts, network lights, the set-up of a light by its driver, and Pathweft's own switches for the lights.
using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal static partial class AmbientControls
{
    static ArgumentException Not(string name, string takes) => new($"{name} takes: {takes}");

    /// "add player.exe": what to do, and with what.
    static (string Do, string With) Order(string text)
    {
        var words = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (words.FirstOrDefault()?.ToLowerInvariant(), words.Length > 1 ? words[1].Trim('"') : "");
    }

    // ---- profiles

    static IEnumerable<AmbientControl> Profiles(AmbientClient client, AmbientState state, AmbientHardware hardware)
    {
        string[] profiles = state.Own ? state.EffectProfiles ?? [] : hardware?.Profiles ?? [];
        AmbientControl Each(string name, string label, Func<string, Task> what) => Of(name, label, null, [.. profiles.Select(p => (p, (Func<Task>)(() => what(p))))]);
        yield return Each("profile", "Profile of the lights' own effects", p => state.Own ? client.LoadProfileAsync(p) : client.ProfileAsync("load", p));
        // the OpenRGB program makes a file of the name, and Windows does not tell such names apart by capital letters
        var alike = state.Own ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        yield return new("save_profile", "Save what the lights show as a new profile", AmbientControl.Nothing, "a name no profile has yet; replace_profile takes one that is there", text =>
        {
            string name = text.Trim();
            if (AmbientDevicesTab.NameWrong(name, state.Own) is { } why) throw new ArgumentException($"save_profile: {why}.");
            string there = $"There is a profile {name} already. To replace it, use replace_profile.";
            if (profiles.Contains(name, alike)) throw new ArgumentException(there);
            return () => SaveAsync(name, now => now?.Contains(name, alike) == true ? there : null, false);
        });
        yield return Each("replace_profile", "Replace a profile with what the lights show", p => SaveAsync(p, now => now?.Contains(p, StringComparer.Ordinal) == true ? null : $"The profile {p} is not there any more. Nothing was saved.", true));
        if (state.Own) yield return Each("remove_profile", "Remove a profile", p => client.ProfileAsync("remove", p)); // the OpenRGB program removes none

        async Task SaveAsync(string name, Func<string[], string> wrong, bool replace)
        {
            string[] now = state.Own ? (await NowAsync(client).ConfigureAwait(false)).EffectProfiles : (await client.HardwareAsync().ConfigureAwait(false))?.Profiles;
            if (wrong(now) is { } why) throw new InvalidOperationException(why);
            await client.ProfileAsync("save", name, state.Own ? replace : null).ConfigureAwait(false); // Pathweft's engine looks once more
        }
    }

    // ---- levels in programs

    static IEnumerable<AmbientControl> Programs(AmbientClient client, AmbientState state)
    {
        const string takes = "add player.exe, or remove player.exe";
        string all = string.Join(", ", (state.Settings.At("fullscreen_profiles") as JsonObject ?? []).Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase));
        yield return new("programs", "Programs with levels of their own in fullscreen", all.Length > 0 ? all : AmbientControl.Nothing, takes, text =>
        {
            var (what, file) = Order(text);
            if (what is not ("add" or "remove") || AmbientSettings.ProgramKey(file) is not { } name) throw Not("programs", takes);
            return () => client.SaveOutputAsync(o =>
            {
                var programs = AmbientSettings.Profiles(o);
                if (what == "remove") programs.Remove(name);
                else if (!programs.ContainsKey(name)) programs[name] = new JsonObject();
            });
        });
    }

    static AmbientControl ProgramLevel(AmbientClient client, AmbientState state, string id, string called)
    {
        const string takes = "a program and its level, like player.exe: 40, or player.exe: usual for the level all programs have";
        string all = string.Join(", ", (state.Settings.At("fullscreen_profiles") as JsonObject ?? []).Where(p => p.Value.Number(id) != null).Select(p => $"{p.Key}: {Say(p.Value.Number(id, 0))}"));
        return new("program_level." + id, called + ": level in single programs", all.Length > 0 ? all : AmbientControl.Nothing, takes, text =>
        {
            int at = text.LastIndexOf(':');
            string file = at > 0 ? AmbientSettings.ProgramKey(text[..at]) : null, value = text[(at + 1)..].Trim();
            bool usual = value.Equals("usual", StringComparison.OrdinalIgnoreCase);
            var level = Amount(value, 0, 100, true);
            if (file == null || level == null && !usual) throw Not("program_level." + id, takes);
            return () => client.SaveOutputAsync(o =>
            {
                var programs = AmbientSettings.Profiles(o);
                if (usual) (programs[file] as JsonObject)?.Remove(id);
                else (programs[file] as JsonObject ?? (JsonObject)(programs[file] = new JsonObject()))[id] = level.Value;
            });
        });
    }

    // ---- the warm screen

    static readonly string[] ShortcutNames = ["warm_screen", "show_lights", "cooler", "warmer", "brighter", "dimmer", "schedule"];

    static IEnumerable<AmbientControl> ScreenLists(AmbientClient client, AmbientState state)
    {
        const string takes = "add C:\\Films\\player.exe, or remove C:\\Films\\player.exe";
        string[] left = AmbientSettings.LeftOut(state);
        yield return new("screen.left_out", "Programs the warm screen waits for", left.Length > 0 ? string.Join("; ", left) : AmbientControl.Nothing, takes, text =>
        {
            var (what, file) = Order(text);
            if (what is not ("add" or "remove") || !Path.IsPathFullyQualified(file) || AmbientSettings.ProgramKey(file) == null) throw Not("screen.left_out", takes);
            string path = Path.GetFullPath(file);
            return () => client.SaveScreenAsync(s =>
            {
                var next = AmbientSettings.Paths(s, path, what == "add" ? path : null);
                if (next.Count > AmbientSettings.MostLeft) throw new InvalidOperationException($"There can be {AmbientSettings.MostLeft} programs at most. Nothing was changed.");
                s[AmbientSettings.Left] = next;
            });
        });
        for (int i = 0; i < ShortcutNames.Length; i++)
        {
            var (key, label) = AmbientSettings.Shortcuts[i];
            yield return Shortcut(client, state, "shortcut." + ShortcutNames[i], key, "Shortcut: " + label);
        }
    }

    static AmbientControl Shortcut(AmbientClient client, AmbientState state, string name, string key, string label)
    {
        const string takes = "a letter, digit, arrow, Space or function key, with or without Ctrl, Alt, Shift and Win, like Ctrl+Alt+F5; or none";
        static void Free(JsonObject settings, string key, string wanted)
        {
            var other = AmbientSettings.Shortcuts.FirstOrDefault(o => wanted != "" && o.Key != key && AmbientShortcut.Text(settings.At(o.Key)) == wanted);
            if (other.Key != null) throw new InvalidOperationException($"{wanted} is \u201C{other.Label}\u201D already.");
        }
        var stored = state.Screen.Settings.At(key);
        string now = AmbientShortcut.Text(stored);
        return new(name, label, AmbientShortcut.IsUnread(stored) ? "not usable" : now == "" ? "none" : now, takes, text =>
        {
            string wanted = text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : AmbientShortcut.Typed(text) ?? throw Not(name, takes);
            Free(state.Screen.Settings, key, wanted);
            return () => client.SaveScreenAsync(s =>
            {
                Free(s, key, wanted);
                s[key] = AmbientShortcut.Write(wanted, !state.Own);
            });
        }) { Settled = true, Reads = text => text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? "none" : AmbientShortcut.Typed(text) ?? text };
    }

    // ---- lights on the network

    /// What the last search found, and which light program looked.
    sealed record Search(AmbientEndpoint At, AmbientFound[] All);
    static volatile Search search;

    static IEnumerable<AmbientControl> Network(AmbientClient client, AmbientState state)
    {
        if (!state.Own) yield break; // the OpenRGB program finds its own
        const string takes = "find, and then its value lists what answered; add govee 192.168.1.20; add nanoleaf 192.168.1.20 and the number of its sections; pair or remove and the light's id. A Nanoleaf light has to flash first: hold its power button";
        var there = state.Devices.Where(d => d.Network != null).Select(d => (d.Id, Light: d.Network)).ToArray();
        var waits = state.Unpaired;
        string all = string.Join(", ", there.Select(l => $"{l.Id} {l.Light.Address}".Trim()).Concat(waits.Select(l => $"{l.Id} {l.Light.Address} (has to be paired)")));
        if (search is { } last && last.At == state.At)
        {
            var answered = last.All.Where(f => !f.Added && there.All(l => l.Light.Address != f.Address)).Select(f => $"{f.Kind} {f.Address} ({(!f.Usable ? "not supported" : f.Again != null ? "to be paired as " + f.Again : "can be added")})").ToArray();
            all += (all.Length > 0 ? "; " : "") + "found: " + (answered.Length > 0 ? string.Join(", ", answered) : "no other light");
        }
        yield return new("network_lights", "Lights on the network", all.Length > 0 ? all : AmbientControl.Nothing, takes, text =>
        {
            switch (text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                case ["find"]: return async () => search = new(state.At, await client.FindLightsAsync().ConfigureAwait(false));
                case ["add", "govee", var at] when IPAddress.TryParse(at, out _): return () => client.AddLightAsync("govee", at, 0);
                case ["add", "nanoleaf", var at, var parts] when IPAddress.TryParse(at, out _) && Amount(parts, 1, 255, true) is { } sections: return () => client.AddLightAsync("nanoleaf", at, (int)sections);
                case ["pair", var id] when waits.Any(l => l.Id == id): return () => client.PairLightAsync(id);
                case ["remove", var id] when there.Concat(waits).Any(l => l.Id == id): return () => client.RemoveLightAsync(id);
                default: throw Not("network_lights", takes);
            }
        });
    }

    // ---- a light of the OpenRGB program that is not in the light map

    static IEnumerable<AmbientControl> Driver(AmbientClient client, AmbientOldLight light)
    {
        foreach (var zone in light.Zones.Where(z => z.Resizable))
            yield return Number($"leds.{light.Id}.{zone.Index}", $"{light.Name}, {zone.Name}: number of LEDs", zone.Count, zone.Least, zone.Most, true, n => client.ResizeAsync(light, zone, (int)n)) with { Alias = $"leds.{light.Name}.{zone.Name}" };
        foreach (var one in Options(client, light, null, light.Schema, light.Configuration)) yield return one;
        foreach (var zone in light.Zones)
            foreach (var one in Options(client, light, zone, zone.Schema, zone.Configuration)) yield return one;
    }

    static IEnumerable<AmbientControl> Options(AmbientClient client, AmbientOldLight light, AmbientZone zone, JsonNode schema, JsonNode configuration)
    {
        if (AmbientOptions.Read(schema, configuration) is not { Known: true } options) yield break; // those need the maker's own program
        string of = zone == null ? light.Id : $"{light.Id}.{zone.Index}", called = zone == null ? light.Name : $"{light.Name}, {zone.Name}";
        foreach (var option in options.All)
        {
            string name = $"option.{of}.{option.Key}", now = AmbientOption.Say(options.Value(option));
            string takes = option.Kind switch
            {
                AmbientOptionKind.Choice => string.Join(", ", option.Choices.Select(AmbientOption.Say)), AmbientOptionKind.Switch => OnOff, AmbientOptionKind.Whole => "a whole number", AmbientOptionKind.Number => "a number",
                AmbientOptionKind.List => "nothing, it is only shown", _ => "a text",
            };
            yield return new(name, $"{called}: {option.Name}", option.Kind == AmbientOptionKind.Switch ? now == "true" ? "on" : "off" : now == "" ? AmbientControl.Nothing : option.Hidden ? "hidden" : now, takes, text =>
            {
                JsonNode value = option.Kind switch
                {
                    AmbientOptionKind.Choice => option.Choices.FirstOrDefault(c => AmbientOption.Say(c) == text.Trim()),
                    AmbientOptionKind.Switch => text.Trim().ToLowerInvariant() switch { "on" => JsonValue.Create(true), "off" => JsonValue.Create(false), _ => null },
                    AmbientOptionKind.List => throw new ArgumentException($"{name} can be read here, as in the lights' options. The maker's own program sets it."),
                    _ => AmbientOptions.Typed(option, text),
                };
                var next = AmbientOptions.Read(schema, configuration);
                next.Set(option, value ?? throw Not(name, takes));
                if (next.Wrong() is { } why) throw new ArgumentException(why);
                return async () =>
                {
                    // only this one is changed in what the light has by then
                    const string other = "The options of the light were changed meanwhile. Nothing was changed.";
                    var there = await ThereAsync(client, light).ConfigureAwait(false);
                    var part = zone == null ? null : there.Zones.FirstOrDefault(z => z.Index == zone.Index) ?? throw new InvalidOperationException(other);
                    var fresh = zone == null ? AmbientOptions.Read(there.Schema, there.Configuration) : AmbientOptions.Read(part.Schema, part.Configuration);
                    if (fresh is not { Known: true } || fresh.All.FirstOrDefault(o => o.Key == option.Key) is not { } same || !JsonNode.DeepEquals(same.Schema, option.Schema) || !JsonNode.DeepEquals(fresh.Value(same), options.Value(option)))
                        throw new InvalidOperationException(other);
                    fresh.Set(same, value);
                    await client.ConfigureAsync(there, part, fresh).ConfigureAwait(false);
                };
            }) { Settled = !option.Hidden && option.Kind != AmbientOptionKind.List };
        }
    }

    // ---- Pathweft's own

    static IEnumerable<AmbientControl> OwnSwitches()
    {
        var now = ThermalsSettings.Read();
        AmbientControl Own(string name, string key, bool on) => Flag(name, AmbientSettings.Switches.First(o => o.Key == key).Label, on, set => Task.Run(() => AmbientPlace.Keep(key, set)));
        yield return Own("quick_controls_levels", ThermalsSettings.LightsLevelsKey, now.LightsLevels);
        yield return Own("icon_opens_lights", ThermalsSettings.LightsTrayKey, now.LightsTray);
        yield return Own("end_with_window", ThermalsSettings.LightsWindowKey, now.LightsWindow);
    }
}
