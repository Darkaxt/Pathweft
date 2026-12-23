using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FileExplorer.Thermals;

internal enum StabilityKind { Whea, UnexpectedShutdown, BugCheck }
internal enum StabilityStatus { Loading, Ready, Partial, Unreadable }

// THERM-08: one sign of an unstable setting; Serious ones raise an alert, corrected PCIe errors (WHEA 17) are only listed.
internal sealed record StabilityEvent(long Id, DateTimeOffset Time, StabilityKind Kind, int WheaId, bool Serious)
{
    internal string Title => Kind switch
    {
        StabilityKind.Whea => WheaId == 17 ? "Corrected hardware error (WHEA 17)" : $"Hardware error (WHEA {WheaId})",
        StabilityKind.UnexpectedShutdown => "Unexpected shutdown",
        _ => "Blue screen",
    };
    internal string Tone => Serious ? "RiskHigh" : "TransferWarn";
}

/// THERM-08: WHEA-Logger errors and warnings, Kernel-Power 41 and blue screens (WER-SystemErrorReporting 1001) from the
/// System log over the last 7 days, then live. Read only. Adapted from taskbar-thermals StabilityMonitor.cs (MIT).
internal sealed class StabilityWatcher : IDisposable
{
    internal const string Filter =
        "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3)) or " +
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
        "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)";
    readonly object gate = new();
    readonly List<StabilityEvent> events = [];
    readonly HashSet<long> seen = [];
    EventLogWatcher watcher;
    internal bool Available { get; private set; } = true;
    internal bool Loaded { get; private set; }
    /// PC-20: distinguishes none (Ready), not readable (Unreadable) and only a part (Partial).
    internal StabilityStatus Status { get; private set; } = StabilityStatus.Loading;
    /// Raised on a pool thread for an event written after Start.
    internal event Action<StabilityEvent> Logged;

#if DEBUG
    // Verification: a fixture list instead of the System log (THERM-08 is accepted with fixture events).
    internal static IReadOnlyList<StabilityEvent> FixtureEvents;
    internal static StabilityStatus? FixtureStatus;
    internal void AddForVerification(StabilityEvent e) { if (Add(e)) Logged?.Invoke(e); }
#endif

    internal void Start(TimeSpan lookback)
    {
#if DEBUG
        if (FixtureEvents != null || FixtureStatus != null)
        {
            if (FixtureEvents != null) foreach (var e in FixtureEvents) Add(e);
            Status = FixtureStatus ?? StabilityStatus.Ready;
            Available = Status is StabilityStatus.Ready or StabilityStatus.Partial;
            Loaded = true;
            return;
        }
#endif
        bool historyOk = false, liveOk = false;
        try
        {
            var history = new EventLogQuery("System", PathType.LogName, $"*[System[({Filter}) and TimeCreated[timediff(@SystemTime) <= {(long)lookback.TotalMilliseconds}]]]");
            using (var reader = new EventLogReader(history))
                for (var record = reader.ReadEvent(); record != null; record = reader.ReadEvent())
                    using (record) Add(Describe(record));
            historyOk = true;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { }
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, $"*[System[{Filter}]]"));
            watcher.EventRecordWritten += (_, e) =>
            {
                if (e.EventRecord is not { } record) return;
                StabilityEvent ev;
                using (record) ev = Describe(record);
                if (Add(ev)) Logged?.Invoke(ev);
            };
            watcher.Enabled = true;
            liveOk = true;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { }
        Status = historyOk && liveOk ? StabilityStatus.Ready
            : historyOk || liveOk ? StabilityStatus.Partial
            : StabilityStatus.Unreadable;
        Available = Status is StabilityStatus.Ready or StabilityStatus.Partial;
        Loaded = true;
    }

    /// Events newer than the moment, newest first.
    internal StabilityEvent[] Since(DateTimeOffset? since)
    {
        lock (gate) return events.Where(e => since == null || e.Time > since).OrderByDescending(e => e.Time).ToArray();
    }

    bool Add(StabilityEvent ev)
    {
        lock (gate) { if (!seen.Add(ev.Id)) return false; events.Add(ev); return true; }
    }

    static StabilityEvent Describe(EventRecord r)
    {
        long id = r.RecordId ?? r.GetHashCode();
        var time = r.TimeCreated is { } t ? new DateTimeOffset(t) : DateTimeOffset.Now;
        return r.ProviderName switch
        {
            "Microsoft-Windows-WHEA-Logger" => new(id, time, StabilityKind.Whea, r.Id, r.Id != 17),
            "Microsoft-Windows-Kernel-Power" => new(id, time, StabilityKind.UnexpectedShutdown, 0, true),
            _ => new(id, time, StabilityKind.BugCheck, 0, true),
        };
    }

    public void Dispose()
    {
        if (watcher == null) return;
        watcher.Enabled = false; watcher.Dispose();
    }
}

internal enum CoolerState { WaitingForThrm, Disconnected, WaitingForReading, Connected, DifferentModel, InvalidReading }
internal enum CoolerModel { Unknown, Bs2Pro, Bs3Pro, Bs2, Bs3 }

internal sealed record CoolerSnapshot(CoolerState State, int? Rpm = null, CoolerModel Model = CoolerModel.Unknown, bool FromPathweft = false, int? TopRpm = null)
{
    internal const int MaximumRpm = 4000;
    /// Of the top speed the cooler reports on its power now when Pathweft drives it (THERM-24, S207), else 4,000 RPM.
    internal int? Percent => Rpm is int rpm ? (int)Math.Round(rpm * 100.0 / (TopRpm is > 0 and int top ? top : MaximumRpm), MidpointRounding.AwayFromZero) : null;
    internal static readonly CoolerSnapshot Waiting = new(CoolerState.WaitingForThrm);
    internal string Name => Model switch { CoolerModel.Bs2Pro => "BS2 Pro", CoolerModel.Bs3Pro => "BS3 Pro", CoolerModel.Bs2 => "BS2", CoolerModel.Bs3 => "BS3", _ => "Cooler" };
    internal static CoolerModel ModelOf(string name) => name switch { "BS2 Pro" => CoolerModel.Bs2Pro, "BS3 Pro" => CoolerModel.Bs3Pro, "BS2" => CoolerModel.Bs2, "BS3" => CoolerModel.Bs3, _ => CoolerModel.Unknown };
    internal string Detail => State switch
    {
        CoolerState.Connected => $"{Rpm:N0} RPM ({Percent}%)",
        CoolerState.WaitingForThrm => "THRM is not running",
        CoolerState.Disconnected => "not connected",
        CoolerState.WaitingForReading => "waiting for a reading",
        CoolerState.DifferentModel => "not a BS2 Pro or BS3 Pro",
        _ => "no valid reading",
    };
}

/// THERM-09: THRM's frames, read only. The HID product ID is the identity (0x1002 BS2 Pro, 0x1004 BS3 Pro); RPM / 4,000
/// is the percentage. Adapted from taskbar-thermals CoolerTelemetry.cs (MIT).
internal sealed class CoolerTelemetry
{
    bool connected, supported;
    CoolerModel model;
    internal CoolerSnapshot Current { get; private set; } = CoolerSnapshot.Waiting;

    internal CoolerSnapshot Accept(string frame)
    {
        using var document = JsonDocument.Parse(frame);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Current;
        if (IsTrue(root, "isResponse"))
        {
            if (!IsTrue(root, "success") || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("connected", out _)) return Current;
            connected = IsTrue(data, "connected");
            SetModel(data);
            Current = new(connected ? (supported ? CoolerState.WaitingForReading : CoolerState.DifferentModel) : CoolerState.Disconnected, Model: connected ? model : CoolerModel.Unknown);
            if (connected && supported && data.TryGetProperty("currentData", out var fan)) ReadFan(fan);
        }
        else if (IsTrue(root, "isEvent") && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
        {
            switch (type.GetString())
            {
                case "device-disconnected":
                case "device-error":
                    connected = false; Current = new(CoolerState.Disconnected); break;
                case "device-connected":
                    connected = true; SetModel(root.TryGetProperty("data", out var device) ? device : default);
                    Current = new(supported ? CoolerState.WaitingForReading : CoolerState.DifferentModel, Model: model); break;
                case "fan-data-update" when connected && supported:
                    if (root.TryGetProperty("data", out var fan)) ReadFan(fan); else Current = new(CoolerState.InvalidReading, Model: model);
                    break;
            }
        }
        return Current;
    }

    internal CoolerSnapshot PipeClosed() { connected = supported = false; model = CoolerModel.Unknown; return Current = CoolerSnapshot.Waiting; }

    void ReadFan(JsonElement data)
    {
        Current = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("currentRpm", out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int rpm) && rpm is >= 0 and <= 5000 // THRM's custom speed reaches 5,000 RPM
            ? new(CoolerState.Connected, rpm, model) : new(CoolerState.InvalidReading, Model: model);
    }

    void SetModel(JsonElement data)
    {
        model = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("productId", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()?.ToLowerInvariant() switch { "0x1002" => CoolerModel.Bs2Pro, "0x1004" => CoolerModel.Bs3Pro, _ => CoolerModel.Unknown }
            : CoolerModel.Unknown;
        supported = model != CoolerModel.Unknown;
    }

    static bool IsTrue(JsonElement data, string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// THERM-09: observes THRM's v3 pipe. It sends only GetDeviceStatus (a status read) and never a control request or HID
/// access; THRM subscribes a new client to its fan events. Adapted from taskbar-thermals ThrmClient.cs (MIT).
internal sealed class ThrmObserver
{
    internal const string Pipe = "THRM-IPC";
    readonly string pipeName;
    CoolerSnapshot current = CoolerSnapshot.Waiting;
    internal CoolerSnapshot Current => Volatile.Read(ref current);
    internal event Action Changed;
#if DEBUG
    internal ThrmObserver() : this(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_THRM_PIPE") is { Length: > 0 } p ? p : Pipe) { }
#else
    internal ThrmObserver() : this(Pipe) { }
#endif
    internal ThrmObserver(string pipe) => pipeName = pipe;

    internal async Task RunAsync(CancellationToken cancel)
    {
        var telemetry = new CoolerTelemetry();
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                // THRM absent: no pipe instance, and .NET's connect would spin until it appears; look every 2 s instead.
                if (!WaitNamedPipeW(@"\\.\pipe\" + pipeName, 1)) { await Task.Delay(2000, cancel).ConfigureAwait(false); continue; }
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1000, cancel).ConfigureAwait(false);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { protocolVersion = "3.0", requestId = Guid.NewGuid().ToString("N"), type = "GetDeviceStatus" }).AsMemory(), cancel).ConfigureAwait(false);
                while (await reader.ReadLineAsync(cancel).ConfigureAwait(false) is string frame) Publish(telemetry.Accept(frame));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
            catch (IOException) { }
            catch (JsonException) { }
            catch (UnauthorizedAccessException) { Publish(telemetry.PipeClosed()); return; }
            finally { Publish(telemetry.PipeClosed()); }
            // THRM restarting or absent: look again shortly rather than spinning.
            try { await Task.Delay(2000, cancel).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WaitNamedPipeW(string name, uint timeout);

    void Publish(CoolerSnapshot snapshot)
    {
        if (snapshot == Current) return;
        Volatile.Write(ref current, snapshot);
        Changed?.Invoke();
    }
}
