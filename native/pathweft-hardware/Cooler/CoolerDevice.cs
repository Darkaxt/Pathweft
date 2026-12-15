// THERM-14: one connected cooler: the reader thread, the response broker, the commands and their caches, ported from
// THRM internal/device (device.go, query.go, response.go). Commands are serialized by `control`; the reader never takes it.
using System.Diagnostics;

namespace Pathweft.Hardware.Cooler;

internal sealed record CoolerStatus(int Gear, bool Realtime, int CurrentRpm, int TargetRpm, int MaxGear, int MaxCode, DateTimeOffset At);

internal sealed class CoolerException(string message) : Exception(message) { }

internal sealed class CoolerDevice : IDisposable
{
    public const int AnswerTimeoutMs = 900, GearVerifyMs = 1400, WakeSettleMs = 450, WakeVerifyMs = 3000, FlashSpacingMs = 150;
    public const int WakeRpm = 1700, MaxRpm = 5000;
    private static readonly HashSet<byte> FlashCommands = [Cmd.GearRpm, Cmd.RgbEnable, Cmd.GearLight, Cmd.PowerOnStart, Cmd.SmartStartStop, Cmd.RgbCommit];

    private readonly ICoolerLink link;
    private readonly ServiceLog log;
    private readonly object control = new(), state = new();
    private readonly Dictionary<byte, Queue<TaskCompletionSource<byte[]>>> waiters = new();
    private readonly List<(Func<CoolerStatus, bool> Match, TaskCompletionSource<CoolerStatus> Done)> statusWaiters = new();
    private readonly Thread reader;
    private volatile bool stopping, broken;
    private long lastFlash;

    // Caches and realtime state; `state` guards them because the reader updates them on status frames.
    private readonly int?[] gearTable = new int?[4];
    private bool? rgbEnabled, gearLight;
    private bool realtime;
    private int? commanded;
    private int generation, writeFailures;
    private long lastWriteFailure;
    private CoolerStatus status;

    public CoolerDevice(ICoolerLink link, ServiceLog log)
    {
        this.link = link;
        this.log = log;
        Product = link.Product;
        Model = CoolerProtocol.Model(link.Product);
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "Cooler reader" };
        reader.Start();
    }

    public string Model { get; }
    public string Firmware { get; private set; }
    public int Tier { get; private set; }
    public ushort Product { get; }
    /// The top speed the cooler reports it can reach on its power now (CoolerProtocol.TopRpm).
    public int TopRpm => CoolerProtocol.TopRpm(Product, Status?.MaxCode ?? -1, GearTable);
    public bool Broken => broken;
    public CoolerStatus Status { get { lock (state) return status; } }
    public int[] GearTable { get { lock (state) return gearTable.Select(v => v ?? 0).ToArray(); } }

    /// THRM's connect query: 01 (three attempts), 02, 04, 07, 09, 0B, 22, 27, 25, 45; partial answers are accepted.
    public void Query()
    {
        lock (control)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                byte[] version = Ask(Cmd.FirmwareVersion, [], null);
                if (version is { Length: >= 4 }) { Firmware = string.Join('.', version.Take(5)); break; }
                Thread.Sleep(80);
            }
            foreach (byte command in new[] { Cmd.ConfigState, Cmd.DeviceId })
                Ask(command, [], null);
            if (Ask(Cmd.Capability, [], null) is { Length: >= 1 } tier) Tier = tier[0];
            foreach (byte command in new[] { Cmd.RuntimeProfile, Cmd.IdentityBlock, Cmd.RpmState })
                Ask(command, [], null);
            if (Ask(Cmd.GearTable, [], null) is { Length: >= 8 } table)
                lock (state)
                    for (int i = 0; i < 4; i++)
                    {
                        int rpm = table[2 * i] | table[2 * i + 1] << 8;
                        gearTable[i] = rpm > 0 ? rpm : null;
                    }
            Ask(Cmd.WorkMode, [], null);
            Ask(Cmd.RgbStatus, [], null);
        }
    }

    /// Realtime RPM 0..5000 with THRM's zero handling: 0 is a real stop (no 0x24 after it); leaving zero uses the soft wake
    /// 24, 08 [gear], 450 ms, 23, 21 [max(target,1700)], 450 ms, 21 [target], then a tachometer check after 3 s.
    public void SetRpm(int rpm)
    {
        if (rpm is < 0 or > MaxRpm) throw new CoolerException("RPM must be 0.." + MaxRpm);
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
                bool disconnect;
                lock (state)
                {
                    realtime = false;
                    commanded = null;
                    long now = Stopwatch.GetTimestamp();
                    if (lastWriteFailure != 0 && Stopwatch.GetElapsedTime(lastWriteFailure, now) > TimeSpan.FromMinutes(2)) writeFailures = 0;
                    lastWriteFailure = now;
                    disconnect = ++writeFailures >= 3;
                }
                if (disconnect) { broken = true; log.Write("Cooler: three realtime writes failed; reconnecting."); }
                throw;
            }
        }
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
        Require(Cmd.ExitRealtime, [], 1, 2);
        Require(Cmd.FixedGear, [(byte)gear], 1);
        lock (state) realtime = false;
        Thread.Sleep(WakeSettleMs);
        EnterRealtime();
        int kick = Math.Max(rpm, WakeRpm);
        Require(Cmd.RealtimeRpm, Le16(kick), 1);
        if (kick != rpm)
        {
            Thread.Sleep(WakeSettleMs);
            Require(Cmd.RealtimeRpm, Le16(rpm), 1);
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
        if (rpm is < 800 or > MaxRpm) throw new CoolerException("gear RPM must be 800..5000");
        lock (control)
        {
            if (Tier > 0 && gear > CoolerProtocol.MaxGearRpmGear(Tier))
                throw new CoolerException($"This cooler's controller cannot select gear {gear}.");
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
                lock (state) { realtime = false; commanded = null; generation++; }
                if (!verified.Wait(GearVerifyMs))
                    log.Write($"Cooler: no status confirmed gear {gear} within 1.4 s.");
            }
            finally { Drop(verified); }
        }
    }

    public void SetGearLight(bool on)
    {
        lock (control)
        {
            lock (state) if (gearLight == on) return;
            try { Require(Cmd.GearLight, [(byte)(on ? 1 : 0)], 1); lock (state) gearLight = on; }
            catch (CoolerException) { lock (state) gearLight = null; throw; }
        }
    }

    public void SetPowerOnStart(bool on) { lock (control) Require(Cmd.PowerOnStart, [(byte)(on ? 1 : 2)], 1); }

    /// 0 off, 1 immediate, 2 delayed.
    public void SetSmartStartStop(int mode)
    {
        if (mode is < 0 or > 2) throw new CoolerException("smart start/stop must be off, immediate or delayed");
        lock (control) Require(Cmd.SmartStartStop, [(byte)mode], 1);
    }

    public void SetRgbEnabled(bool on) { lock (control) RgbEnable(on); }

    private void RgbEnable(bool on)
    {
        lock (state) if (rgbEnabled == on) return;
        try { Require(Cmd.RgbEnable, [(byte)(on ? 1 : 0)], 1); lock (state) rgbEnabled = on; }
        catch (CoolerException) { lock (state) rgbEnabled = null; throw; }
    }

    /// Custom light program: ensure enabled, 41, 47 frames 0..18 ascending, then 43 [01]. Aborts on the first failure.
    public void UploadLights(byte[] program)
    {
        if (program.Length != CoolerLights.ProgramLength) throw new ArgumentException("light program length");
        lock (control)
        {
            RgbEnable(true);
            Require(Cmd.RgbInit, [], 1);
            for (int frame = 0; frame < CoolerLights.Frames; frame++)
            {
                var payload = new byte[11];
                payload[0] = (byte)frame;
                Array.Copy(program, frame * 10, payload, 1, 10);
                Require(Cmd.RgbFrame, payload, 1);
            }
            Require(Cmd.RgbCommit, [1], 1);
        }
    }

    /// Native firmware preset 1..5 (0 stops); used by the temperature-coloured light mode. Not flash-backed.
    public void SetPreset(int preset, bool activate)
    {
        if (preset is < 0 or > 5) throw new CoolerException("preset must be 0..5");
        lock (control)
        {
            if (activate)
            {
                Require(Cmd.RgbPreset, [0], 1);
                RgbEnable(true);
            }
            Require(Cmd.RgbPreset, [(byte)preset], 1);
        }
    }

    public void LightsOff() { lock (control) { Require(Cmd.RgbPreset, [0], 1); RgbEnable(false); } }

    private void Require(byte command, byte[] payload, params byte[] accepted)
    {
        byte[] answer = Ask(command, payload, accepted);
        if (answer == null) throw new CoolerException($"The cooler did not acknowledge command {command:X2}.");
    }

    /// Registers the waiter, writes and waits 900 ms. Returns the answer payload (ACK accepted) or null. Caller holds `control`.
    private byte[] Ask(byte command, byte[] payload, byte[] accepted)
    {
        if (broken) throw new CoolerException("The cooler is disconnected.");
        bool flash = FlashCommands.Contains(command);
        if (flash && lastFlash != 0)
        {
            int wait = FlashSpacingMs - (int)Stopwatch.GetElapsedTime(lastFlash).TotalMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
        }
        var answer = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (state)
        {
            if (!waiters.TryGetValue(command, out var queue)) waiters[command] = queue = new();
            queue.Enqueue(answer);
        }
        try
        {
            link.Write(CoolerProtocol.Report(command, payload, CoolerProtocol.ReportLength));
            if (!answer.Task.Wait(AnswerTimeoutMs)) return null;
            byte[] result = answer.Task.Result;
            if (result.Length == 0) return null;
            if (accepted != null && Array.IndexOf(accepted, result[0]) < 0)
            {
                log.Write($"Cooler: command {command:X2} answered {CoolerProtocol.AckName(command, result[0])}.");
                return null;
            }
            return result;
        }
        catch (IOException ex)
        {
            broken = true;
            log.Write("Cooler: write failed: " + ex.Message);
            throw new CoolerException("The cooler is disconnected.");
        }
        finally
        {
            if (flash) lastFlash = Stopwatch.GetTimestamp();
            lock (state)
                if (waiters.TryGetValue(command, out var queue) && queue.Contains(answer))
                    waiters[command] = new(queue.Where(w => w != answer));
        }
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
                int count;
                try { count = link.Read(buffer, 100); errors = 0; }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or AggregateException)
                {
                    if (++errors >= 20) { broken = true; log.Write("Cooler: 20 read errors in a row; disconnected."); break; }
                    Thread.Sleep(500);
                    continue;
                }
                if (count == 0 || !CoolerProtocol.TryParse(buffer.AsSpan(0, count), out var frame) || !frame.ChecksumOk) continue;
                if (frame.Command == Cmd.Status && frame.Payload.Length >= 7) OnStatus(frame.Payload);
                TaskCompletionSource<byte[]> waiter = null;
                lock (state)
                    if (waiters.TryGetValue(frame.Command, out var queue) && queue.Count > 0) waiter = queue.Dequeue();
                waiter?.TrySetResult(frame.Payload);
            }
        }
        finally { link.Dispose(); } // The reader owns the handle: it is never closed under an active read.
    }

    private void OnStatus(byte[] p)
    {
        int code = p[0] >> 4;
        var next = new CoolerStatus(CoolerProtocol.SelectedGear(p[0]), (p[1] & 1) != 0, p[3] | p[4] << 8, p[5] | p[6] << 8, CoolerProtocol.MaxGearOf(code), code, DateTimeOffset.UtcNow);
        List<TaskCompletionSource<CoolerStatus>> matched = new();
        lock (state)
        {
            status = next;
            // A manual-mode status means the firmware left realtime: the next RPM write must enter it again.
            if (!next.Realtime) { realtime = false; commanded = null; }
            foreach (var w in statusWaiters.Where(w => w.Match(next)).ToArray()) { matched.Add(w.Done); statusWaiters.Remove(w); }
        }
        foreach (var done in matched) done.TrySetResult(next);
    }

    private static byte[] Le16(int value) => [(byte)value, (byte)(value >> 8)];

    public void Dispose()
    {
        stopping = true;
        if (Thread.CurrentThread != reader) reader.Join(3000);
    }
}
