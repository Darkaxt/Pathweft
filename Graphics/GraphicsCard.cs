// Ported from LenovoLegionToolkit.Lib/Controllers/GPUController.cs, System/NVAPI.cs and Extensions/PhyscialGPUExtensions.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FileExplorer.Automations;
using Microsoft.Win32;

namespace FileExplorer.Graphics;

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

internal sealed record GraphicsProcessInfo(int Pid, string Name, string ExecutablePath, GpuPreference Preference);

internal sealed record GraphicsCardStatus(
    GraphicsCardState State,
    string PerformanceState,
    bool DisplayConnected,
    string DeviceId,
    GraphicsProcessInfo[] Processes,
    bool IsNvidiaLaptop,
    bool HybridMode)
{
    internal static GraphicsCardStatus Empty(GraphicsCardState state = GraphicsCardState.NotFound, bool isNvidiaLaptop = false, bool hybridMode = false) =>
        new(state, "", false, null, [], isNvidiaLaptop, hybridMode);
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
    Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, CancellationToken cancel);
    Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, CancellationToken cancel);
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

// Reads NVIDIA laptop dGPU state via nvapi64.dll (nvapi_QueryInterface).
// Checks coprocessor power state first so a card in GC6 or GC-off is never woken.
// Display connection is checked via NvAPI_GPU_GetConnectedDisplayIds (count-only query).
internal sealed class NvapiGraphicsCardReader : IGraphicsCardReader
{
    static readonly string[] ExcludedProcesses = ["dwm.exe", "explorer.exe"];
    readonly IGpuPreferenceStore preferences;
    bool? hasNvidiaCache;
    string cachedDeviceId;

    internal NvapiGraphicsCardReader(IGpuPreferenceStore preferences = null)
    {
        this.preferences = preferences ?? new RegistryGpuPreferenceStore();
    }

    public Task<GraphicsCardStatus> ReadAsync(bool hybridMode, CancellationToken cancel) =>
        Task.Run(() => ReadOnWorker(hybridMode), cancel);

    GraphicsCardStatus ReadOnWorker(bool hybridMode)
    {
        if (hasNvidiaCache == false) return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);
        if (hasNvidiaCache == null)
        {
            var active = HasActiveNvidiaAdapter(out string pnpId);
            if (active == false) { hasNvidiaCache = false; return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode); }
            if (active == true) { hasNvidiaCache = true; cachedDeviceId ??= pnpId; }
            else return GraphicsCardStatus.Empty(GraphicsCardState.Unknown, false, hybridMode);
        }

        if (!NvapiNative.EnsureInitialized())
            return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);

        IntPtr gpu = NvapiNative.GetLaptopGpu();
        if (gpu == IntPtr.Zero)
            return GraphicsCardStatus.Empty(GraphicsCardState.NotFound, false, hybridMode);

        // First check coprocessor power state: when GC6 or off, call nothing else so the card is never woken.
        if (NvapiNative.IsCoprocOff(gpu))
            return new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, cachedDeviceId, [], true, hybridMode);

        if (!NvapiNative.TryGetCurrentPState(gpu, out uint pstate, out bool notPowered))
        {
            if (notPowered)
                return new GraphicsCardStatus(GraphicsCardState.Off, "Off", false, cachedDeviceId, [], true, hybridMode);
        }

        string pstateText = notPowered ? "Off" : $"P{pstate}";
        bool displayConnected = NvapiNative.IsDisplayConnected(gpu);
        var activeApps = NvapiNative.QueryActiveApps(gpu);
        var processes = new List<GraphicsProcessInfo>();
        foreach (var (pid, rawName) in activeApps)
        {
            string name = Path.GetFileName(rawName ?? "");
            if (ExcludedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            string exePath = TryGetProcessPath(pid) ?? rawName ?? "";
            string displayName = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(exePath) : name;
            processes.Add(new GraphicsProcessInfo(pid, displayName, exePath, preferences.Get(exePath)));
        }

        string deviceId = cachedDeviceId;
        if (string.IsNullOrEmpty(deviceId))
        {
            HasActiveNvidiaAdapter(out deviceId);
            cachedDeviceId = deviceId;
        }

        GraphicsCardState state;
        if (!hybridMode || displayConnected)
            state = GraphicsCardState.DisplayConnected;
        else if (processes.Count > 0)
            state = GraphicsCardState.Active;
        else
            state = GraphicsCardState.On;

        return new GraphicsCardStatus(state, pstateText, displayConnected, deviceId, processes.ToArray(), true, hybridMode);
    }

    static bool? HasActiveNvidiaAdapter(out string pnpDeviceId)
    {
        pnpDeviceId = null;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT PNPDeviceID, ConfigManagerErrorCode, Status FROM Win32_VideoController");
            using var results = searcher.Get();
            bool foundInactive = false;
            foreach (ManagementObject obj in results)
            {
                string pnp = obj["PNPDeviceID"]?.ToString();
                if (string.IsNullOrEmpty(pnp) || !pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    continue;
                uint err = obj["ConfigManagerErrorCode"] != null ? Convert.ToUInt32(obj["ConfigManagerErrorCode"]) : 0;
                string status = obj["Status"]?.ToString();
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

    static string TryGetProcessPath(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.MainModule?.FileName;
        }
        catch { return null; }
    }
}

internal sealed class SystemGraphicsCardActions : IGraphicsCardActions
{
    static readonly Regex SafeNvidiaDeviceId = new(@"^PCI\\VEN_10DE&[A-Za-z0-9&_\\-]+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static bool IsValidNvidiaDeviceId(string deviceId) =>
        !string.IsNullOrWhiteSpace(deviceId) && deviceId.Length <= 200 && SafeNvidiaDeviceId.IsMatch(deviceId);

    public async Task<(bool Closed, string Error)> CloseProcessPolitelyAsync(int pid, string name, CancellationToken cancel)
    {
        string target = string.IsNullOrWhiteSpace(name) ? pid.ToString() : name;
        string error = await AutomationPrograms.CloseAsync(target, cancel).ConfigureAwait(false);
        if (error == null) return (true, null);
        // Check if the specific PID exited meanwhile.
        try
        {
            using var p = Process.GetProcessById(pid);
            return (p.HasExited, error);
        }
        catch (ArgumentException) { return (true, null); }
    }

    public async Task<(bool Ended, string Error)> EndProcessAsync(int pid, string name, CancellationToken cancel)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(true);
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
            using var worker = new MaintenanceClient();
            var reply = await worker.Start(new("restart-gpu", deviceId, null, null), true);
            if (!reply.Ok)
                return (false, string.IsNullOrWhiteSpace(reply.Message) ? "The graphics card could not be restarted." : reply.Message);
            return (true, string.IsNullOrWhiteSpace(reply.Message) ? "Graphics card restarted." : reply.Message);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    internal static (bool Ok, string Message) ExecuteRestartElevated(string deviceId, CancellationToken cancel)
    {
        if (!IsValidNvidiaDeviceId(deviceId))
            return (false, "Invalid NVIDIA device id.");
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
        string output = process.StandardOutput.ReadToEnd();
        string err = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(30_000))
        {
            try { process.Kill(true); } catch { }
            return (false, "pnputil timed out.");
        }
        if (process.ExitCode == 0) return (true, "Graphics card restarted.");
        string detail = !string.IsNullOrWhiteSpace(err) ? err.Trim() : output.Trim();
        return (false, string.IsNullOrWhiteSpace(detail) ? $"pnputil exited with code {process.ExitCode}." : detail);
    }
}

internal static unsafe class NvapiNative
{
    const int NvapiOk = 0;
    const int NvapiPortIdNotFound = -148;
    const int NvapiGpuNotPowered = -153;
    const uint SystemTypeLaptop = 1;
    const uint MaxPhysicalGpus = 64;

    const uint IdInitialize = 0x0150E828;
    const uint IdUnload = 0xD22BDD7E;
    const uint IdEnumPhysicalGpus = 0xE5AC921F;
    const uint IdGetSystemType = 0xBAAABFCC;
    const uint IdGetCurrentPstate = 0x927DA4F6;
    const uint IdQueryActiveApps = 0x65B1C5F5;
    const uint IdGetConnectedDisplayIds = 0x0078DBA2;
    // Private NVAPI coprocessor power-state query (NvAPI_GPU_GetCoprocInfo).
    const uint IdGetCoprocInfo = 0x1C5659CD;
    // Private NVAPI clock boost lock / rated TDP / dynamic P-states for KeepAwake (GPU-03).
    const uint IdSetClockBoostLock = 0x39442CFB;
    const uint IdEnableDynamicPstates = 0x189A1FDF;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvInitializeDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvUnloadDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnumPhysicalGpusDelegate(IntPtr* handles, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetSystemTypeDelegate(IntPtr gpu, out uint systemType);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetCurrentPstateDelegate(IntPtr gpu, out uint pstate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvQueryActiveAppsDelegate(IntPtr gpu, IntPtr apps, ref uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetConnectedDisplayIdsDelegate(IntPtr gpu, IntPtr ids, ref uint count, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetCoprocInfoDelegate(IntPtr gpu, ref CoprocInfoV1 info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnableDynamicPstatesDelegate(IntPtr gpu);

    [StructLayout(LayoutKind.Sequential)]
    struct CoprocInfoV1
    {
        public uint Version;
        public uint PowerState; // 0 = Running, 1 = Gc6, 2 = GcOff
        public fixed uint Reserved[14];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct ActiveAppV2
    {
        public uint Version;
        public uint ProcessId;
        public fixed byte ProcessName[260];
    }

    static readonly object Gate = new();
    static IntPtr library;
    static bool initialized;
    static NvInitializeDelegate fnInit;
    static NvUnloadDelegate fnUnload;
    static NvEnumPhysicalGpusDelegate fnEnumGpus;
    static NvGetSystemTypeDelegate fnGetSystemType;
    static NvGetCurrentPstateDelegate fnGetCurrentPstate;
    static NvQueryActiveAppsDelegate fnQueryActiveApps;
    static NvGetConnectedDisplayIdsDelegate fnGetConnectedDisplayIds;
    static NvGetCoprocInfoDelegate fnGetCoprocInfo;
    static NvEnableDynamicPstatesDelegate fnEnableDynamicPstates;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr QueryInterface(uint id);

    static T Resolve<T>(uint id) where T : Delegate
    {
        IntPtr ptr = QueryInterface(id);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    internal static bool EnsureInitialized()
    {
        lock (Gate)
        {
            if (initialized) return true;
            try
            {
                if (library == IntPtr.Zero && !NativeLibrary.TryLoad("nvapi64.dll", out library))
                    return false;
                fnInit ??= Resolve<NvInitializeDelegate>(IdInitialize);
                fnUnload ??= Resolve<NvUnloadDelegate>(IdUnload);
                fnEnumGpus ??= Resolve<NvEnumPhysicalGpusDelegate>(IdEnumPhysicalGpus);
                fnGetSystemType ??= Resolve<NvGetSystemTypeDelegate>(IdGetSystemType);
                fnGetCurrentPstate ??= Resolve<NvGetCurrentPstateDelegate>(IdGetCurrentPstate);
                fnQueryActiveApps ??= Resolve<NvQueryActiveAppsDelegate>(IdQueryActiveApps);
                fnGetConnectedDisplayIds ??= Resolve<NvGetConnectedDisplayIdsDelegate>(IdGetConnectedDisplayIds);
                fnGetCoprocInfo ??= Resolve<NvGetCoprocInfoDelegate>(IdGetCoprocInfo);
                fnEnableDynamicPstates ??= Resolve<NvEnableDynamicPstatesDelegate>(IdEnableDynamicPstates);
                if (fnInit == null || fnEnumGpus == null) return false;
                initialized = fnInit() == NvapiOk;
                return initialized;
            }
            catch { return false; }
        }
    }

    internal static IntPtr GetLaptopGpu()
    {
        if (!EnsureInitialized() || fnEnumGpus == null || fnGetSystemType == null) return IntPtr.Zero;
        IntPtr* handles = stackalloc IntPtr[(int)MaxPhysicalGpus];
        if (fnEnumGpus(handles, out uint count) != NvapiOk || count == 0) return IntPtr.Zero;
        uint limit = Math.Min(count, MaxPhysicalGpus);
        for (uint i = 0; i < limit; i++)
        {
            if (fnGetSystemType(handles[i], out uint sysType) == NvapiOk && sysType == SystemTypeLaptop)
                return handles[i];
        }
        return IntPtr.Zero;
    }

    internal static bool IsCoprocOff(IntPtr gpu)
    {
        if (fnGetCoprocInfo == null || gpu == IntPtr.Zero) return false;
        var info = new CoprocInfoV1 { Version = (1u << 16) | (uint)sizeof(CoprocInfoV1) };
        if (fnGetCoprocInfo(gpu, ref info) != NvapiOk) return false;
        return info.PowerState is 1 or 2; // GC6 or GC-off
    }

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

    internal static bool IsDisplayConnected(IntPtr gpu)
    {
        if (fnGetConnectedDisplayIds == null || gpu == IntPtr.Zero) return false;
        uint count = 0;
        return fnGetConnectedDisplayIds(gpu, IntPtr.Zero, ref count, 0) == NvapiOk && count > 0;
    }

    internal static List<(int Pid, string Name)> QueryActiveApps(IntPtr gpu)
    {
        var result = new List<(int, string)>();
        if (fnQueryActiveApps == null || gpu == IntPtr.Zero) return result;
        uint count = 0;
        if (fnQueryActiveApps(gpu, IntPtr.Zero, ref count) != NvapiOk || count == 0) return result;
        int size = sizeof(ActiveAppV2);
        uint version = (2u << 16) | (uint)size;
        IntPtr buffer = Marshal.AllocHGlobal((int)count * size);
        try
        {
            for (uint i = 0; i < count; i++)
                Marshal.WriteInt32(buffer, (int)(i * size), (int)version);
            if (fnQueryActiveApps(gpu, buffer, ref count) != NvapiOk) return result;
            for (uint i = 0; i < count; i++)
            {
                var app = *(ActiveAppV2*)(buffer + (int)(i * size));
                string name = Marshal.PtrToStringAnsi((IntPtr)app.ProcessName) ?? "";
                result.Add(((int)app.ProcessId, name));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    internal static bool EnableDynamicPStates(IntPtr gpu) =>
        fnEnableDynamicPstates != null && gpu != IntPtr.Zero && fnEnableDynamicPstates(gpu) == NvapiOk;
}
