using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

public partial class MainWindow
{
    // L12: defer restoring the hidden right pane in single-pane mode until dual-pane is enabled.
    bool rightPaneLoaded;
    string rightPaneFallback;

    internal void EnsureRightPaneLoaded()
    {
        if (rightPaneLoaded) return;
        rightPaneLoaded = true;
        if (!Settings.Tabs.TryGetValue(Right.Name, out var paths) || !Right.Restore(paths, Settings.ActiveTab.TryGetValue(Right.Name, out var a) ? a : 0, Settings.Pins.GetValueOrDefault(Right.Name)))
            Right.Navigate(rightPaneFallback ?? Path.GetPathRoot(Environment.SystemDirectory));
    }

    // L9: cache drive connection metadata per drive-set signature and update DriveButtons in place when only free space changes.
    static readonly object driveConnectionLock = new();
    static string driveConnectionKey = "";
    static Dictionary<string, string> driveConnectionCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearDriveConnectionCache()
    {
        lock (driveConnectionLock)
        {
            driveConnectionKey = "";
            driveConnectionCache = new(StringComparer.OrdinalIgnoreCase);
        }
    }

#if DEBUG
    internal static Func<IEnumerable<string>, Dictionary<string, string>> DriveConnectionsReaderForVerification;
    internal static int DriveConnectionReadsForVerification;
#endif

    internal static List<DriveRow> AttachDriveConnections(List<DriveRow> rows)
    {
        var eligible = rows.Where(d => !d.Network && d.Total > 0 && d.Format != "Cloud").ToArray();
        string key = string.Join("|", eligible.Select(d => $"{d.Name}:{d.VolumeLabel}:{d.Total}"));
        Dictionary<string, string> snapshot;
        bool miss;
        lock (driveConnectionLock)
        {
            snapshot = driveConnectionCache;
            miss = key != driveConnectionKey;
        }
        if (miss)
        {
            var names = eligible.Select(d => d.Name).ToArray();
#if DEBUG
            Interlocked.Increment(ref DriveConnectionReadsForVerification);
            var read = DriveConnectionsReaderForVerification != null
                ? DriveConnectionsReaderForVerification(names)
                : DriveConnections.Read(names).ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? "", StringComparer.OrdinalIgnoreCase);
#else
            var read = DriveConnections.Read(names).ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? "", StringComparer.OrdinalIgnoreCase);
#endif
            snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in eligible)
                snapshot[d.Name] = read.TryGetValue(d.Name, out var text) && text != null ? text : "";
            lock (driveConnectionLock)
            {
                driveConnectionCache = snapshot;
                driveConnectionKey = key;
            }
        }
        return rows.Select(row => snapshot.TryGetValue(row.Name, out var text) ? row with { Connection = text } : row).ToList();
    }

    sealed class DriveButtonState
    {
        public Button Button;
        public TextBlock Size;
        public Grid Bar;
        public Border Fill;
        public double Frac;
    }

    readonly List<DriveButtonState> driveButtons = new();

    void ApplyDriveRows(List<DriveRow> rows)
    {
        if (rows.SequenceEqual(shownDrives)) return; // nothing moved: leave the buttons alone
        bool plugged = !rows.Select(d => (d.Name, d.VolumeLabel, d.RemotePath, d.Format, d.Network))
            .SequenceEqual(shownDrives.Select(d => (d.Name, d.VolumeLabel, d.RemotePath, d.Format, d.Network)));
        shownDrives = rows;
        if (!plugged && driveButtons.Count == rows.Count)
        {
            for (int i = 0; i < rows.Count; i++) UpdateDriveButton(driveButtons[i], rows[i]);
        }
        else
        {
            Drives.Children.Clear();
            driveButtons.Clear();
            foreach (var d in rows)
            {
                var state = CreateDriveButton(d);
                driveButtons.Add(state);
                Drives.Children.Add(state.Button);
            }
            if (plugged) { ClearDriveConnectionCache(); ShowDriveNodes(); } // only when drives came or went: rebuilding closes opened branches
        }
        UpdateStats();
    }

    static string DriveSizeText(DriveRow d) =>
        d.Total <= 0 ? "Quota unavailable"
        : d.CloudQuota ? $"{d.Used / 1073741824:N0} / {d.Total / 1073741824.0:N0} GiB"
        : $"{d.Used / 1e9:N0} / {d.Total / 1e9:N0} GB";

    static string DriveToolTip(DriveRow d) =>
        $"{d.Name}  {d.Format}  ·  {DrivePresentation.Capacity(d.Total, d.Free, d.CloudQuota)}"
        + (d.Connection.Length > 0 ? " · " + d.Connection : "")
        + (DrivePresentation.SpaceSource(d.Connection, d.CloudQuota, d.MountTotal, d.MountFree) is { } source ? "\n" + source : "");

    static void UpdateDriveButton(DriveButtonState state, DriveRow d)
    {
        state.Frac = DrivePresentation.UsedPercent(d.Total, d.Free) / 100;
        state.Size.Text = DriveSizeText(d);
        state.Bar.Visibility = d.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
        state.Fill.Background = DrivePresentation.Fill(d.Total, d.Free);
        if (state.Bar.ActualWidth > 0) state.Fill.Width = state.Bar.ActualWidth * state.Frac;
        state.Button.ToolTip = DriveToolTip(d);
    }

    Button DriveButton(DriveRow d) => CreateDriveButton(d).Button;

    DriveButtonState CreateDriveButton(DriveRow d)
    {
        var label = d.RemotePath.Length > 0 ? d.Label + " (" + d.RemotePath + ")" : d.Label;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition());
        var icon = ShellIcon(d.Name, d.Network ? "\uE968" : "\uEDA2", 16, new(0, 0, 8, 0));
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        name.Inlines.Add(new System.Windows.Documents.Run(d.Name.TrimEnd((char)92) + "  ") { FontWeight = FontWeights.SemiBold });
        name.Inlines.Add(new System.Windows.Documents.Run(label) { Foreground = (Brush)FindResource("Muted") });
        var size = new TextBlock { Margin = new(6, 0, 0, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        var bar = new Grid { Height = 2, Margin = new(0, 4, 0, 1) };
        bar.Children.Add(new Border { Background = Hex("#1AFFFFFF") });
        var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left };
        bar.Children.Add(fill);
        Grid.SetColumn(name, 1); Grid.SetColumn(size, 2);
        Grid.SetRow(bar, 1); Grid.SetColumn(bar, 1); Grid.SetColumnSpan(bar, 2);
        g.Children.Add(icon); g.Children.Add(name); g.Children.Add(size); g.Children.Add(bar);
        var b = new Button { Content = g, Style = (Style)FindResource("Side"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new(0, 1, 0, 1) };
        var state = new DriveButtonState { Button = b, Size = size, Bar = bar, Fill = fill };
        UpdateDriveButton(state, d);
        bar.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * state.Frac;
        b.Click += (_, _) => { active.Navigate(d.Name); active.FocusList(); };
        b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { active.OpenInBackgroundTab(d.Name); e.Handled = true; } };
        // Windows' own menu for the drive (Properties, Eject, Format, BitLocker…), hosted as the folders' Windows menu is
        b.MouseRightButtonUp += async (_, e) => { e.Handled = true; await ShellMenu.ShowAsync(this, d.Name, new[] { d.Name }, rename: false); RefreshDrives(); };
        return state;
    }
}
