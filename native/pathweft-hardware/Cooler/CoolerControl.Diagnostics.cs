using System.Text;

namespace Pathweft.Hardware.Cooler;

// THERM-46: recovery reads, adapted from THRM ipc_handlers_temperature.go and guiapp/diagnostics_api.go (695dfb5).
internal sealed partial class CoolerControl
{
    private static bool FreshSample(Reading reading, long at) => reading != null && at != 0
        && System.Diagnostics.Stopwatch.GetElapsedTime(at) <= TimeSpan.FromSeconds(3);

    private static int? LightTemperature(Reading reading, long at)
    {
        if (!FreshSample(reading, at)) return null;
        int temp = Math.Max(Positive(reading.CpuTemp), Positive(reading.GpuTemp));
        return temp > 0 ? temp : null;
    }

    private object TestTemperature()
    {
        lock (sync)
        {
            var input = FreshSample(latest, sampleAt) ? Resolve(config, latest) : null;
            return new
            {
                ok = true, temperature = input is { Temp: > 0 } ? (int?)input.Temp : null,
                source = config.ReadGpu ? config.TempSource : "cpu", sensor = input is { Temp: > 0 } ? input.Source : null,
                error = input == null ? "No recent temperature sample" : input.Temp <= 0 ? "No valid temperature reading" : null,
            };
        }
    }

    private object Diagnostics()
    {
        const int cap = 256 * 1024;
        string tail = "";
        try
        {
            // Same log as ServiceLog; share deletion so exporting does not prevent normal log rotation.
            using var stream = new FileStream(Path.Combine(Path.GetDirectoryName(path)!, "service.log"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length, start = Math.Max(0, length - cap);
            stream.Position = Math.Max(0, start - 1);
            bool atLineStart = start == 0 || stream.ReadByte() == '\n';
            byte[] bytes = new byte[(int)(length - start)];
            stream.ReadExactly(bytes);
            int first = atLineStart ? 0 : Array.IndexOf(bytes, (byte)'\n') + 1;
            int last = Array.LastIndexOf(bytes, (byte)'\n');
            if ((atLineStart || first > 0) && last >= first) tail = Encoding.UTF8.GetString(bytes, first, last + 1 - first);
        }
        catch (FileNotFoundException) { /* No log has been written yet. */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new RequestException("The hardware service log could not be read."); }
        return new { ok = true, service_version = Program.Version, log_tail = tail };
    }
}
