// Ported from LenovoLegionToolkit.Lib/System/DgpuAwakeManager.cs and Controllers/GPUController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.IO;
using System.Runtime.InteropServices;
using FileExplorer.Thermals;
using Microsoft.Win32;

namespace FileExplorer.Graphics;

internal enum KeepAwakePinMode
{
    None = 0,
    Lowest = 1,
    Highest = 2
}

internal sealed record KeepAwakeSettings(bool Enabled, bool AlsoOnBattery, KeepAwakePinMode PinMode)
{
    internal static readonly KeepAwakeSettings Off = new(false, false, KeepAwakePinMode.None);

    internal static KeepAwakeSettings From(ThermalsSettings.Values values)
    {
        if (values == null) return Off;
        var pin = values.KeepAwakePin switch
        {
            "lowest" => KeepAwakePinMode.Lowest,
            "highest" => KeepAwakePinMode.Highest,
            _ => KeepAwakePinMode.None
        };
        return new(values.KeepAwake, values.KeepAwakeBattery, pin);
    }
}

internal interface IKeepAwakeDriver : IDisposable
{
    bool StartHold();
    void StopHold();
    bool IsDeviceUsable();
    bool ApplyPinMode(KeepAwakePinMode mode);
    void ResetAutomaticState();
}

// Holds the laptop's NVIDIA dGPU awake by creating and retaining an ID3D11Device + ID3D11DeviceContext
// (D3D11CreateDevice) on the NVIDIA DXGI adapter (VendorId 0x10DE). Releasing the D3D11 device ends the hold.
// P-state pinning uses NvAPI_GPU_SetRatedTdpControl (clear) + NvAPI_GPU_SetClockBoostLock (CreatePStateLock),
// and unpinning uses CreateDynamicReset + NvAPI_GPU_EnableDynamicPstates.
internal sealed class KeepAwake : IDisposable
{
    readonly IKeepAwakeDriver driver;
    readonly string pinMarkerPath;
    readonly object gate = new();
    readonly System.Threading.Timer healthTimer;
    KeepAwakeSettings settings = KeepAwakeSettings.Off;
    bool onMainsPower = true;
    bool integratedOnly;
    bool suspended;
    bool holding;
    bool pinnedByUs;
    KeepAwakePinMode appliedPin = KeepAwakePinMode.None;
    bool disposed;

    internal bool IsHolding { get { lock (gate) return holding; } }
    internal bool IsPinnedByUs { get { lock (gate) return pinnedByUs; } }
    internal KeepAwakeSettings CurrentSettings { get { lock (gate) return settings; } }

    internal KeepAwake(IKeepAwakeDriver driver = null, string pinMarkerPath = null)
    {
        this.driver = driver ?? new D3D11KeepAwakeDriver();
        this.pinMarkerPath = pinMarkerPath ?? Path.Combine(Settings.Dir, "keepawake.pinned");
        healthTimer = new System.Threading.Timer(_ => CheckDeviceHealth(), null, Timeout.Infinite, Timeout.Infinite);
        RecoverPreviousCrashPin();
    }

    void RecoverPreviousCrashPin()
    {
        try
        {
            if (File.Exists(pinMarkerPath))
            {
                driver.ResetAutomaticState();
                File.Delete(pinMarkerPath);
            }
        }
        catch { }
    }

    internal void Update(KeepAwakeSettings nextSettings, bool isOnMainsPower, bool isIntegratedOnly = false)
    {
        lock (gate)
        {
            if (disposed) return;
            settings = nextSettings ?? KeepAwakeSettings.Off;
            onMainsPower = isOnMainsPower;
            integratedOnly = isIntegratedOnly;
            ReconcileLocked();
        }
    }

    internal void SetPowerSource(bool isOnMainsPower)
    {
        lock (gate)
        {
            if (disposed) return;
            onMainsPower = isOnMainsPower;
            ReconcileLocked();
        }
    }

    internal void SetIntegratedOnly(bool isIntegratedOnly)
    {
        lock (gate)
        {
            if (disposed) return;
            integratedOnly = isIntegratedOnly;
            ReconcileLocked();
        }
    }

    internal void SetSuspended(bool isSuspended)
    {
        lock (gate)
        {
            if (disposed) return;
            suspended = isSuspended;
            ReconcileLocked();
        }
    }

    internal void CheckDeviceHealth()
    {
        lock (gate)
        {
            if (disposed || !holding) return;
            if (!driver.IsDeviceUsable())
            {
                driver.StopHold();
                holding = driver.StartHold();
                if (holding && settings.PinMode != KeepAwakePinMode.None)
                    ApplyPinLocked(settings.PinMode);
            }
        }
    }

    void ReconcileLocked()
    {
        bool shouldHold = settings.Enabled && !suspended && !integratedOnly && (onMainsPower || settings.AlsoOnBattery);
        if (shouldHold)
        {
            if (!holding)
            {
                holding = driver.StartHold();
                if (holding) healthTimer.Change(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            }
            if (holding)
            {
                if (settings.PinMode == KeepAwakePinMode.None)
                {
                    UnpinIfNeededLocked();
                }
                else if (!pinnedByUs || appliedPin != settings.PinMode)
                {
                    ApplyPinLocked(settings.PinMode);
                }
            }
        }
        else if (holding)
        {
            healthTimer.Change(Timeout.Infinite, Timeout.Infinite);
            UnpinIfNeededLocked();
            driver.StopHold();
            holding = false;
        }
    }

    void ApplyPinLocked(KeepAwakePinMode mode)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pinMarkerPath));
            File.WriteAllText(pinMarkerPath, mode.ToString());
        }
        catch { }
        if (driver.ApplyPinMode(mode))
        {
            pinnedByUs = true;
            appliedPin = mode;
        }
        else
        {
            try { if (File.Exists(pinMarkerPath)) File.Delete(pinMarkerPath); } catch { }
        }
    }

    void UnpinIfNeededLocked()
    {
        if (!pinnedByUs) return;
        driver.ResetAutomaticState();
        pinnedByUs = false;
        appliedPin = KeepAwakePinMode.None;
        try { if (File.Exists(pinMarkerPath)) File.Delete(pinMarkerPath); } catch { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            healthTimer.Dispose();
            UnpinIfNeededLocked();
            if (holding)
            {
                driver.StopHold();
                holding = false;
            }
            driver.Dispose();
        }
    }
}

// Helper-side host for KeepAwake (wired into Agent.cs).
internal static class KeepAwakeHost
{
    static readonly object Gate = new();
    static KeepAwake current;
    static bool subscribed;

    internal static KeepAwake Current { get { lock (Gate) return current; } }

    internal static void Use(ThermalsSettings.Values values, IKeepAwakeDriver driver = null)
    {
        var cfg = KeepAwakeSettings.From(values);
        lock (Gate)
        {
            if (!cfg.Enabled)
            {
                StopLocked();
                return;
            }
            current ??= new KeepAwake(driver);
            if (!subscribed)
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                subscribed = true;
            }
            bool mains = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            current.Update(cfg, mains, isIntegratedOnly: false);
        }
        _ = RefreshIntegratedModeAsync();
    }

    internal static void Stop()
    {
        lock (Gate) StopLocked();
    }

    static void StopLocked()
    {
        if (subscribed)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            subscribed = false;
        }
        current?.Dispose();
        current = null;
    }

    static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        var inst = Current;
        if (inst == null) return;
        if (e.Mode == PowerModes.Suspend)
            inst.SetSuspended(true);
        else if (e.Mode == PowerModes.Resume)
        {
            inst.SetSuspended(false);
            bool mains = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            inst.SetPowerSource(mains);
            _ = RefreshIntegratedModeAsync();
        }
        else if (e.Mode == PowerModes.StatusChange)
        {
            bool mains = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            inst.SetPowerSource(mains);
        }
    }

    static async Task RefreshIntegratedModeAsync()
    {
        try
        {
            var info = await LaptopClient.StatusAsync(CancellationToken.None).ConfigureAwait(false);
            bool integrated = info?.Feature("graphics")?.State == "integrated";
            Current?.SetIntegratedOnly(integrated);
        }
        catch { }
    }
}

// Native D3D11 + DXGI hold for KeepAwake.
// Holds an ID3D11Device + ID3D11DeviceContext on the NVIDIA adapter (VendorId 0x10DE).
internal sealed unsafe class D3D11KeepAwakeDriver : IKeepAwakeDriver
{
    const uint NvidiaVendorId = 0x10DE;
    const uint D3D11SdkVersion = 7;
    const uint D3D11CreateDeviceBgraSupport = 0x20;
    const int D3DDriverTypeUnknown = 0;
    // Verified from Windows SDK 10.0.19041.0 um\d3d11.h ID3D11DeviceVtbl: 0-based slot 39.
    const int SlotGetDeviceRemovedReason = 39;

    static readonly Guid IidIdxgifactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    IntPtr d3dDevice;
    IntPtr d3dContext;

    [DllImport("dxgi.dll", ExactSpelling = true)]
    static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        IntPtr pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DxgiAdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    public bool StartHold()
    {
        if (d3dDevice != IntPtr.Zero) return true;
        IntPtr factory = IntPtr.Zero;
        IntPtr adapter = IntPtr.Zero;
        try
        {
            Guid iid = IidIdxgifactory1;
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero)
                return false;

            // IDXGIFactory1::EnumAdapters1 is vtable slot 12 (IUnknown 3 + IDXGIObject 4 + IDXGIFactory 5).
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)(*(IntPtr*)(*(IntPtr*)factory + 12 * IntPtr.Size));
            for (uint i = 0; ; i++)
            {
                if (enumAdapters1(factory, i, out IntPtr candidate) < 0 || candidate == IntPtr.Zero)
                    break;
                // IDXGIAdapter1::GetDesc1 is vtable slot 10 (IUnknown 3 + IDXGIObject 4 + IDXGIAdapter 3).
                var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, out DxgiAdapterDesc1, int>)(*(IntPtr*)(*(IntPtr*)candidate + 10 * IntPtr.Size));
                if (getDesc1(candidate, out var desc) >= 0 && desc.VendorId == NvidiaVendorId)
                {
                    adapter = candidate;
                    break;
                }
                Marshal.Release(candidate);
            }
            if (adapter == IntPtr.Zero) return false;

            int hr = D3D11CreateDevice(
                adapter,
                D3DDriverTypeUnknown,
                IntPtr.Zero,
                D3D11CreateDeviceBgraSupport,
                IntPtr.Zero,
                0,
                D3D11SdkVersion,
                out d3dDevice,
                out _,
                out d3dContext);
            if (hr < 0 || d3dDevice == IntPtr.Zero)
            {
                StopHold();
                return false;
            }
            return true;
        }
        catch
        {
            StopHold();
            return false;
        }
        finally
        {
            if (adapter != IntPtr.Zero) Marshal.Release(adapter);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    public bool IsDeviceUsable()
    {
        if (d3dDevice == IntPtr.Zero) return false;
        try
        {
            var getReason = (delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr*)(*(IntPtr*)d3dDevice + SlotGetDeviceRemovedReason * IntPtr.Size));
            return getReason(d3dDevice) == 0;
        }
        catch { return false; }
    }

    public void StopHold()
    {
        if (d3dContext != IntPtr.Zero) { Marshal.Release(d3dContext); d3dContext = IntPtr.Zero; }
        if (d3dDevice != IntPtr.Zero) { Marshal.Release(d3dDevice); d3dDevice = IntPtr.Zero; }
    }

    public bool ApplyPinMode(KeepAwakePinMode mode)
    {
        if (mode == KeepAwakePinMode.None || d3dDevice == IntPtr.Zero) return false;
        IntPtr gpu = NvapiNative.GetLaptopGpu();
        if (gpu == IntPtr.Zero) return false;
        uint[] states = NvapiNative.GetSupportedGraphicsPStates(gpu);
        if (states.Length == 0) return false;
        // States are sorted ascending (P0 = highest performance, largest P-number = lowest performance).
        uint target = mode == KeepAwakePinMode.Highest ? states[0] : states[^1];
        return NvapiNative.SetPStateLock(gpu, target);
    }

    public void ResetAutomaticState()
    {
        IntPtr gpu = NvapiNative.GetLaptopGpu();
        if (gpu != IntPtr.Zero) NvapiNative.ResetDynamicPerformanceStates(gpu);
    }

    public void Dispose() => StopHold();
}
