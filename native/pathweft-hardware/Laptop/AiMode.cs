// Ported from LenovoLegionToolkit.Lib/Controllers/AIController.cs and System/Management/WMI.LenovoIntelligentOPList.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Pathweft.Hardware.Laptop;

// MODE-01: Balance with games (AI Engine sub-mode).
// In Balance mode on mains power, while a game runs, sets the sub-mode listed in LENOVO_INTELLIGENT_OP_LIST
// for that game (or the first listed sub-mode); returns to 0 when the game ends, mode/power changes, lease expires,
// service stops, or switch goes off. Only undoes a sub-mode that Pathweft itself set.
// Game names remain in service memory only and are never logged or returned in status.
internal sealed class AiMode(LenovoIo io)
{
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);

    private Dictionary<string, int> opList;
    private int firstSubMode;
    private bool? supported;
    private bool enabled;
    private string currentGame;
    private long leaseDue;
    private bool setByUs;

    internal bool Enabled => enabled;
    /// Something to watch or undo: a game was reported, or a sub-mode of ours is set.
    internal bool Active => leaseDue != 0 || setByUs;

    // Matches Compatibility.GetSupportsAIModeAsync(): true when GetIntelligentSubMode answers, false when unavailable.
    internal bool IsSupported()
    {
        if (supported.HasValue) return supported.Value;
        try
        {
            _ = io.ZoneGet("GetIntelligentSubMode");
            supported = true;
            return true;
        }
        catch (WmiUnavailableException)
        {
            supported = false;
            return false;
        }
        catch (Exception ex) when (LenovoIo.Failed(ex))
        {
            return false;
        }
    }

    internal (bool Ok, int SubMode, string State) Apply(bool? on, string game, string powerMode, string powerSource, bool updateGame, TimeSpan? leaseOverride = null)
    {
        if (on.HasValue) enabled = on.Value;
        if (updateGame)
        {
            currentGame = string.IsNullOrWhiteSpace(game) ? null : Path.GetFileName(game.Trim());
            leaseDue = currentGame != null ? Stopwatch.GetTimestamp() + (long)((leaseOverride ?? LeaseDuration).TotalSeconds * Stopwatch.Frequency) : 0;
        }

        if (!IsSupported())
            return (false, 0, "unsupported");

        if (currentGame != null && leaseDue != 0 && Stopwatch.GetTimestamp() >= leaseDue)
        {
            currentGame = null;
            leaseDue = 0;
        }

        bool shouldEnable = enabled
            && string.Equals(powerMode, "balance", StringComparison.OrdinalIgnoreCase)
            && string.Equals(powerSource, "adapter", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(currentGame);

        int current = io.ZoneGet("GetIntelligentSubMode");
        if (shouldEnable)
        {
            int target = ResolveSubMode(currentGame);
            if (target > 0 && current != target)
            {
                io.ZoneSet("SetIntelligentSubMode", target, "Data");
                setByUs = true;
                return (true, target, "active");
            }
            return (true, current, "active");
        }
        else
        {
            if (setByUs && current != 0)
            {
                io.ZoneSet("SetIntelligentSubMode", 0, "Data");
                setByUs = false;
                return (true, 0, "idle");
            }
            if (current == 0) setByUs = false;
            return (true, current, "idle");
        }
    }

    /// The mode, the power source or the lease may have changed: set or undo what follows. Nothing is read when there is nothing to do.
    internal void Reconcile(string powerMode, string powerSource)
    {
        if (!Active || !IsSupported()) return;
        Apply(null, null, powerMode, powerSource, updateGame: false);
    }

    /// At the start: with the switch on, a sub-mode still set is from before a restart of the service, so it is undone like our own.
    internal void Start(bool on)
    {
        enabled = on;
        if (on && IsSupported() && io.ZoneGet("GetIntelligentSubMode") != 0) setByUs = true;
    }

    internal bool LeaseEnded => leaseDue != 0 && Stopwatch.GetTimestamp() >= leaseDue;

    internal void Stop()
    {
        currentGame = null;
        leaseDue = 0;
        if (!setByUs || !IsSupported()) return;
        try
        {
            if (io.ZoneGet("GetIntelligentSubMode") != 0)
                io.ZoneSet("SetIntelligentSubMode", 0, "Data");
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
        finally { setByUs = false; }
    }

    internal int ResolveSubMode(string gameName)
    {
        EnsureOpList();
        if (opList != null && !string.IsNullOrWhiteSpace(gameName))
        {
            if (opList.TryGetValue(gameName, out int exact)) return exact;
            string stem = Path.GetFileNameWithoutExtension(gameName);
            if (opList.TryGetValue(stem, out int byStem)) return byStem;
            if (opList.TryGetValue(stem + ".exe", out int byExe)) return byExe;
        }
        return firstSubMode > 0 ? firstSubMode : 1;
    }

    private void EnsureOpList()
    {
        if (opList != null) return;
        opList = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        firstSubMode = 0;
        try
        {
            var rows = io.Do("LENOVO_INTELLIGENT_OP_LIST", h => h.Rows("LENOVO_INTELLIGENT_OP_LIST", "processname", "mode"));
            foreach (var row in rows)
            {
                string name = row.TryGetValue("processname", out var n) ? Convert.ToString(n, CultureInfo.InvariantCulture) : null;
                int mode = row.TryGetValue("mode", out var m) && m != null ? Convert.ToInt32(m, CultureInfo.InvariantCulture) : 0;
                if (mode <= 0) continue;
                if (firstSubMode == 0) firstSubMode = mode;
                if (!string.IsNullOrWhiteSpace(name)) opList[name.Trim()] = mode;
            }
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { opList = null; } // read again at the next game
    }
}
