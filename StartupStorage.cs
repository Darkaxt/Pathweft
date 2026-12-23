using System.IO;
using System.Runtime.InteropServices;

namespace FileExplorer;

// PC-06, PC-07, PC-08: portable drive-root normalization, verified first-run data drive selection,
// and startup storage recovery with Retry.
internal readonly record struct DataDriveCandidate(string Name, DriveType DriveType, bool IsReady);

static class StartupStorage
{
    const uint MbRetryCancel = 0x00000005;
    const uint MbIconError = 0x00000010;
    const int IdRetry = 4;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    // PC-08: preserve drive roots ("E:\") while trimming trailing separators on subfolders ("E:\App").
    internal static string NormalizePortableDir(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            throw new IOException("Portable base directory is empty.");
        string full = Path.GetFullPath(baseDirectory);
        return Path.TrimEndingDirectorySeparator(full);
    }

    internal static string ResolvePortableDataDir(string baseDirectory)
        => Path.GetFullPath(Path.Combine(NormalizePortableDir(baseDirectory), "Data"));

    // PC-07: validate location.txt before using it; an empty or relative pointer is an error, not a crash.
    internal static string ReadLocationPointer(string locationFile, string fallbackDir)
    {
        if (!File.Exists(locationFile)) return fallbackDir;
        string text = File.ReadAllText(locationFile).Trim();
        if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text))
            throw new IOException("Pathweft's location.txt is empty or does not name an absolute folder.");
        return Path.GetFullPath(text);
    }

    // PC-07: detect clearly damaged settings.txt (NUL bytes or non-empty file with no key=value lines)
    // so startup offers Retry instead of silently resetting to defaults.
    internal static string[] ReadSettingsLines(string filePath)
    {
        if (!File.Exists(filePath)) return [];
        string[] lines = File.ReadAllLines(filePath);
        bool hasNonEmpty = false, hasPair = false;
        foreach (string line in lines)
        {
            if (line.IndexOf('\0') >= 0)
                throw new IOException("Pathweft's settings.txt is damaged and cannot be read.");
            if (string.IsNullOrWhiteSpace(line)) continue;
            hasNonEmpty = true;
            if (line.IndexOf('=') > 0) hasPair = true;
        }
        if (hasNonEmpty && !hasPair)
            throw new IOException("Pathweft's settings.txt is damaged and cannot be read.");
        return lines;
    }

    // PC-06: try provisioning each eligible data drive before writing data-root.txt.
    // An existing data-root.txt is never changed silently.
    internal static string SelectAndProvisionBulk(
        string settingsDir,
        string systemRoot,
        string systemFallback,
        string userSid,
        IEnumerable<DataDriveCandidate> drives,
        Func<string, bool> tryProvision,
        Func<string> chooseFolder = null,
        string legacyPath = null)
    {
        string choice = Path.Combine(settingsDir, "data-root.txt");
        if (File.Exists(choice))
        {
            string root = File.ReadAllText(choice).Trim();
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                throw new IOException("Pathweft's data-root.txt must name an absolute folder on a data drive.");
            root = Path.GetFullPath(root);
            if (Path.GetPathRoot(root).Equals(systemRoot, StringComparison.OrdinalIgnoreCase)
                && !root.TrimEnd('\\').Equals(systemFallback.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Pathweft bulk storage must use a data drive, not the Windows system drive. Set data-root.txt in the settings folder.");
            if (!Directory.Exists(Path.GetPathRoot(root)))
                throw new IOException("Pathweft's data drive is unavailable: " + Path.GetPathRoot(root));
            if (!tryProvision(root))
                throw new IOException("Pathweft's data folder could not be prepared: " + root);
            return root;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(legacyPath) && Directory.Exists(legacyPath))
            candidates.Add(legacyPath);

        bool anyNonSystem = false;
        foreach (var drive in drives.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (drive.DriveType == DriveType.Fixed && drive.IsReady
                && !drive.Name.Equals(systemRoot, StringComparison.OrdinalIgnoreCase))
            {
                anyNonSystem = true;
                candidates.Add(Path.Combine(drive.Name, "AppData", "Pathweft", userSid));
            }
        }
        if (!anyNonSystem)
            candidates.Add(systemFallback);

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!tryProvision(candidate)) continue;
            try { Directory.CreateDirectory(settingsDir); File.WriteAllText(choice, candidate); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return candidate;
        }

        if (chooseFolder != null)
        {
            string picked = chooseFolder();
            if (!string.IsNullOrWhiteSpace(picked) && Path.IsPathFullyQualified(picked))
            {
                picked = Path.GetFullPath(picked);
                if (tryProvision(picked))
                {
                    try { Directory.CreateDirectory(settingsDir); File.WriteAllText(choice, picked); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    return picked;
                }
            }
        }

        throw new IOException("No writable data drive is available for Pathweft's storage.");
    }

    internal static bool TryProvisionTemp(string bulkRoot)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(bulkRoot, "Temp"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // PC-07: run profile resolution, settings load and bulk storage preparation inside one retryable handler.
    internal static bool Initialize(bool hidden, Func<string, bool> askRetry = null, Func<string> chooseFolder = null)
    {
        askRetry ??= hidden ? _ => false : ShowRetryDialog;
        chooseFolder ??= hidden ? null : PickDataFolder;

        while (true)
        {
            try
            {
                Settings.ResetCachedDir();
                DataFolder.ResetCachedBulk();
                Settings.Load();
                if (Settings.Profile == null)
                {
                    string bulk = DataFolder.ResolveAndProvision(chooseFolder);
                    string runtimeTemp = Directory.CreateDirectory(Path.Combine(bulk, "Temp")).FullName;
                    Environment.SetEnvironmentVariable("TEMP", runtimeTemp);
                    Environment.SetEnvironmentVariable("TMP", runtimeTemp);
                }
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                string hint = "Reconnect the drive, close any program holding the file, or check location.txt / data-root.txt.";
                if (!askRetry(error.Message + "\n\n" + hint))
                    return false;
            }
        }
    }

    static bool ShowRetryDialog(string message)
        => MessageBoxW(0, message, "Pathweft", MbRetryCancel | MbIconError) == IdRetry;

    static string PickDataFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder for Pathweft data" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
