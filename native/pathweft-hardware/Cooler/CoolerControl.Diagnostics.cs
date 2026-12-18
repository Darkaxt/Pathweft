using System.Text;
using System.Text.RegularExpressions;

namespace Pathweft.Hardware.Cooler;

// THERM-46: recovery reads, adapted from THRM ipc_handlers_temperature.go and guiapp/diagnostics_api.go (695dfb5).
internal sealed partial class CoolerControl
{
    private static bool FreshSample(Reading reading, long at) => reading != null && at != 0
        && System.Diagnostics.Stopwatch.GetElapsedTime(at) <= TimeSpan.FromSeconds(3);

    private static int? LightTemperature(CoolerConfig cfg, Reading reading, long at)
    {
        if (!FreshSample(reading, at)) return null;
        var input = Resolve(cfg, reading);
        int temp = Math.Max(input.Cpu, input.Gpu);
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

    private static readonly Regex DiagnosticDevicePath = new(
        @"(?:(?:\\\\[?.]\\)?(?:HID|USB|BTHENUM|BTHLEDEVICE)[#\\])[^\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DiagnosticAddress = new(
        @"(?<![0-9a-f])(?:[0-9a-f]{12}|[0-9a-f]{2}(?:[:-][0-9a-f]{2}){5})(?![0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Audit issue 155: older services (1.1.238) logged whole received frames after a link summary; a frame may hold the
    // cooler's device ID, so any run of 16 or more hex digits, or of eight or more spaced hex bytes, is withheld.
    private static readonly Regex DiagnosticFrame = new(
        @"(?<![0-9a-f])(?:[0-9a-f]{16,}|[0-9a-f]{2}(?:[ ,][0-9a-f]{2}){7,})(?![0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DiagnosticSchedule = new(
        @"Cooler: schedule [^\r\n]*", RegexOptions.CultureInvariant);

    private static string ScrubDiagnosticLog(string tail, int cap)
    {
        // Schedule messages include user-defined rule and curve names, including in older logs.
        tail = DiagnosticSchedule.Replace(tail, "Cooler: schedule details withheld.");
        tail = DiagnosticAddress.Replace(DiagnosticFrame.Replace(DiagnosticDevicePath.Replace(tail, "<device path>"), "<frame>"), "<address>");
        int bytes = Encoding.UTF8.GetByteCount(tail), start = 0;
        while (bytes > cap)
        {
            int end = tail.IndexOf('\n', start) + 1;
            if (end == 0) return "";
            bytes -= Encoding.UTF8.GetByteCount(tail.AsSpan(start, end - start));
            start = end;
        }
        return tail[start..];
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
        return new { ok = true, service_version = Program.Version, log_tail = ScrubDiagnosticLog(tail, cap) };
    }
}
