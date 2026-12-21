using System.Windows;
using System.Windows.Media;

namespace FileExplorer;

// DL-15: bindable download progress properties on file explorer rows, updated in place without reloading the pane.
public partial class Entry
{
    double? downloadProgress;
    string downloadProgressText;
    Brush downloadProgressBrush;
    string downloadTip;

    public double? DownloadProgress => downloadProgress;
    public string DownloadProgressText => downloadProgressText;
    public Brush DownloadProgressBrush => downloadProgressBrush;
    public string DownloadTip => downloadTip;
    public Visibility DownloadProgressVisibility => downloadProgress.HasValue ? Visibility.Visible : Visibility.Collapsed;

    internal void SetDownloadProgress(double? percent, string text, Brush brush, string tip)
    {
        bool had = downloadProgress.HasValue;
        bool has = percent.HasValue;
        bool changed = false;
        if (downloadProgress != percent) { downloadProgress = percent; Changed(nameof(DownloadProgress)); changed = true; }
        if (downloadProgressText != text) { downloadProgressText = text; Changed(nameof(DownloadProgressText)); changed = true; }
        if (!ReferenceEquals(downloadProgressBrush, brush)) { downloadProgressBrush = brush; Changed(nameof(DownloadProgressBrush)); changed = true; }
        if (downloadTip != tip) { downloadTip = tip; Changed(nameof(DownloadTip)); changed = true; }
        if (had != has) { Changed(nameof(DownloadProgressVisibility)); changed = true; }
        if (changed) Changed(nameof(Tip));
    }
}
