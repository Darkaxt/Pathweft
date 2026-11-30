using System.IO;

namespace FileExplorer;

/// CORE-41: a line for every folder handed to the running window, on both sides (the launch that sends it and the
/// window that receives it), in handoff.log in the settings folder, so an opening that did nothing can be traced
/// to where it stopped. Kept short: past 64 KB the older half goes. Never throws; several processes may write at once.
static class HandOffLog
{
    const long Limit = 64 * 1024;
    static readonly object gate = new();

    internal static void Write(string line)
    {
        try
        {
            string file = Path.Combine(Settings.Dir, "handoff.log");
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} pid={Environment.ProcessId} {line}{Environment.NewLine}";
            lock (gate)
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                        if (stream.Length > Limit)
                        {
                            stream.Position = stream.Length / 2;
                            var rest = new StreamReader(stream).ReadToEnd();
                            rest = rest[(rest.IndexOf('\n') + 1)..];
                            stream.SetLength(0);
                            var kept = System.Text.Encoding.UTF8.GetBytes(rest);
                            stream.Write(kept);
                        }
                        stream.Seek(0, SeekOrigin.End);
                        stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                        return;
                    }
                    catch (IOException) { Thread.Sleep(20); } // another Pathweft is writing its line
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
    }
}
