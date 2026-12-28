// AMB-56 (docs/AMBILIGHT-PARITY.md): where the light program that answers keeps its files, and why none answers.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal static class AmbientPlace
{
    static readonly TimeSpan Starting = TimeSpan.FromSeconds(30);

#if DEBUG
    internal static Action<string> OpenForVerification;
#endif

    /// The folder of the settings of the program that gave this state; null: not known.
    internal static async Task<string> FolderAsync(AmbientState state)
        => state is { Own: true } ? AmbientEngine.Folder : Settings.Profile != null ? null : await Task.Run(() => AmbientClient.FindOpenRgb() is { } found && found.At == state?.At ? found.Folder : null);

    /// A setting of Pathweft's own. One that cannot be written is said, and it stays as it was.
    internal static void Keep(string key, bool on)
    {
        try { Thermals.ThermalsSettings.Set(key, on); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("The Pathweft setting could not be written: " + error.Message, error); }
    }

    /// What went wrong, or null.
    internal static string Open(string folder, string missing)
    {
#if DEBUG
        if (OpenForVerification is { } instead) { instead(folder); return null; }
#endif
        if (folder == null || !Directory.Exists(folder)) return missing;
        try { using var opened = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); return null; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { return "The folder could not be opened: " + error.Message; }
    }

    /// Why no light program answers: it is only just starting, what it tells of itself cannot be read or is of another version, or none runs.
    internal static string Missing()
    {
        if (AmbientEnd.Is) return AmbientEnd.Said;
        if (Settings.Profile != null) return AmbientClient.NotRunning;
        if (Thermals.ThermalsSettings.Read().Ambient) return Say(Path.Combine(AmbientEngine.Folder, "lights-control.json"), "pathweft-lights") ?? AmbientClient.NotRunning;
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcessesByName("OpenRGB"))
            using (process)
                try
                {
                    if (process.SessionId != session) continue;
                    if (DateTime.Now - process.StartTime < Starting) return AmbientClient.IsStarting;
                    return RunningApps.ImagePath(process.Id) is { } image && AmbientClient.RecordFiles(Path.GetDirectoryName(image)).Select(f => Trouble(f)).FirstOrDefault(t => t != null) is { } why
                        ? why : "OpenRGB runs, but does not offer its lights to Pathweft.";
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } // ended meanwhile
        return AmbientClient.NotRunning;
    }

    static string Say(string record, string name)
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcessesByName(name))
            using (process)
                try
                {
                    if (process.SessionId != session) continue;
                    return DateTime.Now - process.StartTime < Starting ? AmbientClient.IsStarting : Trouble(record) ?? "The light program runs, but has not said how to reach it.";
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// What is wrong with a record that is there, or null.
    internal static string Trouble(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var record = new FileInfo(file).Length < 4096 ? JsonNode.Parse(File.ReadAllText(file)) : null;
            if (record is not JsonObject || record.Whole("pid", 0) <= 0 || record.Text("endpoint") == null) return "What the light program tells of itself cannot be read. Start it again.";
            return record.Whole("protocol", 0) == 1 ? null : "The light program is of another version than this Pathweft expects.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return "What the light program tells of itself cannot be read. Start it again."; }
    }
}
