// PC-11 (docs/OTHER-PCS.md): which physical cooler an interface belongs to, and which one may be opened.
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Pathweft.Hardware.Cooler;

/// One physical cooler. UnitId is a hash: the instance ids and Bluetooth addresses behind it stay in the service and out of its log.
internal sealed record CoolerUnit(string UnitId, string Model, string Transport, ushort Product, string Path = null)
{
    public static string HashIdentity(string raw)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw ?? ""));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    /// A Bluetooth cooler is its address, whether Windows shows it as a HID device or it is found by its advertisement.
    public static string OfAddress(ulong address) => HashIdentity($"ble:{address:X12}");

    /// All HID interfaces of one device give the same unit. Bluetooth: the address in the path, which survives pairing again.
    /// USB: the instance of the USB device above it, which holds its serial number, or its port when it has none.
    public static string OfPath(string hidPath)
    {
        string instance = hidPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? hidPath[4..] : hidPath;
        int guid = instance.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) instance = instance[..guid];
        instance = instance.Replace('#', '\\');
        if (BluetoothAddress(instance) is { } address) return OfAddress(address);
        return HashIdentity((UsbDevice(instance) ?? instance).ToUpperInvariant());
    }

    /// `HID\{service}_Dev_VID&0137d7_PID&1004_REV&0110_<address>[&Col01]\...`
    internal static ulong? BluetoothAddress(string instance)
    {
        var m = Regex.Match(instance, @"_dev_vid&[0-9a-f]+_pid&[0-9a-f]+_rev&[0-9a-f]+_([0-9a-f]{12})(?![0-9a-f])", RegexOptions.IgnoreCase);
        return m.Success ? Convert.ToUInt64(m.Groups[1].Value, 16) : null;
    }

    /// The product a path names, for an interface Windows does not let the service look into: `pid_1004` (USB), `pid&1004` (Bluetooth).
    internal static bool TryProduct(string path, out ushort product)
    {
        var m = Regex.Match(path, "pid[_&]([0-9a-f]{4})", RegexOptions.IgnoreCase);
        product = m.Success ? Convert.ToUInt16(m.Groups[1].Value, 16) : (ushort)0;
        return m.Success;
    }

    private static string UsbDevice(string instance)
    {
        if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) return null;
        for (int depth = 0; depth < 8 && CM_Get_Parent(out uint parent, node, 0) == 0; depth++)
        {
            node = parent;
            var text = new char[256];
            if (CM_Get_Device_IDW(node, text, text.Length, 0) != 0) continue;
            string id = new string(text).Split('\0')[0];
            // `USB\VID_xxxx&PID_xxxx\<serial or port>`; a composite device's own functions (`&MI_00`) belong to the device above.
            if (id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) && !id.Contains("&MI_", StringComparison.OrdinalIgnoreCase)) return id;
        }
        return null;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, int bufferLen, uint flags);
}
