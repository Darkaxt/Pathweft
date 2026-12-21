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

    async Task AddDownloadsFromPaneAsync(DownloadsClient client, DownloadAddRequest request)
    {
        var (added, errors) = await request.AddAsync(client);
        string into = request.Folder ?? client.ReadSettings().Dir;
        Status.Text = errors.Length == 0 ? (added == 1 ? $"Download added into {into}" : $"{added} downloads added into {into}")
            : added > 0 ? $"Added {added}, failed {errors.Length}: {errors[0]}" : $"Download failed: {errors[0]}";
    }
}
