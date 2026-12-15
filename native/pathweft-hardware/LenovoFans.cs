// THERM-23: a Lenovo laptop's own fans. LibreHardwareMonitor has no reader for Lenovo's embedded controller, but the
// firmware answers through its WMI interface (root\WMI, administrators and LocalSystem only): LENOVO_OTHER_METHOD
// GetFeatureValue returns the CPU and GPU fan speeds, and LENOVO_FAN_TABLE_DATA holds each fan's maximum.
// This reader calls no Set method (Cooler/LaptopFans.cs writes the fan table, THERM-24). Machines without these classes
// report no fans from here.
using System.Diagnostics;
using System.Management;

namespace Pathweft.Hardware;

internal sealed class LenovoFans : IDisposable
{
    private static readonly (string Name, uint Feature, int FanId)[] Known = [("CPU fan", 0x04030001, 1), ("GPU fan", 0x04030002, 2)];
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    private ManagementObject method;
    private Dictionary<int, float> max;
    private bool unsupported;
    private long stamp;
    private Fan[] last = [];

    /// The fans' speeds, read at most every two seconds; empty when the firmware has no such interface.
    public Fan[] Read()
    {
        if (unsupported || (stamp != 0 && Stopwatch.GetElapsedTime(stamp) < Every)) return last;
        stamp = Stopwatch.GetTimestamp();
        try
        {
            if (method == null)
            {
                using var methods = new ManagementClass(@"root\WMI", "LENOVO_OTHER_METHOD", null);
                method = methods.GetInstances().Cast<ManagementObject>().FirstOrDefault();
                if (method == null) { unsupported = true; return last = []; }
                max = [];
                using var tables = new ManagementObjectSearcher(@"root\WMI", "SELECT Fan_Id, CurrentFanMaxSpeed FROM LENOVO_FAN_TABLE_DATA");
                foreach (ManagementObject row in tables.Get())
                    using (row)
                        if (Convert.ToInt32(row["Fan_Id"]) is int id && Convert.ToSingle(row["CurrentFanMaxSpeed"]) is float top and > 0)
                            max[id] = Math.Max(max.GetValueOrDefault(id), top);
            }
            var fans = new List<Fan>();
            foreach (var (name, feature, fanId) in Known)
            {
                try
                {
                    using var input = method.GetMethodParameters("GetFeatureValue");
                    input["IDs"] = feature;
                    using var output = method.InvokeMethod("GetFeatureValue", input, null);
                    float rpm = Convert.ToSingle(output?["value"]);
                    fans.Add(new(name, rpm, max.TryGetValue(fanId, out float top) ? (float?)top : null));
                }
                catch (ManagementException) { /* This model does not report that fan. */ }
            }
            return last = fans.ToArray();
        }
        catch (ManagementException error) when (error.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace or ManagementStatus.NotFound)
        {
            unsupported = true;
            return last = [];
        }
        catch (Exception error) when (error is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            method?.Dispose(); method = null; // read again next time
            return last = [];
        }
    }

    public void Dispose() => method?.Dispose();
}
