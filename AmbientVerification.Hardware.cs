#if DEBUG
using System.Text.Json.Nodes;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-59 (docs/AMBILIGHT-PARITY.md, "Hardware"): zones, their sizes and effects, and driver options, without a page, against FakeLightProgram.
public partial class MainWindow
{
    static async Task VerifyAmbientHardwareModel(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        var client = AmbientClient.For(fake.Endpoint);
        async Task<AmbientOldLight> Native() => (await client.HardwareAsync()).Others[0];
        var hardware = await client.HardwareAsync();
        var native = hardware.Others.Length == 1 ? hardware.Others[0] : null;
        check(native is { Mapped: false, Id: "native-1", Zones.Length: 3 } && hardware.Lights.All(l => l.Mapped) && native.Zones[1] is { Kind: "Line", First: 1, Count: 3, Least: 0, Most: 120, Resizable: true, Parts.Length: 2 }
            && native.Zones[2] is { Kind: "Grid", Grid: "2 \u00D7 2", Resizable: false } && native.Zones[0] is { Kind: "Single", Grid: "" }, "AMB-59 a light outside the light map is told of, with its zones and their parts");
        var counted = hardware.Lights.Concat(hardware.Others).Where(l => l.Zones.Sum(z => z.Count) != l.LedNames.Length).Select(l => l.Id).ToArray();
        check(hardware.Lights.Length > 0 && counted.Length == 0, "AMB-59 the zones of a light have all its LEDs: " + string.Join(", ", counted));

        // effects by zone
        var strip = native.Part(native.Zones[1]);
        check(native.ZonesWithEffects.Select(z => z.Index).SequenceEqual([1, 2]) && string.Join("|", strip.Kinds.Select(k => k.Id + " " + k.Name)) == "0:leds Static|1 Wave" && strip.LedNames.SequenceEqual(["Key 2", "Key 3", "Key 4"]),
            "AMB-59 a zone has its own effects and LEDs, without those that need the whole light: " + string.Join("|", strip.Kinds.Select(k => k.Id + " " + k.Name)));
        fake.Take();
        await client.ShowOldAsync(strip, new("1", 5, "right", [], false, false));
        await client.ShowOldAsync((await Native()).Part(native.Zones[2]), new("0:leds", 0, null, [], false, false, 0, ["010203", "010203", "010203", "010203"]));
        var sent = fake.Take().Select(r => JsonNode.Parse(r)).ToArray();
        native = await Native();
        check(sent.Length == 2 && sent[0].At("mode").Whole("zone", -1) == 1 && sent[0].At("mode").Whole("speed", 0) == 5 && sent[0].At("mode").Whole("direction", -1) == 1 && sent[1].At("mode").Whole("zone", -1) == 2
            && native is { Own: true, Now: null, Keepable: null, ShownName: "a different one in each zone" } && native.Part(native.Zones[1]).Now is { Type: "1", Speed: 5, Direction: "right" }, "AMB-59 each zone shows its own effect: " + native.ShownName);

        // sizes
        check(await AmbientError(() => client.ResizeAsync(native, native.Zones[1], 121)) is { } wide && wide.Contains("0 to 120") && await AmbientError(() => client.ResizeAsync(native, native.Zones[2], 4)) != null
            && await AmbientError(() => client.ResizeAsync(hardware.Lights[0], native.Zones[1], 5)) is { } bound && bound.Contains("light map") && fake.Take().Length == 0, "AMB-59 a size outside the zone's range, a fixed zone and a light of the light map are refused before anything is sent");
        await client.ResizeAsync(native, native.Zones[1], 60);
        check(fake.Take() is ["""{"command":"hardware","action":"resize","device":"native-1","identity":"identity of native-1","zone":1,"count":60}"""] && (await Native()).Zones[1].Count == 60
            && await AmbientError(() => client.ResizeAsync(native, native.Zones[1], 50)) is { } changed && changed.StartsWith("Another light is there now") && fake.Take().Length == 0, "AMB-59 a zone is sized, and a light read before that is another one");

        // driver options
        native = await Native();
        var options = AmbientOptions.Read(native.Schema, native.Configuration);
        AmbientOption Option(string key) => options.All.Single(o => o.Key == key);
        check(options.Known && string.Join("|", options.All.Select(o => $"{o.Group}/{o.Name}:{o.Kind}{(o.Hidden ? "*" : "")}")) == "/Order of the colours:Choice|/loud:Switch|/Tries:Whole|/gain:Number|/access_token:Text*|/places:List|Network/Port:Whole"
            && options.Value(Option("tries")).ToJsonString() == "3" && options.Value(Option("net/port")).ToJsonString() == "80" && options.Wrong() == null, "AMB-59 the driver's options are read, with what they begin with: " + string.Join("|", options.All.Select(o => o.Name + ":" + o.Kind)));
        string Tried(string key, JsonNode value)
        {
            var one = AmbientOptions.Read(native.Schema, native.Configuration);
            one.Set(one.All.Single(o => o.Key == key), value);
            return one.Wrong();
        }
        string[] faults = [Tried("order", null), Tried("order", "BGR"), Tried("tries", 10), Tried("tries", 2.5), Tried("gain", 0.4), Tried("access_token", "abc"), Tried("access_token", "wxyz"), Tried("places", new JsonArray(1, 2, 3)), Tried("net/port", 0)];
        check(faults.All(f => f != null) && Tried("order", "GRB") == null && Tried("tries", 9) == null && !faults.Any(f => f.Contains("wxyz")), "AMB-59 a missing, a wrong and a too large value are said: " + string.Join(" ", faults));
        check(AmbientOptions.Typed(Option("tries"), "4").ToJsonString() == "4" && AmbientOptions.Typed(Option("tries"), "4x") == null && AmbientOptions.Typed(Option("gain"), "1,25").ToJsonString() == "1.25", "AMB-59 a typed number is taken as it is meant");
        options.Set(Option("tries"), 10);
        fake.Take();
        bool held = await AmbientError(() => client.ConfigureAsync(native, null, options)) != null && fake.Take().Length == 0;
        options.Set(Option("tries"), 5); options.Set(Option("net/port"), 8080);
        await client.ConfigureAsync(native, null, options);
        var given = JsonNode.Parse(fake.Take().Single());
        check(held && given.Text("action") == "configuration" && given.At("zone") == null && given.At("configuration").Whole("tries", 0) == 5 && given.At("configuration").At("net").Whole("port", 0) == 8080 && given.At("configuration").At("places").ToJsonString() == "[1,2]",
            "AMB-59 the options are sent whole, and only when all of them are right");
        var strange = AmbientOptions.Read(JsonNode.Parse("""{"type":"object","properties":{"a":{"type":"integer"},"b":{"oneOf":[{"type":"integer"}]}}}"""), new JsonObject());
        check(strange is { Known: false, All.Length: 0 } && strange.Wrong() == AmbientOptions.Foreign && AmbientOptions.Read(null, null) == null && AmbientOptions.Read(new JsonObject(), null) == null, "AMB-59 a description this version does not know whole is not offered");
    }
}
#endif
