// Ported from THRM bridge/TempBridge/Program.cs GpuPowerStateGate (https://github.com/TIANLI0/THRM, 655646e).
using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;

namespace Pathweft.Hardware;

/// THERM-31: an NVIDIA card Windows has put in D3 (a sleeping laptop graphics card) is not read, so reading it never wakes it.
internal sealed class GpuPowerGate
{
    private const uint CrSuccess = 0, DigcfPresent = 0x2, DevpropTypeBinary = 0x1003, PowerDataPid = 32;
    private const int ErrorNoMoreItems = 259, PowerDeviceD3 = 4;
    private static readonly Guid DisplayClass = new("4D36E968-E325-11CE-BFC1-08002BE10318");
    private static readonly Guid PowerDataFmtid = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private readonly HashSet<string> sleeping = new(StringComparer.OrdinalIgnoreCase);
    private bool allNvidiaAsleep;

    public static GpuPowerGate Capture(IEnumerable<IHardware> hardware)
    {
        var gate = new GpuPowerGate();
        if (hardware.Any(h => h.HardwareType == HardwareType.GpuNvidia)) gate.ReadSleeping();
        return gate;
    }

    public bool Asleep(IHardware hardware)
    {
        if (hardware.HardwareType != HardwareType.GpuNvidia) return false;
        string id = (hardware as GenericGpu)?.DeviceId;
        return string.IsNullOrEmpty(id) ? allNvidiaAsleep : sleeping.Contains(id);
    }

    /// PC-24: sorted present display adapter instance IDs, read from SetupAPI without waking any sleeping GPU.
    public static string DisplayAdapterSignature()
    {
        Guid cls = DisplayClass;
        IntPtr set = SetupDiGetClassDevsW(ref cls, IntPtr.Zero, IntPtr.Zero, DigcfPresent);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return "";
        try
        {
            var ids = new List<string>();
            var id = new StringBuilder(256);
            var info = new DevInfo { Size = (uint)Marshal.SizeOf<DevInfo>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
            {
                id.Clear();
                if (SetupDiGetDeviceInstanceIdW(set, ref info, id, (uint)id.Capacity, out _))
                    ids.Add(id.ToString());
            }
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join("|", ids);
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private void ReadSleeping()
    {
        Guid cls = DisplayClass;
        IntPtr set = SetupDiGetClassDevsW(ref cls, IntPtr.Zero, IntPtr.Zero, DigcfPresent);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
        try
        {
            bool all = true;
            var id = new StringBuilder(256);
            var info = new DevInfo { Size = (uint)Marshal.SizeOf<DevInfo>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
            {
                id.Clear();
                if (!SetupDiGetDeviceInstanceIdW(set, ref info, id, (uint)id.Capacity, out _)) { all = false; continue; }
                string device = id.ToString();
                if (!device.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase)) continue;
                if (PowerState(info.DevInst) == PowerDeviceD3) sleeping.Add(device);
                else all = false;
            }
            allNvidiaAsleep = Marshal.GetLastWin32Error() == ErrorNoMoreItems && all && sleeping.Count > 0;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static int PowerState(uint devInst)
    {
        var key = new PropKey { Fmtid = PowerDataFmtid, Pid = PowerDataPid };
        uint size = 256;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint type, buffer, ref size, 0);
            return cr != CrSuccess || type != DevpropTypeBinary || size < 8 ? -1 : Marshal.ReadInt32(buffer, 4);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevInfo { public uint Size; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropKey { public Guid Fmtid; public uint Pid; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfo info);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DevInfo info, StringBuilder id, uint size, out uint required);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint devInst, ref PropKey key, out uint type, IntPtr buffer, ref uint size, uint flags);
}
