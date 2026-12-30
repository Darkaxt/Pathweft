using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FileExplorer;

// NET-99: Settings page "Network protect" (VirusTotal for start-up programs and unused allow-rule clean-up).
internal sealed class NetworkProtectPage : ContentControl
{
    sealed record DayChoice(int Days, string Label);
    static readonly int[] StandardDayChoices = [7, 14, 30, 60, 90, 180, 365];
    const int DefaultUnusedAllowDays = 90;

    readonly NetworkClient client;
    readonly VirusTotalRunner runner;

    // VirusTotal controls
    readonly CheckBox vtOnBox = new()
    {
        Content = "Check programs that start with Windows",
        ToolTip = "Sends each file's SHA-256, never the file itself",
        Margin = new(0, 2, 0, 4),
    };
    readonly StackPanel vtDetails = new() { Margin = new(28, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly PasswordBox keyBox = new() { MinWidth = 180, Margin = new(0, 0, 6, 0) };
    readonly Button saveKeyButton = new() { Content = "Save", Margin = new(0, 0, 6, 0), Padding = new(10, 4, 10, 4) };
    readonly Button removeKeyButton = new() { Content = "Remove", Margin = new(0, 0, 8, 0), Padding = new(10, 4, 10, 4) };
    readonly TextBlock keyStateText = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock keyErrorText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4), Visibility = Visibility.Collapsed };
    readonly Button checkNowButton = new() { Content = "Check now", Margin = new(0, 0, 6, 0), Padding = new(10, 4, 10, 4) };
    readonly Button stopButton = new() { Content = "Stop", Margin = new(0, 0, 8, 0), Padding = new(10, 4, 10, 4), Visibility = Visibility.Collapsed };
    readonly TextBlock progressText = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly TextBlock lastCheckedText = new() { Margin = new(0, 2, 0, 2), Visibility = Visibility.Collapsed };
    readonly TextBlock runnerProblemText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4), Visibility = Visibility.Collapsed };
    readonly ScrollViewer resultsScroller = new()
    {
        MaxHeight = 260,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Margin = new(0, 4, 0, 4),
        Visibility = Visibility.Collapsed,
    };
    readonly StackPanel resultsPanel = new();

    // Rules controls
    readonly TextBlock rulesProblemText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly CheckBox unusedAllowBox = new()
    {
        Content = "Remove allow rules of programs that are not used",
        ToolTip = "Block rules always stay",
        Margin = new(0, 2, 0, 4),
    };
    readonly StackPanel unusedAllowDetails = new() { Margin = new(28, 0, 0, 4), Visibility = Visibility.Collapsed };
    readonly ComboBox unusedAllowDaysCombo = new() { DisplayMemberPath = "Label" };

    Action<string> openLink = OpenInBrowser;
    NetworkOptions lastOptions;
    bool serviceAvailable;
    bool rulesInFlight;
    bool filling;
    long requestVersion;
    long appliedVersion;
    Task pendingWork = Task.CompletedTask;

    internal NetworkProtectPage(NetworkClient client = null, VirusTotalRunner runner = null)
    {
        this.client = client ?? NetworkClient.Shared;
        this.runner = runner ?? VirusTotalRunner.Shared;
        Focusable = false;
        AutomationProperties.SetName(this, "Network protect");

        keyBox.SetResourceReference(StyleProperty, "SettingsSecret");
        keyStateText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        keyErrorText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        progressText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        lastCheckedText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        runnerProblemText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        rulesProblemText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        unusedAllowDaysCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");

        AutomationProperties.SetName(vtOnBox, "Check programs that start with Windows");
        AutomationProperties.SetName(keyBox, "VirusTotal API key");
        foreach (var button in new[] { saveKeyButton, removeKeyButton, checkNowButton, stopButton }) button.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(saveKeyButton, "Save VirusTotal API key");
        AutomationProperties.SetName(removeKeyButton, "Remove VirusTotal API key");
        AutomationProperties.SetName(checkNowButton, "Check now");
        AutomationProperties.SetName(stopButton, "Stop");
        AutomationProperties.SetName(unusedAllowBox, "Remove allow rules of programs that are not used");
        AutomationProperties.SetName(unusedAllowDaysCombo, "After days without traffic");

        PopulateDayChoices(null);
        resultsScroller.Content = resultsPanel;

        var root = new StackPanel();
        BuildVirusTotalSection(root);
        BuildRulesSection(root);
        Content = root;

        WireEvents();
        ApplyPrefs();
        ApplyRunnerState();
        ApplyServiceState();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) _ = RefreshAsync(); };
    }

    void BuildVirusTotalSection(StackPanel root)
    {
        root.Children.Add(new TextBlock { Text = "VirusTotal", FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 4) });
        root.Children.Add(vtOnBox);

        var keyRow = new Grid { Margin = new(0, 2, 0, 4) };
        keyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var keyLabel = new TextBlock { Text = "API key", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        Grid.SetColumn(keyLabel, 0);
        Grid.SetColumn(keyBox, 1);
        Grid.SetColumn(saveKeyButton, 2);
        Grid.SetColumn(removeKeyButton, 3);
        Grid.SetColumn(keyStateText, 4);
        keyRow.Children.Add(keyLabel);
        keyRow.Children.Add(keyBox);
        keyRow.Children.Add(saveKeyButton);
        keyRow.Children.Add(removeKeyButton);
        keyRow.Children.Add(keyStateText);
        vtDetails.Children.Add(keyRow);
        vtDetails.Children.Add(keyErrorText);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 2, 0, 4) };
        actionRow.Children.Add(checkNowButton);
        actionRow.Children.Add(stopButton);
        actionRow.Children.Add(progressText);
        vtDetails.Children.Add(actionRow);

        vtDetails.Children.Add(lastCheckedText);
        vtDetails.Children.Add(runnerProblemText);
        vtDetails.Children.Add(resultsScroller);
        root.Children.Add(vtDetails);
    }

    void BuildRulesSection(StackPanel root)
    {
        root.Children.Add(new TextBlock { Text = "Rules", FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 4) });
        root.Children.Add(rulesProblemText);
        root.Children.Add(unusedAllowBox);
        unusedAllowDetails.Children.Add(ChoiceRow("After days without traffic", unusedAllowDaysCombo));
        root.Children.Add(unusedAllowDetails);
    }

    void WireEvents()
    {
        vtOnBox.Click += (_, _) =>
        {
            if (filling) return;
            var prefs = NetworkPrefs.Shared;
            prefs.VirusTotal = vtOnBox.IsChecked == true;
            vtDetails.Visibility = prefs.VirusTotal ? Visibility.Visible : Visibility.Collapsed;
            prefs.Save();
            if (!prefs.VirusTotal) runner.Cancel();
        };
        saveKeyButton.Click += (_, _) => SaveKey();
        removeKeyButton.Click += (_, _) => RemoveKey();
        checkNowButton.Click += (_, _) => _ = runner.CheckAsync(byHand: true);
        stopButton.Click += (_, _) => runner.Cancel();

        unusedAllowBox.Click += (_, _) =>
        {
            if (filling) return;
            int? days = unusedAllowBox.IsChecked == true
                ? (unusedAllowDaysCombo.SelectedItem as DayChoice)?.Days ?? DefaultUnusedAllowDays
                : null;
            pendingWork = SetUnusedAllowDaysAsync(days);
        };
        unusedAllowDaysCombo.SelectionChanged += (_, _) =>
        {
            if (filling || unusedAllowBox.IsChecked != true || unusedAllowDaysCombo.SelectedItem is not DayChoice choice) return;
            if (lastOptions?.UnusedAllowDays == choice.Days) return;
            pendingWork = SetUnusedAllowDaysAsync(choice.Days);
        };
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        NetworkPrefs.Changed -= OnPrefsChanged;
        NetworkPrefs.Changed += OnPrefsChanged;
        runner.Changed -= OnRunnerChanged;
        runner.Changed += OnRunnerChanged;
        ApplyPrefs();
        ApplyRunnerState();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        NetworkPrefs.Changed -= OnPrefsChanged;
        runner.Changed -= OnRunnerChanged;
    }

    void OnPrefsChanged()
    {
        if (Dispatcher.CheckAccess()) { ApplyPrefs(); ApplyRunnerState(); }
        else Dispatcher.BeginInvoke(() => { ApplyPrefs(); ApplyRunnerState(); });
    }

    void OnRunnerChanged()
    {
        if (Dispatcher.CheckAccess()) ApplyRunnerState();
        else Dispatcher.BeginInvoke(ApplyRunnerState);
    }

    void SaveKey()
    {
        string key = keyBox.Password?.Trim() ?? "";
        keyBox.Clear();
        if (!IsValidVirusTotalKey(key))
        {
            SetKeyError("That is not a VirusTotal key");
            ApplyRunnerState();
            return;
        }
        try
        {
            VirusTotalKey.Save(key);
            SetKeyError(null);
        }
        catch (Win32Exception ex)
        {
            SetKeyError(ex.Message);
        }
        ApplyRunnerState();
    }

    void RemoveKey()
    {
        try
        {
            VirusTotalKey.Remove();
            SetKeyError(null);
            runner.Cancel();
        }
        catch (Win32Exception ex)
        {
            SetKeyError(ex.Message);
        }
        ApplyRunnerState();
    }

    static bool IsValidVirusTotalKey(string key) =>
        key != null && key.Length == 64 && key.All(char.IsAsciiLetterOrDigit);

    internal async Task RefreshAsync()
    {
        if (NetworkPrefs.Shared.VirusTotal) _ = runner.ReadKnownAsync();
        long version = ++requestVersion;
        try
        {
            var options = await NetworkOptions.ReadAsync(client, CancellationToken.None);
            if (version < appliedVersion) return;
            appliedVersion = version;
            if (options == null)
            {
                serviceAvailable = false;
                SetRulesProblem(client.LastError ?? "The network monitor service is not running.");
            }
            else
            {
                serviceAvailable = true;
                lastOptions = options;
                SetRulesProblem(null);
            }
            ApplyServiceState();
        }
        catch (Exception error)
        {
            if (version < appliedVersion) return;
            appliedVersion = version;
            serviceAvailable = false;
            SetRulesProblem(error.Message);
            ApplyServiceState();
        }
    }

    async Task SetUnusedAllowDaysAsync(int? days)
    {
        long version = ++requestVersion;
        rulesInFlight = true;
        ApplyServiceState();
        try
        {
            var change = new Dictionary<string, object> { ["unused_allow_days"] = days };
            var options = await NetworkOptions.SetAsync(client, change, CancellationToken.None);
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                serviceAvailable = true;
                lastOptions = options;
                SetRulesProblem(null);
            }
        }
        catch (Exception error)
        {
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                SetRulesProblem(string.IsNullOrEmpty(error.Message) ? client.LastError : error.Message);
            }
        }
        finally
        {
            rulesInFlight = false;
            ApplyServiceState();
        }
    }

    void ApplyPrefs()
    {
        filling = true;
        try
        {
            bool on = NetworkPrefs.Shared.VirusTotal;
            vtOnBox.IsChecked = on;
            vtDetails.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { filling = false; }
    }

    void ApplyRunnerState()
    {
        bool hasKey = VirusTotalKey.Present;
        bool isRunning = runner.Running;
        var (done, total) = runner.Progress;

        keyStateText.Text = hasKey ? "Key saved" : "No key";
        removeKeyButton.IsEnabled = hasKey;
        checkNowButton.IsEnabled = hasKey && !isRunning;
        stopButton.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        progressText.Text = isRunning && total > 0 ? $"{done} of {total}" : isRunning ? "Checking…" : "";
        progressText.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;

        if (runner.LastRun is { } last)
        {
            lastCheckedText.Text = $"Last checked {last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}";
            lastCheckedText.Visibility = Visibility.Visible;
        }
        else
        {
            lastCheckedText.Text = "";
            lastCheckedText.Visibility = Visibility.Collapsed;
        }

        string prob = runner.Problem;
        runnerProblemText.Text = prob ?? "";
        runnerProblemText.Visibility = string.IsNullOrEmpty(prob) ? Visibility.Collapsed : Visibility.Visible;

        RenderResults(runner.Results);
    }

    void RenderResults(VirusTotalResult[] results)
    {
        resultsPanel.Children.Clear();
        if (results == null || results.Length == 0)
        {
            resultsScroller.Visibility = Visibility.Collapsed;
            return;
        }
        resultsScroller.Visibility = Visibility.Visible;
        foreach (var r in results)
        {
            var row = new Grid { Margin = new(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(160) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var name = new TextBlock
            {
                Text = Path.GetFileName(r.Path),
                ToolTip = r.Path,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 0, 8, 0),
            };
            var summary = new TextBlock
            {
                Text = r.Summary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 0, 8, 0),
            };
            if (r.Status == VirusTotalStatus.Malicious)
                summary.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
            else if (r.Status == VirusTotalStatus.Suspicious)
                summary.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");

            Grid.SetColumn(name, 0);
            Grid.SetColumn(summary, 1);
            row.Children.Add(name);
            row.Children.Add(summary);

            if (!string.IsNullOrEmpty(r.Link))
            {
                string link = r.Link;
                var report = new Button
                {
                    Content = "Report",
                    Padding = new(6, 2, 6, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                report.SetResourceReference(StyleProperty, "Tab");
                report.Click += (_, _) => openLink?.Invoke(link);
                Grid.SetColumn(report, 2);
                row.Children.Add(report);
            }
            resultsPanel.Children.Add(row);
        }
    }

    void ApplyServiceState()
    {
        filling = true;
        try
        {
            int? days = lastOptions?.UnusedAllowDays;
            bool on = days.HasValue;
            unusedAllowBox.IsChecked = on;
            unusedAllowBox.IsEnabled = serviceAvailable && !rulesInFlight;
            unusedAllowDetails.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            unusedAllowDaysCombo.IsEnabled = serviceAvailable && !rulesInFlight;

            int selected = days ?? DefaultUnusedAllowDays;
            PopulateDayChoices(selected);
            unusedAllowDaysCombo.SelectedItem = unusedAllowDaysCombo.Items.OfType<DayChoice>().FirstOrDefault(c => c.Days == selected);
        }
        finally { filling = false; }
    }

    void PopulateDayChoices(int? extraDays)
    {
        var values = StandardDayChoices.ToList();
        if (extraDays is > 0 && !values.Contains(extraDays.Value))
        {
            values.Add(extraDays.Value);
            values.Sort();
        }
        if (unusedAllowDaysCombo.Items.Count == values.Count
            && unusedAllowDaysCombo.Items.OfType<DayChoice>().Select(c => c.Days).SequenceEqual(values))
            return;

        unusedAllowDaysCombo.Items.Clear();
        foreach (int d in values)
            unusedAllowDaysCombo.Items.Add(new DayChoice(d, d == 1 ? "1 day" : $"{d} days"));
    }

    void SetKeyError(string text)
    {
        keyErrorText.Text = text ?? "";
        keyErrorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetRulesProblem(string text)
    {
        rulesProblemText.Text = text ?? "";
        rulesProblemText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
    }

    static Grid ChoiceRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

#if DEBUG
    internal CheckBox VirusTotalSwitchForVerification => vtOnBox;
    internal string KeyBoxPasswordForVerification => keyBox.Password;
    internal string KeyStateTextForVerification => keyStateText.Text;
    internal string KeyErrorTextForVerification => keyErrorText.Visibility == Visibility.Visible ? keyErrorText.Text : "";
    internal void SaveKeyForVerification(string key) { keyBox.Password = key; saveKeyButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
    internal void RemoveKeyForVerification() => removeKeyButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    internal void RefreshRunnerViewForVerification() => ApplyRunnerState();
    internal string[] ResultFileNamesForVerification =>
        resultsPanel.Children.OfType<Grid>().Select(g => g.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "").ToArray();
    internal Action<string> OpenLinkForVerification { set => openLink = value; }
    internal CheckBox UnusedAllowSwitchForVerification => unusedAllowBox;
    internal ComboBox UnusedAllowDaysComboForVerification => unusedAllowDaysCombo;
    internal string RulesProblemTextForVerification => rulesProblemText.Visibility == Visibility.Visible ? rulesProblemText.Text : "";
    internal Task PendingWorkForVerification => pendingWork;
#endif
}
