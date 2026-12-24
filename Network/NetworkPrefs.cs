using System.IO;
using System.Text.Json;

namespace FileExplorer;

// NET-81 to NET-99: what Pathweft itself keeps for the network monitor, in the profile folder. The recording and alert
// options belong to the service (NetworkOptions). Everything here is off, or as it was before, until it is chosen.
internal sealed class NetworkPrefs
{
    // NET-82: the kinds of event that also show a notification.
    public HashSet<string> Notify { get; set; } = new(StringComparer.Ordinal);
    // NET-90: the scanner's interval and how many addresses it asks at once; as before by default.
    public int ScanMinutes { get; set; } = 10;
    public int ScanParallel { get; set; } = 64;
    public bool OnlyUnknownDevices { get; set; } = true;
    // NET-91: the scanner reads names by reverse DNS, as it always did, until it is switched off.
    public bool ReverseDns { get; set; } = true;
    // NET-89: the suspicious list is downloaded only while this is on.
    public bool SuspiciousList { get; set; }
    public long SuspiciousChecked { get; set; }
    // NET-97
    public NetworkPlan Plan { get; set; } = new();
    public bool WhileAway { get; set; }
    public long LastLook { get; set; }
    // NET-96
    public bool MiniOpen { get; set; }
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public double MiniOpacity { get; set; } = 0.9;
    // NET-99
    public bool VirusTotal { get; set; }
    // The newest event a notification was considered for.
    public long NotifiedThrough { get; set; } = -1;
    // NET-86: the proxy setting as last seen; null: not looked at (the "connection" alert was off).
    public string Proxy { get; set; }

    internal static readonly int[] ScanMinuteChoices = [5, 10, 15, 30, 60, 180, 360, 720, 1440];
    internal static readonly int[] ScanParallelChoices = [8, 16, 32, 64, 128];

    static NetworkPrefs shared;
    static string sharedDir;
    internal static event Action Changed;
    static string File => Path.Combine(Settings.Dir, "network-view.json");

    // One set for every window and page of this process; read again when the profile folder is another one (verification).
    internal static NetworkPrefs Shared
    {
        get
        {
            if (shared == null || sharedDir != Settings.Dir) { sharedDir = Settings.Dir; shared = Load(); }
            return shared;
        }
    }

    static NetworkPrefs Load()
    {
        NetworkPrefs p;
        try { p = JsonSerializer.Deserialize<NetworkPrefs>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { p = new(); }
        p.Notify = new(p.Notify ?? [], StringComparer.Ordinal);
        p.Plan ??= new();
        if (!ScanMinuteChoices.Contains(p.ScanMinutes)) p.ScanMinutes = 10;
        if (!ScanParallelChoices.Contains(p.ScanParallel)) p.ScanParallel = 64;
        p.MiniOpacity = double.IsFinite(p.MiniOpacity) ? Math.Clamp(p.MiniOpacity, 0.3, 1) : 0.9;
        return p;
    }

    // Saves and tells the open windows. False: the file could not be written, the choice lasts until Pathweft closes.
    internal bool Save(bool tell = true)
    {
        bool saved = true;
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            string next = File + ".new";
            System.IO.File.WriteAllText(next, JsonSerializer.Serialize(this));
            System.IO.File.Move(next, File, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { saved = false; }
        if (tell) Changed?.Invoke();
        return saved;
    }
}

// NET-97: the data plan. Warned holds the period (its first day) for which 75 % and 100 % were already reported.
internal sealed class NetworkPlan
{
    public bool On { get; set; }
    public double LimitGb { get; set; } = 100;
    public int StartDay { get; set; } = 1;
    public bool CountUpload { get; set; } = true;
    public bool CountLan { get; set; }
    public bool CountTailscale { get; set; }
    public string Warned75 { get; set; }
    public string Warned100 { get; set; }
}
