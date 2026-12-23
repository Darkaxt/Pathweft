// THERM-23, THERM-57: Windows' own view of a physical drive for the Components map: its bus (nvme, sata, usb or null)
// and its vendor and product as Windows names it. LibreHardwareMonitor reads the drive behind a USB enclosure's bridge,
// so its model can differ from the enclosure Windows shows, and some drives come back without a model at all.
using System.Buffers.Binary;
using System.IO; // also compiled into Pathweft's Debug build, whose implicit usings leave it out
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware;

internal static class DiskIdentity
{
    private const uint QueryProperty = 0x002D1400; // IOCTL_STORAGE_QUERY_PROPERTY, StorageDeviceProperty
    private static readonly Dictionary<string, (string Name, string Bus)?> Cache = [];

    /// THERM-57: map Windows STORAGE_BUS_TYPE to the Components map's bus name (NVMe 17, SATA 11, ATA 3, USB 7; RAID 8 or
    /// unknown stays null and draws as M.2).
    internal static string BusName(uint busType) => busType switch
    {
        17 => "nvme",
        11 or 3 => "sata",
        7 => "usb",
        _ => null,
    };

    /// The physical drive number from a LibreHardwareMonitor storage identifier ("/nvme/2", "/hdd/0").
    public static int? Number(string identifier) =>
        identifier?.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, var last, ..] && int.TryParse(last, out int n) && n >= 0 ? n : null;

    /// Read-only STORAGE_QUERY_PROPERTY on \\.\PhysicalDriveN (no access rights requested); null when Windows does not answer.
    /// Cached per drive number and LibreHardwareMonitor name, so another drive plugged in under the same number is read afresh.
    public static (string Name, string Bus)? Read(int number, string seenAs)
    {
        string key = number + "|" + seenAs;
        lock (Cache)
            if (Cache.TryGetValue(key, out var known)) return known;
        (string, string)? value = null;
        try
        {
            using var handle = CreateFile(@"\\.\PhysicalDrive" + number, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            var descriptor = new byte[1024];
            if (!handle.IsInvalid && DeviceIoControl(handle, QueryProperty, new byte[12], 12, descriptor, (uint)descriptor.Length, out uint count, IntPtr.Zero) && count >= 32)
            {
                string Text(int at)
                {
                    int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(at));
                    if (offset <= 0 || offset >= count) return null;
                    int end = Array.IndexOf(descriptor, (byte)0, offset, (int)count - offset);
                    return Encoding.ASCII.GetString(descriptor, offset, (end < 0 ? (int)count : end) - offset).Trim();
                }
                string name = string.Join(" ", new[] { Text(12), Text(16) }.Where(s => !string.IsNullOrEmpty(s)));
                value = (name, BusName(BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(28))));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        lock (Cache) Cache[key] = value;
        return value;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength, byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
}
