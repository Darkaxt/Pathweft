// THERM-14: one connected cooler: the reader thread, the response broker, the commands and their caches, ported from
// THRM internal/device (device.go, query.go, response.go). Commands are serialized by `control`; the reader never takes it.
using System.Diagnostics;
using System.Text;

namespace Pathweft.Hardware.Cooler;

/// Mode is the status frame's raw mode byte: bit 0 realtime, bits 1..3 the smart start/stop setting (THRM DecodeFrame).
internal sealed record CoolerStatus(int Gear, bool Realtime, int CurrentRpm, int TargetRpm, int MaxGear, int MaxCode, DateTimeOffset At, int Mode = 0)
{
    public string SmartStartStop => (Mode & 0x0E) switch { 0x02 => "off", 0x04 => "immediate", 0x08 => "delayed", _ => null };
}

/// THERM-30 (THRM device/query.go QueryDeviceSettings, types.go DeviceSettings): what the cooler reports about itself at
/// connect or on a refresh. Serial and DeviceId identify the owner's device: they are shown only in the local panel, never
/// written to the service log, the status or anything shared outside the PC.
internal sealed record CoolerDeviceInfo(
    DateTimeOffset ReadAt, string Firmware, int? ThrmFirmware, string ConfigState, string DeviceId, string IdentityMarker,
    int? Tier, int? GearLimit, int? RuntimeProfile, int? MeasuredRpm, int? TargetRpm, int[] GearTable, string WorkState,
    bool? LightsOn, CoolerHidInfo Hid, string[] ReadErrors);

internal sealed class CoolerException(string message) : Exception(message) { }

internal sealed class CoolerDevice : IDisposable
{
    public const int AnswerTimeoutMs = 900, GearVerifyMs = 1400, WakeSettleMs = 450, WakeVerifyMs = 3000, FlashSpacingMs = 150;
    public const int WakeRpm = 1700, MaxRpm = 5000;
    // THERM-28 (THRM device/link_health.go, coreapp/system_device.go): a link is alive while a valid frame arrived within 3 s;
    // once a status frame has arrived, 12 s without a valid frame is a lost link. A new connection is ready after a status
    // frame or an answered query, within 6 s.
    public static readonly TimeSpan AliveWindow = TimeSpan.FromSeconds(3), SilenceTimeout = TimeSpan.FromSeconds(12), ReadyTimeout = TimeSpan.FromSeconds(6);
    private static readonly HashSet<byte> FlashCommands = [Cmd.GearRpm, Cmd.RgbEnable, Cmd.GearLight, Cmd.PowerOnStart, Cmd.SmartStartStop, Cmd.RgbCommit];

    private readonly ICoolerLink link;
    private readonly ServiceLog log;
    private readonly object control = new(), state = new();
    private readonly Dictionary<byte, Queue<TaskCompletionSource<byte[]>>> waiters = new();
    private readonly List<(Func<CoolerStatus, bool> Match, TaskCompletionSource<CoolerStatus> Done)> statusWaiters = new();
    private readonly Thread reader;
    private volatile bool stopping, broken, sealedForShutdown, shutdownRequested;
    // THERM-28 shutdown: the thread that stops the outputs, its absolute deadline, and the token that interrupts everything else.
    private int shutdownThread;
    private long shutdownDeadline, firstAnswerAt;
    private readonly CancellationTokenSource abort = new();
    private long lastFlash;

    // Caches and realtime state; `state` guards them because the reader updates them on status frames.
    private readonly int?[] gearTable = new int?[4];
    private bool? rgbEnabled, gearLight;
    // THERM-30 (THRM device/rgb.go): the light program last committed on this connection; an identical one is not uploaded
    // again while the strip is on.
    private byte[] lastProgram;
    private bool realtime;
    private int? commanded;
    private int generation, writeFailures, writeErrors;
    private long lastWriteFailure;
    private CoolerStatus status;
    // THERM-29 (THRM system_device.go didDeviceSwitchToManualMode): the mode of the previous status (null before the first on
    // this connection), when Pathweft itself last left realtime, and a gear the cooler's own button chose (0: none).
    private static readonly TimeSpan OwnManualWindow = TimeSpan.FromSeconds(2.5);
    private bool? lastReportedRealtime;
    private long ownManualAt;
    private int switchedGear;

    // THERM-28: the link's health and a bounded flight recorder of the last 32 frames (status frames only update liveness).
    private readonly object health = new();
    private readonly (long At, bool Tx, bool Valid, string Hex)[] recent = new (long, bool, bool, string)[32];
    private long lastRx, lastStatusAt, rxCount, txCount, ringAt;

    // THERM-52: opt-in bounded 100-frame debug history for the current connection (never written to service.log).
    private readonly object debugLock = new();
    private readonly List<DebugFrame> debugFrames = new();
    private volatile bool debugCapture;
    private long debugSeq;

    // THERM-53: BS1 command-side stopped flag and 3 s heartbeat state.
    private bool bs1Stopped;
    private int bs1HeartbeatTick;
    private readonly Timer bs1Heartbeat;

    public CoolerDevice(ICoolerLink link, ServiceLog log)
    {
        this.link = link;
        this.log = log;
        Product = link.Product;
        Family = link.Family;
        Transport = link.Transport;
        Model = IsBs1 ? "BS1" : CoolerProtocol.Model(link.Product);
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "Cooler reader" };
        reader.Start();
        if (IsBs1)
            bs1Heartbeat = new Timer(_ => Bs1HeartbeatTick(), null, Bs1Protocol.HeartbeatIntervalMs, Bs1Protocol.HeartbeatIntervalMs);
    }

    public CoolerFamily Family { get; }
    public CoolerTransport Transport { get; }
    public string TransportName => Transport == CoolerTransport.Ble ? "Bluetooth" : "USB";
    public bool IsBs1 => Family == CoolerFamily.Bs1;
    public string Model { get; }
    public string Firmware { get; private set; }
    /// THERM-30: the last device read (Query), with its unanswered commands.
    public CoolerDeviceInfo Info { get; private set; }
    public int Tier { get; private set; }
    public ushort Product { get; }
    /// The top speed the cooler reports it can reach on its power now (CoolerProtocol.TopRpm).
    public int TopRpm => IsBs1 ? 3000 : CoolerProtocol.TopRpm(Product, Status?.MaxCode ?? -1, GearTable);
    public bool Broken => broken;
    /// Why the link was given up, for the log and the status (null while it works).
    public string LostReason { get; private set; }
    /// THRM's HasLightStrip: only the Pro HID models have a programmable light strip.
    public bool HasLightStrip => !IsBs1 && Product is CoolerProtocol.Bs2Pro or CoolerProtocol.Bs3Pro;
    /// THERM-50: controller maintenance is only supported on the BS2/BS3 family.
    public bool SupportsMaintenance => !IsBs1 && Product is CoolerProtocol.Bs2 or CoolerProtocol.Bs2Pro or CoolerProtocol.Bs3 or CoolerProtocol.Bs3Pro;
    /// THERM-29 (THRM device/query.go manualGearLimitLocked): the gears this cooler can select: four slots, three on a
    /// standard BS3 (it acknowledges a fourth without switching to it), and no more than its controller tier allows.
    public int GearLimit => IsBs1 ? 4 : Math.Min(Product == CoolerProtocol.Bs3 ? 3 : 4, Tier > 0 ? CoolerProtocol.MaxGearRpmGear(Tier) : 4);
    /// A valid frame arrived within the last 3 s (THRM's HasRecentHIDResponse).
    public bool Alive { get { lock (health) return lastRx != 0 && Stopwatch.GetElapsedTime(lastRx) <= AliveWindow; } }
    /// Issue 108: a status frame within the alive window; other frames keep the link alive but measure nothing.
    public bool StatusFresh { get { lock (health) return lastStatusAt != 0 && Stopwatch.GetElapsedTime(lastStatusAt) <= AliveWindow; } }
    public CoolerStatus Status { get { lock (state) return status; } }
    public int[] GearTable { get { lock (state) return gearTable.Select(v => v ?? 0).ToArray(); } }

    /// THRM's connect query (QueryDeviceSettings): 01 (three attempts), 02, 04, 07, 09, 0B, 22, 27, 25, 45; partial answers
    /// are accepted and the unanswered commands are listed in Info.ReadErrors.
    public void Query()
    {
        lock (control)
        {
            if (IsBs1)
            {
                CoolerHidInfo bs1Hid;
                try { bs1Hid = link.Describe(); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { bs1Hid = null; }
                Info = new(DateTimeOffset.UtcNow, null, null, null, null, null, null, 4, null,
                    Status?.CurrentRpm, Status?.TargetRpm, [.. Bs1Protocol.NominalGearRpm], null, null, bs1Hid, []);
                return;
            }
            var errors = new List<string>();
            byte[] Read(byte command, int length)
            {
                byte[] answer = Ask(command, [], null);
                if (answer == null) { errors.Add($"0x{command:X2}: no answer"); return null; }
                if (answer.Length < length) { errors.Add($"0x{command:X2}: incomplete answer"); return null; }
                return answer;
            }
            string firmware = null;
            int? thrmFirmware = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                // THRM: four bytes a.b.c.d; a non-zero fifth byte is the THRM firmware's own version.
                byte[] version = Ask(Cmd.FirmwareVersion, [], null);
                if (version is { Length: >= 4 })
                {
                    firmware = $"{version[0]}.{version[1]}.{version[2]}.{version[3]}";
                    if (version.Length >= 5 && version[4] != 0) thrmFirmware = version[4];
                    break;
                }
                if (attempt == 2) errors.Add("0x01: no answer");
                else Thread.Sleep(80);
            }
            if (firmware != null) Firmware = firmware;
            string configState = Read(Cmd.ConfigState, 1) is { } cs
                ? cs[0] switch { 1 => "not initialized", 2 => "initialized", _ => $"unknown (0x{cs[0]:X2})" } : null;
            string deviceId = Read(Cmd.DeviceId, 6) is { } id ? Colons(id.AsSpan(0, 6)) : null;
            // Audit issue 79: Info holds only what this read answered; the operational caches keep their last good values.
            int? tierRead = null;
            int[] tableRead = null;
            if (Read(Cmd.Capability, 1) is { } tier) { Tier = tier[0]; tierRead = tier[0]; }
            int? runtimeProfile = Read(Cmd.RuntimeProfile, 1) is { } rp ? rp[0] : null;
            string marker = null;
            if (Read(Cmd.IdentityBlock, 13) is { } identity)
            {
                marker = Convert.ToHexString(identity, 0, 7);
                deviceId ??= Colons(identity.AsSpan(7, 6));
            }
            int? measured = null, target = null;
            if (Read(Cmd.RpmState, 4) is { } speeds) { measured = speeds[0] | speeds[1] << 8; target = speeds[2] | speeds[3] << 8; }
            if (Read(Cmd.GearTable, 8) is { } table)
            {
                tableRead = new int[4];
                lock (state)
                    for (int i = 0; i < 4; i++)
                    {
                        int rpm = table[2 * i] | table[2 * i + 1] << 8;
                        gearTable[i] = rpm > 0 ? rpm : null;
                        tableRead[i] = Math.Max(rpm, 0);
                    }
            }
            string work = Read(Cmd.WorkMode, 1) is { } wm ? WorkStateName(wm[0]) : null;
            bool? lightsOn = null;
            // THRM seeds its light cache from 0x45, so a strip that is already on is not enabled again.
            if (HasLightStrip && Read(Cmd.RgbStatus, 1) is { } rgb) { lightsOn = rgb[0] != 0; lock (state) rgbEnabled = lightsOn; }
            CoolerHidInfo hid;
            try { hid = link.Describe(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { hid = null; }
            Info = new(DateTimeOffset.UtcNow, firmware, thrmFirmware, configState, deviceId, marker, tierRead, tierRead != null ? GearLimit : null,
                runtimeProfile, measured, target, tableRead, work, lightsOn, hid, [.. errors]);
        }
    }

    private static string Colons(ReadOnlySpan<byte> bytes) => string.Join(':', bytes.ToArray().Select(b => b.ToString("X2")));

    /// THRM types.go WorkStateName.
    public static string WorkStateName(int value) => value switch
    {
        1 or 2 or 3 => "fixed gear " + value,
        4 => "fixed gear 4 / initialized fallback",
        5 => "auto/realtime",
        _ => $"unknown (0x{value:X2})",
    };

    /// Realtime RPM 0..5000 with THRM's zero handling: 0 is a real stop (no 0x24 after it); leaving zero uses the soft wake
    /// 24, 08 [gear], 450 ms, 23, 21 [max(target,1700)], 450 ms, 21 [target], then a tachometer check after 3 s.
    public void SetRpm(int rpm)
    {
        if (rpm is < 0 or > MaxRpm) throw new CoolerException("RPM must be 0.." + MaxRpm);
        if (IsBs1) { SetBs1Rpm(rpm); return; }
        lock (control)
        {
            bool fromZero, first;
            lock (state)
            {
                if (realtime && commanded == rpm) return;
                fromZero = commanded == 0 && rpm > 0;
                first = commanded == null && rpm > 0;
            }
            try
            {
                if (fromZero) SoftWake(rpm);
                else
                {
                    EnterRealtime();
                    Require(Cmd.RealtimeRpm, Le16(rpm), 1);
                }
                int mine;
                lock (state) { commanded = rpm; writeFailures = 0; mine = ++generation; }
                if (fromZero || first) ScheduleWakeCheck(mine, rpm);
            }
            catch (CoolerException)
            {
                bool third;
                lock (state)
                {
                    realtime = false;
                    commanded = null;
                    long now = Stopwatch.GetTimestamp();
                    if (lastWriteFailure != 0 && Stopwatch.GetElapsedTime(lastWriteFailure, now) > TimeSpan.FromMinutes(2)) writeFailures = 0;
                    lastWriteFailure = now;
                    third = ++writeFailures >= 3;
                }
                // THERM-28 (THRM device.go): the third failure probes with a work-mode query; the link is given up only when the
                // probe fails and no valid frame arrived recently. Otherwise realtime is entered again on the next write.
                if (third && !broken)
                {
                    bool probe = Probe(), alive = Alive;
                    lock (state) writeFailures = 0;
                    if (!probe && !alive) Lose("three realtime writes failed and the cooler did not answer a work-mode query");
                    else log.Write("Cooler: three realtime writes failed but the cooler still answers (" + (probe ? "work-mode query" : "recent frames") + "); keeping the link.");
                }
                throw;
            }
        }
    }

    private bool Probe(int timeoutMs = AnswerTimeoutMs)
    {
        try { return Ask(Cmd.WorkMode, [], null, timeoutMs) != null; }
        catch (CoolerException) { return false; }
    }

    private void EnterRealtime()
    {
        bool known;
        lock (state) known = realtime;
        if (known) return;
        Require(Cmd.EnterRealtime, [], 1, 3);
        lock (state) realtime = true;
    }

    private void SoftWake(int rpm)
    {
        int gear;
        lock (state) gear = Math.Clamp(status?.Gear ?? 1, 1, 4);
        MarkOwnManual();
        Require(Cmd.ExitRealtime, [], 1, 2);
        Require(Cmd.FixedGear, [(byte)gear], 1);
        lock (state) realtime = false;
        Pause(WakeSettleMs);
        EnterRealtime();
        int kick = Math.Max(rpm, WakeRpm);
        Require(Cmd.RealtimeRpm, Le16(kick), 1);
        if (kick != rpm)
        {
            Pause(WakeSettleMs);
            Require(Cmd.RealtimeRpm, Le16(rpm), 1);
        }
        MarkOwnManual();
    }

    /// Pathweft is leaving realtime itself (a soft wake or a gear): the manual status that follows is not the cooler's button.
    private void MarkOwnManual() { lock (state) ownManualAt = Stopwatch.GetTimestamp(); }

    /// THERM-29: the gear the cooler's own button switched to since the last call (it left realtime control on its own), or 0.
    public int TakeButtonGear()
    {
        lock (state)
        {
            int gear = switchedGear;
            switchedGear = 0;
            return gear;
        }
    }

    private void ScheduleWakeCheck(int mine, int rpm)
    {
        _ = Task.Delay(WakeVerifyMs).ContinueWith(_ =>
        {
            if (stopping || broken) return;
            lock (control)
            {
                lock (state)
                {
                    // Only if nothing newer was commanded, we are still in realtime and the tachometer still reads zero.
                    if (generation != mine || commanded != rpm || !realtime || status == null || status.CurrentRpm != 0) return;
                }
                try { SoftWake(rpm); log.Write("Cooler: the fan had not started; repeated the soft wake once."); }
                catch (CoolerException ex) { log.Write("Cooler: soft wake repeat failed: " + ex.Message); }
            }
        }, TaskScheduler.Default);
    }

    /// Selects manual gear 1..4 at an RPM: 0x26 writes the slot (flash) and selects it; when the slot already holds that RPM
    /// 0x08 selects it without a flash write. Waits up to 1.4 s for a status frame showing that gear outside realtime.
    public void SelectGear(int gear, int rpm)
    {
        if (gear is < 1 or > 4) throw new CoolerException("gear must be 1..4");
        if (!IsBs1 && rpm is < 800 or > MaxRpm) throw new CoolerException("gear RPM must be 800..5000");
        lock (control)
        {
            if (IsBs1)
            {
                MarkOwnManual();
                try
                {
                    WriteBs1(Bs1Protocol.GearFrame(gear));
                    lock (state) { realtime = false; bs1Stopped = false; commanded = null; generation++; }
                }
                finally { MarkOwnManual(); }
                return;
            }
            if (gear > GearLimit)
                throw new CoolerException(gear == 4 && GearLimit == 3 && Product == CoolerProtocol.Bs3
                    ? "This cooler has three gears." : $"This cooler's controller cannot select gear {gear}.");
            MarkOwnManual();
            bool cached;
            lock (state) cached = gearTable[gear - 1] == rpm;
            var verified = WaitStatus(s => !s.Realtime && s.Gear == gear);
            try
            {
                if (cached) Require(Cmd.FixedGear, [(byte)gear], 1);
                else
                {
                    try { Require(Cmd.GearRpm, [(byte)(gear - 1), (byte)rpm, (byte)(rpm >> 8)], 1); }
                    catch (CoolerException) { lock (state) gearTable[gear - 1] = null; throw; }
                    lock (state) gearTable[gear - 1] = rpm;
                }
                // THERM-28 (THRM device.go setManualGearLocked): an acknowledged write is not enough; the gear counts only when a
                // manual-mode status shows it within 1.4 s, otherwise the change fails and the caller keeps its settings.
                if (!Await(verified, GearVerifyMs))
                {
                    var now = Status;
                    string reason = now == null ? "but no status confirmed it"
                        : now.Realtime ? "but stayed under realtime control" : $"but stayed in gear {now.Gear}";
                    log.Write($"Cooler: gear {gear} was written {reason}.");
                    throw new CoolerException($"The cooler acknowledged gear {gear} {reason}.");
                }
                lock (state) { realtime = false; commanded = null; generation++; }
            }
            finally { Drop(verified); MarkOwnManual(); }
        }
    }

    public void SetGearLight(bool on)
    {
        if (IsBs1) return;
        lock (control)
        {
            lock (state) if (gearLight == on) return;
            try { Require(Cmd.GearLight, [(byte)(on ? 1 : 0)], 1); lock (state) gearLight = on; }
            catch (CoolerException) { lock (state) gearLight = null; throw; }
        }
    }

    public void SetPowerOnStart(bool on)
    {
        lock (control)
        {
            if (IsBs1) { WriteBs1(Bs1Protocol.PowerOnStartFrame(on)); return; }
            Require(Cmd.PowerOnStart, [(byte)(on ? 1 : 2)], 1);
        }
    }

    /// 0 off, 1 immediate, 2 delayed.
    public void SetSmartStartStop(int mode)
    {
        if (IsBs1) return;
        if (mode is < 0 or > 2) throw new CoolerException("smart start/stop must be off, immediate or delayed");
        lock (control) Require(Cmd.SmartStartStop, [(byte)mode], 1);
    }

    public void SetRgbEnabled(bool on) { if (IsBs1) return; lock (control) RgbEnable(on); }

    private void RgbEnable(bool on)
    {
        lock (state) if (rgbEnabled == on) return;
        try { Require(Cmd.RgbEnable, [(byte)(on ? 1 : 0)], 1); lock (state) rgbEnabled = on; }
        catch (CoolerException) { lock (state) rgbEnabled = null; throw; }
    }

    /// Custom light program: ensure enabled, 41, 47 frames 0..18 ascending, then 43 [01]. Aborts on the first failure.
    /// THERM-30 (THRM device/rgb.go): the same program as the last one committed is not sent again while the strip is on.
    public bool UploadLights(byte[] program, Action beforeUpload = null, Action beforeCommit = null)
    {
        if (IsBs1) return false;
        if (program.Length != CoolerLights.ProgramLength) throw new ArgumentException("light program length");
        lock (control)
        {
            lock (state)
                if (rgbEnabled == true && lastProgram != null && lastProgram.AsSpan().SequenceEqual(program)) return false;
            beforeUpload?.Invoke();
            lock (state) lastProgram = null;
            RgbEnable(true);
            Require(Cmd.RgbInit, [], 1);
            for (int frame = 0; frame < CoolerLights.Frames; frame++)
            {
                var payload = new byte[11];
                payload[0] = (byte)frame;
                Array.Copy(program, frame * 10, payload, 1, 10);
                Require(Cmd.RgbFrame, payload, 1);
            }
            if (Ask(Cmd.RgbCommit, [1], [1], beforeWrite: beforeCommit) == null)
                throw new CoolerException("The cooler did not acknowledge command 43.");
            lock (state) lastProgram = (byte[])program.Clone();
            return true;
        }
    }

    /// Native firmware preset 1..5 (0 stops); used by the temperature-coloured light mode. Not flash-backed.
    public void SetPreset(int preset, bool activate)
    {
        if (IsBs1) return;
        if (preset is < 0 or > 5) throw new CoolerException("preset must be 0..5");
        lock (control)
        {
            lock (state) lastProgram = null;
            if (activate) Require(Cmd.RgbPreset, [0], 1);
            // Issue 82: a strip whose state is not known to be on (a lost 46 00 answer may have turned it off) is enabled
            // first; RgbEnable sends nothing while the strip is known on.
            RgbEnable(true);
            Require(Cmd.RgbPreset, [(byte)preset], 1);
        }
    }

    public void LightsOff() { if (IsBs1) return; lock (control) { lock (state) lastProgram = null; Require(Cmd.RgbPreset, [0], 1); RgbEnable(false); } }

    /// THERM-50 (THRM internal/device/maintenance.go): controller maintenance (initialize, clear_latch, factory_reset).
    /// Registers the waiter before writing, rejects bad checksum/empty/unexpected status, times out at 900 ms, never retries.
    public byte Maintenance(string action)
    {
        if (!SupportsMaintenance) throw new CoolerException("Controller maintenance is only supported on BS2/BS3 coolers.");
        (byte cmd, byte[] accepted) = action switch
        {
            "initialize" => (Cmd.Initialize, new byte[] { 1, 5 }),
            "clear_latch" => (Cmd.ClearLatch, new byte[] { 1 }),
            "factory_reset" => (Cmd.FactoryReset, new byte[] { 1 }),
            _ => throw new CoolerException("action is initialize, clear_latch or factory_reset"),
        };
        lock (control)
        {
            MarkOwnManual();
            bool timedOut = false;
            byte[] answer = Ask(cmd, [], accepted, onTimeout: () => timedOut = true);
            if (answer == null || answer.Length == 0)
            {
                MarkOwnManual();
                throw new CoolerException(timedOut
                    ? $"The cooler did not answer {action} (command 0x{cmd:X2}) in time; outcome unknown."
                    : $"The cooler did not accept {action} (command 0x{cmd:X2}).");
            }
            InvalidateCaches();
            MarkOwnManual();
            return answer[0];
        }
    }

    private void InvalidateCaches()
    {
        lock (state)
        {
            realtime = false;
            commanded = null;
            lastProgram = null;
            rgbEnabled = null;
            gearLight = null;
            Array.Clear(gearTable);
            generation++;
        }
    }

    /// THERM-52: enable or disable bounded 100-frame capture; turning it off drops the history immediately.
    public void SetDebugCapture(bool on)
    {
        debugCapture = on;
        if (!on) lock (debugLock) debugFrames.Clear();
    }

    public DebugFrame[] GetDebugFrames()
    {
        lock (debugLock) return [.. debugFrames];
    }

    /// THERM-52 (THRM internal/device/debug.go SendDebugCommand): canonical parse, read-command allowlist check,
    /// raw write under `control`, cache invalidation on mutating commands, and wait for frames seen in the window.
    public (byte Command, bool IsRead, string FrameHex, string RawHex, int WaitMs, DebugFrame[] Frames) SendDebugCommand(string input, int waitMs, bool confirmed)
    {
        // A4: debug console uses BS2/BS3 25-byte reports; refuse for BS1.
        if (IsBs1) throw new CoolerException("The debug console supports BS2/BS3 coolers only.");
        waitMs = Math.Clamp(waitMs, 0, CoolerDebug.MaxWaitMs);
        var (frame, cmd, payload) = CoolerDebug.NormalizeInput(input);
        bool isRead = CoolerDebug.IsReadCommand(cmd);
        if (!isRead && !confirmed)
            throw new CoolerException($"Command 0x{cmd:X2} writes to the cooler's firmware state and requires confirmation.");
        long startSeq;
        lock (debugLock) startSeq = debugSeq;
        byte[] report;
        bool mutates = CoolerDebug.MutatesDevice(cmd);
        lock (control)
        {
            if (broken) throw new CoolerException("The cooler is disconnected.");
            if (sealedForShutdown) throw new CoolerException("The cooler is stopped for shutdown.");
            if (shutdownRequested && !OnShutdownThread) throw Cancelled();
            if (mutates) MarkOwnManual();
            report = CoolerProtocol.Report(cmd, payload, CoolerProtocol.ReportLength);
            try { link.Write(report, 2000, abort.Token); }
            catch (IOException ex) { throw new CoolerException("Writing the debug command failed: " + ex.Message); }
            Record(true, true, report);
            RecordDebug(true, report);
            log.Debug($"Cooler TX 0x{cmd:X2} len={2 + payload.Length} (console)");
            if (mutates) { InvalidateCaches(); MarkOwnManual(); }
        }
        if (waitMs > 0) Pause(waitMs);
        DebugFrame[] seen;
        lock (debugLock) seen = debugFrames.Where(f => f.Id > startSeq).ToArray();
        return (cmd, isRead, string.Join(' ', frame.Select(b => b.ToString("X2"))), string.Join(' ', report.Select(b => b.ToString("X2"))), waitMs, seen);
    }

    private void RecordDebug(bool tx, ReadOnlySpan<byte> bytes)
    {
        if (!debugCapture) return;
        lock (debugLock)
        {
            if (!debugCapture) return;
            long id = ++debugSeq;
            debugFrames.Add(CoolerDebug.BuildDebugFrame(id, tx, bytes));
            if (debugFrames.Count > CoolerDebug.MaxFrames)
                debugFrames.RemoveRange(0, debugFrames.Count - CoolerDebug.MaxFrames);
        }
    }

    private void Require(byte command, byte[] payload, params byte[] accepted)
    {
        byte[] answer = Ask(command, payload, accepted);
        if (answer == null) throw new CoolerException($"The cooler did not acknowledge command {command:X2}.");
    }

    /// Registers the waiter, writes and waits 900 ms. Returns the answer payload (ACK accepted) or null. Caller holds `control`.
    private byte[] Ask(byte command, byte[] payload, byte[] accepted, int timeoutMs = AnswerTimeoutMs, Action beforeWrite = null, Action onTimeout = null)
    {
        if (broken) throw new CoolerException("The cooler is disconnected.");
        if (sealedForShutdown) throw new CoolerException("The cooler is stopped for shutdown.");
        bool shutdownCall = OnShutdownThread;
        if (shutdownRequested && !shutdownCall) throw Cancelled();
        bool flash = FlashCommands.Contains(command);
        if (flash && lastFlash != 0)
        {
            int wait = FlashSpacingMs - (int)Stopwatch.GetElapsedTime(lastFlash).TotalMilliseconds;
            if (wait > 0) Pause(wait);
        }
        // The shutdown's own write and answer each get what is left of its one deadline when they start (Await recomputes it
        // after the write, so a slow write leaves less time for the answer).
        int writeMs = 2000;
        if (shutdownCall && (writeMs = ShutdownLeftMs()) <= 0) throw ShutdownLimit();
        beforeWrite?.Invoke(); // reserve immediately before the commit, after flash spacing
        var answer = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (state)
        {
            if (!waiters.TryGetValue(command, out var queue)) waiters[command] = queue = new();
            queue.Enqueue(answer);
        }
        try
        {
            byte[] report = CoolerProtocol.Report(command, payload, CoolerProtocol.ReportLength);
            link.Write(report, writeMs, shutdownCall ? CancellationToken.None : abort.Token);
            Interlocked.Exchange(ref writeErrors, 0);
            Record(true, true, report);
            RecordDebug(true, report);
            log.Debug($"Cooler TX 0x{command:X2} len={2 + payload.Length}");
            if (!Await(answer.Task, timeoutMs)) { onTimeout?.Invoke(); log.Debug($"Cooler TX 0x{command:X2} timed out after {timeoutMs} ms"); return null; }
            byte[] result = answer.Task.Result;
            if (result.Length == 0) return null;
            if (accepted != null && Array.IndexOf(accepted, result[0]) < 0)
            {
                log.Write($"Cooler: command {command:X2} answered {CoolerProtocol.AckName(command, result[0])}.");
                return null;
            }
            return result;
        }
        catch (IOException) when (shutdownRequested && !shutdownCall) { throw Cancelled(); }
        catch (IOException ex)
        {
            // THERM-28 (THRM response.go): a failed write is logged with the link's health and fails this command only; the
            // link is given up by the silence, read-error and realtime-write rules, not by one write.
            int n = Interlocked.Increment(ref writeErrors);
            if (n == 1 || n % 5 == 0) log.Write($"Cooler: write of {command:X2} failed ({n} in a row): {ex.Message}. {LinkSnapshot()}");
            return null;
        }
        finally
        {
            if (flash) lastFlash = Stopwatch.GetTimestamp();
            lock (state)
                if (waiters.TryGetValue(command, out var queue) && queue.Contains(answer))
                    waiters[command] = new(queue.Where(w => w != answer));
        }
    }

    private bool OnShutdownThread => shutdownRequested && Environment.CurrentManagedThreadId == shutdownThread;

    private static CoolerException Cancelled() => new("Windows is shutting down; the cooler command was cancelled.");

    /// Milliseconds left before the shutdown's deadline.
    private int ShutdownLeftMs() => (int)Math.Max(0, (shutdownDeadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency);

    private static CoolerException ShutdownLimit() => new("the shutdown time limit was reached");

    /// A wait that a shutdown interrupts (its waiters are cancelled); false on timeout. On the shutdown thread it never
    /// waits past the shutdown's deadline.
    private bool Await(Task task, int timeoutMs)
    {
        if (OnShutdownThread)
        {
            int left = ShutdownLeftMs();
            if (left <= 0) throw ShutdownLimit();
            timeoutMs = Math.Min(timeoutMs, left);
        }
        try { return task.Wait(timeoutMs); }
        catch (AggregateException) { throw Cancelled(); }
    }

    /// A pause that a shutdown interrupts; the shutdown's own commands keep the device's spacing within its deadline.
    private void Pause(int ms)
    {
        if (OnShutdownThread)
        {
            if (ms >= ShutdownLeftMs()) throw ShutdownLimit();
            Thread.Sleep(ms);
            return;
        }
        if (abort.Token.WaitHandle.WaitOne(ms)) throw Cancelled();
    }

    private Task<CoolerStatus> WaitStatus(Func<CoolerStatus, bool> match)
    {
        var done = new TaskCompletionSource<CoolerStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (state) statusWaiters.Add((match, done));
        return done.Task;
    }

    private void Drop(Task<CoolerStatus> task) { lock (state) statusWaiters.RemoveAll(w => w.Done.Task == task); }

    private void ReadLoop()
    {
        var buffer = new byte[64];
        int errors = 0;
        try
        {
            while (!stopping && !broken)
            {
                // THERM-28 (THRM link_health.go silent()): after a status frame, 12 s without any valid frame is a lost link,
                // even while reads keep returning nothing.
                if (Silent()) { Lose("no valid frame from the cooler for 12 s"); break; }
                int count;
                try { count = link.Read(buffer, 100); errors = 0; }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or AggregateException)
                {
                    if (++errors >= 20) { Lose("20 read errors in a row"); break; }
                    Thread.Sleep(500);
                    continue;
                }
                if (count == 0) continue;
                RecordDebug(false, buffer.AsSpan(0, count));
                if (!CoolerProtocol.TryParse(buffer.AsSpan(0, count), out var frame) || !frame.ChecksumOk)
                {
                    Record(false, false, buffer.AsSpan(0, count), 0);
                    log.Debug($"Cooler RX unparsed/bad-checksum ({count} B)");
                    continue;
                }
                bool isStatus = frame.Command == Cmd.Status && frame.Payload.Length >= 7;
                if (!isStatus) log.Debug($"Cooler RX 0x{frame.Command:X2} len={2 + frame.Payload.Length} sum=OK");
                lock (health)
                {
                    lastRx = Stopwatch.GetTimestamp();
                    if (isStatus) { lastStatusAt = lastRx; rxCount++; }
                }
                if (isStatus) OnStatus(frame.Payload);
                else Record(false, true, buffer.AsSpan(0, count), frame.Command);
                TaskCompletionSource<byte[]> waiter = null;
                lock (state)
                    if (waiters.TryGetValue(frame.Command, out var queue) && queue.Count > 0) waiter = queue.Dequeue();
                if (waiter != null)
                {
                    Interlocked.CompareExchange(ref firstAnswerAt, Stopwatch.GetTimestamp(), 0);
                    waiter.TrySetResult(frame.Payload);
                }
            }
        }
        finally { link.Dispose(); } // The reader owns the handle: it is never closed under an active read.
    }

    private bool Silent()
    {
        lock (health) return lastStatusAt != 0 && lastRx != 0 && Stopwatch.GetElapsedTime(lastRx) >= link.SilenceTimeout;
    }

    private void Lose(string reason)
    {
        if (broken) return;
        LostReason = reason;
        broken = true;
        log.Write($"Cooler: {reason}; reconnecting. {LinkSnapshot()}");
    }

    private void Record(bool tx, bool valid, ReadOnlySpan<byte> bytes, byte command = 0)
    {
        // Audit issue 77: the device ID (0x04) and identity block (0x0B) answers, and frames that did not parse (which may be
        // either), keep only their header in the link snapshot that goes to the service log.
        bool withhold = !tx && (!valid || command is Cmd.DeviceId or Cmd.IdentityBlock);
        string hex = withhold
            ? Convert.ToHexString(bytes[..Math.Min(bytes.Length, 4)]) + (bytes.Length > 4 ? $"+{bytes.Length - 4} bytes withheld" : "")
            : Convert.ToHexString(bytes.Length > 32 ? bytes[..32] : bytes);
        lock (health)
        {
            recent[ringAt++ % recent.Length] = (Stopwatch.GetTimestamp(), tx, valid, hex);
            if (tx) txCount++; else rxCount++;
        }
    }

    /// THERM-28 (THRM's link health log): counts, the age of the last valid and status frames and the last 32 frames.
    public string LinkSnapshot()
    {
        static string Age(long at) => at == 0 ? "never" : $"{Stopwatch.GetElapsedTime(at).TotalSeconds:0.0} s ago";
        lock (health)
        {
            var text = new StringBuilder($"Link: {txCount} sent, {rxCount} received, last valid frame {Age(lastRx)}, last status {Age(lastStatusAt)}");
            for (long i = Math.Max(0, ringAt - recent.Length); i < ringAt; i++)
            {
                var e = recent[i % recent.Length];
                text.Append($"; {(e.Tx ? "tx" : e.Valid ? "rx" : "rx bad")} {Age(e.At)} {e.Hex}");
            }
            return text.ToString();
        }
    }

    /// THERM-28 (THRM system_device.go waitForDeviceReady): after connecting, wait up to 6 s for a status frame or an answer;
    /// after a 350 ms grace a work-mode query goes out every 750 ms. False means the cooler is not answering.
    public bool WaitReady()
    {
        long start = Stopwatch.GetTimestamp(), lastQuery = 0;
        long deadline = start + (long)(ReadyTimeout.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            if (broken || stopping) return false;
            // A status frame received before the deadline counts even when it arrived during a probe.
            lock (health) if (lastStatusAt != 0 && lastStatusAt <= deadline) return true;
            // An answer (to the query before this wait or to a probe) counts only if it was received before the deadline.
            long answeredAt = Interlocked.Read(ref firstAnswerAt);
            if (answeredAt != 0 && answeredAt <= deadline) return true;
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (elapsed >= ReadyTimeout) return false;
            if (!IsBs1 && elapsed >= TimeSpan.FromMilliseconds(350)
                && (lastQuery == 0 || Stopwatch.GetElapsedTime(lastQuery) >= TimeSpan.FromMilliseconds(750)))
            {
                lastQuery = Stopwatch.GetTimestamp();
                // Each probe waits only until the next one is due (750 ms) or the deadline, so the cadence holds while silent.
                int wait = (int)Math.Max(1, Math.Min(750, (ReadyTimeout - elapsed).TotalMilliseconds));
                lock (control) Probe(wait);
                continue;
            }
            Thread.Sleep(100);
        }
    }

    /// THERM-28 (THRM session_end.go): stop the fan and, when asked, the light strip, then refuse every later command, so
    /// nothing in flight can drive the cooler after the shutdown. The operation in flight is interrupted (its write and waits
    /// end, its next command is refused), and acquiring the device, every write and every answer share one deadline.
    public string StopForShutdown(bool lights, TimeSpan budget)
    {
        shutdownDeadline = Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency);
        shutdownThread = Environment.CurrentManagedThreadId;
        shutdownRequested = true;
        abort.Cancel();
        lock (state)
        {
            foreach (var queue in waiters.Values) foreach (var w in queue) w.TrySetCanceled();
            foreach (var w in statusWaiters) w.Done.TrySetCanceled();
        }
        bool entered = false;
        try
        {
            Monitor.TryEnter(control, TimeSpan.FromMilliseconds(ShutdownLeftMs()), ref entered);
            if (!entered)
            {
                sealedForShutdown = true;
                return "stopping the fan failed: the cooler stayed busy past the time limit";
            }
            var done = new List<string>();
            try { SetRpm(0); done.Add("fan stopped"); }
            catch (CoolerException ex) { done.Add("stopping the fan failed: " + ex.Message); }
            // N11: BS1 has no light strip; do not report "lights off".
            if (lights && !IsBs1)
            {
                try { LightsOff(); done.Add("lights off"); }
                catch (CoolerException ex) { done.Add("turning the lights off failed: " + ex.Message); }
            }
            sealedForShutdown = true;
            return string.Join(", ", done);
        }
        finally { if (entered) Monitor.Exit(control); }
    }

    private void OnStatus(byte[] p)
    {
        CoolerStatus next;
        if (IsBs1)
        {
            if (!Bs1Protocol.TryDecodeStatus(p, Transport, out next)) return;
        }
        else
        {
            int code = p[0] >> 4;
            next = new CoolerStatus(CoolerProtocol.SelectedGear(p[0]), (p[1] & 1) != 0, p[3] | p[4] << 8, p[5] | p[6] << 8, CoolerProtocol.MaxGearOf(code), code, DateTimeOffset.UtcNow, p[1]);
        }
        List<TaskCompletionSource<CoolerStatus>> matched = new();
        lock (state)
        {
            status = next;
            // THERM-29 (THRM onFanDataUpdate): realtime control followed by a manual-mode status that Pathweft did not ask for
            // means the cooler's own button chose a gear. The first status of a connection is no transition.
            if (lastReportedRealtime == true && !next.Realtime && (ownManualAt == 0 || Stopwatch.GetElapsedTime(ownManualAt) > OwnManualWindow))
                switchedGear = Math.Clamp(next.Gear, 1, 4);
            lastReportedRealtime = next.Realtime;
            // A manual-mode status means the firmware left realtime: the next RPM write must enter it again.
            if (!next.Realtime) { realtime = false; commanded = null; }
            foreach (var w in statusWaiters.Where(w => w.Match(next)).ToArray()) { matched.Add(w.Done); statusWaiters.Remove(w); }
        }
        foreach (var done in matched) done.TrySetResult(next);
    }

    /// THERM-53: BS1 realtime speed with enter-realtime (23 + 50 ms) and zero-to-positive kick (max(target,1700) + 450 ms).
    private void SetBs1Rpm(int rpm)
    {
        lock (control)
        {
            bool needEnter, fromZero;
            lock (state)
            {
                if (realtime && commanded == rpm) return;
                fromZero = bs1Stopped && rpm > 0;
                needEnter = !realtime || fromZero;
            }
            try
            {
                if (needEnter)
                {
                    WriteBs1(Bs1Protocol.EnterRealtimeFrame());
                    Pause(Bs1Protocol.EnterRealtimeWaitMs);
                    if (broken || stopping) throw new CoolerException("BS1 disconnected during realtime entry.");
                    if (fromZero)
                    {
                        int kick = Math.Max(rpm, Bs1Protocol.WakeRpm);
                        WriteBs1(Bs1Protocol.RealtimeRpmFrame(kick));
                        Pause(Bs1Protocol.WakeKickWaitMs);
                        if (broken || stopping) throw new CoolerException("BS1 disconnected during zero-to-positive kick.");
                    }
                }
                WriteBs1(Bs1Protocol.RealtimeRpmFrame(rpm));
                lock (state) { realtime = true; bs1Stopped = rpm == 0; commanded = rpm; }
            }
            catch (CoolerException)
            {
                lock (state) { realtime = false; commanded = null; }
                throw;
            }
        }
    }

    /// THERM-53: BS1 3 s heartbeat: in gear send 45 only; in realtime send 23 on even ticks and 45 on odd ticks.
    private void Bs1HeartbeatTick()
    {
        if (stopping || broken || sealedForShutdown) return;
        if (!Monitor.TryEnter(control, 200)) return;
        try
        {
            if (stopping || broken || sealedForShutdown) return;
            int idx = bs1HeartbeatTick++;
            bool inRealtime;
            lock (state) inRealtime = realtime;
            byte[] frame = inRealtime && idx % 2 == 0 ? Bs1Protocol.EnterRealtimeFrame() : Bs1Protocol.KeepaliveFrame();
            WriteBs1(frame);
        }
        catch (CoolerException ex)
        {
            Lose("BS1 heartbeat failed: " + ex.Message);
        }
        finally { Monitor.Exit(control); }
    }

    /// Sends one raw BS1 frame (wrapping in the 32-byte USB envelope when Transport == Usb). Caller holds `control`.
    private void WriteBs1(byte[] frame)
    {
        if (broken) throw new CoolerException("The cooler is disconnected.");
        if (sealedForShutdown) throw new CoolerException("The cooler is stopped for shutdown.");
        bool shutdownCall = OnShutdownThread;
        if (shutdownRequested && !shutdownCall) throw Cancelled();
        int writeMs = 2000;
        if (shutdownCall && (writeMs = ShutdownLeftMs()) <= 0) throw ShutdownLimit();
        byte[] wire = Transport == CoolerTransport.Usb ? Bs1Protocol.BuildUsbReport(frame) : frame;
        try
        {
            link.Write(wire, writeMs, shutdownCall ? CancellationToken.None : abort.Token);
            Record(true, true, wire);
            RecordDebug(true, wire);
            log.Debug($"BS1 TX 0x{frame[2]:X2} ({TransportName}, {wire.Length} B)");
        }
        catch (IOException) when (shutdownRequested && !shutdownCall) { throw Cancelled(); }
        catch (IOException ex) { throw new CoolerException("BS1 write failed: " + ex.Message); }
    }

    private static byte[] Le16(int value) => [(byte)value, (byte)(value >> 8)];

    public void Dispose()
    {
        stopping = true;
        bs1Heartbeat?.Dispose();
        if (Thread.CurrentThread != reader) reader.Join(IsBs1 && Transport == CoolerTransport.Usb ? Bs1Protocol.HidCloseWaitMs : 3000);
    }
}
