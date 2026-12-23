// Ported from LenovoLegionToolkit.Lib/Controllers/AIController.cs and System/Management/WMI.LenovoIntelligentOPList.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Globalization;
using System.IO;

namespace Pathweft.Hardware.Laptop;

// MODE-01: Balance with games (AI Engine sub-mode).
// In Balance mode on mains power, while a game runs, sets the sub-mode listed in LENOVO_INTELLIGENT_OP_LIST
// for that game (or the first listed sub-mode); returns to 0 when the game ends, mode/power changes, or switch goes off.
internal sealed class AiMode(LenovoIo io)
{
    private Dictionary<string, int> opList;
    private int firstSubMode;
    private bool? supported;
    private bool enabled;
    private string currentGame;

    internal bool Enabled => enabled;
    internal string CurrentGame => currentGame;

    internal bool IsSupported()
    {
        if (supported.HasValue) return supported.Value;
        try
        {
            _ = io.ZoneGet("GetIntelligentSubMode");
            supported = true;
        }
        catch { supported = false; }
        return supported.Value;
    }

    internal (bool Ok, int SubMode, string State) Apply(bool? on, string game, string powerMode, string powerSource, bool updateGame)
    {
        if (on.HasValue) enabled = on.Value;
        if (updateGame) currentGame = string.IsNullOrWhiteSpace(game) ? null : Path.GetFileName(game.Trim());

        if (!IsSupported())
            return (false, 0, "unsupported");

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
                return (true, target, "active");
            }
            return (true, current, "active");
        }
        else
        {
            if (current != 0)
            {
                io.ZoneSet("SetIntelligentSubMode", 0, "Data");
                return (true, 0, "idle");
            }
            return (true, 0, "idle");
        }
    }

    internal void Reconcile(string powerMode, string powerSource)
    {
        if (!IsSupported()) return;
        Apply(null, null, powerMode, powerSource, updateGame: false);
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
