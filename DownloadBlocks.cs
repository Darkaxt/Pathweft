using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

/// DL-32: a download stopped because Control D blocks a name it needs. Allowed: a rule lets the name through now, and
/// the download goes on once Windows gets an address for it.
internal sealed record DownloadBlock(string Domain, string Endpoint, string Reason, bool Malware, bool Allowed)
{
    internal string Text => Allowed ? "Allowed in Control D, waiting for the new address" : $"Blocked by Control D{(Malware ? " as malware" : "")} ({Reason})";
}

/// The names that gave the downloads service no usable address, looked up in the Control D log Pathweft collects. The list never
/// waits for it: a look runs beside it and the next refresh shows what it found.
internal sealed class DownloadBlocks(DownloadsClient client)
{
    static readonly TimeSpan Again = TimeSpan.FromSeconds(10), Patience = TimeSpan.FromMinutes(5); // the log is about a minute behind
    sealed class Seen { public string Name; public DateTime First = DateTime.UtcNow, Next; public DownloadBlock Block; }

    readonly ConcurrentDictionary<string, Seen> seen = new(StringComparer.Ordinal); // by row
    readonly ConcurrentDictionary<string, (string Rule, DateTime At)> allowed = new(StringComparer.OrdinalIgnoreCase);
    Task looking = Task.CompletedTask;
#if DEBUG
    internal static Func<string, Task<bool>> HasAddressForVerification;
#endif

    /// Marks the rows of one listing and starts a look when one is due.
    internal void Mark(List<DownloadItem> items)
    {
        if (!Settings.ControlD) { seen.Clear(); return; }
        bool due = false; var here = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (DownloadsClient.IsJob(item.Gid) ? item.Unresolved is not { Length: > 0 } : item.Status != "error" || item.IsTorrent) continue;
            here.Add(item.Gid);
            var row = seen.GetOrAdd(item.Gid, _ => new() { Name = item.Unresolved });
            if (row.Block != null) items[i] = item with { Blocked = row.Block };
            due |= Due(row);
        }
        foreach (var gone in seen.Keys.Where(k => !here.Contains(k))) seen.TryRemove(gone, out _);
        if (!due || !looking.IsCompleted) return;
        var waiting = items.Where(i => i.Status == "waiting" && DownloadsClient.IsJob(i.Gid)).Select(i => i.Gid).ToHashSet(StringComparer.Ordinal);
        looking = Task.Run(() => LookAsync(waiting));
    }

    static bool Due(Seen row) => row.Name != "" && (row.Block == null || row.Block.Allowed) && DateTime.UtcNow is var now && now >= row.Next && (row.Block != null || now - row.First < Patience);

    async Task LookAsync(HashSet<string> waiting)
    {
        try
        {
            var due = seen.Where(s => Due(s.Value)).ToArray();
            foreach (var (_, row) in due) row.Next = DateTime.UtcNow + Again;
            // the engine's own rows: the service says which of them stand on a name without an address
            if (due.Where(s => s.Value.Name == null).Select(s => s.Key).ToArray() is { Length: > 0 } unnamed)
                foreach (var (gid, name) in await client.UnresolvedAsync(unnamed))
                    if (seen.TryGetValue(gid, out var row)) row.Name = name;
            foreach (var (gid, row) in due)
            {
                if (row.Name is not { Length: > 0 }) continue;
                if (row.Block is { Allowed: true }) { await GoOnAsync(gid, row); continue; }
                row.Block = Find(row.Name, AllowedAt(row.Name));
                // it waits for the rule and asks nobody meanwhile
                if (row.Block != null && waiting.Contains(gid)) await client.PauseAsync(gid);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or SqliteException or UnauthorizedAccessException) { } // the next look tries again
    }

    DateTime? AllowedAt(string name) => allowed.Where(a => Covers(a.Key, name)).Select(a => (DateTime?)a.Value.At).Max();
    static bool Covers(string rule, string name) => name.Equals(rule, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase);

    /// The newest decision about this very name, when it is a block and newer than a rule made here since.
    internal static DownloadBlock Find(string name, DateTime? since = null)
    {
        using var store = ControlDStore.OpenExisting();
        if (store == null) return null;
        string endpoint = ControlDCollector.MainEndpoint(ControlDCollector.CachedAccount());
        var now = DateTimeOffset.UtcNow;
        if (store.Newest(endpoint, now.AddDays(-7).ToUnixTimeMilliseconds(), now.AddMinutes(5).ToUnixTimeMilliseconds(), name) is not { } last) return null;
        if (ControlDStore.Class(last.Action) != 0 || since is { } rule && last.At <= new DateTimeOffset(rule).ToUnixTimeMilliseconds()) return null;
        return new(name, last.Endpoint, PerformancePanel.ControlDReason(last.Trigger, last.Value, last.Action), (last.Value ?? "").Contains("malware", StringComparison.OrdinalIgnoreCase), false);
    }

    /// A rule lets this name through: every row it stopped goes on as soon as Windows has an address for it.
    internal void Allow(string rule)
    {
        allowed[rule] = (rule, DateTime.UtcNow);
        foreach (var row in seen.Values.Where(r => r.Block != null && Covers(rule, r.Name))) { row.Block = row.Block with { Allowed = true }; row.Next = default; }
    }

    async Task GoOnAsync(string gid, Seen row)
    {
        if (!await HasAddress(row.Name))
        {
            // The old answer can stay in Windows for as long as Control D's setting says. After that the row says again what stopped it.
            if (AllowedAt(row.Name) is not { } at || DateTime.UtcNow - at > Patience) { row.Block = null; row.First = DateTime.UtcNow; }
            return;
        }
        seen.TryRemove(gid, out _);
        if (DownloadsClient.IsJob(gid)) await client.UnpauseAsync(gid); else await client.AgainAsync(gid);
        DownloadProgressWatcher.NotifyChanged();
    }

    static async Task<bool> HasAddress(string name)
    {
#if DEBUG
        if (HasAddressForVerification != null) return await HasAddressForVerification(name);
#endif
        try { return (await System.Net.Dns.GetHostAddressesAsync(name)).Any(a => !a.Equals(System.Net.IPAddress.Any) && !a.Equals(System.Net.IPAddress.IPv6Any)); }
        catch (SocketException) { return false; }
    }
}

// DL-32: Allow on a blocked row.
internal sealed partial class PerformancePanel
{
    DownloadRow[] BlockedDownloadRows() => SelectedDownloadRows().Where(r => r.Item.Blocked is { Allowed: false }).ToArray();

    internal async Task AllowBlockedDownloadAsync()
    {
        if (BlockedDownloadRows() is not [{ Item.Blocked: { } block }, ..]) return;
        ControlDReview review;
        try { review = await ControlDChanges.Review(block.Endpoint, block.Domain, CancellationToken.None); }
        catch (ControlDException error) { ShowDownloadsMessage($"{block.Domain}: {error.Message}"); return; }
        var outcome = await ControlDChangeWindow.Ask(System.Windows.Window.GetWindow(this), review, "allow");
        if (outcome == null) return;
        if (outcome is { State: "Confirmed", After: { Do: 1, Status: 1 } }) DownloadsClientInstance.Blocks.Allow(review.Host);
        else ShowDownloadsMessage($"{outcome.State}: {outcome.Detail}");
        await RefreshDownloadsAsync();
    }
}
