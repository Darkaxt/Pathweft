using System.IO;
using System.Threading;
using System.Windows;

namespace FileExplorer;

// DL-10: folder-menu New > Download… and file-menu Download here on .torrent/.metalink files.
public partial class MainWindow
{
    internal static bool IsDownloadDescriptor(string ext) =>
        ext.Equals(".torrent", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".metalink", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".meta4", StringComparison.OrdinalIgnoreCase)
        || IsLinkContainer(ext);

    /// DL-13: a list of links rather than one download; it opens in the Add box.
    static bool IsLinkContainer(string ext) => ext.ToLowerInvariant() is ".dlc" or ".ccf" or ".rsdf";

    void NewDownload(string targetDir)
    {
        if (!DownloadsClient.Shared.Enabled) return;
        if (active.ArchiveRoot != null || active.InSearch || PaneView.IsVirtual(targetDir) || RemoteAddress.IsRemote(targetDir))
        {
            Status.Text = "Downloads can only be saved to a local folder";
            return;
        }
        var req = DownloadAddDialog.Ask(this, targetDir);
        if (req == null) return;
        _ = AddDownloadsFromPaneAsync(DownloadsClient.Shared, req);
    }

    void DownloadHere(string descriptorPath)
    {
        if (!DownloadsClient.Shared.Enabled || string.IsNullOrWhiteSpace(descriptorPath)) return;
        string folder = Path.GetDirectoryName(descriptorPath);
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (IsLinkContainer(Path.GetExtension(descriptorPath)))
        {
            if (DownloadAddDialog.Ask(this, folder, file: descriptorPath) is { } req) _ = AddDownloadsFromPaneAsync(DownloadsClient.Shared, req);
            return;
        }
        _ = ShowAddedAsync(DownloadAdds.AddFileAsync(DownloadsClient.Shared, descriptorPath, folder), folder);
    }

    Task AddDownloadsFromPaneAsync(DownloadsClient client, DownloadAddRequest request) => ShowAddedAsync(request.AddAsync(client), request.Folder ?? client.ReadSettings().Dir);

    async Task ShowAddedAsync(Task<DownloadAddResult> adding, string into)
    {
        var result = await adding;
        int added = result.Gids.Count;
        string status = result.Errors.Count == 0 ? (added == 1 ? $"Download added into {into}" : $"{added} downloads added into {into}")
            : added > 0 ? $"Added {added}, failed {result.Errors.Count}: {result.Errors[0].Error}" : $"Download failed: {result.Errors[0].Error}";
        // TORR-02: one that was in the list already is not added into this folder as a download of its own.
        if (DownloadJoin.Said(result.Torrents) is { } said) status = result.Errors.Count == 0 && result.Torrents.Count(t => t.Joined) >= added ? said : status + ". " + said;
        Status.Text = string.IsNullOrEmpty(result.AccountTrouble) ? status : status + " — " + PerformancePanel.AccountAttentionText(result.AccountTrouble);
    }

    RegisteredWaitHandle grabWait;
    EventWaitHandle grabEvent;
    static bool grabOpen; // one window asks, however many are open
    static readonly HashSet<string> grabAsked = new(StringComparer.Ordinal);

    /// DL-17: a page sent links to the service; the Add box opens with them, one after the other.
    internal void WatchClickNLoad(DownloadsClient client)
    {
        if (grabWait != null) return;
        grabEvent = new EventWaitHandle(false, EventResetMode.AutoReset, client.GrabEventName);
        grabWait = ThreadPool.RegisterWaitForSingleObject(grabEvent, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (grabWait == null) return;
            _ = ShowGrabbedAsync(client); _ = TellCaptchasAsync(client); _ = TellFailedAsync(client, true);
        }), null, -1, false);
        void Checked() => _ = TellCaptchasAsync(client);
        Preview.CaptchaQuiet.Changed += Checked;
        Preview.CaptchaQuiet.Attach(this);
        Closed += (_, _) =>
        {
            grabWait.Unregister(null); grabWait = null;
            grabEvent.Dispose(); Preview.CaptchaQuiet.Changed -= Checked;
        };
        _ = TellFailedAsync(client, false);
        _ = TellCaptchasAsync(client); // asked while Pathweft was closed
        if (client.Enabled && client.ReadSettings().ClickNLoad.Enabled) _ = ShowGrabbedAsync(client); // sent while Pathweft was closed
        DownloadUnpack.StartShared(client, this);
    }

    static readonly HashSet<string> captchasTold = new(StringComparer.Ordinal); // told once, however many windows are open

    /// HOST-05, HOST-14: a host asks for a CAPTCHA the user has to answer. The open Downloads view shows it; elsewhere a notice says so.
    async Task TellCaptchasAsync(DownloadsClient client)
    {
        if (!client.Enabled || grabWait == null) return;
        var asks = await client.CaptchasForUserAsync();
        if (asks == null || grabWait == null) return;
        captchasTold.RemoveWhere(id => asks.All(a => a.Id != id));
        foreach (var ask in asks)
            if (captchasTold.Add(ask.Id) && !PerformancePanel.DownloadsInView)
                Notices.ScreenNotice.Show("downloads", ask.Host, "Asks for a CAPTCHA: Network, Downloads");
    }

    static readonly DownloadFailureNotices failedTold = new();
    static readonly SemaphoreSlim failureNoticeRead = new(1, 1);

    /// A download that stopped with an error is told once; those that had failed before Pathweft started are not.
    async Task TellFailedAsync(DownloadsClient client, bool tell)
    {
        if (!client.Enabled || grabWait == null) return;
        await failureNoticeRead.WaitAsync();
        try
        {
            if (grabWait == null) return;
            var result = await client.ListAllPagedAsync();
            if (grabWait == null) return;
            var fresh = failedTold.Observe(result, tell);
            if (fresh.Length > 0 && !PerformancePanel.DownloadsInView)
                Notices.ScreenNotice.Show("downloads", DownloadFailureNotices.Title(fresh), fresh[0].Problem + ": Network, Downloads");
        }
        finally { failureNoticeRead.Release(); }
    }

    /// What the question about further requests of a page does.
    internal const string GrabDoes = "drop_links";

    async Task ShowGrabbedAsync(DownloadsClient client)
    {
        if (grabOpen || grabWait == null) return;
        grabOpen = true;
        try
        {
            // A request stays until it is answered, here or by a program: each is shown once.
            async Task<(string Id, string Package)[]> Fresh() => [.. (await client.PendingAsync()).Where(p => !grabAsked.Contains(p.Id))];
            while (client.Enabled && await Fresh() is { Length: > 0 } waiting)
                for (int i = 0; i < waiting.Length; i++)
                {
                    if (grabWait == null) return;
                    if (!grabAsked.Add(waiting[i].Id) || (await client.PendingAsync()).All(p => p.Id != waiting[i].Id)) continue; // a program took it meanwhile
                    ShowFromTray(); TakeForeground(); // the click was in the browser
                    if (DownloadAddDialog.Ask(this, client.ReadSettings().Dir, client, list: waiting[i].Id) is { } req) { await AddDownloadsFromPaneAsync(client, req); continue; }
                    // A page that sends one request after the other is stopped with one answer.
                    var more = await Fresh();
                    if (more.Length == 0) return;
                    if (PromptDialog.Choose(this, more.Length == 1 ? "Another page sent links" : $"{more.Length} more requests with links are waiting", "Click'n'Load can be turned off in Settings, Services, Downloads.", "Show next", "Drop all") != 0)
                    {
                        await client.DropPendingAsync([.. more.Select(m => m.Id)]);
                        break; // one that came meanwhile is asked about, not left waiting unseen
                    }
                    (waiting, i) = (more, -1);
                }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Status.Text = "Click'n'Load: " + ex.Message; }
        finally { grabOpen = false; }
    }
}

internal sealed class DownloadFailureNotices
{
    readonly HashSet<(string Id, string Episode)> told = new();
    bool initialized;

    /// TORR-10: files that TorBox fetches of one torrent are one download.
    internal static string Title(DownloadItem[] fresh)
    {
        var rows = DownloadSets.Lines(fresh);
        return rows.Length > 1 ? $"{rows.Length} downloads failed" : fresh.Length > 1 ? $"{fresh.Length} files of {rows[0].Name} failed" : rows[0].Name + " failed";
    }

    internal DownloadItem[] Observe(DownloadListResult result, bool announce)
    {
        if (result is not { Complete: true } || initialized && !announce) return [];
        var failed = result.Items.Where(i => i.Status == "error" && DownloadsClient.IsJob(i.Gid))
            .ToLookup(i => (i.Gid, i.FailureEpisode ?? ""));
        told.RemoveWhere(key => !failed.Contains(key));
        var fresh = failed.Where(g => told.Add(g.Key)).Select(g => g.First()).ToArray();
        bool tell = initialized && announce;
        initialized = true;
        return tell ? fresh : [];
    }
}
