using System.Globalization;
using System.Text;

namespace FileExplorer;

internal enum PackageSearchField
{
    NameOrId,
    Name,
    Id,
    Exact,
}

internal sealed record PackageFilterCriteria(
    string Query = "",
    PackageSearchField Field = PackageSearchField.NameOrId,
    bool CaseSensitive = false,
    bool IgnoreSpecialChars = true,
    HashSet<string> AllowedSources = null
);

internal sealed class PackageEngine
{
    static readonly IPackageManagerAdapter[] Adapters =
    [
        new WinGetAdapter(),
        new ScoopAdapter(),
        new ChocolateyAdapter(),
        new NpmAdapter(),
        new PipAdapter(),
        new CargoAdapter(),
        new DotNetToolAdapter(),
        new PowerShell5Adapter(),
        new PowerShell7Adapter(),
    ];

    static readonly Dictionary<PackageManagerId, IPackageManagerAdapter> ById = Adapters.ToDictionary(a => a.Id);

    internal static IReadOnlyList<IPackageManagerAdapter> AllAdapters => Adapters;
    internal static IPackageManagerAdapter GetAdapter(PackageManagerId id) => ById[id];

    internal static bool IsManagerEnabled(PackageManagerId id) =>
        !Settings.PackagesDisabledManagers.Contains(id.ToString());

    internal static void SetManagerEnabled(PackageManagerId id, bool enabled)
    {
        if (enabled) Settings.PackagesDisabledManagers.Remove(id.ToString());
        else Settings.PackagesDisabledManagers.Add(id.ToString());
        Settings.Save();
    }

    internal static async Task<PackageManagerStatus[]> DetectAllAsync(IPackageProcessRunner runner, CancellationToken cancel)
    {
        var tasks = Adapters.Select(async adapter =>
        {
            if (!IsManagerEnabled(adapter.Id))
                return new PackageManagerStatus(adapter.Id, adapter.DisplayName, PackageManagerState.Disabled, Sources: adapter.DefaultSources);
            try { return await adapter.DetectAsync(runner, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { return new PackageManagerStatus(adapter.Id, adapter.DisplayName, PackageManagerState.NotFound, Sources: adapter.DefaultSources, Error: ex.Message); }
        });
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    internal static async Task<(PackageEntry[] Entries, string[] Warnings)> SearchAsync(
        IPackageProcessRunner runner,
        IReadOnlyList<PackageManagerStatus> statuses,
        string query,
        IReadOnlyCollection<PackageManagerId> selectedManagers,
        CancellationToken cancel,
        Action<PackageListResult> onPartial = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return ([], []);
        var ready = statuses.Where(s => s.State == PackageManagerState.Ready && (selectedManagers == null || selectedManagers.Contains(s.Id))).ToArray();
        List<PackageEntry> all = [];
        List<string> warnings = [];
        var tasks = ready.Select(async st =>
        {
            var adapter = GetAdapter(st.Id);
            PackageListResult res;
            try
            {
                res = await adapter.SearchAsync(runner, st, query, cancel).ConfigureAwait(false);
                // MAINT-78: some managers match the text literally, so "note-pad" misses "notepad"; retry once without separators.
                string joined = JoinedQuery(query);
                if (res.Entries.Length == 0 && !res.Incomplete && joined.Length >= 2 && joined != query.Trim())
                    res = await adapter.SearchAsync(runner, st, joined, cancel).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { res = new(st.Id, [], true, $"{st.DisplayName}: {ex.Message}"); }
            onPartial?.Invoke(res);
            return res;
        });
        foreach (var res in await Task.WhenAll(tasks).ConfigureAwait(false))
        {
            all.AddRange(res.Entries);
            if (res.Incomplete) warnings.Add(string.IsNullOrWhiteSpace(res.Warning) ? $"{PackageManagerNames.Display(res.Manager)} search incomplete." : res.Warning);
        }
        return ([.. all], [.. warnings]);
    }

    internal static string JoinedQuery(string query) => new((query ?? "").Trim().Where(c => c is not ('-' or '_' or '.' or ' ')).ToArray());

    internal static async Task<(PackageEntry[] Entries, string[] Warnings)> ListInstalledAsync(
        IPackageProcessRunner runner,
        IReadOnlyList<PackageManagerStatus> statuses,
        InstalledApp[] s47bApps,
        CancellationToken cancel,
        Action<PackageListResult> onPartial = null)
    {
        var (managerEntries, warnings) = await ListInstalledRawAsync(runner, statuses, cancel, onPartial).ConfigureAwait(false);
        return (MergeInstalled(s47bApps ?? [], managerEntries), warnings);
    }

    // MAINT-66: the managers' own lists, before the merge with the Windows apps scan, so they can run alongside it.
    internal static async Task<(PackageEntry[] Entries, string[] Warnings)> ListInstalledRawAsync(
        IPackageProcessRunner runner,
        IReadOnlyList<PackageManagerStatus> statuses,
        CancellationToken cancel,
        Action<PackageListResult> onPartial = null)
    {
        var ready = statuses.Where(s => s.State == PackageManagerState.Ready).ToArray();
        List<PackageEntry> managerEntries = [];
        List<string> warnings = [];
        var tasks = ready.Select(async st =>
        {
            var adapter = GetAdapter(st.Id);
            PackageListResult res;
            try { res = await adapter.ListInstalledAsync(runner, st, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { res = new(st.Id, [], true, $"{st.DisplayName}: {ex.Message}"); }
            onPartial?.Invoke(res);
            return res;
        });
        foreach (var res in await Task.WhenAll(tasks).ConfigureAwait(false))
        {
            managerEntries.AddRange(res.Entries);
            if (res.Incomplete) warnings.Add(string.IsNullOrWhiteSpace(res.Warning) ? $"{PackageManagerNames.Display(res.Manager)} list incomplete." : res.Warning);
        }
        return ([.. managerEntries], [.. warnings]);
    }

    // MAINT-53: Attach WinGet ID/source to matching desktop/Store rows (no duplicates);
    // deduplicate Scoop and Chocolatey rows between S47b reader and manager adapters.
    internal static PackageEntry[] MergeInstalled(IReadOnlyList<InstalledApp> s47bApps, IReadOnlyList<PackageEntry> managerEntries)
    {
        List<PackageEntry> result = [];
        var wingetRows = managerEntries.Where(e => e.Manager == PackageManagerId.WinGet).ToList();
        var usedWinget = new HashSet<int>();
        var seenScoop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenChoco = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in s47bApps)
        {
            if (app.Source == MaintenanceApps.Scoop)
            {
                seenScoop.Add(app.Key);
                var adapterMatch = managerEntries.FirstOrDefault(e => e.Manager == PackageManagerId.Scoop && e.Id.Equals(app.Key, StringComparison.OrdinalIgnoreCase));
                result.Add(new(PackageManagerId.Scoop, app.Key, app.Name, adapterMatch?.Version is { Length: > 0 } sv ? sv : app.Version,
                    Source: adapterMatch?.Source ?? "", Scope: adapterMatch?.Scope is { Length: > 0 } sc ? sc : app.Scope,
                    Publisher: app.Publisher, Bytes: app.Bytes, InstalledDate: app.Installed, InstallLocation: app.Location,
                    IsGlobal: adapterMatch?.IsGlobal == true, IsNativePinned: adapterMatch?.IsNativePinned == true,
                    AttachedAppId: app.Id, DesktopApp: app));
                continue;
            }
            if (app.Source == MaintenanceApps.Chocolatey)
            {
                seenChoco.Add(app.Key);
                var adapterMatch = managerEntries.FirstOrDefault(e => e.Manager == PackageManagerId.Chocolatey && e.Id.Equals(app.Key, StringComparison.OrdinalIgnoreCase));
                result.Add(new(PackageManagerId.Chocolatey, app.Key, app.Name, adapterMatch?.Version is { Length: > 0 } cv ? cv : app.Version,
                    Source: "community", Scope: app.Scope, Publisher: app.Publisher, Bytes: app.Bytes, InstalledDate: app.Installed,
                    InstallLocation: app.Location, AttachedAppId: app.Id, DesktopApp: app));
                continue;
            }

            // Desktop or Store app: try to attach a WinGet entry (by ProductCode, ARP key, or exact Name + Version)
            int matchIdx = FindWinGetAttachment(app, wingetRows, usedWinget);
            if (matchIdx >= 0)
            {
                usedWinget.Add(matchIdx);
                var wg = wingetRows[matchIdx];
                result.Add(new(PackageManagerId.WinGet, wg.Id, app.Name, app.Version.Length > 0 ? app.Version : wg.Version,
                    Source: wg.Source.Length > 0 ? wg.Source : app.Source, Scope: app.Scope, Publisher: app.Publisher,
                    Bytes: app.Bytes, InstalledDate: app.Installed, InstallLocation: app.Location,
                    IsTruncatedId: wg.IsTruncatedId, AttachedAppId: app.Id, DesktopApp: app));
            }
            else
            {
                // Desktop / Store row without WinGet match
                result.Add(new(PackageManagerId.WinGet, app.Package.Length > 0 ? app.Package : app.Id, app.Name, app.Version,
                    Source: app.Source, Scope: app.Scope, Publisher: app.Publisher, Bytes: app.Bytes,
                    InstalledDate: app.Installed, InstallLocation: app.Location, AttachedAppId: app.Id, DesktopApp: app));
            }
        }

        // Unmatched WinGet entries added as WinGet rows
        for (int i = 0; i < wingetRows.Count; i++)
        {
            if (usedWinget.Contains(i)) continue;
            var wg = wingetRows[i];
            result.Add(wg with { Source = wg.Source.Length > 0 ? wg.Source : "winget" });
        }

        // Remaining adapters (npm, pip, Cargo, .NET Tool, PowerShell 5/7) plus Scoop/Choco not already in S47b
        foreach (var entry in managerEntries)
        {
            if (entry.Manager == PackageManagerId.WinGet) continue;
            if (entry.Manager == PackageManagerId.Scoop && seenScoop.Contains(entry.Id)) continue;
            if (entry.Manager == PackageManagerId.Chocolatey && seenChoco.Contains(entry.Id)) continue;
            result.Add(entry);
        }

        return [.. result];
    }

    static int FindWinGetAttachment(InstalledApp app, List<PackageEntry> wingetRows, HashSet<int> used)
    {
        string regLeaf = app.Key.Contains('\\') ? app.Key[(app.Key.LastIndexOf('\\') + 1)..].Replace(" (32-bit view)", "", StringComparison.OrdinalIgnoreCase) : app.Key;
        for (int i = 0; i < wingetRows.Count; i++)
        {
            if (used.Contains(i)) continue;
            var wg = wingetRows[i];
            if (!string.IsNullOrEmpty(app.ProductCode) && wg.Id.Contains(app.ProductCode, StringComparison.OrdinalIgnoreCase))
                return i;
            if (!string.IsNullOrEmpty(regLeaf) && wg.Id.EndsWith("\\" + regLeaf, StringComparison.OrdinalIgnoreCase))
                return i;
            if (!string.IsNullOrEmpty(app.Package) && wg.Id.Equals(app.Package, StringComparison.OrdinalIgnoreCase))
                return i;
            if (wg.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(app.Version)
                && wg.Version.Equals(app.Version, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        // MAINT-84: WinGet lists some programs with an unknown version while Windows reports none (or the reverse);
        // the same name is still the same program, so it stays one row.
        for (int i = 0; i < wingetRows.Count; i++)
        {
            if (used.Contains(i)) continue;
            var wg = wingetRows[i];
            if (wg.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase)
                && (PackageVersionComparer.IsUnknown(wg.Version) || PackageVersionComparer.IsUnknown(app.Version)))
                return i;
        }
        return -1;
    }

    // MAINT-85: installed apps per package manager for the Windows apps card. Windows programs and Store apps that
    // no package manager handles count under their own kind.
    internal static (string Label, int Count)[] CountBySource(IEnumerable<PackageEntry> installed) =>
        installed.GroupBy(e => e.Manager == PackageManagerId.WinGet && e.DesktopApp != null && e.Source == e.DesktopApp.Source ? e.DesktopApp.Source : e.ManagerName)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(c => c.Item2).ThenBy(c => c.Item1, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    internal static async Task<(PackageEntry[] Entries, string[] Warnings)> ListUpdatesAsync(
        IPackageProcessRunner runner,
        IReadOnlyList<PackageManagerStatus> statuses,
        IReadOnlyList<PackageEntry> installed,
        IReadOnlyList<ForkEntry> forks,
        IReadOnlyList<IgnoreEntry> ignores,
        CancellationToken cancel,
        Action<PackageListResult> onPartial = null,
        DateTime? utcNow = null)
    {
        var raw = await ListUpdatesRawAsync(runner, statuses, cancel, onPartial).ConfigureAwait(false);
        return FilterUpdates(raw, installed, forks, ignores, utcNow);
    }

    // MAINT-66: the managers' update lists; runs at the same time as the installed lists.
    internal static async Task<PackageListResult[]> ListUpdatesRawAsync(
        IPackageProcessRunner runner,
        IReadOnlyList<PackageManagerStatus> statuses,
        CancellationToken cancel,
        Action<PackageListResult> onPartial = null)
    {
        var ready = statuses.Where(s => s.State == PackageManagerState.Ready).ToArray();
        var tasks = ready.Select(async st =>
        {
            var adapter = GetAdapter(st.Id);
            PackageListResult res;
            try { res = await adapter.ListUpdatesAsync(runner, st, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { res = new(st.Id, [], true, $"{st.DisplayName}: {ex.Message}"); }
            onPartial?.Invoke(res);
            return res;
        });
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    internal static (PackageEntry[] Entries, string[] Warnings) FilterUpdates(
        IReadOnlyList<PackageListResult> raw,
        IReadOnlyList<PackageEntry> installed,
        IReadOnlyList<ForkEntry> forks,
        IReadOnlyList<IgnoreEntry> ignores,
        DateTime? utcNow = null)
    {
        var installedByKey = (installed ?? []).GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        List<PackageEntry> offered = [];
        List<string> warnings = [];
        var now = utcNow ?? DateTime.UtcNow;
        foreach (var res in raw)
        {
            if (res.Incomplete) warnings.Add(string.IsNullOrWhiteSpace(res.Warning) ? $"{PackageManagerNames.Display(res.Manager)} updates incomplete." : res.Warning);
            foreach (var raw1 in res.Entries)
            {
                var entry = raw1;
                if (installedByKey.TryGetValue(raw1.Key, out var inst))
                    entry = entry with
                    {
                        InstallLocation = inst.InstallLocation,
                        Scope = inst.Scope.Length > 0 ? inst.Scope : entry.Scope,
                        IsGlobal = inst.IsGlobal || entry.IsGlobal,
                        Source = entry.Source.Length > 0 ? entry.Source : inst.Source,
                        IsNativePinned = entry.IsNativePinned || inst.IsNativePinned,
                    };
                // MAINT-59 point (1): hard gate at list building — forked/ignored/natively-pinned updates never appear or count in badge.
                if (PackageGate.IsUpdateHidden(entry, forks, ignores, now)) continue;
                offered.Add(entry);
            }
        }
        return ([.. offered], [.. warnings]);
    }

    // MAINT-51: Search modes (Name or ID, Name, ID, Exact), Case sensitive, Ignore special characters (accents + punctuation + whitespace).
    internal static bool MatchesFilter(PackageEntry entry, PackageFilterCriteria criteria, string normalizedQuery = null)
    {
        if (criteria.AllowedSources != null)
        {
            string sourceKey = SourceTreeKey(entry);
            if (!criteria.AllowedSources.Contains(sourceKey) && !criteria.AllowedSources.Contains(entry.Manager.ToString()))
                return false;
        }
        if (string.IsNullOrWhiteSpace(criteria.Query)) return true;

        string q = normalizedQuery ?? NormalizeForSearch(criteria.Query, criteria.CaseSensitive, criteria.IgnoreSpecialChars);
        var (_, _, name, id) = KeysFor(entry, criteria.CaseSensitive, criteria.IgnoreSpecialChars);
        var comp = criteria.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        return criteria.Field switch
        {
            PackageSearchField.Name => name.Contains(q, comp),
            PackageSearchField.Id => id.Contains(q, comp),
            PackageSearchField.Exact => name.Equals(q, comp) || id.Equals(q, comp),
            _ => name.Contains(q, comp) || id.Contains(q, comp),
        };
    }

    /// A package's name and ID as the search compares them, kept as long as the entry: a changed package is a new entry.
    sealed record SearchKeys(bool CaseSensitive, bool IgnoreSpecialChars, string Name, string Id);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PackageEntry, SearchKeys> searchKeys = new();
#if DEBUG
    internal static int SearchKeysMadeForVerification;
#endif
    static SearchKeys KeysFor(PackageEntry entry, bool caseSensitive, bool ignoreSpecialChars)
    {
        if (searchKeys.TryGetValue(entry, out var kept) && kept.CaseSensitive == caseSensitive && kept.IgnoreSpecialChars == ignoreSpecialChars) return kept;
        var made = new SearchKeys(caseSensitive, ignoreSpecialChars, NormalizeForSearch(entry.Name, caseSensitive, ignoreSpecialChars), NormalizeForSearch(entry.Id, caseSensitive, ignoreSpecialChars));
        searchKeys.AddOrUpdate(entry, made);
#if DEBUG
        System.Threading.Interlocked.Increment(ref SearchKeysMadeForVerification);
#endif
        return made;
    }

    internal static string SourceTreeKey(PackageEntry entry) =>
        $"{entry.Manager}:{(string.IsNullOrWhiteSpace(entry.Source) ? entry.ManagerName : entry.Source)}";

    internal static string NormalizeForSearch(string text, bool caseSensitive, bool ignoreSpecialChars)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text.Trim();
        if (ignoreSpecialChars)
        {
            string decomposed = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            s = sb.ToString();
        }
        return caseSensitive ? s : s.ToLowerInvariant();
    }
}
