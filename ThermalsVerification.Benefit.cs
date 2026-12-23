#if DEBUG
// THRM cooling-benefit and noise-test verification (695dfb5), https://github.com/TIANLI0/THRM.
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using FileExplorer.Thermals;
using Pathweft.Hardware.Cooler;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCoolingTestLease(string data, Action<bool, string> check)
    {
        VerifyCoolingReportStorage(data, check);
        string unplugged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data))!, "cooler-frames.log.unplugged");
        var before = (await CoolerStatusNow())?.Config;
        if (before == null) { check(false, "THERM-55/56 fake cooler settings available"); return; }
        var owner = Guid.NewGuid();
        var cancel = CancellationToken.None;
        Task<CoolerAnswer> Set(object patch) => CoolerClient.SetAsync(patch, cancel);
        Task<JsonElement> Noise(string action, int rpm = 0) => CoolerClient.NoiseLeaseAsync(action, owner, cancel, rpm);
        async Task<bool> Refused(Func<Task> operation)
        {
            try { await operation(); return false; }
            catch (InvalidOperationException) { return true; }
        }
        try
        {
            await Set(new { enabled = true, mode = "fixed", rpm = 1700 });
            bool ready = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, CurrentRpm: 1700 }, 12000);
            check(ready, "THERM-55/56 fake cooler running the saved speed");
            if (!ready) return;
            await Noise("begin"); await Noise("set_rpm", 1000);
            check(await Refused(() => Set(new { rpm = 1800 }))
                && await Refused(() => CoolerClient.NoiseLeaseAsync("begin", Guid.NewGuid(), cancel)),
                "THERM-55/56 test lease refuses settings changes and a competing owner");
            check((await CoolerStatusNow())?.Config?.FixedRpm == 1700, "THERM-55/56 temporary RPM does not replace saved speed");
            var end = await Noise("end");
            check(HardwareClient.Text(end, "outcome") == "ended" && HardwareClient.Text(end, "restore_error") == null
                && await UntilTrue(async () => (await CoolerStatusNow())?.CurrentRpm == 1700, 4000), "THERM-56 end restores the previous speed");
            check(await Refused(() => CoolerClient.NoiseLeaseAsync("save", owner, cancel, points: [new(1000, 0), new(2000, 2)])),
                "THERM-56 incomplete sweep cannot be saved");
            await Noise("begin"); await Noise("set_rpm", 1000);
            await Set(new { connection = "disconnect" });
            end = await Noise("end");
            check(HardwareClient.Text(end, "outcome") == "disconnected" && HardwareClient.Text(end, "restore_error") == null,
                "THERM-55/56 intentional disconnect restores before closing the cooler");
            await Set(new { connection = "connect" });
            check(await UntilTrue(async () => (await CoolerStatusNow())?.CurrentRpm == 1700, 4000), "THERM-55/56 fake cooler replays after reconnect");
            await Noise("begin"); await Noise("set_rpm", 1000);
            await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = "suspend" }, cancel);
            end = await Noise("end");
            check(HardwareClient.Text(end, "outcome") == "suspended" && HardwareClient.Text(end, "restore_error") == null
                && HardwareClient.Text(end, "test_error") == "Test stopped: the PC went to sleep.",
                "THERM-55/56 suspend restores test settings before ordinary suspend policy");
            await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = "resume" }, cancel);
            bool resumed = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, CurrentRpm: 1700 }, 12000);
            check(resumed, "THERM-55/56 fake cooler resumes with saved speed");
            if (!resumed) return;
            await Noise("begin"); await Noise("set_rpm", 1000);
            using (var requester = new NetworkClient(HardwareClient.Shared.PipeName, "fake hardware service"))
            {
                await Noise("end");
                await requester.RequestAsync("noise_lease", new { action = "begin", owner }, cancel);
                await requester.RequestAsync("noise_lease", new { action = "set_rpm", owner, rpm = 1000 }, cancel);
                check(await UntilTrue(async () => (await CoolerStatusNow())?.CurrentRpm == 1000, 4000),
                    "THERM-55/56 disappearing client had actually changed the fake cooler speed");
            }
            // No heartbeat or release from the vanished client. Status reads on our other connection cannot renew it.
            bool expired = await UntilTrue(async () => (await CoolerStatusNow())?.CurrentRpm == 1700, 17000);
            end = await Noise("end");
            check(expired && HardwareClient.Text(end, "outcome") == "client_lost" && HardwareClient.Text(end, "restore_error") == null,
                "THERM-55/56 closing the requesting connection without release restores on heartbeat expiry");
            await VerifyCoolingTestThrm(data, check);
            await Noise("begin"); await Noise("set_rpm", 1000);
            File.WriteAllText(unplugged, "");
            bool lost = await UntilTrue(async () =>
            {
                end = await Noise("get"); // Read without ending or renewing the lease.
                return HardwareClient.Text(end, "outcome") == "disconnected";
            }, 10000);
            check(lost && HardwareClient.Text(end, "restore_error") != null,
                "THERM-55/56 physical disconnect distinctly reports the failed restore");
        }
        finally
        {
            File.Delete(unplugged);
            try { await Noise("end"); } catch (InvalidOperationException) { }
            await Set(new { enabled = before.Enabled, mode = before.Mode, rpm = before.FixedRpm });
        }
    }

    async Task VerifyCoolingTestThrm(string data, Action<bool, string> check)
    {
        string name = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_THRM_PIPE");
        if (string.IsNullOrEmpty(name)) { check(false, "THERM-55/56 fake THRM pipe is configured"); return; }
        string frames = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data))!, "cooler-frames.log");
        var owner = Guid.NewGuid();
        var cancel = CancellationToken.None;
        var prior = await CoolerClient.BenefitAsync("get", null, cancel);
        var beginning = await CoolerClient.NoiseLeaseAsync("begin", owner, cancel);
        check(HardwareClient.Text(beginning, "outcome") == "running" && HardwareClient.Text(beginning, "test_error") == null
            && HardwareClient.Text(beginning, "restore_error") == null, "THERM-55/56 a new test starts with clean result fields");
        await CoolerClient.NoiseLeaseAsync("set_rpm", owner, cancel, 1000);
        int mark = SharedLines(frames).Length;
        using (var fakeThrm = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            JsonElement ended = default;
            bool seen = await UntilTrue(async () =>
            {
                ended = await CoolerClient.NoiseLeaseAsync("get", owner, cancel);
                return HardwareClient.Text(ended, "outcome") == "thrm_running";
            }, 10000);
            check(seen && HardwareClient.Text(ended, "test_error") == "Test stopped: THRM took control of the cooler."
                && !SharedLines(frames)[mark..].Any(f => f.Contains("\"cmd\":\"21\"")), "THERM-55/56 THRM takeover stops the lease without a restore write");
            var after = await CoolerClient.BenefitAsync("get", null, cancel);
            check(new[] { "outcome", "test_error", "restore_error" }.All(key => HardwareClient.Text(prior, key) == HardwareClient.Text(after, key)),
                "THERM-55/56 noise termination does not modify the benefit test result");
        }
        await CoolerClient.NoiseLeaseAsync("end", owner, cancel);
        check(await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, CurrentRpm: 1700 }, 12000),
            "THERM-55/56 fake cooler resumes saved fixed mode after THRM leaves");
    }

    // Called around the scenario's existing final fake shutdown. The caller takes the frame mark after setup.
    async Task<object> BeginCoolingTestForShutdown(Action<bool, string> check)
    {
        var owner = Guid.NewGuid();
        var cancel = CancellationToken.None;
        await CoolerClient.SetAsync(new { enabled = true, mode = "fixed", rpm = 1700 }, cancel);
        bool ready = await UntilTrue(async () => (await CoolerStatusNow()) is { Connected: true, CurrentRpm: 1700 }, 12000);
        check(ready, "THERM-55/56 fake cooler running the previous mode before shutdown test");
        if (!ready) return null;
        await CoolerClient.NoiseLeaseAsync("begin", owner, cancel);
        var step = await CoolerClient.NoiseLeaseAsync("set_rpm", owner, cancel, 1000);
        check(HardwareClient.Text(step, "outcome") == "running", "THERM-55/56 the test lease is active before shutdown");
        return owner;
    }

    async Task VerifyCoolingTestShutdownAfter(object owner, string coolerLog, int stopMark, Action<bool, string> check)
    {
        if (owner is not Guid id) return;
        using var cancel = new CancellationTokenSource(10000);
        var end = await CoolerClient.NoiseLeaseAsync("end", id, cancel.Token);
        bool ended = HardwareClient.Text(end, "outcome") == "shutdown";
        var commands = SharedLines(coolerLog)[stopMark..];
        bool restored = commands.Any(f => f.Contains("\"cmd\":\"21\"") && f.Contains("\"payload\":\"A406\""));
        bool stopped = commands.Any(f => f.Contains("\"cmd\":\"21\"") && f.Contains("\"payload\":\"0000\""));
        var saved = (await CoolerStatusNow())?.Config;
        check(ended && stopped && !restored && HardwareClient.Text(end, "test_error") == "Test aborted by Windows shutdown."
            && HardwareClient.Text(end, "restore_error") == null && saved is { Mode: "fixed", FixedRpm: 1700 },
            "THERM-55/56 shutdown aborts the lease, stops fan outputs and retains the saved mode without a restore write");
    }

    static void VerifyCoolingReportStorage(string data, Action<bool, string> check)
    {
        string path = Path.Combine(data, "benefit-persistence-verification.json");
        var report = GoldenBenefitReport();
        try
        {
            CoolerBenefitStore.Write(path, report);
            // Same cold persistence read as a restarted CoolerControl; no in-memory state is shared.
            var disk = CoolerBenefitStore.Read(path);
            check(disk != null && CoolerBenefitText.Format(disk, DateTimeOffset.UnixEpoch) == GoldenBenefitText.ReplaceLineEndings("\n") + "\n"
                && !ReferenceEquals(disk, report), "THERM-55 latest report survives a cold read from disk");
            CoolerBenefitStore.Clear(path);
            check(!File.Exists(path) && CoolerBenefitStore.Read(path) == null, "THERM-55 clear removes the stored report");
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    private static BenefitReport GoldenBenefitReport()
    {
        BenefitStep[] steps =
        [
            new(1000, 1000, 70, 60, 25, 5, 1200, 1300, 10, 1, 2, true, true, [new("cpu/package", "Package", 70)]),
            new(2000, 2000, 68, 59, 27, 6, 1100, 1200, 10, 1, 2, true, true, [new("cpu/package", "Package", 68)]),
            new(3000, 3000, 67, 58, 28, 6, 1000, 1100, 10, 1, 2, true, true, [new("cpu/package", "Package", 67)]),
        ];
        NoisePoint[] noise = [new(1000, 0), new(2000, 3), new(3000, 8)];
        return new(DateTimeOffset.UnixEpoch, "Fixture pad", "Fixture CPU", "Fixture GPU", "Steady load", steps,
            CoolerBenefitAnalysis.Analyze(steps, noise), noise);
    }

    private const string GoldenBenefitText = """
        Pathweft cooling benefit report
        ===============================
        Generated: 1970-01-01T00:00:00+00:00

        Machine and workload
        --------------------
        Measured at: 1970-01-01T00:00:00+00:00
        Cooler model: Fixture pad
        CPU: Fixture CPU
        GPU: Fixture GPU
        Workload: Steady load

        How the data was collected
        --------------------------
        The user holds one workload unchanged. At each speed the cooler spins up, then temperature must stay within 1.5 C across six polls after at least 30 s. The test samples for 15 s, marking the step unsettled if it still drifted at 150 s.
        The cooler is the external pad; laptop fans are internal. Temperatures are C, power is W, and speeds are RPM. Zero means unavailable for individual temperature, power and fan fields.

        Per-step measurements
        ---------------------
         target  actual   cpuT   gpuT   cpuW   gpuW  cpuFan  gpuFan    n     dT     dW  settled  reached
           1000    1000   70.0   60.0   25.0    5.0    1200    1300   10    1.0    2.0  True     True
           2000    2000   68.0   59.0   27.0    6.0    1100    1200   10    1.0    2.0  True     True
           3000    3000   67.0   58.0   28.0    6.0    1000    1100   10    1.0    2.0  True     True

        Per-sensor readings (C) at each cooler speed
        -------------------------------------------
        A blank cell means the sensor had no valid reading at that step.
        Sensor | 1000 | 2000 | 3000
        Package (cpu/package) | 70.0 | 68.0 | 67.0

        Analysis produced by Pathweft
        -----------------------------
        Compared range: 1000 RPM -> 3000 RPM
        Changes: -3.0 C, +4.0 W, -200 RPM internal fan
        Per 1000 RPM: -1.5 C, +2.0 W, -100.0 RPM internal fan
        Diminishing-returns knee: 3000 RPM
        Best benefit per dB of added noise: 2000 RPM
        Regime: Mixed. Temperature fell and sustained power rose under this workload.
        Reliability: no problems detected.

        Measured noise profile
        ----------------------
        Relative A-weighted dB above the quietest speed, not absolute sound pressure level.
           1000 0.0
           2000 3.0
           3000 8.0
        """;

    static void VerifyCoolingTests(Action<bool, string> check)
    {
        BenefitFrame Frame(double? temp = 70, double? power = 20) => new(temp, null, power, null, 1500, 0, []);
        check(CoolerBenefitRun.LoadError(null) != null && CoolerBenefitRun.LoadError(Frame(power: null)) != null
            && CoolerBenefitRun.LoadError(Frame(power: 19.9)) != null && CoolerBenefitRun.LoadError(Frame()) == null,
            "THERM-55 missing power and 19.9 W refused; exactly 20 W accepted");
        long now = 0;
        int target = 0;
        List<int> writes = [];
        var run = new CoolerBenefitRun(() => now, () => Frame(), () => target, rpm => { target = rpm; writes.Add(rpm); });
        run.Start();
        foreach (int speed in new[] { 1000, 1600, 2200, 2800, 3400, 4000 })
        {
            check(run.Phase == "spinning" && target == speed, "THERM-55 step starts with its prescribed fan command");
            for (int i = 0; i < 2; i++) { now += 700; run.Tick(); }
            check(run.Phase == "spinning", "THERM-55 two hit polls are not enough");
            now += 700; run.Tick();
            for (int i = 0; i < 9; i++) { now += 3000; run.Tick(); }
            check(run.Phase == "settling", "THERM-55 stable temperature cannot skip the 30-second minimum");
            now += 3000; run.Tick();
            check(run.Phase == "sampling", "THERM-55 stable temperature starts sampling at 30 seconds");
            for (int i = 0; i < 9; i++) { now += 1500; run.Tick(); }
            now += 1500;
            check(run.Tick() == (speed == 4000) && run.Steps[^1] is { Samples: 10, Settled: true, Reached: true },
                "THERM-55 sample window lasts fifteen seconds with ten frames; final speed ends sweep");
        }
        check(writes.SequenceEqual([1000, 1600, 2200, 2800, 3400, 4000]), "THERM-55 commands exactly six speed steps");
        now = 0;
        var stalled = new CoolerBenefitRun(() => now, () => now < 154200 ? null : Frame(), () => 600, _ => { });
        stalled.Start();
        for (int i = 0; i < 6; i++) { now += 700; stalled.Tick(); }
        check(stalled.Phase == "settling", "THERM-55 five small changes permit an unreachable speed to proceed");
        for (int i = 0; i < 49; i++) { now += 3000; stalled.Tick(); }
        check(stalled.Phase == "settling", "THERM-55 missing and stale frames cannot settle");
        now += 3000; stalled.Tick();
        check(stalled.Phase == "sampling", "THERM-55 wait cap is 150 seconds even without a valid frame");
        for (int i = 0; i < 10; i++) { now += 1500; stalled.Tick(); }
        check(stalled.Steps[0] is { Settled: false, Reached: false, ActualRpm: 600 }, "THERM-55 records unsettled and unreachable, not target RPM");
        now = 0;
        var unreported = new CoolerBenefitRun(() => now, () => null, () => 0, _ => { });
        unreported.Start();
        for (int i = 0; i < 35; i++) { now += 700; unreported.Tick(); }
        check(unreported.Phase == "spinning", "THERM-55 missing speed before deadline does not count as a stall");
        now = 25000; unreported.Tick();
        check(unreported.Phase == "settling", "THERM-55 missing speed hits exact 25-second deadline");

        BenefitStep Step(int rpm, double temp, double power) => new(rpm, rpm, temp, 0, power, 0, 1000, 0, 10, 0, 0, true, true, []);
        var baseline = Step(1000, 70, 30);
        BenefitAnalysis Analyze(params BenefitStep[] steps) => CoolerBenefitAnalysis.Analyze(steps, []);
        check(Analyze(baseline, Step(2000, 68, 33)).Regime == "Mixed" && Analyze(baseline, Step(2000, 69, 33)).Regime == "Thermal limited"
            && Analyze(baseline, Step(2000, 68, 32)).Regime == "Power limited" && Analyze(baseline, Step(2000, 69, 32)).Regime == "Inconclusive",
            "THERM-55 all regimes at inclusive temperature and power boundaries");
        check(Analyze(baseline).Regime == "Inconclusive" && Analyze(baseline, Step(2000, 68, 33)).Warnings.Contains("Too few valid steps"),
            "THERM-55 minimum valid step boundaries");
        var mid = Step(2000, 66, 30); var end = Step(3000, 65.5, 30);
        var noise = new[] { new NoisePoint(1000, 0), new NoisePoint(3000, 10) };
        var result = CoolerBenefitAnalysis.Analyze([baseline, mid, end], noise);
        check(result.KneeRpm == 2000 && result.WorthwhileRpm == 2000 && CoolerBenefitAnalysis.NoiseAt(2000, noise) == 5,
            "THERM-55 knee and interpolated best benefit per added noise");
        check(Analyze(Step(1000, 70, 14), Step(2000, 69, 14.9)).Warnings.Contains("Load too light")
            && !Analyze(Step(1000, 70, 14), Step(2000, 69, 15)).Warnings.Contains("Load too light"), "THERM-55 strict 15 W light load warning");
        check(!Analyze(baseline, mid, end with { CpuPower = 37.5 }).Warnings.Contains("Load unstable")
            && Analyze(baseline, mid, end with { CpuPower = 37.6 }).Warnings.Contains("Load unstable"), "THERM-55 strict 25% power drift warning");
        check(Analyze(baseline, mid, end with { TempRange = 3, PowerRange = 15, ActualRpm = 2750 }).Warnings.Length == 0
            && Analyze(baseline, mid, end with { TempRange = 3.1 }).Warnings.Contains("At least one step did not settle")
            && Analyze(baseline, mid, end with { PowerRange = 15.1 }).Warnings.Contains("At least one step did not settle")
            && Analyze(baseline, mid, end with { ActualRpm = 2749 }).Warnings.Contains("At least one speed was unreachable"),
            "THERM-55 spread and reachability thresholds");
        string golden = "Pathweft cooling benefit report\n===============================\nGenerated: 1970-01-01T00:00:00+00:00\n\nNo measurement report is stored yet.\n";
        check(CoolerBenefitText.Format(null, DateTimeOffset.UnixEpoch) == golden, "THERM-55 empty text export matches golden text");
        var measured = new BenefitReport(DateTimeOffset.UnixEpoch, "Fixture pad", "Fixture CPU", null, "Steady load", [baseline, mid, end], result, noise);
        var copy = JsonSerializer.Deserialize<BenefitReport>(JsonSerializer.Serialize(measured));
        check(copy.Created == measured.Created && copy.Noise.SequenceEqual(noise) && copy.Steps.Length == 3
            && CoolerBenefitText.Format(copy, DateTimeOffset.UnixEpoch).Contains("Best benefit per dB of added noise: 2000 RPM\n"),
            "THERM-55 complete report round-trips with analysis and noise used for its text export");

        var pcm = new float[NoiseAnalysis.Window];
        check(NoiseAnalysis.Level(pcm, 48000) == NoiseAnalysis.Floor, "THERM-56 silent PCM clamps to -120 dB");
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (float)Math.Sin(2 * Math.PI * 1000 * i / 48000) * .5f;
        double high = NoiseAnalysis.Level(pcm, 48000);
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (float)Math.Sin(2 * Math.PI * 100 * i / 48000) * .5f;
        double low = NoiseAnalysis.Level(pcm, 48000);
        check(Math.Abs(NoiseAnalysis.AWeight(1000)) < .1 && Math.Abs(NoiseAnalysis.AWeight(100) + 19.1) < .3 && high - low is > 18 and < 21,
            "THERM-56 A-weighting known frequencies and weighted synthetic PCM");
        var first = NoiseAnalysis.Summarize([-60, -55, -45, -120]); var retry = NoiseAnalysis.Summarize([-61, -60, -59]);
        check(first == (-55, 15) && NoiseAnalysis.Choose(first, retry) == (-60, 2)
            && NoiseAnalysis.Choose(first, NoiseAnalysis.Summarize([-120])) == first, "THERM-56 median excludes floor and repeat uses a quieter spread, not silence");
        var sound = NoiseAnalysis.Analyze([new(1000, 1000, -60), new(1250, 1040, -60), new(1500, 1500, -53), new(2000, 2000, -57)]);
        check(sound is { Rise: 7, Knee: 1000, Resonance: 1500, LowConfidence: false } && sound.Profile.Length == 3,
            "THERM-56 nearby actual speeds merge and interior peak shows knee and resonance");
        check(NoiseAnalysis.Analyze([new(1000, 1000, -60), new(1500, 1500, -57.1)]) is { LowConfidence: true }
            && NoiseAnalysis.Analyze([new(1000, 1000, -120), new(1500, 1500, -53)]) == null,
            "THERM-56 small rise warns and silent capture cannot be saved");
    }
}
#endif
