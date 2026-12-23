// Adapted from THRM frontend cooling-benefit.ts/noise-test.ts and internal/coreapp/cooling_benefit.go (695dfb5), https://github.com/TIANLI0/THRM.
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed partial class CoolerControl
{
    private sealed record TestLease(Guid Owner, string Kind, CoolerConfig Previous, int? PreviousRpm, long Touched);
    private volatile TestLease testLease;
    private sealed class TestResult
    {
        public Guid Owner;
        public string Outcome, Error, RestoreError;
    }
    private TestResult benefitResult = new(), noiseResult = new();
    private int? deferredTestFnQ;
    private int noiseSteps;
    private string benefitModel, benefitCpu, benefitGpu, benefitWorkload;
    private CoolerBenefitRun benefitRun;
    private string BenefitPath => Path.ChangeExtension(path, "benefit.json");
    private string benefitSampleCpu;
    private BenefitReport benefitReport;
    private bool reportLoaded;

    private static long TestTime() => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    private void RefuseDuringTest()
    {
        if (testLease != null) throw new RequestException("A cooling benefit or noise test is using the cooler.");
    }

    private void BeginTest(Guid owner, string kind)
    {
        RefuseDuringTest();
        if (shutDown || suspended || thrmRunning || userDisconnected || !config.Enabled || replayDeferred || !replayed
            || device is not { Broken: false, Alive: true, StatusFresh: true })
            throw new RequestException("Connect the cooler and let Pathweft take control first.");
        int? previousRpm = device.Status is { Realtime: true } s ? s.TargetRpm : null;
        if (config.Mode == "curve" && previousRpm == null)
            throw new RequestException("The configured curve does not currently control the cooler.");
        var result = new TestResult { Owner = owner, Outcome = "running" };
        if (kind == "benefit") benefitResult = result; else noiseResult = result;
        testLease = new(owner, kind, config.Clone(), previousRpm, TestTime());
        if (shutDown)
        {
            testLease = null;
            throw new RequestException("Windows is shutting down.");
        }
    }

    private void TouchTest(Guid owner, string kind)
    {
        if (testLease is not { } lease || lease.Owner != owner || lease.Kind != kind)
            throw new RequestException("This test no longer controls the cooler.");
        testLease = lease with { Touched = TestTime() };
    }

    // The test never changes the saved configuration. At shutdown the output-stop policy supersedes a live restore.
    private void EndTest(string outcome, string failure = null)
    {
        if (testLease is not { } lease) return;
        if (shutDown) { outcome = "shutdown"; failure = "Test aborted by Windows shutdown."; }
        else if (thrmRunning) { outcome = "thrm_running"; failure = "Test stopped: THRM took control of the cooler."; }
        else if (outcome == "suspended") failure = "Test stopped: the PC went to sleep.";
        var result = lease.Kind == "benefit" ? benefitResult : noiseResult;
        result.Outcome = outcome;
        result.Error = failure;
        try
        {
            if (outcome is "shutdown" or "thrm_running") return;
            if (device is not { Broken: false, Alive: true }) throw new CoolerException("The cooler is disconnected.");
            if (lease.Previous.Mode == "curve")
            {
                int prior = lease.PreviousRpm.Value;
                device.SetRpm(prior);
                lastTarget = prior;
                ResetThermalHistory();
            }
            else ApplyMode(lease.Previous);
            // Discard a button change reported during the temporary sweep rather than persisting it as a new mode.
            device.TakeButtonGear();
        }
        catch (Exception ex) when (ex is CoolerException or IOException or InvalidOperationException)
        {
            result.RestoreError = "Restoring fan settings failed: " + ex.Message;
            replayed = false;
            replayNextConnection = true;
            log.Write("Cooler: test ended, but restoring fan settings failed.");
        }
        finally
        {
            benefitRun = null;
            testLease = null;
            if (outcome is "shutdown" or "service_stopped") deferredTestFnQ = null;
            else if (outcome is not ("thrm_running" or "suspended" or "disconnected")) ApplyDeferredTestFnQ();
        }
    }

    private void ApplyDeferredTestFnQ()
    {
        if (deferredTestFnQ is not int raw || testLease != null || shutDown || suspended || thrmRunning
            || userDisconnected || !config.Enabled || device is not { Broken: false, Alive: true }) return;
        deferredTestFnQ = null;
        FnQChanged(raw);
    }

    private bool StepTest()
    {
        if (testLease == null) return false;
        if (device is not { Broken: false, Alive: true } || thrmRunning || userDisconnected)
            EndTest("disconnected", "The cooler connection was lost.");
        else if (TestTime() - testLease.Touched >= 12000)
            EndTest("client_lost", "The test window stopped responding.");
        else if (benefitRun != null)
        {
            try
            {
                if (benefitRun.Tick())
                {
                    var steps = benefitRun.Steps.ToArray();
                    var noise = testLease.Previous.Tuning.NoiseProfile ?? [];
                    var result = new BenefitReport(DateTimeOffset.UtcNow, benefitModel, benefitCpu, benefitGpu, benefitWorkload,
                        steps, CoolerBenefitAnalysis.Analyze(steps, noise), noise);
                    EndTest("completed");
                    if (benefitResult.Outcome == "completed") SaveBenefit(result);
                }
            }
            catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (testLease != null) EndTest("failed", ex.Message);
                else { benefitResult.Outcome = "failed"; benefitResult.Error = "The report could not be saved: " + ex.Message; }
            }
        }
        return testLease != null;
    }

    private int TestRpm() => device is { StatusFresh: true, Status: { } s } ? s.CurrentRpm : 0;

    private BenefitFrame BenefitSensors()
    {
        Reading reading;
        long at;
        lock (sync) { reading = latest; at = sampleAt; }
        if (reading == null || at == 0 || Stopwatch.GetElapsedTime(at) > TimeSpan.FromSeconds(3)) return null;
        double? Value(float? value) => value is float f && float.IsFinite(f) && f > 0 ? f : null;
        IEnumerable<BenefitSensor> Group(string prefix, TempSensor[] items) => (items ?? [])
            .Where(s => s.Temp > 0 && !string.IsNullOrEmpty(s.Key)).Select(s => new BenefitSensor(prefix + s.Key, s.Name, s.Temp));
        var sensors = Group("cpu/", reading.CpuSensors).Concat(Group("gpu/", reading.GpuSensors))
            .Concat((reading.Parts ?? []).Where(p => Value(p.Temp).HasValue)
                .Select(p => new BenefitSensor(p.Kind + "/" + p.Name, p.Name, p.Temp.Value))).ToArray();
        bool freshTemperature = reading.TemperatureTime != default && DateTimeOffset.UtcNow - reading.TemperatureTime <= TimeSpan.FromSeconds(3);
        return new(freshTemperature ? Value(reading.CpuTemp) : null, freshTemperature ? Value(reading.GpuTemp) : null,
            Value(reading.CpuPower), Value(reading.GpuPower), FanRpm(reading.Fans, "cpu"), FanRpm(reading.Fans, "gpu"),
            freshTemperature ? sensors : []);
    }

    private BenefitReport LatestBenefit()
    {
        if (reportLoaded) return benefitReport;
        try
        {
            benefitReport = CoolerBenefitStore.Read(BenefitPath);
            reportLoaded = true;
            return benefitReport;
        }
        catch (JsonException) { throw new RequestException("The stored cooling benefit report is unreadable."); }
    }

    private void SaveBenefit(BenefitReport result)
    {
        CoolerBenefitStore.Write(BenefitPath, result);
        benefitReport = result;
        reportLoaded = true;
    }

    private static Guid TestOwner(JsonElement request)
    {
        if (request.TryGetProperty("owner", out var owner) && owner.ValueKind == JsonValueKind.String
            && owner.TryGetGuid(out var id) && id != Guid.Empty) return id;
        throw new RequestException("A test owner is required.");
    }

    private object BenefitRequest(JsonElement request)
    {
        string action = request.GetProperty("action").GetString();
        // Do not start a mutation and then fail its reply because an existing report is unreadable.
        if (action == "start") LatestBenefit();
        switch (action)
        {
            case "start":
                var id = TestOwner(request);
                string reason = CoolerBenefitRun.LoadError(BenefitSensors());
                if (reason != null) throw new RequestException(reason);
                string label = request.TryGetProperty("workload", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString().Trim() : "";
                if (label.Length > 120 || label.Any(char.IsControl)) throw new RequestException("Use a single-line workload label of at most 120 characters.");
                BeginTest(id, "benefit");
                benefitModel = device.Model;
                lock (sync) { benefitCpu = benefitSampleCpu; benefitGpu = latest?.Gpus?.FirstOrDefault(g => g.Key == latest.Gpu)?.Name; }
                benefitWorkload = label;
                benefitRun = new(TestTime, BenefitSensors, TestRpm, device.SetRpm);
                try { benefitRun.Start(); }
                catch (CoolerException ex) { EndTest("failed", ex.Message); }
                break;
            case "abort":
                var owner = TestOwner(request);
                if (testLease is { Kind: "benefit" } running && running.Owner == owner) EndTest("cancelled");
                else if (owner != benefitResult.Owner) throw new RequestException("This test does not own the cooler.");
                break;
            case "get":
                if (request.TryGetProperty("owner", out var heartbeat) && heartbeat.ValueKind == JsonValueKind.String
                    && heartbeat.TryGetGuid(out var heartbeatId))
                {
                    if (heartbeatId != benefitResult.Owner) throw new RequestException("This test no longer owns the cooler.");
                    if (testLease is { Kind: "benefit" }) TouchTest(heartbeatId, "benefit");
                }
                break;
            case "clear":
                RefuseDuringTest();
                CoolerBenefitStore.Clear(BenefitPath);
                benefitReport = null;
                reportLoaded = true;
                break;
            case "export_text": return new { ok = true, text = CoolerBenefitText.Format(LatestBenefit(), DateTimeOffset.UtcNow) };
            default: throw new RequestException("Unknown cooling benefit action.");
        }
        return new { ok = true, phase = benefitRun?.Phase, step = benefitRun?.Step, target_rpm = benefitRun?.Target,
            actual_rpm = benefitRun?.Actual, elapsed_ms = benefitRun?.ElapsedMs, busy = testLease != null,
            outcome = benefitResult.Outcome, test_error = benefitResult.Error, restore_error = benefitResult.RestoreError, report = LatestBenefit() };
    }

    private object NoiseLeaseRequest(JsonElement request)
    {
        string action = request.GetProperty("action").GetString();
        var owner = TestOwner(request);
        switch (action)
        {
            case "begin": BeginTest(owner, "noise"); noiseSteps = 0; break;
            case "set_rpm":
                int rpm = request.GetProperty("rpm").GetInt32();
                if (rpm < 1000 || rpm > 4000 || rpm % 250 != 0) throw new RequestException("Invalid noise sweep speed.");
                TouchTest(owner, "noise");
                if (noiseSteps >= 13 || rpm != 1000 + noiseSteps * 250) throw new RequestException("Invalid noise sweep speed or order.");
                try { device.SetRpm(rpm); noiseSteps++; }
                catch (CoolerException ex) { EndTest("failed", ex.Message); }
                break;
            case "poll": TouchTest(owner, "noise"); break;
            case "get":
                if (owner != noiseResult.Owner) throw new RequestException("This test does not own the cooler.");
                break;
            case "end":
                if (testLease is { Kind: "noise" } lease && lease.Owner == owner) EndTest("ended");
                else if (owner != noiseResult.Owner) throw new RequestException("This test does not own the cooler.");
                break;
            case "save":
                RefuseDuringTest();
                if (owner != noiseResult.Owner || noiseResult.Outcome != "ended" || noiseResult.RestoreError != null || noiseSteps != 13)
                    throw new RequestException("Complete a noise sweep and restore the cooler first.");
                var points = request.GetProperty("points").Deserialize<NoisePoint[]>(Protocol.Json);
                if (points is not { Length: >= 2 and <= 13 } || points.Any(p => p == null || p.Rpm is <= 0 or > 4500
                    || !double.IsFinite(p.Db) || p.Db is < 0 or > 120) || points.Min(p => p.Db) != 0
                    || points.Zip(points.Skip(1), (a, b) => b.Rpm - a.Rpm).Any(gap => gap < 60))
                    throw new RequestException("The noise sweep did not produce a valid profile.");
                var next = config.Clone();
                next.Tuning.NoiseProfile = points;
                next.Tuning.NoiseProfileAt = DateTimeOffset.UtcNow;
                Save(next);
                break;
            default: throw new RequestException("Unknown noise lease action.");
        }
        return new { ok = true, rpm = TestRpm(), outcome = noiseResult.Outcome, test_error = noiseResult.Error, restore_error = noiseResult.RestoreError };
    }
}
