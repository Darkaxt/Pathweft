#if DEBUG
using System.Globalization;
using System.IO;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task VerifyAccent49(string root, Func<string, object, Task<JsonElement>> call,
        Func<JsonElement, (bool Error, JsonElement Data, string Text)> result, Action<bool, string> check)
    {
        var settle = new AccentSettle();
        check(settle.Observe(0, "110000") == null && settle.Observe(300000, "220000") == null
            && settle.Observe(599999, "330000") == null && settle.Observe(1199998, "330000") == null
            && settle.Observe(1199999, "330000") == "330000",
            "THERM-49 bursts reset the ten-minute settle window and only the final colour qualifies");
        var before = (await CoolerStatusNow()).Config;
        string frames = Path.Combine(root, "cooler-frames.log");
        int Commits() => SharedLines(frames).Count(s => s.Contains("\"cmd\":\"43\""));
        async Task<long> Count() => (await CoolerClient.DeviceAsync(false, CancellationToken.None))?.Rows
            .Where(x => x.Label == "Light uploads saved to the cooler").Select(x => long.Parse(x.Value, CultureInfo.CurrentCulture)).SingleOrDefault() ?? -1;
        static Task<CoolerAnswer> Set(object patch) => CoolerClient.SetAsync(patch, CancellationToken.None);
        try
        {
            await Set(new { mode = "gear" });
            // Return from opted-out reconnect and make the board's previous light mode unambiguous.
            await Set(new { lights = "smart_temp" });
            int commits = Commits(); long uploads = await Count();
            var proposed = new { name = "set_cooler", arguments = new { lights = "single", brightness = 100, colours = new[] { "accent" } } };
            var applied = result(await call("tools/call", proposed));
            string state = applied.Data.ValueKind == JsonValueKind.Object && applied.Data.TryGetProperty("state", out var status) ? status.GetString() : null;
            string fixtureData = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_DATA");
            using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureData, "cooler.json")));
            check(!applied.Error && state == "Confirmed" && (await CoolerStatusNow()).Config.Colours.SequenceEqual(new[] { "accent" })
                && saved.RootElement.GetProperty("colours")[0].GetString() == "accent" && Commits() == commits, "THERM-49 MCP and saved config preserve the accent token without uploading before it settles");
            var finalColour = settle.Observe(1200000, "330000");
            int atFirst = SharedLines(frames).Length;
            var first = await Set(new { accent_rgb = finalColour });
            _ = await Set(new { accent_rgb = finalColour });
            bool correctColour = SharedLines(frames).Skip(atFirst).Any(s => s.Contains("\"cmd\":\"47\"") && s.Contains("330000"));
            check(first?.Config?.AccentRgb == "330000" && correctColour && Commits() == commits + 1 && await Count() == uploads + 1,
                "THERM-49 the settled accent uploads once, an identical program is skipped, and Device information counts it");
            for (int i = 1; i < 10; i++) await Set(new { accent_rgb = $"33{i:X2}00" });
            string prior = (await CoolerStatusNow()).Config.AccentRgb;
            try { await Set(new { accent_rgb = "660000" }); }
            catch (InvalidOperationException) { }
            var log = await CoolerClient.DiagnosticsAsync(CancellationToken.None);
            check(Commits() == commits + 10 && await Count() == uploads + 10 && (await CoolerStatusNow()).Config.AccentRgb == prior
                && log?.LogTail?.Contains("accent light upload refused: daily limit reached") == true,
                "THERM-49 the eleventh automatic upload is refused and logged, leaving the last applied accent and counter unchanged");
            await Set(new { colours = new[] { "007799" } });
            check(Commits() == commits + 11 && await Count() == uploads + 11, "THERM-49 manual Apply still uploads and counts after the automatic cap");
            await Set(new { lights = "smart_temp", colours = new[] { "accent" } });
            await Set(new { accent_rgb = "221100" });
            check(Commits() == commits + 11 && await Count() == uploads + 11, "THERM-49 By temperature never uploads a custom program for accent changes");
        }
        finally
        {
            await Set(new { lights = before.Lights, colours = before.Colours.Length == 0 ? new[] { "FFFFFF" } : before.Colours,
                brightness = before.Brightness, light_speed = before.LightSpeed, mode = before.Mode });
        }
    }
}
#endif
