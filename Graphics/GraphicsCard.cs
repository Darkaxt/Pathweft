// Ported from LenovoLegionToolkit.Lib/Controllers/GPUController.cs, System/NVAPI.cs and Extensions/PhyscialGPUExtensions.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
// NVAPI constants and layouts from NvAPIWrapper (e6758b9a) and NVIDIA nvapi.h / nvapi_lite_common.h.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FileExplorer.GraphicsCards;

internal enum GraphicsCardState
{
    Unknown,
    NotFound,
    Off,
    On,
    Active,
    DisplayConnected
}

internal enum GpuPreference
{
    Default = 0,
    PowerSaving = 1,
    HighPerformance = 2
}

internal sealed record GraphicsProcessInfo(
    int Pid,
    string Name,
    string ExecutablePath,
    GpuPreference Preference,
    DateTime? StartTimeUtc = null,
    bool IsProtected = false);

internal sealed record GraphicsCardStatus(
    GraphicsCardState State,
    string PerformanceState,
    bool? DisplayConnected,
    string DeviceId,
    GraphicsProcessInfo[] Processes,
    bool IsNvidiaLaptop,
    bool HybridMode)
{
    internal static GraphicsCardStatus Empty(GraphicsCardState state = GraphicsCardState.NotFound, bool isNvidiaLaptop = false, bool hybridMode = false) =>
        new(state, "", null, null, [], isNvidiaLaptop, hybridMode);
}

internal interface IGpuPreferenceStore
{
    GpuPreference Get(string exePath);
    bool Set(string exePath, GpuPreference preference);
}

internal interface IGraphicsCardReader
{
    Task<GraphicsCardStatus> ReadAsync(bool hybridMode, CancellationToken cancel);
}

internal interface IGraphicsCardActions
{
    Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel);
    Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel);
    Task<(bool Ok, string Message)> RestartCardAsync(string deviceId, CancellationToken cancel);
}

internal sealed class RegistryGpuPreferenceStore : IGpuPreferenceStore
{
    const string SubKey = @"Software\Microsoft\DirectX\UserGpuPreferences";

    public GpuPreference Get(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return GpuPreference.Default;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SubKey, false);
            return Parse(key?.GetValue(exePath) as string);
        }
        catch { return GpuPreference.Default; }
    }

    public bool Set(string exePath, GpuPreference preference)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SubKey, true);
            if (key == null) return false;
            string existing = key.GetValue(exePath) as string ?? "";
            string updated = UpdateValue(existing, preference);
            if (string.IsNullOrEmpty(updated))
                key.DeleteValue(exePath, false);
            else
                key.SetValue(exePath, updated, RegistryValueKind.String);
            return true;
        }
        catch { return false; }
    }

    internal static GpuPreference Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return GpuPreference.Default;
        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("GpuPreference=1", StringComparison.OrdinalIgnoreCase)) return GpuPreference.PowerSaving;
            if (part.Equals("GpuPreference=2", StringComparison.OrdinalIgnoreCase)) return GpuPreference.HighPerformance;
        }
        return GpuPreference.Default;
    }

    // Preserves all other semicolon-separated flags in the UserGpuPreferences value.
    internal static string UpdateValue(string existing, GpuPreference preference)
    {
        var flags = (existing ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(f => !f.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (preference == GpuPreference.PowerSaving) flags.Add("GpuPreference=1");
        else if (preference == GpuPreference.HighPerformance) flags.Add("GpuPreference=2");
        return flags.Count == 0 ? "" : string.Join(';', flags) + ";";
    }
}

// Reads NVIDIA laptop dGPU state via System32\nvapi64.dll (nvapi_QueryInterface).
// Checks coprocessor power state first (V8 108B then V7 96B): when off/GC6 or unknown, nothing else is called
// so a sleeping card is never woken. Display connection checks both NvAPI display handles and connected display IDs.
internal sealed class NvapiGraphicsCardReader : IGraphicsCardReader
{
    static readonly string[] ExcludedProcesses = ["dwm.exe", "explorer.exe"];
    readonly IGpuPreferenceStore preferences;

    internal NvapiGraphicsCardReader(IGpuPreferenceStore preferences = null)
    {
        this.preferences = preferences ?? new RegistryGpuPreferenceStore();
    }

    public Task<GraphicsCardStatus> ReadAsync(bool hybridMode, CancellationToken cancel) =>
        Task.Run(() => ReadOnWorker(hybridMode), cancel);

    GraphicsCardStatus ReadOnWorker(bool hybridMode)
    {
        // Re-check WMI on each read when not cached so turning off Integrated only is picked up immediately.
        var active = HasActiveNvidiaDisplayAdapter(out string pnpId);
        if (active == false) return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);
        if (active == null) return GraphicsCardStatus.Empty(GraphicsCardState.Unknown, true, hybridMode);

        if (!NvapiNative.EnsureInitialized())
            return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);

        IntPtr gpu = NvapiNative.GetLaptopGpu();
        if (gpu == IntPtr.Zero)
            return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);

        // First check coprocessor power state (nv_CoprocInfoV8 / nv_CoprocInfoV7).
        // When off/GC6 or unknown, call nothing else so a sleeping card is never woken.
        var coproc = NvapiNative.QueryCoprocState(gpu);
        if (coproc is NvapiNative.CoprocQueryState.GcOff or NvapiNative.CoprocQueryState.Gc6)
            return new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, pnpId, [], true, hybridMode);
        if (coproc == NvapiNative.CoprocQueryState.Unknown)
            return new GraphicsCardStatus(GraphicsCardState.Unknown, "Unknown", null, pnpId, [], true, hybridMode);

        bool known = NvapiNative.TryGetCurrentPState(gpu, out uint pstate, out bool notPowered);
        if (notPowered) return new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, pnpId, [], true, hybridMode);
        string pstateText = known ? $"P{pstate}" : "";

        bool? displayConnected = NvapiNative.IsDisplayConnected(gpu);
        var activeApps = NvapiNative.QueryActiveApps(gpu);
        var processes = new List<GraphicsProcessInfo>();
        string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        int selfPid = Environment.ProcessId;

        foreach (var (pid, rawName) in activeApps)
        {
            string name = Path.GetFileName(rawName ?? "");
            if (ExcludedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            var (exePath, startTimeUtc) = TryGetProcessIdentity(pid);
            string displayName = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(exePath ?? "") : name;
            // A program Windows says nothing about (another user's, a protected one) is shown but never closed; so are Windows' and Pathweft's own.
            bool isProtected = pid == selfPid || exePath == null || startTimeUtc == null || IsUnderSystemRoot(exePath, sysRoot) || IsUnderSystemRoot(exePath, AppContext.BaseDirectory);
            processes.Add(new GraphicsProcessInfo(pid, displayName, exePath ?? "", preferences.Get(exePath), startTimeUtc, isProtected));
        }

        GraphicsCardState state;
        if (displayConnected == null)
            state = GraphicsCardState.Unknown;
        else if (displayConnected == true)
            state = GraphicsCardState.DisplayConnected;
        else if (processes.Count > 0)
            state = GraphicsCardState.Active;
        else
            state = GraphicsCardState.On;

        return new GraphicsCardStatus(state, pstateText, displayConnected, pnpId, processes.ToArray(), true, hybridMode);
    }

    internal static bool IsUnderSystemRoot(string exePath, string systemRoot)
    {
        if (string.IsNullOrWhiteSpace(exePath) || string.IsNullOrWhiteSpace(systemRoot)) return false;
        string root = systemRoot.TrimEnd('\\') + "\\";
        return exePath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool? HasActiveNvidiaDisplayAdapter(out string pnpDeviceId)
    {
        pnpDeviceId = null;
        try
        {
            var cards = MaintenanceSecurity.Wmi.Query(@"root\cimv2", "SELECT PNPDeviceID, ConfigManagerErrorCode, Status FROM Win32_VideoController");
            bool foundInactive = false;
            foreach (object card in cards.Items)
            {
                string pnp = cards.Get(card, "PNPDeviceID")?.ToString();
                if (string.IsNullOrEmpty(pnp) || !pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    continue;
                uint err = cards.Get(card, "ConfigManagerErrorCode") is { } code and not DBNull ? Convert.ToUInt32(code) : 0;
                string status = cards.Get(card, "Status")?.ToString();
                if (err != 0 || !string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase))
                {
                    foundInactive = true;
                    continue;
                }
                pnpDeviceId = pnp;
                return true;
            }
            return foundInactive ? null : false;
        }
        catch { return null; }
    }

    static (string Path, DateTime? StartTimeUtc) TryGetProcessIdentity(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            DateTime? start = null;
            try { start = p.StartTime.ToUniversalTime(); } catch { }
            string path = null;
            try { path = p.MainModule?.FileName; } catch { }
            return (path, start);
        }
        catch { return (null, null); }
    }
}

internal sealed class SystemGraphicsCardActions : IGraphicsCardActions
{
    static readonly Regex SafeNvidiaDeviceId = new(@"^PCI\\VEN_10DE&[A-Za-z0-9&_\\-]+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    const uint WmClose = 0x0010;
    const uint GwOwner = 4;

    internal static bool IsValidNvidiaDeviceId(string deviceId) =>
        !string.IsNullOrWhiteSpace(deviceId) && deviceId.Length <= 200 && SafeNvidiaDeviceId.IsMatch(deviceId);

    internal static bool MatchesStartTime(DateTime? expectedUtc, DateTime? actualUtc) =>
        expectedUtc != null && actualUtc != null && Math.Abs((actualUtc.Value - expectedUtc.Value).TotalMilliseconds) < 500;

    const string Unsure = "Windows does not say when this program started, so it was left open.";

    public async Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
            return (false, "Cannot close this process.");
        Process target;
        try { target = Process.GetProcessById(pid); }
        catch (ArgumentException) { return (true, null); }

        using (target)
        {
            DateTime? actualStart = null;
            try { actualStart = target.StartTime.ToUniversalTime(); } catch { }
            if (startTimeUtc == null || actualStart == null) return (false, Unsure);
            if (!MatchesStartTime(startTimeUtc, actualStart))
                return (true, null); // PID was reused; original process already exited.

            int sent = 0;
            uint targetPid = (uint)pid;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(hwnd, out uint wpid);
                if (wpid == targetPid && PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero)) sent++;
                return true;
            }, IntPtr.Zero);

            if (sent == 0) return (false, "The program has no window to close.");

            long deadline = Environment.TickCount64 + 10_000;
            while (Environment.TickCount64 < deadline)
            {
                cancel.ThrowIfCancellationRequested();
                try { if (target.HasExited) return (true, null); }
                catch { return (true, null); }
                await Task.Delay(100, cancel).ConfigureAwait(false);
            }
            try { return (target.HasExited, target.HasExited ? null : "The program stayed open after being asked to close."); }
            catch { return (true, null); }
        }
    }

    public async Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, DateTime? startTimeUtc, CancellationToken cancel)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
            return (false, "Cannot end this process.");
        try
        {
            using var p = Process.GetProcessById(pid);
            DateTime? actualStart = null;
            try { actualStart = p.StartTime.ToUniversalTime(); } catch { }
            if (startTimeUtc == null || actualStart == null) return (false, Unsure);
            if (!MatchesStartTime(startTimeUtc, actualStart))
                return (true, null); // PID was reused; original process already exited.
            p.Kill(entireProcessTree: false);
            await p.WaitForExitAsync(cancel).ConfigureAwait(false);
            return (true, null);
        }
        catch (ArgumentException) { return (true, null); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool Ok, string Message)> RestartCardAsync(string deviceId, CancellationToken cancel)
    {
        if (!IsValidNvidiaDeviceId(deviceId))
            return (false, "The graphics card device id could not be verified.");
        try
        {
            await using var worker = new MaintenanceClient();
            var reply = await worker.Start(new("restart-gpu", deviceId, null, null), true);
            if (!reply.Ok)
                return (false, string.IsNullOrWhiteSpace(reply.Message) ? "The graphics card could not be restarted." : reply.Message);
            var result = System.Text.Json.JsonSerializer.Deserialize<RestartResult>(reply.Message);
            return result == null ? (false, "No result was returned.") : (result.Ok, result.Message);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// What the administrator session answers (a tuple's names do not survive JSON).
    internal sealed record RestartResult(bool Ok, string Message);
    internal static RestartResult RestartHere(string deviceId, CancellationToken cancel)
    {
        var (ok, message) = ExecuteRestartElevated(deviceId, cancel);
        return new(ok, message);
    }

    static (bool Ok, string Message) ExecuteRestartElevated(string deviceId, CancellationToken cancel)
    {
        if (!IsValidNvidiaDeviceId(deviceId))
            return (false, "Invalid NVIDIA device id.");
        // Verify the device is a currently present NVIDIA Display adapter (not NVIDIA HD Audio, which shares VEN_10DE).
        if (!IsPresentNvidiaDisplayDevice(deviceId))
            return (false, "The requested device is not a present NVIDIA display adapter.");

        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("/restart-device");
        info.ArgumentList.Add(deviceId);
        using var process = Process.Start(info);
        if (process == null) return (false, "pnputil could not be started.");

        var outTask = process.StandardOutput.ReadToEndAsync(cancel);
        var errTask = process.StandardError.ReadToEndAsync(cancel);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeoutCts.CancelAfter(30_000);
            process.WaitForExitAsync(timeoutCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            return (false, cancel.IsCancellationRequested ? "Restart cancelled." : "pnputil timed out.");
        }

        string output = outTask.IsCompletedSuccessfully ? outTask.Result : "";
        string err = errTask.IsCompletedSuccessfully ? errTask.Result : "";
        if (process.ExitCode == 0) return (true, "Graphics card restarted.");
        if (process.ExitCode == 3010) return (true, "Graphics card restarted. Restart Windows to finish the change.");
        string detail = !string.IsNullOrWhiteSpace(err) ? err.Trim() : output.Trim();
        return (false, string.IsNullOrWhiteSpace(detail) ? $"pnputil exited with code {process.ExitCode}." : detail);
    }

    static bool IsPresentNvidiaDisplayDevice(string deviceId)
    {
        try
        {
            var cards = MaintenanceSecurity.Wmi.Query(@"root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController");
            foreach (object card in cards.Items)
            {
                string pnp = cards.Get(card, "PNPDeviceID")?.ToString();
                if (string.Equals(pnp, deviceId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}

internal static unsafe class NvapiNative
{
    // Exact status codes from nvapi_lite_common.h (NVIDIA/nvapi) and nv_Status.cs (NvAPIWrapper e6758b9a).
    internal const int NvapiOk = 0;
    internal const int NvapiPortIdNotFound = -105;
    internal const int NvapiGpuNotPowered = -220;
    internal const int NvapiEndEnumeration = -7;

    internal const uint SystemTypeLaptop = 1;
    internal const uint MaxPhysicalGpus = 64;
    internal const int MaxActiveApps = 128; // nv_PrivateActiveApplicationV2.cs
    internal const int LongStringMax = 256; // nvapi_lite_common.h: NVAPI_LONG_STRING_MAX
    internal const int MaxPublicClocks = 32; // nvapi.h: NVAPI_MAX_GPU_PUBLIC_CLOCKS

    // Exact function IDs from nv_FunctionId.cs (NvAPIWrapper e6758b9a).
    internal const uint IdInitialize = 0x0150E828;
    internal const uint IdUnload = 0xD7C61344;
    internal const uint IdEnumPhysicalGpus = 0xE5AC921F;
    internal const uint IdEnumNvidiaDisplayHandle = 0x9ABDD40D;
    internal const uint IdGetPhysicalGpusFromDisplay = 0x34EF9506;
    internal const uint IdGetSystemType = 0xBAAABFCC;
    internal const uint IdGetCurrentPstate = 0x927DA4F6;
    internal const uint IdGetPstates20 = 0x6FF81213;
    internal const uint IdQueryActiveApps = 0x65B1C5F5;
    internal const uint IdGetConnectedDisplayIds = 0x0078DBA2;
    internal const uint IdGetCoprocInfo = 0x019185BE;
    internal const uint IdSetClockBoostLock = 0x39442CFB;
    internal const uint IdSetRatedTdpControl = 0xC9E9BB33;
    internal const uint IdEnableDynamicPstates = 0xFA579A0F;

    internal enum CoprocQueryState { Unknown, GcOff, Running, Gc6, Idle }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr NvQueryInterfaceDelegate(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvInitializeDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvUnloadDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnumPhysicalGpusDelegate(IntPtr* handles, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnumNvidiaDisplayHandleDelegate(uint index, out IntPtr displayHandle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetPhysicalGpusFromDisplayDelegate(IntPtr displayHandle, IntPtr* gpuHandles, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetSystemTypeDelegate(IntPtr gpu, out uint systemType);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetCurrentPstateDelegate(IntPtr gpu, out uint pstate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetPstates20Delegate(IntPtr gpu, IntPtr pstatesInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvQueryActiveAppsDelegate(IntPtr gpu, IntPtr apps, ref uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetConnectedDisplayIdsDelegate(IntPtr gpu, IntPtr ids, ref uint count, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetCoprocInfoV8Delegate(IntPtr gpu, ref CoprocInfoV8 info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetCoprocInfoV7Delegate(IntPtr gpu, ref CoprocInfoV7 info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvSetClockBoostLockDelegate(IntPtr gpu, ref PrivateClockBoostLockV2 lockInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvSetRatedTdpControlDelegate(IntPtr gpu, ref PrivateRatedTdpControlV1 tdpInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnableDynamicPstatesDelegate(IntPtr gpu);

    // nv_CoprocInfoV8.cs: 108 bytes, version 8, RawPowerState byte at 0x24.
    [StructLayout(LayoutKind.Explicit, Size = 108)]
    internal struct CoprocInfoV8
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(0x24)] public byte RawPowerState; // 0 = GcOff, 1 = Running, 2 = Gc6, 3 = Idle
    }

    // nv_CoprocInfoV7.cs: 96 bytes, version 7, RawPowerState byte at 0x24.
    [StructLayout(LayoutKind.Explicit, Size = 96)]
    internal struct CoprocInfoV7
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(0x24)] public byte RawPowerState; // 0 = GcOff, 1 = Running, 2 = Gc6, 3 = Idle
    }

    // nv_PrivateActiveApplicationV2.cs + nvapi_lite_common.h: 4 + 4 + 256 = 264 bytes.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ActiveAppV2
    {
        public uint Version;
        public uint ProcessId;
        public fixed byte ProcessName[LongStringMax];
    }

    // nv_PrivateClockBoostLockV2.cs: 12 + 32 * 24 = 780 bytes.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ClockBoostLockEntry
    {
        public uint ClockDomain;
        public uint Mode;
        public uint LockMode;
        public uint Value;
        public uint VoltageOrPState;
        public uint Flag;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12 + MaxPublicClocks * 24)]
    internal struct PrivateClockBoostLockV2
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4)] public uint Unknown;
        [FieldOffset(8)] public uint Count;
        [FieldOffset(12)] public ClockBoostLockEntry Entry0;
        [FieldOffset(12 + 24)] public ClockBoostLockEntry Entry1;
        [FieldOffset(12 + 48)] public ClockBoostLockEntry Entry2;
        [FieldOffset(12 + 72)] public ClockBoostLockEntry Entry3;
    }

    // nv_PrivateRatedTdpControlV1.cs: 12 bytes, version 1.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PrivateRatedTdpControlV1
    {
        public uint Version;
        public uint Flag;
        public uint Mode;
    }

    // nvapi.h: NV_GPU_PERF_PSTATES20_INFO_V1 (20 + 16 * 456 = 7316 bytes).
    const int Pstates20HeaderBytes = 20;
    const int Pstates20ClockEntryBytes = 44;
    const int Pstates20VoltageEntryBytes = 24;
    const int Pstates20EntryBytes = 8 + 8 * Pstates20ClockEntryBytes + 4 * Pstates20VoltageEntryBytes; // 456
    const int Pstates20V1Size = Pstates20HeaderBytes + 16 * Pstates20EntryBytes; // 7316

    static readonly object Gate = new();
    static IntPtr library;
    static bool initialized;
    static NvQueryInterfaceDelegate fnQueryInterface;
    static NvInitializeDelegate fnInit;
    static NvUnloadDelegate fnUnload;
    static NvEnumPhysicalGpusDelegate fnEnumGpus;
    static NvEnumNvidiaDisplayHandleDelegate fnEnumDisplay;
    static NvGetPhysicalGpusFromDisplayDelegate fnGpusFromDisplay;
    static NvGetSystemTypeDelegate fnGetSystemType;
    static NvGetCurrentPstateDelegate fnGetCurrentPstate;
    static NvGetPstates20Delegate fnGetPstates20;
    static NvQueryActiveAppsDelegate fnQueryActiveApps;
    static NvGetConnectedDisplayIdsDelegate fnGetConnectedDisplayIds;
    static NvGetCoprocInfoV8Delegate fnGetCoprocV8;
    static NvGetCoprocInfoV7Delegate fnGetCoprocV7;
    static NvSetClockBoostLockDelegate fnSetClockBoostLock;
    static NvSetRatedTdpControlDelegate fnSetRatedTdp;
    static NvEnableDynamicPstatesDelegate fnEnableDynamicPstates;

    static T Resolve<T>(uint id) where T : Delegate
    {
        if (fnQueryInterface == null) return null;
        IntPtr ptr = fnQueryInterface(id);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    internal static bool EnsureInitialized()
    {
        lock (Gate)
        {
            if (initialized) return true;
            try
            {
                // Load nvapi64.dll from System32 only (never from the program directory).
                if (library == IntPtr.Zero)
                {
                    string dllPath = Path.Combine(Environment.SystemDirectory, "nvapi64.dll");
                    if (!NativeLibrary.TryLoad(dllPath, out library)) return false;
                    if (!NativeLibrary.TryGetExport(library, "nvapi_QueryInterface", out IntPtr qiPtr)) return false;
                    fnQueryInterface = Marshal.GetDelegateForFunctionPointer<NvQueryInterfaceDelegate>(qiPtr);
                }
                fnInit ??= Resolve<NvInitializeDelegate>(IdInitialize);
                fnUnload ??= Resolve<NvUnloadDelegate>(IdUnload);
                fnEnumGpus ??= Resolve<NvEnumPhysicalGpusDelegate>(IdEnumPhysicalGpus);
                fnEnumDisplay ??= Resolve<NvEnumNvidiaDisplayHandleDelegate>(IdEnumNvidiaDisplayHandle);
                fnGpusFromDisplay ??= Resolve<NvGetPhysicalGpusFromDisplayDelegate>(IdGetPhysicalGpusFromDisplay);
                fnGetSystemType ??= Resolve<NvGetSystemTypeDelegate>(IdGetSystemType);
                fnGetCurrentPstate ??= Resolve<NvGetCurrentPstateDelegate>(IdGetCurrentPstate);
                fnGetPstates20 ??= Resolve<NvGetPstates20Delegate>(IdGetPstates20);
                fnQueryActiveApps ??= Resolve<NvQueryActiveAppsDelegate>(IdQueryActiveApps);
                fnGetConnectedDisplayIds ??= Resolve<NvGetConnectedDisplayIdsDelegate>(IdGetConnectedDisplayIds);
                fnGetCoprocV8 ??= Resolve<NvGetCoprocInfoV8Delegate>(IdGetCoprocInfo);
                fnGetCoprocV7 ??= Resolve<NvGetCoprocInfoV7Delegate>(IdGetCoprocInfo);
                fnSetClockBoostLock ??= Resolve<NvSetClockBoostLockDelegate>(IdSetClockBoostLock);
                fnSetRatedTdp ??= Resolve<NvSetRatedTdpControlDelegate>(IdSetRatedTdpControl);
                fnEnableDynamicPstates ??= Resolve<NvEnableDynamicPstatesDelegate>(IdEnableDynamicPstates);
                if (fnInit == null || fnEnumGpus == null) return false;
                initialized = fnInit() == NvapiOk;
                return initialized;
            }
            catch { return false; }
        }
    }

    /// For the calls another file declares.
    internal static T Function<T>(uint id) where T : Delegate => EnsureInitialized() ? Resolve<T>(id) : null;

    /// The card Pathweft shows and sets: the laptop's own, else the first.
    internal static bool TryGetGpu(out IntPtr gpu, out bool laptop)
    {
        gpu = IntPtr.Zero;
        laptop = false;
        if (!EnsureInitialized() || fnEnumGpus == null) return false;
        IntPtr* handles = stackalloc IntPtr[(int)MaxPhysicalGpus];
        if (fnEnumGpus(handles, out uint count) != NvapiOk || count == 0) return false;
        gpu = handles[0];
        uint limit = Math.Min(count, MaxPhysicalGpus);
        for (uint i = 0; i < limit && !laptop && fnGetSystemType != null; i++)
            if (fnGetSystemType(handles[i], out uint sysType) == NvapiOk && sysType == SystemTypeLaptop) { gpu = handles[i]; laptop = true; }
        return true;
    }

    internal static IntPtr GetLaptopGpu() => TryGetGpu(out var gpu, out bool laptop) && laptop ? gpu : IntPtr.Zero;

    internal static CoprocQueryState QueryCoprocState(IntPtr gpu)
    {
        if (gpu == IntPtr.Zero) return CoprocQueryState.Unknown;
        if (fnGetCoprocV8 != null)
        {
            var v8 = new CoprocInfoV8 { Version = (8u << 16) | (uint)sizeof(CoprocInfoV8) };
            if (fnGetCoprocV8(gpu, ref v8) == NvapiOk) return MapRawCoproc(v8.RawPowerState);
        }
        if (fnGetCoprocV7 != null)
        {
            var v7 = new CoprocInfoV7 { Version = (7u << 16) | (uint)sizeof(CoprocInfoV7) };
            if (fnGetCoprocV7(gpu, ref v7) == NvapiOk) return MapRawCoproc(v7.RawPowerState);
        }
        return CoprocQueryState.Unknown;
    }

    static CoprocQueryState MapRawCoproc(byte raw) => raw switch
    {
        0 => CoprocQueryState.GcOff,
        1 => CoprocQueryState.Running,
        2 => CoprocQueryState.Gc6,
        3 => CoprocQueryState.Idle,
        _ => CoprocQueryState.Unknown
    };

    internal static bool TryGetCurrentPState(IntPtr gpu, out uint pstate, out bool notPowered)
    {
        pstate = 0;
        notPowered = false;
        if (fnGetCurrentPstate == null || gpu == IntPtr.Zero) return false;
        int status = fnGetCurrentPstate(gpu, out pstate);
        if (status == NvapiOk) return true;
        notPowered = status is NvapiGpuNotPowered or NvapiPortIdNotFound;
        return false;
    }

    // Checks both NVIDIA display handles (EnumNvidiaDisplayHandle + GetPhysicalGPUsFromDisplay)
    // and GetConnectedDisplayIds. Returns null (unknown) when queries fail so controls are not offered.
    internal static bool? IsDisplayConnected(IntPtr gpu)
    {
        if (gpu == IntPtr.Zero) return null;
        bool handlesQueried = false;
        if (fnEnumDisplay != null && fnGpusFromDisplay != null)
        {
            IntPtr* displayGpus = stackalloc IntPtr[(int)MaxPhysicalGpus];
            for (uint i = 0; i < 64; i++)
            {
                int st = fnEnumDisplay(i, out IntPtr disp);
                if (st == NvapiEndEnumeration) { handlesQueried = true; break; }
                if (st != NvapiOk) break;
                handlesQueried = true;
                if (fnGpusFromDisplay(disp, displayGpus, out uint count) == NvapiOk)
                {
                    uint limit = Math.Min(count, MaxPhysicalGpus);
                    for (uint g = 0; g < limit; g++)
                        if (displayGpus[g] == gpu) return true;
                }
            }
        }
        if (fnGetConnectedDisplayIds != null)
        {
            uint count = 0;
            int st = fnGetConnectedDisplayIds(gpu, IntPtr.Zero, ref count, 0);
            if (st == NvapiOk) return count > 0;
        }
        return handlesQueried ? false : null;
    }

    // Single call with fixed array of 128 entries (nv_PrivateActiveApplicationV2.cs).
    internal static List<(int Pid, string Name)> QueryActiveApps(IntPtr gpu)
    {
        var result = new List<(int, string)>();
        if (fnQueryActiveApps == null || gpu == IntPtr.Zero) return result;
        int size = sizeof(ActiveAppV2);
        uint version = (2u << 16) | (uint)size;
        uint count = MaxActiveApps;
        IntPtr buffer = Marshal.AllocHGlobal(MaxActiveApps * size);
        try
        {
            for (int i = 0; i < MaxActiveApps; i++)
                Marshal.WriteInt32(buffer, i * size, (int)version);
            if (fnQueryActiveApps(gpu, buffer, ref count) != NvapiOk) return result;
            uint limit = Math.Min(count, (uint)MaxActiveApps);
            for (uint i = 0; i < limit; i++)
            {
                var app = *(ActiveAppV2*)(buffer + (int)(i * size));
                string name = Marshal.PtrToStringAnsi((IntPtr)app.ProcessName) ?? "";
                result.Add(((int)app.ProcessId, name));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    // Returns P-state IDs that have a Graphics clock domain (0), ordered ascending (P0 = highest, largest number = lowest).
    internal static uint[] GetSupportedGraphicsPStates(IntPtr gpu)
    {
        if (fnGetPstates20 == null || gpu == IntPtr.Zero) return [];
        IntPtr buf = Marshal.AllocHGlobal(Pstates20V1Size);
        try
        {
            new Span<byte>((void*)buf, Pstates20V1Size).Clear();
            Marshal.WriteInt32(buf, 0, (int)((1u << 16) | (uint)Pstates20V1Size));
            if (fnGetPstates20(gpu, buf) != NvapiOk) return [];
            uint numPstates = Math.Min((uint)Marshal.ReadInt32(buf, 8), 16u);
            uint numClocks = Math.Min((uint)Marshal.ReadInt32(buf, 12), 8u);
            var states = new List<uint>();
            for (uint p = 0; p < numPstates; p++)
            {
                int pOffset = Pstates20HeaderBytes + (int)p * Pstates20EntryBytes;
                uint pstateId = (uint)Marshal.ReadInt32(buf, pOffset);
                bool hasGraphics = false;
                for (uint c = 0; c < numClocks; c++)
                {
                    int cOffset = pOffset + 8 + (int)c * Pstates20ClockEntryBytes;
                    if ((uint)Marshal.ReadInt32(buf, cOffset) == 0) { hasGraphics = true; break; }
                }
                if (hasGraphics && !states.Contains(pstateId)) states.Add(pstateId);
            }
            states.Sort();
            return [.. states];
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    internal static bool SetPStateLock(IntPtr gpu, uint pstateId)
    {
        if (gpu == IntPtr.Zero || fnSetClockBoostLock == null) return false;
        if (fnSetRatedTdp != null)
        {
            var clearTdp = new PrivateRatedTdpControlV1 { Version = (1u << 16) | (uint)sizeof(PrivateRatedTdpControlV1), Flag = 1, Mode = 0 };
            fnSetRatedTdp(gpu, ref clearTdp);
        }
        // Matches nv_PrivateClockBoostLockV2.CreatePStateLock (domains 0,1 reset; domains 4,5 locked to pstateId).
        var lockInfo = new PrivateClockBoostLockV2
        {
            Version = (2u << 16) | (uint)sizeof(PrivateClockBoostLockV2),
            Count = 4,
            Entry0 = new ClockBoostLockEntry { ClockDomain = 0, LockMode = 0 },
            Entry1 = new ClockBoostLockEntry { ClockDomain = 1, LockMode = 0 },
            Entry2 = new ClockBoostLockEntry { ClockDomain = 4, LockMode = 1, VoltageOrPState = pstateId },
            Entry3 = new ClockBoostLockEntry { ClockDomain = 5, LockMode = 1, VoltageOrPState = pstateId }
        };
        return fnSetClockBoostLock(gpu, ref lockInfo) == NvapiOk;
    }

    internal static bool ResetDynamicPerformanceStates(IntPtr gpu)
    {
        if (gpu == IntPtr.Zero) return false;
        if (fnSetRatedTdp != null)
        {
            var clearTdp = new PrivateRatedTdpControlV1 { Version = (1u << 16) | (uint)sizeof(PrivateRatedTdpControlV1), Flag = 1, Mode = 0 };
            fnSetRatedTdp(gpu, ref clearTdp);
        }
        if (fnSetClockBoostLock != null)
        {
            var reset = new PrivateClockBoostLockV2
            {
                Version = (2u << 16) | (uint)sizeof(PrivateClockBoostLockV2),
                Count = 4,
                Entry0 = new ClockBoostLockEntry { ClockDomain = 0, LockMode = 0 },
                Entry1 = new ClockBoostLockEntry { ClockDomain = 1, LockMode = 0 },
                Entry2 = new ClockBoostLockEntry { ClockDomain = 4, LockMode = 0 },
                Entry3 = new ClockBoostLockEntry { ClockDomain = 5, LockMode = 0 }
            };
            fnSetClockBoostLock(gpu, ref reset);
        }
        return fnEnableDynamicPstates != null && fnEnableDynamicPstates(gpu) == NvapiOk;
    }
}
