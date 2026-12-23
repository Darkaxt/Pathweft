#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task VerifyCoolerMcp67(string root, Func<string, object, Task<JsonElement>> call,
        Func<JsonElement, (bool Error, JsonElement Data, string Text)> result, Action<bool, string> check)
    {
        var before = (await CoolerStatusNow()).Config;
        var lights = new { bands = new[] { new[] { 10, 4 }, new[] { 60, 9 }, new[] { 59, 5 } }, band_hysteresis = before.BandHysteresis == 4 ? 5 : 4 };
        object Set(object fields) => new { name = "set_cooler", arguments = fields };
        static string State(JsonElement data) => data.ValueKind == JsonValueKind.Object ? data.GetProperty("state").GetString() : null;
        static string Row(JsonElement data, string key, string column) => data.GetProperty("review").GetProperty("changes")
            .EnumerateArray().FirstOrDefault(r => r.GetProperty("setting").GetString() == key) is { ValueKind: JsonValueKind.Object } row
            ? row.GetProperty(column).GetString() : null;
        const string normalizedBands = "[[0, 4], [60, 1], [61, 5]]";
        const string normalizedGear = "[[900, 900, 1500], [1500, 2000, 2100], [2200, 2300, 2400], [2500, 2600, 2700]]";
        int[][] asked = [[900, 850, 1500], [1200, 2000, 2100], [2200, 2300, 2400], [2500, 2600, 2700]];
        var declined = result(await DeclineCoolerMcp67(root, Set(new { lights.bands, lights.band_hysteresis, gear_rpm = asked })));
        var unchanged = (await CoolerStatusNow()).Config;
        check(!declined.Error && State(declined.Data) == "Declined" && Row(declined.Data, "bands", "proposed") == normalizedBands
            && Row(declined.Data, "gear_rpm", "proposed") == normalizedGear
            && unchanged.Bands.SequenceEqual(before.Bands) && unchanged.BandHysteresis == before.BandHysteresis
            && unchanged.GearRpm.Length == before.GearRpm.Length && unchanged.GearRpm.Zip(before.GearRpm).All(p => p.First.SequenceEqual(p.Second)),
            "THERM-45 declining the normalized light and gear proposals leaves bands, hysteresis and all gear speeds unchanged");
        var malformed = result(await call("tools/call", Set(new { bands = new[] { new[] { "30", "2" } } })));
        check(malformed.Error && malformed.Text.Contains("bands is a list of [min_temp, preset]"), "THERM-45 malformed bands are refused before review");
        var applied = result(await call("tools/call", Set(lights)));
        var live = (await CoolerStatusNow()).Config;
        check(!applied.Error && State(applied.Data) == "Confirmed" && Row(applied.Data, "bands", "proposed") == normalizedBands
            && Row(applied.Data, "bands", "before") == Row(declined.Data, "bands", "before")
            && Row(applied.Data, "band_hysteresis", "proposed") == lights.band_hysteresis.ToString()
            && live.Bands.SequenceEqual(new[] { (0, 4), (60, 1), (61, 5) }) && live.BandHysteresis == lights.band_hysteresis,
            "THERM-45 applying the light-band proposal confirms all normalized bands and hysteresis from cooler_status");

        var speeds = result(await call("tools/call", Set(new { gear_rpm = asked })));
        live = (await CoolerStatusNow()).Config;
        check(!speeds.Error && State(speeds.Data) == "Confirmed"
            && Row(speeds.Data, "gear_rpm", "proposed") == "[[900, 900, 1500], [1500, 2000, 2100], [2200, 2300, 2400], [2500, 2600, 2700]]"
            && live.GearRpm.SelectMany(x => x).SequenceEqual(new[] { 900, 900, 1500, 1500, 2000, 2100, 2200, 2300, 2400, 2500, 2600, 2700 }),
            "THERM-45 all four normalized gear speed rows are reviewed and confirmed from readback");
        await CoolerClient.SetAsync(new { bands = before.Bands.Select(b => new[] { b.MinTemp, b.Preset }).ToArray(),
            band_hysteresis = before.BandHysteresis, gear_rpm = before.GearRpm }, CancellationToken.None);

        var temperature = await CoolerClient.TestTemperatureAsync(CancellationToken.None);
        check(temperature is { Temperature: > 0, Source: "max" or "cpu" or "gpu", Sensor.Length: > 0, Error: null },
            "THERM-46 Test temperature reports the chosen source from the fake service's sample");
        var diagnostics = await CoolerClient.DiagnosticsAsync(CancellationToken.None);
        check(diagnostics is { ServiceVersion.Length: > 0, LogTail.Length: > 0 }
            && Encoding.UTF8.GetByteCount(diagnostics.LogTail) <= 256 * 1024
            && !new[] { "FAKE-0001", "FA:4E:00:00:00:01", "FA4E00000001", "10203040506070" }.Any(id => diagnostics.LogTail.Contains(id, StringComparison.OrdinalIgnoreCase)),
            "THERM-46 Diagnostics returns a bounded log tail without the fixture's serial, device ID or identity marker");
        await VerifyCoolerReconnect67(Path.Combine(root, "cooler-frames.log"), before.FollowCoolerButton, check);
        await VerifyAccent49(root, call, result, check);
        await VerifyLaptopMcp(root, call, result, check);
    }

    static async Task<JsonElement> DeclineCoolerMcp67(string root, object request, bool accentRepairNeeded = false)
    {
        var start = new ProcessStartInfo(Program.Executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--performance-mcp");
        start.Environment["PATHWEFT_PROFILE"] = Path.Combine(root, "mcp-cooler-decline");
        start.Environment["PATHWEFT_VERIFY_MCP_REVIEW"] = "decline";
        if (accentRepairNeeded) start.Environment["PATHWEFT_VERIFY_COOLER_ACCENT_REPAIR"] = "1";
        using var child = Process.Start(start)!;
        var errors = child.StandardError.ReadToEndAsync();
        async Task<JsonElement> Call(int id, string method, object parameters)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
            await child.StandardInput.FlushAsync();
            using var response = JsonDocument.Parse(await child.StandardOutput.ReadLineAsync() ?? "{}");
            return response.RootElement.Clone();
        }
        await Call(1, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "Pathweft THERM-45 check", version = "1" } });
        await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        var answer = await Call(2, "tools/call", request);
        child.StandardInput.Close(); await child.WaitForExitAsync();
        if (child.ExitCode != 0 || (await errors).Length > 0) throw new InvalidOperationException("The decline verification MCP child did not exit cleanly.");
        return answer;
    }

    static async Task VerifyCoolerReconnect67(string frames, bool restoreFollow, Action<bool, string> check)
    {
        string unplugged = frames + ".unplugged";
        static bool ReplayFrame(string line) => new[] { "21", "23", "26", "48", "0C", "0D", "44", "46", "47" }
            .Any(c => line.Contains($"\"cmd\":\"{c}\""));
        try
        {
            foreach (bool follow in new[] { false, true })
            {
                await CoolerClient.SetAsync(new { follow_cooler_button = follow }, CancellationToken.None);
                File.WriteAllText(unplugged, "");
                bool lost = await UntilTrue(async () => (await CoolerStatusNow())?.State == "no_device", 30000);
                int mark = SharedLines(frames).Length;
                File.Delete(unplugged);
                bool reconnected = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, SampleReady: true }, 25000);
                // Read past a fresh sensor tick: suppressing only the connect-time replay must not let control take over next tick.
                bool replay = await UntilTrue(() => Task.FromResult(SharedLines(frames).Skip(mark).Any(ReplayFrame)), follow ? 3000 : 10000);
                check(lost && reconnected && replay == !follow, follow
                    ? "THERM-46 the fake cooler reconnects without replay or automatic control writes when Keep settings is off"
                    : "THERM-46 the fake cooler reconnects and replays its settings when Keep settings is on");
            }
        }
        finally
        {
            File.Delete(unplugged);
            await CoolerClient.SetAsync(new { follow_cooler_button = restoreFollow }, CancellationToken.None);
        }
    }
}
#endif
