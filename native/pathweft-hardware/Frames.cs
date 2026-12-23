// Ported from Lenovo Legion Toolkit FpsSensorController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b)
// and Windows ETW / Intel PresentMon present event definitions.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Pathweft.Hardware;

/// OSD-03: pure frame-time arithmetic: FPS over the last 1 s, 1% low over the last 30 s, and mean frame time (ms).
internal sealed class FrameMetrics
{
    private const double FpsWindowSeconds = 1.0;
    private const double LowWindowSeconds = 30.0;
    private readonly Queue<double> stamps = new();
    private readonly Queue<(double Time, double DeltaMs)> deltas = new();
    private double? lastStamp;

    public void Add(double timeSeconds)
    {
        if (!double.IsFinite(timeSeconds)) return;
        if (lastStamp is double prev)
        {
            if (timeSeconds <= prev) return;
            double dt = (timeSeconds - prev) * 1000.0;
            if (dt > 0 && dt < 10_000) deltas.Enqueue((timeSeconds, dt));
        }
        lastStamp = timeSeconds;
        stamps.Enqueue(timeSeconds);
        Prune(timeSeconds);
    }

    public (double? Fps, double? Low, double? Ms) Snapshot(double nowSeconds)
    {
        Prune(nowSeconds);
        if (stamps.Count == 0) return (null, null, null);
        // Count frames in the last 1 s window.
        int recent = 0;
        double cutoff = nowSeconds - FpsWindowSeconds;
        foreach (double t in stamps)
            if (t >= cutoff) recent++;
        if (recent == 0) return (0, 0, null);
        double fps = recent / FpsWindowSeconds;
        double? meanMs = null;
        double? lowFps = null;
        if (deltas.Count > 0)
        {
            double sum = 0;
            int recentDeltas = 0;
            var all = new List<double>(deltas.Count);
            foreach (var (t, dt) in deltas)
            {
                all.Add(dt);
                if (t >= cutoff) { sum += dt; recentDeltas++; }
            }
            if (recentDeltas > 0) meanMs = sum / recentDeltas;
            else meanMs = 1000.0 / fps;
            // 1% low: average of the slowest 1% frame times over the last 30 s, converted to FPS.
            all.Sort((a, b) => b.CompareTo(a));
            int take = Math.Max(1, (int)Math.Ceiling(all.Count * 0.01));
            double slowSum = 0;
            for (int i = 0; i < take; i++) slowSum += all[i];
            double slowAvg = slowSum / take;
            if (slowAvg > 0) lowFps = 1000.0 / slowAvg;
        }
        else
        {
            meanMs = 1000.0 / fps;
            lowFps = fps;
        }
        return (Math.Round(fps, 1), lowFps is double l ? Math.Round(l, 1) : null, meanMs is double m ? Math.Round(m, 2) : null);
    }

    public void Clear()
    {
        stamps.Clear();
        deltas.Clear();
        lastStamp = null;
    }

    private void Prune(double nowSeconds)
    {
        double cutoff = nowSeconds - LowWindowSeconds;
        while (stamps.Count > 0 && stamps.Peek() < cutoff) stamps.Dequeue();
        while (deltas.Count > 0 && deltas.Peek().Time < cutoff) deltas.Dequeue();
    }
}

internal interface IFrameTrace : IDisposable
{
    void StopLeftover();
    void Start(int pid, Action<double> onPresent);
    void Stop();
}

/// OSD-03: manages the "Pathweft frames" ETW session for the hardware service; ends automatically 10 s after the last `frames` request.
internal sealed class FrameTracker : IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);
    private readonly object sync = new();
    private readonly IFrameTrace trace;
    private readonly ServiceLog log;
    private readonly Func<double> clock;
    private readonly FrameMetrics metrics = new();
    private readonly Timer idleTimer;
    private int? activePid;
    private double lastPollSeconds;
    private bool disposed;

    public FrameTracker(IFrameTrace trace, ServiceLog log, Func<double> clock = null)
    {
        this.trace = trace;
        this.log = log;
        this.clock = clock ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        try { trace.StopLeftover(); }
        catch (Exception ex) { log.Write("Frames: leftover stop failed: " + ex.Message); }
        idleTimer = new Timer(_ => CheckIdle(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public object Dispatch(JsonElement request)
    {
        string op = request.GetProperty("op").GetString();
        return op switch
        {
            "frames_start" => Start(Pid(request)),
            "frames" => Read(),
            "frames_stop" => Stop(),
            _ => throw new RequestException("unknown op"),
        };
    }

    private static int Pid(JsonElement request)
    {
        if (!request.TryGetProperty("pid", out var field) || field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out int pid) || pid <= 0)
            throw new RequestException("invalid pid");
        return pid;
    }

    private object Start(int pid)
    {
        lock (sync)
        {
            if (disposed) throw new RequestException("service stopping");
            if (activePid != pid)
            {
                StopLocked();
                metrics.Clear();
                activePid = pid;
                lastPollSeconds = clock();
                try { trace.Start(pid, OnPresent); }
                catch (Exception ex)
                {
                    activePid = null;
                    log.Write("Frames: start failed: " + ex.Message);
                    throw new RequestException("could not start frames trace");
                }
            }
            else
            {
                lastPollSeconds = clock();
            }
            idleTimer.Change(IdleTimeout, TimeSpan.FromSeconds(2));
            return new { ok = true };
        }
    }

    private object Read()
    {
        lock (sync)
        {
            if (activePid == null) return new { ok = true, fps = (double?)null, low = (double?)null, ms = (double?)null };
            double now = clock();
            lastPollSeconds = now;
            var (fps, low, ms) = metrics.Snapshot(now);
            return new { ok = true, fps, low, ms };
        }
    }

    private object Stop()
    {
        lock (sync)
        {
            StopLocked();
            return new { ok = true };
        }
    }

    private void OnPresent(double timeSeconds)
    {
        lock (sync)
        {
            if (activePid != null) metrics.Add(timeSeconds);
        }
    }

    private void CheckIdle()
    {
        lock (sync)
        {
            if (disposed || activePid == null) return;
            if (clock() - lastPollSeconds >= IdleTimeout.TotalSeconds) StopLocked();
        }
    }

    private void StopLocked()
    {
        if (activePid == null) return;
        activePid = null;
        idleTimer.Change(Timeout.Infinite, Timeout.Infinite);
        metrics.Clear();
        try { trace.Stop(); }
        catch (Exception ex) { log.Write("Frames: stop failed: " + ex.Message); }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            StopLocked();
        }
        idleTimer.Dispose();
        trace.Dispose();
    }
}

/// OSD-03: real-time ETW trace session "Pathweft frames" using advapi32 directly (no TraceEvent dependency).
internal sealed class EtwFrameTrace : IFrameTrace
{
    internal const string SessionName = "Pathweft frames";

    // Provider GUIDs, event IDs and keywords from Intel PresentMon (PresentData/PresentMonTraceConsumer.cpp, ETW/*.h)
    // and Windows SDK ETW manifests:
    // - Microsoft-Windows-DXGI: {CA11C036-0102-4A2D-A6AD-F03CFED5D3C9}, Present_Start = 42, PresentMPO_Start = 55
    // - Microsoft-Windows-D3D9: {783ACA0A-790E-4D7F-8451-AA850511C6B9}, Present_Start = 1
    // - Microsoft-Windows-DxgKrnl: {802EC45A-1E99-4B83-9920-87C98277BA9D}, Keyword Base = 0x40, Present_Info = 184, PresentHistory_Start = 215
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ulong DxgKrnlBaseKeyword = 0x40;

    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EventTraceControlStop = 1;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelInformation = 4;
    private const ulong InvalidTraceHandle = ulong.MaxValue;

    private readonly object sync = new();
    private ulong sessionHandle;
    private ulong traceHandle = InvalidTraceHandle;
    private Thread processThread;
    private EventRecordCallback callbackDelegate;
    private int targetPid;
    private Action<double> onPresent;
    private bool sawUserModePresent;

    public void StopLeftover() => StopSessionByName(SessionName);

    public void Start(int pid, Action<double> onPresent)
    {
        lock (sync)
        {
            StopLocked();
            StopSessionByName(SessionName);
            targetPid = pid;
            this.onPresent = onPresent;
            sawUserModePresent = false;

            IntPtr propsPtr = AllocProperties(SessionName, out _);
            try
            {
                uint status = StartTraceW(out sessionHandle, SessionName, propsPtr);
                if (status != 0) throw new InvalidOperationException($"StartTraceW failed ({status}).");
            }
            finally { Marshal.FreeHGlobal(propsPtr); }

            try
            {
                EnableProvider(sessionHandle, DxgiProvider, ulong.MaxValue);
                EnableProvider(sessionHandle, D3d9Provider, ulong.MaxValue);
                EnableProvider(sessionHandle, DxgKrnlProvider, DxgKrnlBaseKeyword);

                callbackDelegate = OnEventRecord;
                var logfile = new EVENT_TRACE_LOGFILEW
                {
                    LoggerName = Marshal.StringToHGlobalUni(SessionName),
                    ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callbackDelegate),
                };
                try
                {
                    traceHandle = OpenTraceW(ref logfile);
                    if (traceHandle == InvalidTraceHandle)
                        throw new InvalidOperationException($"OpenTraceW failed ({Marshal.GetLastWin32Error()}).");
                }
                finally { Marshal.FreeHGlobal(logfile.LoggerName); }

                ulong handle = traceHandle;
                processThread = new Thread(() =>
                {
                    ulong[] handles = [handle];
                    ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
                })
                { IsBackground = true, Name = "Pathweft frames ETW" };
                processThread.Start();
            }
            catch
            {
                StopLocked();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (sync) StopLocked();
    }

    private void StopLocked()
    {
        if (traceHandle != InvalidTraceHandle)
        {
            CloseTrace(traceHandle);
            traceHandle = InvalidTraceHandle;
        }
        if (sessionHandle != 0)
        {
            StopSessionByName(SessionName);
            sessionHandle = 0;
        }
        var thread = processThread;
        processThread = null;
        if (thread != null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(2));
        callbackDelegate = null;
        onPresent = null;
        targetPid = 0;
    }

    private void OnEventRecord(ref EVENT_RECORD record)
    {
        if (record.EventHeader.ProcessId != (uint)targetPid) return;
        Guid provider = record.EventHeader.ProviderId;
        ushort id = record.EventHeader.EventDescriptor.Id;
        bool userMode = (provider == DxgiProvider && id is 42 or 55) || (provider == D3d9Provider && id == 1);
        if (userMode)
        {
            sawUserModePresent = true;
            onPresent?.Invoke(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }
        else if (!sawUserModePresent && provider == DxgKrnlProvider && id is 184 or 215)
        {
            onPresent?.Invoke(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }
    }

    private static void EnableProvider(ulong handle, Guid provider, ulong matchAnyKeyword)
    {
        uint status = EnableTraceEx2(handle, ref provider, EventControlCodeEnableProvider, TraceLevelInformation, matchAnyKeyword, 0, 0, IntPtr.Zero);
        if (status != 0) throw new InvalidOperationException($"EnableTraceEx2 failed ({status}).");
    }

    private static void StopSessionByName(string name)
    {
        IntPtr propsPtr = AllocProperties(name, out _);
        try { ControlTraceW(0, name, propsPtr, EventTraceControlStop); }
        finally { Marshal.FreeHGlobal(propsPtr); }
    }

    private static IntPtr AllocProperties(string name, out uint totalSize)
    {
        uint baseSize = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        uint nameBytes = (uint)((name.Length + 1) * 2);
        totalSize = baseSize + nameBytes;
        IntPtr ptr = Marshal.AllocHGlobal((int)totalSize);
        Marshal.Copy(new byte[totalSize], 0, ptr, (int)totalSize);
        var props = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new WNODE_HEADER { BufferSize = totalSize, ClientContext = 1, Flags = WnodeFlagTracedGuid },
            BufferSize = 64,
            MinimumBuffers = 2,
            MaximumBuffers = 16,
            LogFileMode = EventTraceRealTimeMode,
            LoggerNameOffset = baseSize,
        };
        Marshal.StructureToPtr(props, ptr, false);
        return ptr;
    }

    public void Dispose() => Stop();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(ref EVENT_RECORD eventRecord);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong traceHandle, string instanceName, IntPtr properties);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong traceHandle, string instanceName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct WNODE_HEADER
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_DESCRIPTOR
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_HEADER
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ETW_BUFFER_CONTEXT
    {
        public byte ProcessorNumber;
        public byte Alignment;
        public ushort LoggerId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
        public ETW_BUFFER_CONTEXT BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_HEADER
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public byte Type;
        public byte Level;
        public ushort Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime;
        public uint UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TIME_ZONE_INFORMATION
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string StandardName;
        public SYSTEMTIME StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DaylightName;
        public SYSTEMTIME DaylightDate;
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TIME_ZONE_INFORMATION TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_LOGFILEW
    {
        public IntPtr LogFileName;
        public IntPtr LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }
}

/// OSD-03: fake trace for console mode (--frames-fake <file>). Records lifecycle actions (leftover_stop, start <pid>, stop)
/// to <file>.log and reads optional present timestamps (one double seconds per line) from <file>.
internal sealed class FakeFrameTrace(string path) : IFrameTrace
{
    private readonly string logPath = path + ".log";
    private readonly object sync = new();
    private CancellationTokenSource cts;
    private Thread feedThread;

    public void StopLeftover() => Record("leftover_stop");

    public void Start(int pid, Action<double> onPresent)
    {
        lock (sync)
        {
            StopLocked();
            Record("start " + pid.ToString(CultureInfo.InvariantCulture));
            cts = new CancellationTokenSource();
            var token = cts.Token;
            feedThread = new Thread(() =>
            {
                try
                {
                    if (!File.Exists(path)) return;
                    foreach (string line in File.ReadAllLines(path))
                    {
                        if (token.IsCancellationRequested) break;
                        if (double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double t))
                            onPresent(t);
                    }
                }
                catch (IOException) { }
            })
            { IsBackground = true, Name = "Fake frames" };
            feedThread.Start();
        }
    }

    public void Stop()
    {
        lock (sync) StopLocked();
    }

    private void StopLocked()
    {
        if (cts == null) return;
        cts.Cancel();
        var thread = feedThread;
        feedThread = null;
        cts.Dispose();
        cts = null;
        if (thread != null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(1));
        Record("stop");
    }

    private void Record(string line)
    {
        try { File.AppendAllText(logPath, line + "\n"); }
        catch (IOException) { }
    }

    public void Dispose() => Stop();
}
