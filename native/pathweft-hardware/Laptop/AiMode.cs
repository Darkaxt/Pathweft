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
    internal bool HasActiveLease => leaseDue != 0 && Stopwatch.GetTimestamp() < leaseDue;
    internal long LeaseDue => leaseDue;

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
            if (target > 0 && current == target) setByUs = true;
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

    internal void Reconcile(string powerMode, string powerSource)
    {
        if (!IsSupported()) return;
        Apply(null, null, powerMode, powerSource, updateGame: false);
    }

    internal void ExpireLeaseIfDue(string powerMode, string powerSource)
    {
        if (leaseDue != 0 && Stopwatch.GetTimestamp() >= leaseDue)
        {
            currentGame = null;
            leaseDue = 0;
            Reconcile(powerMode, powerSource);
        }
    }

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
        catch { }
    }
}
