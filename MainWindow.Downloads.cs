using System.IO;

namespace FileExplorer;

// DL-10: folder-menu New > Download… and file-menu Download here on .torrent/.metalink files.
public partial class MainWindow
{
    internal static bool IsDownloadDescriptor(string ext) =>
        ext.Equals(".torrent", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".metalink", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".meta4", StringComparison.OrdinalIgnoreCase);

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
        _ = AddDownloadsFromPaneAsync(DownloadsClient.Shared, new DownloadAddRequest([], descriptorPath, folder));
    }

    internal async Task<(int Added, string StatusMessage)> AddDownloadsFromPaneAsync(DownloadsClient client, DownloadAddRequest req)
    {
        if (!client.Enabled)
        {
            string off = "Downloads is off";
            Status.Text = off;
            return (0, off);
        }
        if (!await client.IsAliveAsync())
        {
            bool started = await client.StartAsync();
            if (!started)
            {
                string err = client.LastError ?? "Could not start the downloads service";
                Status.Text = err;
                return (0, err);
            }
        }
        var opts = !string.IsNullOrWhiteSpace(req.Folder) ? new Dictionary<string, string> { ["dir"] = req.Folder } : null;
        int added = 0;
        var errors = new List<string>();
        foreach (string u in req.Urls ?? [])
        {
            try
            {
                string gid = await client.AddUriAsync(u, opts);
                if (!string.IsNullOrEmpty(gid)) added++;
                else errors.Add(client.LastError ?? "failed");
            }
            catch (Exception ex) when (ex is DownloadUncertainOutcomeException or InvalidOperationException or IOException or ArgumentException)
            {
                errors.Add(ex.Message);
            }
        }
        if (!string.IsNullOrWhiteSpace(req.TorrentPath))
        {
            try
            {
                string gid = await client.AddTorrentFileAsync(req.TorrentPath, opts);
                if (!string.IsNullOrEmpty(gid)) added++;
                else errors.Add(client.LastError ?? "failed");
            }
            catch (Exception ex) when (ex is DownloadUncertainOutcomeException or InvalidOperationException or IOException or ArgumentException)
            {
                errors.Add(ex.Message);
            }
        }
        if (added > 0) DownloadProgressWatcher.NotifyChanged();
        string message = errors.Count == 0
            ? (added == 1 ? $"Download added into {req.Folder}" : $"{added} downloads added into {req.Folder}")
            : (added > 0 ? $"Added {added}, failed {errors.Count}: {errors[0]}" : $"Download failed: {errors[0]}");
        Status.Text = message;
        return (added, message);
    }
}
