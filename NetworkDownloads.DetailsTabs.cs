using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// DL-24: one file row in Details > Files.
internal sealed class DownloadFileRow : INotifyPropertyChanged
{
    public int Index { get; init; }
    public string Name { get; init; }
    bool selected;
    string sizeText, progressText;

    public bool Selected { get => selected; set { if (selected == value) return; selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
    public string SizeText { get => sizeText; set { if (sizeText == value) return; sizeText = value; PropertyChanged?.Invoke(this, new(nameof(SizeText))); } }
    public string ProgressText { get => progressText; set { if (progressText == value) return; progressText = value; PropertyChanged?.Invoke(this, new(nameof(ProgressText))); } }
    public event PropertyChangedEventHandler PropertyChanged;
}

// DL-24, DL-26: Files and Options tabs of the Downloads details pane.
internal sealed partial class PerformancePanel
{
    readonly ListView detailsFilesList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadFileRow> detailsFileRows = new();
    readonly TextBlock detailsFilesMessage = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button detailsFilesApply = new() { Content = "Apply", Visibility = Visibility.Collapsed };
    string detailsFilesGid;
    bool detailsFilesDirty, detailsFilesLoading, detailsFilesChooseMode;

    // Options tab controls
    readonly Dictionary<string, TextBox> optBoxes = new(StringComparer.Ordinal);
    readonly Dictionary<string, TextBlock> optErrors = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> optLoaded = new(StringComparer.Ordinal);
    ComboBox optPieceOrder;
    TextBlock optPieceOrderError;
    StackPanel optTorrentSection;
    Button optApplyBtn;
    TextBlock optStatus;
    string detailsOptionsGid;

    static readonly HashSet<string> LiveDownloadOptions = new(StringComparer.Ordinal)
    {
        "max-download-limit", "max-upload-limit", "bt-max-peers"
    };

    void BuildDetailsFilesTab()
    {
        detailsFilesRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detailsFilesRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(DownloadFileRow.Selected)) { Mode = BindingMode.TwoWay });
        check.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DownloadFileRow.Name)));
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = 48 });
        view.Columns.Add(new GridViewColumn { Header = "File", CellTemplate = TextCell(nameof(DownloadFileRow.Name)), Width = 340 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = TextCell(nameof(DownloadFileRow.SizeText)), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell(nameof(DownloadFileRow.ProgressText)), Width = 80 });
        detailsFilesList.View = view;
        detailsFilesList.ItemsSource = detailsFileRows;
        AutomationProperties.SetName(detailsFilesList, "Download files");
        ClickToCopy.Attach(detailsFilesList);
        detailsFilesRoot.Children.Add(detailsFilesList);

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        detailsFilesApply.SetResourceReference(StyleProperty, "AuxiliaryAction");
        detailsFilesApply.Tag = "on";
        detailsFilesApply.Click += async (_, _) => await RunDownloadsCommandAsync(ApplyDetailsFilesAsync);
        DockPanel.SetDock(detailsFilesApply, Dock.Right);
        footer.Children.Add(detailsFilesApply);
        detailsFilesMessage.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        footer.Children.Add(detailsFilesMessage);
        Grid.SetRow(footer, 1);
        detailsFilesRoot.Children.Add(footer);
    }

    async Task RefreshDetailsFilesTabAsync(string gid, long seq)
    {
        var files = await DownloadsClientInstance.GetFilesAsync(gid);
        if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal)) return;

        bool switched = !string.Equals(detailsFilesGid, gid, StringComparison.Ordinal);
        if (switched)
        {
            detailsFilesGid = gid;
            detailsFilesDirty = false;
            detailsFileRows.Clear();
        }
        var row = downloadsList.SelectedItem as DownloadRow;
        detailsFilesChooseMode = string.Equals(row?.Item.ModuleNote, "Choose files", StringComparison.OrdinalIgnoreCase);

        detailsFilesLoading = true;
        try
        {
            if (detailsFileRows.Count != files.Length)
            {
                detailsFileRows.Clear();
                string baseDir = row?.Item.Dir ?? "";
                foreach (var f in files)
                {
                    string display = RelativeTorrentPath(f.Path, baseDir, f.Index);
                    var fr = new DownloadFileRow
                    {
                        Index = f.Index,
                        Name = display,
                        Selected = f.Selected,
                        SizeText = f.Length > 0 ? MainWindow.Fmt(f.Length) : "—",
                        ProgressText = $"{f.Progress:0.#}%"
                    };
                    fr.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(DownloadFileRow.Selected) && !detailsFilesLoading)
                        {
                            detailsFilesDirty = true;
                            UpdateFilesApplyState();
                        }
                    };
                    detailsFileRows.Add(fr);
                }
            }
            else
            {
                for (int i = 0; i < files.Length; i++)
                {
                    detailsFileRows[i].SizeText = files[i].Length > 0 ? MainWindow.Fmt(files[i].Length) : "—";
                    detailsFileRows[i].ProgressText = $"{files[i].Progress:0.#}%";
                    if (!detailsFilesDirty) detailsFileRows[i].Selected = files[i].Selected;
                }
            }
        }
        finally { detailsFilesLoading = false; }
        UpdateFilesApplyState();
    }

    void UpdateFilesApplyState()
    {
        int chosen = detailsFileRows.Count(r => r.Selected);
        bool showBtn = detailsFilesDirty || detailsFilesChooseMode;
        detailsFilesApply.Visibility = showBtn ? Visibility.Visible : Visibility.Collapsed;
        detailsFilesApply.Content = detailsFilesChooseMode ? "Start" : "Apply";
        detailsFilesApply.IsEnabled = chosen > 0;
        detailsFilesMessage.Text = chosen == 0 && detailsFileRows.Count > 0 ? "Choose at least one file." : "";
    }

    // DL-24: Apply select-file (pausing and resuming active downloads; starting a magnet waiting for Choose files).
    internal async Task ApplyDetailsFilesAsync()
    {
        if (string.IsNullOrEmpty(detailsFilesGid)) return;
        var indices = detailsFileRows.Where(r => r.Selected).Select(r => r.Index.ToString(CultureInfo.InvariantCulture)).ToArray();
        if (indices.Length == 0) { detailsFilesMessage.Text = "Choose at least one file."; return; }
        string gid = detailsFilesGid;
        var opts = new Dictionary<string, string> { ["select-file"] = string.Join(",", indices) };
        bool ok = await DownloadsClientInstance.ChangeOptionWithRestartAsync(gid, opts, needsRestart: true);
        if (!ok) { ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not update selected files."); return; }
        if (detailsFilesChooseMode)
        {
            await DownloadsClientInstance.UnpauseAsync(gid);
            DownloadProgressWatcher.NotifyChanged();
        }
        detailsFilesDirty = false;
        detailsFilesChooseMode = false;
        UpdateFilesApplyState();
        await RefreshDownloadsAsync();
    }

    void BuildDetailsOptionsTab()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 4) };

        void AddField(Panel host, string key, string label, bool multiline = false, string tip = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            g.Children.Add(lbl);

            var box = new TextBox { VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, ToolTip = tip };
            box.SetResourceReference(StyleProperty, "AuxiliaryText");
            AutomationProperties.SetName(box, label);
            if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 48; box.MaxHeight = 84; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            Grid.SetColumn(box, 1);
            g.Children.Add(box);

            var err = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
            err.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
            Grid.SetRow(err, 1);
            Grid.SetColumn(err, 1);
            g.Children.Add(err);

            optBoxes[key] = box;
            optErrors[key] = err;
            host.Children.Add(g);
        }

        AddField(stack, "max-download-limit", "Download limit (KB/s)", tip: "0 = unlimited");
        AddField(stack, "max-upload-limit", "Upload limit (KB/s)", tip: "0 = unlimited");
        AddField(stack, "max-connection-per-server", "Connections", tip: "1–16 connections per server");
        AddField(stack, "referer", "Referer");
        AddField(stack, "user-agent", "User agent");
        AddField(stack, "header", "Headers", multiline: true, tip: "One header per line (Name: value)");

        optTorrentSection = new StackPanel { Visibility = Visibility.Collapsed };
        AddField(optTorrentSection, "seed-ratio", "Seeding ratio", tip: "0.0 for no ratio limit");
        AddField(optTorrentSection, "seed-time", "Seeding time (minutes)", tip: "0 to stop seeding immediately");
        AddField(optTorrentSection, "bt-max-peers", "Max peers");

        // Piece order combo (bt-piece-selection-strategy)
        var pg = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var plbl = new TextBlock { Text = "Piece order", VerticalAlignment = VerticalAlignment.Center };
        plbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        pg.Children.Add(plbl);
        optPieceOrder = new ComboBox();
        optPieceOrder.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(optPieceOrder, "Piece order");
        optPieceOrder.Items.Add(new ComboBoxItem { Content = "As they come", Tag = "default" });
        optPieceOrder.Items.Add(new ComboBoxItem { Content = "In order (for watching)", Tag = "sequential" });
        optPieceOrder.Items.Add(new ComboBoxItem { Content = "Rarest first", Tag = "rarest-first" });
        optPieceOrder.SelectedIndex = 0;
        Grid.SetColumn(optPieceOrder, 1);
        pg.Children.Add(optPieceOrder);
        optPieceOrderError = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        optPieceOrderError.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        Grid.SetRow(optPieceOrderError, 1);
        Grid.SetColumn(optPieceOrderError, 1);
        pg.Children.Add(optPieceOrderError);
        optTorrentSection.Children.Add(pg);
        stack.Children.Add(optTorrentSection);

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        optApplyBtn = new Button { Content = "Apply", Tag = "on" };
        optApplyBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
        optApplyBtn.Click += async (_, _) => await RunDownloadsCommandAsync(ApplyDetailsOptionsAsync);
        DockPanel.SetDock(optApplyBtn, Dock.Right);
        footer.Children.Add(optApplyBtn);
        optStatus = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        optStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        footer.Children.Add(optStatus);
        stack.Children.Add(footer);

        detailsOptionsRoot.Content = stack;
    }

    async Task RefreshDetailsOptionsTabAsync(string gid, long seq)
    {
        if (string.Equals(detailsOptionsGid, gid, StringComparison.Ordinal)) return;
        var opts = await DownloadsClientInstance.GetOptionsAsync(gid);
        if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal)) return;

        detailsOptionsGid = gid;
        optLoaded.Clear();
        ClearOptionErrors();
        optStatus.Text = "";

        var row = downloadsList.SelectedItem as DownloadRow;
        optTorrentSection.Visibility = row?.Item.IsTorrent == true ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (key, box) in optBoxes)
        {
            string val = opts.TryGetValue(key, out string v) ? v : "";
            if (key is "max-download-limit" or "max-upload-limit")
                val = BytesLimitToKbpsText(val);
            optLoaded[key] = val;
            box.Text = val;
        }
        string strat = opts.TryGetValue("bt-piece-selection-strategy", out string sv) ? sv : "default";
        optLoaded["bt-piece-selection-strategy"] = strat;
        optPieceOrder.SelectedIndex = strat.ToLowerInvariant() switch { "sequential" => 1, "rarest-first" => 2, _ => 0 };
    }

    static string RelativeTorrentPath(string fullPath, string baseDir, int index)
    {
        if (string.IsNullOrEmpty(fullPath)) return $"File {index}";
        if (!string.IsNullOrEmpty(baseDir))
        {
            try
            {
                string rel = Path.GetRelativePath(baseDir, fullPath);
                if (!rel.StartsWith("..", StringComparison.Ordinal)) return rel;
            }
            catch (ArgumentException) { }
        }
        return Path.GetFileName(fullPath);
    }

    static string BytesLimitToKbpsText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "0") return "0";
        if (raw.EndsWith("K", StringComparison.OrdinalIgnoreCase) && long.TryParse(raw[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long k))
            return k.ToString(CultureInfo.InvariantCulture);
        if (raw.EndsWith("M", StringComparison.OrdinalIgnoreCase) && long.TryParse(raw[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long m))
            return (m * 1024).ToString(CultureInfo.InvariantCulture);
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes))
            return (bytes / 1024).ToString(CultureInfo.InvariantCulture);
        return raw;
    }

    void ClearOptionErrors()
    {
        foreach (var tb in optErrors.Values) { tb.Text = ""; tb.Visibility = Visibility.Collapsed; }
        optPieceOrderError.Text = "";
        optPieceOrderError.Visibility = Visibility.Collapsed;
    }

    // DL-26: validate with CheckOptionsAsync, show errors at fields, apply with pause/resume if needed.
    internal async Task ApplyDetailsOptionsAsync()
    {
        if (string.IsNullOrEmpty(detailsOptionsGid)) return;
        ClearOptionErrors();
        optStatus.Text = "";

        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, box) in optBoxes)
        {
            if (optTorrentSection.Visibility != Visibility.Visible && key is "seed-ratio" or "seed-time" or "bt-max-peers") continue;
            string val = box.Text.Trim();
            string prev = optLoaded.TryGetValue(key, out string p) ? p : "";
            if (!string.Equals(val, prev, StringComparison.Ordinal))
            {
                if (key is "max-download-limit" or "max-upload-limit" && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) && kbps >= 0)
                    changed[key] = kbps == 0 ? "0" : $"{kbps}K";
                else
                    changed[key] = val;
                if (key == "max-connection-per-server")
                    changed["split"] = val;
            }
        }
        if (optTorrentSection.Visibility == Visibility.Visible)
        {
            string strat = (optPieceOrder.SelectedItem as ComboBoxItem)?.Tag as string ?? "default";
            string prev = optLoaded.TryGetValue("bt-piece-selection-strategy", out string p) ? p : "default";
            if (!string.Equals(strat, prev, StringComparison.Ordinal))
                changed["bt-piece-selection-strategy"] = strat;
        }
        if (changed.Count == 0) { optStatus.Text = "No changes."; return; }

        var errors = await DownloadsClientInstance.CheckOptionsAsync(changed, "download");
        if (errors is { Count: > 0 })
        {
            foreach (var (k, msg) in errors)
            {
                if (optErrors.TryGetValue(k, out var tb)) { tb.Text = msg; tb.Visibility = Visibility.Visible; }
                else if (k == "bt-piece-selection-strategy") { optPieceOrderError.Text = msg; optPieceOrderError.Visibility = Visibility.Visible; }
                else ShowDownloadsMessage($"{k}: {msg}");
            }
            return;
        }

        bool needsRestart = changed.Keys.Any(k => !LiveDownloadOptions.Contains(k));
        bool ok = await DownloadsClientInstance.ChangeOptionWithRestartAsync(detailsOptionsGid, changed, needsRestart);
        if (!ok) { ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not apply options."); return; }
        foreach (var (k, v) in changed) optLoaded[k] = k is "max-download-limit" or "max-upload-limit" ? BytesLimitToKbpsText(v) : v; // as the box shows it
        optStatus.Text = "Saved.";
        await RefreshDownloadsAsync();
    }

#if DEBUG
    internal ObservableCollection<DownloadFileRow> DetailsFilesForVerification => detailsFileRows;
    internal Dictionary<string, TextBox> DetailsOptionsBoxesForVerification => optBoxes;
    internal ComboBox DetailsPieceOrderForVerification => optPieceOrder;
#endif
}
