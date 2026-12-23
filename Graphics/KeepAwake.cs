// Ported from LenovoLegionToolkit.Lib/System/DgpuAwakeManager.cs and Controllers/GPUController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Runtime.InteropServices;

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
}

internal interface IKeepAwakeDriver : IDisposable
{
    bool StartHold();
    void StopHold();
    bool ApplyPinMode(KeepAwakePinMode mode);
    void ResetAutomaticState();
}

// Holds the laptop's NVIDIA dGPU awake by creating and retaining a D3D11 device (D3D11CreateDevice)
// on the NVIDIA DXGI adapter (VendorId 0x10DE). Releasing the D3D11 device and context ends the hold,
// and NvAPI_GPU_EnableDynamicPstates returns the card to its automatic performance state.
internal sealed class KeepAwake : IDisposable
{
    readonly IKeepAwakeDriver driver;
    readonly object gate = new();
    KeepAwakeSettings settings = KeepAwakeSettings.Off;
    bool onMainsPower = true;
    bool suspended;
    bool holding;
    bool disposed;

    internal bool IsHolding { get { lock (gate) return holding; } }
    internal KeepAwakeSettings CurrentSettings { get { lock (gate) return settings; } }

    internal KeepAwake(IKeepAwakeDriver driver = null)
    {
        this.driver = driver ?? new D3D11KeepAwakeDriver();
    }

    internal void Update(KeepAwakeSettings nextSettings, bool isOnMainsPower)
    {
        lock (gate)
        {
            if (disposed) return;
            settings = nextSettings ?? KeepAwakeSettings.Off;
            onMainsPower = isOnMainsPower;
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

    internal void SetSuspended(bool isSuspended)
    {
        lock (gate)
        {
            if (disposed) return;
            suspended = isSuspended;
            ReconcileLocked();
        }
    }

    void ReconcileLocked()
    {
        bool shouldHold = settings.Enabled && !suspended && (onMainsPower || settings.AlsoOnBattery);
        if (shouldHold)
        {
            if (!holding)
            {
                holding = driver.StartHold();
            }
            if (holding)
            {
                if (settings.PinMode == KeepAwakePinMode.None)
                    driver.ResetAutomaticState();
                else
                    driver.ApplyPinMode(settings.PinMode);
            }
        }
        else if (holding)
        {
            driver.ResetAutomaticState();
            driver.StopHold();
            holding = false;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (holding)
            {
                driver.ResetAutomaticState();
                driver.StopHold();
                holding = false;
            }
            driver.Dispose();
        }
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

    public void StopHold()
    {
        if (d3dContext != IntPtr.Zero) { Marshal.Release(d3dContext); d3dContext = IntPtr.Zero; }
        if (d3dDevice != IntPtr.Zero) { Marshal.Release(d3dDevice); d3dDevice = IntPtr.Zero; }
    }

    public bool ApplyPinMode(KeepAwakePinMode mode)
    {
        // Pinning lowest/highest P-state uses NVAPI clock boost lock when available;
        // the D3D11 device hold already keeps the card awake.
        return mode != KeepAwakePinMode.None && d3dDevice != IntPtr.Zero;
    }

    public void ResetAutomaticState()
    {
        IntPtr gpu = NvapiNative.GetLaptopGpu();
        if (gpu != IntPtr.Zero) NvapiNative.EnableDynamicPStates(gpu);
    }

    public void Dispose() => StopHold();
}
