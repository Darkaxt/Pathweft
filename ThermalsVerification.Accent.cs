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
        long captured = settle.Generation;
        settle.Observe(1200000, "440000"); // status read is still outstanding
        settle.Observe(1200001, "330000");
        check(!settle.CanDispatch(1200002, "330000", "330000", captured)
            && settle.CanDispatch(1800001, "330000", "330000", settle.Generation),
            "THERM-49 audit 175: A→B→A during status read rejects the old generation until A settles again");
        var before = (await CoolerStatusNow()).Config;
        await VerifyAccentActivation(before, check);
        var projected = JsonSerializer.SerializeToElement(CoolingView.DiagnosticSettingsForVerification(before with { Colours = ["accent", "112233", "445566", "private"] }));
        check(projected.GetProperty("colours").EnumerateArray().Select(x => x.GetString()).SequenceEqual(new[] { "accent", "112233", "445566" })
            && !projected.TryGetProperty("accent_rgb", out _), "THERM-49 audit 184: diagnostics preserves accent swatch position without exporting arbitrary strings or resolved accent");
        string frames = Path.Combine(root, "cooler-frames.log");
        int Commits() => SharedLines(frames).Count(s => s.Contains("\"cmd\":\"43\""));
        async Task<long> Count() => (await CoolerClient.DeviceAsync(false, CancellationToken.None))?.Rows
            .Where(x => x.Label == "Light uploads saved to the cooler").Select(x => long.Parse(x.Value, CultureInfo.CurrentCulture)).SingleOrDefault() ?? -1;
        static Task<CoolerAnswer> Set(object patch) => CoolerClient.SetAsync(patch, CancellationToken.None);
        try
        {
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { now = AccentFixtureDay }, CancellationToken.None);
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
            int beforeRepair = SharedLines(frames).Length;
            var gearNoOp = new { name = "set_cooler", arguments = new { gear = (await CoolerStatusNow()).Config.Gear } };
            var noOp = result(await DeclineCoolerMcp67(root, gearNoOp, accentRepairNeeded: true));
            var declinedRepair = result(await DeclineCoolerMcp67(root, proposed, accentRepairNeeded: true));
            string localProfile = Path.Combine(root, "mcp-cooler-decline", "thermals.txt");
            bool noLocalWrite = !File.Exists(localProfile) || !File.ReadAllText(localProfile).Contains("cooleraccent=1");
            var repairRows = declinedRepair.Data.ValueKind == JsonValueKind.Object && declinedRepair.Data.TryGetProperty("review", out var review)
                ? review.GetProperty("changes").EnumerateArray().Select(row => row.GetProperty("setting").GetString()).ToArray() : [];
            check(!noOp.Error && noOp.Data.GetProperty("state").GetString() == "Nothing to change" && !declinedRepair.Error
                && declinedRepair.Data.GetProperty("state").GetString() == "Declined" && repairRows.SequenceEqual(new[] { "Windows accent follower" })
                && noLocalWrite && !SharedLines(frames).Skip(beforeRepair).Any(x => x.Contains("\"cmd\":\"43\"")),
                "THERM-49 audit 189: unrelated no-op stays inert and declining explicit local repair changes neither settings nor flash");
            var finalColour = settle.Observe(1800001, "330000");
            int atFirst = SharedLines(frames).Length;
            var first = await Set(new { accent_rgb = finalColour });
            _ = await Set(new { accent_rgb = finalColour });
            bool correctColour = SharedLines(frames).Skip(atFirst).Any(s => s.Contains("\"cmd\":\"47\"") && s.Contains("330000"));
            check(first?.Config?.AccentRgb == "330000" && correctColour && Commits() == commits + 1 && await Count() == uploads + 1,
                "THERM-49 the settled accent uploads once, an identical program is skipped, and Device information counts it");
            for (int i = 1; i < 9; i++) await Set(new { accent_rgb = $"33{i:X2}00" });
            string prior = (await CoolerStatusNow()).Config.AccentRgb;
            string lostAck = frames + ".commit-ack-lost";
            string commitError = null;
            int beforeLostAck = Commits();
            try
            {
                File.WriteAllText(lostAck, "");
                await Set(new { accent_rgb = "550000" });
            }
            catch (InvalidOperationException ex) { commitError = ex.Message; }
            finally { File.Delete(lostAck); }
            using var ledger = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureData, "cooler-light-writes.json")));
            bool missingAck = commitError?.Contains("did not acknowledge command 43") == true;
            int reserved = ledger.RootElement.GetProperty("accent_today").GetInt32(), sent = Commits() - beforeLostAck;
            long uncertain = ledger.RootElement.GetProperty("uncertain").GetInt64(), total = ledger.RootElement.GetProperty("total").GetInt64();
            check(missingAck && reserved == 10 && uncertain == 1 && total == uploads + 9 && sent == 1,
                $"THERM-49 audit 174: a sent commit with lost ACK leaves its durable allowance charged without advancing confirmed total (missingAck={missingAck}, error={commitError ?? "none"}, accent_today={reserved}/10, uncertain={uncertain}/1, total={total}/{uploads + 9}, sent43={sent}/1)");
            await Set(new { follow_cooler_button = false });
            await Set(new { connection = "disconnect" });
            await Set(new { connection = "connect" });
            bool replayPending = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, AccentReplayPending: true }, 25000);
            try { await Set(new { accent_rgb = prior }); }
            catch (InvalidOperationException) { }
            check(replayPending && Commits() == commits + 10, "THERM-49 audit 173: reconnect waits for settled RGB and even that replay cannot write beyond the daily cap");
            try { await Set(new { accent_rgb = "660000" }); }
            catch (InvalidOperationException) { }
            var log = await CoolerClient.DiagnosticsAsync(CancellationToken.None);
            check(Commits() == commits + 10 && await Count() == uploads + 9 && (await CoolerStatusNow()).Config.AccentRgb == prior
                && log?.LogTail?.Contains("accent light upload refused: daily limit reached") == true,
                "THERM-49 the eleventh automatic upload is refused and logged, leaving the last applied accent and counter unchanged");
            await Set(new { colours = new[] { "007799" } });
            check(Commits() == commits + 11 && await Count() == uploads + 10, "THERM-49 manual Apply still uploads and counts after the automatic cap");
            await Set(new { lights = "smart_temp", colours = new[] { "accent" } });
            await Set(new { accent_rgb = "221100" });
            check(Commits() == commits + 11 && await Count() == uploads + 10, "THERM-49 By temperature never uploads a custom program for accent changes");
        }
        finally
        {
            await Set(new { lights = before.Lights, colours = before.Colours.Length == 0 ? new[] { "FFFFFF" } : before.Colours,
                brightness = before.Brightness, light_speed = before.LightSpeed, mode = before.Mode, follow_cooler_button = before.FollowCoolerButton });
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { }, CancellationToken.None);
        }
    }

    const string AccentFixtureDay = "2030-01-02T12:00:00";

    static async Task VerifyAccentActivation(CoolerConfigInfo before, Action<bool, string> check)
    {
        var after = (await CoolerStatusNow()) with { Config = before with { Lights = "single", Colours = ["accent"] } };
        int sent = 0, armed = 0;
        bool flag = false;
        Task<CoolerAnswer> LostReply() { sent++; throw new InvalidOperationException("reply lost", new IOException()); }
        Task Activate(CoolerConfigInfo cfg) => CoolerClient.ReconcileAccentAsync(cfg.UsesAccent, () => flag, value => flag = value,
            () => false, () => { armed++; return Task.CompletedTask; });
        var recovered = await CoolerChangeWindow.SendAndReadBack(LostReply, () => Task.FromResult(after), x => x.Config.UsesAccent, Activate);
        check(sent == 1 && armed == 1 && flag && recovered.State == "Confirmed", "THERM-49 audit 180: lost mutation reply arms the helper from readback without another mutation");

        Task Locked(CoolerConfigInfo cfg) => CoolerClient.ReconcileAccentAsync(cfg.UsesAccent, () => false,
            _ => throw new UnauthorizedAccessException("locked thermals settings"), () => false, () => throw new InvalidOperationException("unexpected start"));
        var refused = await CoolerChangeWindow.SendAndReadBack(LostReply, () => Task.FromResult(after), x => x.Config.UsesAccent, Locked);
        check(refused.State == "Partly applied" && refused.Detail.Contains("locked thermals settings"), "THERM-49 audit 182: access denied on initial local persistence produces a partial result");
        flag = false;
        Task RollbackLocked(CoolerConfigInfo cfg) => CoolerClient.ReconcileAccentAsync(cfg.UsesAccent, () => flag,
            value => { if (!value) throw new IOException("rollback locked"); flag = value; }, () => false,
            () => throw new InvalidOperationException("helper start failed"));
        var partial = await CoolerChangeWindow.SendAndReadBack(async () => { await RollbackLocked(after.Config); return null; },
            () => Task.FromResult(after), x => x.Config.UsesAccent, Locked);
        check(partial.State == "Partly applied" && partial.Detail.Contains("helper start failed") && partial.Detail.Contains("rollback locked"),
            "THERM-49 audits 180/182: a local activation failure with an inner exception and a failed rollback is still partial");

        flag = false;
        await CoolerClient.ReconcileAccentAsync(true, () => flag, v => flag = v, () => true,
            () => throw new InvalidOperationException("a hotkey must not restart its own agent"));
        check(flag, "THERM-49 audit 183: a running agent reconciles the flag without restarting itself");

        flag = false;
        bool ready = true, signIn = false;
        var repaired = await CoolerChangeWindow.RepairLocalAccent(after,
            () => CoolerClient.ReconcileAccentAsync(true, () => flag, value => flag = value, () => false,
                () => ready ? Task.CompletedTask : throw new InvalidOperationException("unexpected start")),
            () => (flag, ready, signIn));
        check(repaired.State == "Confirmed" && flag && !signIn && repaired.LocalState == "Accent flag: on; helper: ready; Start with Windows: off",
            "THERM-49 audit 193: local repair confirms a ready helper without claiming or enabling sign-in");

        flag = ready = false;
        var localPartial = await CoolerChangeWindow.RepairLocalAccent(after, () => RollbackLocked(after.Config), () => (flag, ready, signIn));
        check(localPartial.State == "Partly applied" && flag && !signIn && localPartial.Detail.Contains("rollback locked")
            && localPartial.LocalState == "Accent flag: on; helper: not ready; Start with Windows: off",
            "THERM-49 audit 193: failed rollback reports a partial outcome and reads back the flag left on");
    }

    static async Task VerifyAccentReservationAfterRestart(string frames, Action<bool, string> check)
    {
        static Task<CoolerAnswer> Set(object patch) => CoolerClient.SetAsync(patch, CancellationToken.None);
        int Commits() => SharedLines(frames).Count(s => s.Contains("\"cmd\":\"43\""));
        var before = (await CoolerStatusNow()).Config;
        try
        {
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { now = AccentFixtureDay }, CancellationToken.None);
            await Set(new { lights = "single", colours = new[] { "accent" }, mode = "gear" });
            int mark = Commits();
            await Set(new { enabled = true });
            bool pending = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, AccentReplayPending: true }, 25000);
            string refused = null;
            try { await Set(new { accent_rgb = "660000" }); }
            catch (InvalidOperationException ex) { refused = ex.Message; }
            check(pending && refused?.Contains("daily limit") == true && Commits() == mark,
                "THERM-49 audit 174: restarted service still refuses another commit after the uncertain tenth reservation");

            const string nextDay = "2030-01-03T12:00:00";
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { now = nextDay }, CancellationToken.None);
            var next = await Set(new { accent_rgb = "660000" });
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { now = AccentFixtureDay }, CancellationToken.None);
            refused = null;
            try { await Set(new { accent_rgb = "660011" }); }
            catch (InvalidOperationException ex) { refused = ex.Message; }
            check(next?.Outcome == "applied" && refused?.Contains("daily limit") == true && Commits() == mark + 1,
                $"THERM-49 audit 174: after charging D+1, correcting the clock back to D retains the cap (D+1={next?.Outcome}, D={refused}, sent43={Commits() - mark})");

            await HardwareClient.Shared.RequestAsync("cooler_clock", new { now = "2030-01-03T23:59:59", after_light_reservation = "2030-01-04T00:00:00" }, CancellationToken.None);
            refused = null;
            try { await Set(new { accent_rgb = "660022" }); }
            catch (InvalidOperationException ex) { refused = ex.Message; }
            string fixtureData = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_DATA");
            using var ledger = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureData, "cooler-light-writes.json")));
            var counts = ledger.RootElement.GetProperty("accent_by_date");
            int oldDay = counts.GetProperty("2030-01-02").GetInt32(), reservedDay = counts.GetProperty("2030-01-03").GetInt32();
            bool chargedNewDay = counts.TryGetProperty("2030-01-04", out _);
            long uncertain = ledger.RootElement.GetProperty("uncertain").GetInt64();
            check(refused?.Contains("local date changed") == true && Commits() == mark + 1 && oldDay == 10 && reservedDay == 2 && !chargedNewDay && uncertain == 2,
                $"THERM-49 audit 174: midnight during durable reservation aborts before 43 and keeps the old-day charge (error={refused}, sent43={Commits() - mark}, D={oldDay}, D+1={reservedDay}, charged D+2={chargedNewDay}, uncertain={uncertain})");
        }
        finally
        {
            await Set(new { enabled = false });
            await Set(new { lights = before.Lights, colours = before.Colours, mode = before.Mode });
            await HardwareClient.Shared.RequestAsync("cooler_clock", new { }, CancellationToken.None);
        }
    }
}
#endif
