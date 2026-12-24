using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer;

// NET-82, NET-89, NET-90, NET-97: Settings page "Network alerts".
internal sealed class NetworkAlertsPage : ContentControl
{
    sealed record Choice<T>(T Value, string Label);
    sealed record KindRow(CheckBox Switch, StackPanel Details, CheckBox Notify, TextBlock Problem);

    readonly NetworkClient client;
    readonly TextBlock problemText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly Dictionary<string, KindRow> kindRows = new(StringComparer.Ordinal);
    readonly HashSet<string> inFlightKinds = new(StringComparer.Ordinal);
    readonly ComboBox scanMinutesCombo = new() { DisplayMemberPath = "Label" };
    readonly ComboBox scanParallelCombo = new() { DisplayMemberPath = "Label" };
    readonly CheckBox onlyUnknownBox = new() { Content = "Only new, unknown devices", Margin = new(0, 2, 0, 2) };
    readonly CheckBox suspiciousListBox = new() { Content = "Use the list Spamhaus DROP", Margin = new(0, 2, 0, 2) };
    readonly TextBlock suspiciousInfo = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4), Visibility = Visibility.Collapsed };
    readonly CheckBox eventLogBox = new() { Content = "Also write to the Windows event log", ToolTip = "Source Pathweft, Application log", Margin = new(0, 6, 0, 6), Visibility = Visibility.Collapsed };
    readonly CheckBox planOnBox = new() { Content = "Watch a data plan", Margin = new(0, 2, 0, 4) };
    readonly StackPanel planDetails = new() { Margin = new(28, 0, 0, 4), Visibility = Visibility.Collapsed };
    readonly TextBox planLimitBox = new TextBox().Styled(true);
    readonly TextBlock planLimitError = new() { Text = "Enter a number of gigabytes", Margin = new(0, 0, 0, 4), Visibility = Visibility.Collapsed };
    readonly ComboBox planDayCombo = new() { DisplayMemberPath = "Label" };
    readonly CheckBox countUploadBox = new() { Content = "Count uploads", Margin = new(0, 2, 0, 2) };
    readonly CheckBox countLanBox = new() { Content = "Count the local network", Margin = new(0, 2, 0, 2) };
    readonly CheckBox countTailscaleBox = new() { Content = "Count Tailscale", Margin = new(0, 2, 0, 2) };
    readonly CheckBox whileAwayBox = new() { Content = "Show what happened while you were away", Margin = new(0, 2, 0, 4) };

    NetworkOptions lastOptions;
    bool serviceAvailable;
    bool eventLogInFlight;
    bool filling;
    bool planLimitInvalid;
    long requestVersion;
    long appliedVersion;
    Task pendingWork = Task.CompletedTask;

    internal NetworkAlertsPage(NetworkClient client = null)
    {
        this.client = client ?? NetworkClient.Shared;
        Focusable = false;
        AutomationProperties.SetName(this, "Network alerts");

        problemText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        suspiciousInfo.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        planLimitError.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        scanMinutesCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        scanParallelCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        planDayCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");

        AutomationProperties.SetName(scanMinutesCombo, "Scan every");
        AutomationProperties.SetName(scanParallelCombo, "Addresses asked at once");
        AutomationProperties.SetName(onlyUnknownBox, "Only new, unknown devices");
        AutomationProperties.SetName(suspiciousListBox, "Use the list Spamhaus DROP");
        AutomationProperties.SetName(eventLogBox, "Also write to the Windows event log");
        AutomationProperties.SetName(planOnBox, "Watch a data plan");
        AutomationProperties.SetName(planLimitBox, "Limit (GB)");
        AutomationProperties.SetName(planDayCombo, "Starts again on day");
        AutomationProperties.SetName(countUploadBox, "Count uploads");
        AutomationProperties.SetName(countLanBox, "Count the local network");
        AutomationProperties.SetName(countTailscaleBox, "Count Tailscale");
        AutomationProperties.SetName(whileAwayBox, "Show what happened while you were away");

        foreach (int m in NetworkPrefs.ScanMinuteChoices)
            scanMinutesCombo.Items.Add(new Choice<int>(m, FormatMinutes(m)));
        foreach (int p in NetworkPrefs.ScanParallelChoices)
            scanParallelCombo.Items.Add(new Choice<int>(p, p.ToString(CultureInfo.CurrentCulture)));
        for (int d = 1; d <= 31; d++)
            planDayCombo.Items.Add(new Choice<int>(d, d.ToString(CultureInfo.CurrentCulture)));

        var root = new StackPanel();
        root.Children.Add(problemText);
        BuildAlertSection(root);
        root.Children.Add(eventLogBox);
        BuildPlanSection(root);
        BuildWhileAwaySection(root);
        Content = root;

        WireEvents();
        ApplyPrefs();
        ApplyServiceState();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) _ = RefreshAsync(); };
    }

    void BuildAlertSection(StackPanel root)
    {
        foreach (var k in NetworkEvent.Kinds)
        {
            if (k.Always) continue;
            var sw = new CheckBox { Content = k.Label, ToolTip = k.About, Margin = new(0, 3, 0, 2) };
            AutomationProperties.SetName(sw, k.Label);

            var details = new StackPanel { Margin = new(28, 0, 0, 4), Visibility = Visibility.Collapsed };
            var notify = new CheckBox { Content = "Show a notification", Margin = new(0, 2, 0, 2) };
            AutomationProperties.SetName(notify, $"{k.Label}: Show a notification");
            var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 2), Visibility = Visibility.Collapsed };
            problem.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

            details.Children.Add(notify);
            details.Children.Add(problem);

            if (k.Id == "device")
            {
                details.Children.Add(ChoiceRow("Scan every", scanMinutesCombo));
                details.Children.Add(ChoiceRow("Addresses asked at once", scanParallelCombo));
                details.Children.Add(onlyUnknownBox);
                var note = new TextBlock { Text = "Pathweft scans the local network at this interval while it runs", TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 2) };
                note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                details.Children.Add(note);
            }
            else if (k.Id == "suspicious_host")
            {
                details.Children.Add(suspiciousListBox);
                details.Children.Add(suspiciousInfo);
            }

            string id = k.Id;
            sw.Click += (_, _) => { if (!filling) pendingWork = SetKindAsync(id, sw.IsChecked == true); };
            notify.Click += (_, _) => SaveNotify(id, notify.IsChecked == true);

            kindRows[id] = new KindRow(sw, details, notify, problem);
            root.Children.Add(sw);
            root.Children.Add(details);
        }
    }

    void BuildPlanSection(StackPanel root)
    {
        root.Children.Add(new TextBlock { Text = "Data plan", FontWeight = FontWeights.SemiBold, Margin = new(0, 10, 0, 4) });
        root.Children.Add(planOnBox);
        planDetails.Children.Add(ChoiceRow("Limit (GB)", planLimitBox));
        planDetails.Children.Add(planLimitError);
        planDetails.Children.Add(ChoiceRow("Starts again on day", planDayCombo));
        planDetails.Children.Add(countUploadBox);
        planDetails.Children.Add(countLanBox);
        planDetails.Children.Add(countTailscaleBox);
        root.Children.Add(planDetails);
    }

    void BuildWhileAwaySection(StackPanel root)
    {
        root.Children.Add(new TextBlock { Text = "When you come back", FontWeight = FontWeights.SemiBold, Margin = new(0, 10, 0, 4) });
        root.Children.Add(whileAwayBox);
    }

    void WireEvents()
    {
        scanMinutesCombo.SelectionChanged += (_, _) =>
        {
            if (filling || scanMinutesCombo.SelectedItem is not Choice<int> c) return;
            var prefs = NetworkPrefs.Shared;
            prefs.ScanMinutes = c.Value;
            prefs.Save();
        };
        scanParallelCombo.SelectionChanged += (_, _) =>
        {
            if (filling || scanParallelCombo.SelectedItem is not Choice<int> c) return;
            var prefs = NetworkPrefs.Shared;
            prefs.ScanParallel = c.Value;
            prefs.Save();
        };
        onlyUnknownBox.Click += (_, _) =>
        {
            if (filling) return;
            var prefs = NetworkPrefs.Shared;
            prefs.OnlyUnknownDevices = onlyUnknownBox.IsChecked == true;
            prefs.Save();
        };
        suspiciousListBox.Click += (_, _) => { if (!filling) pendingWork = SetSuspiciousListAsync(suspiciousListBox.IsChecked == true); };
        eventLogBox.Click += (_, _) => { if (!filling) pendingWork = SetEventLogAsync(eventLogBox.IsChecked == true); };

        planOnBox.Click += (_, _) =>
        {
            if (filling) return;
            var prefs = NetworkPrefs.Shared;
            prefs.Plan.On = planOnBox.IsChecked == true;
            planDetails.Visibility = prefs.Plan.On ? Visibility.Visible : Visibility.Collapsed;
            prefs.Save();
        };
        planLimitBox.LostFocus += (_, _) => CommitPlanLimit();
        planLimitBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitPlanLimit(); };
        planDayCombo.SelectionChanged += (_, _) =>
        {
            if (filling || planDayCombo.SelectedItem is not Choice<int> c) return;
            var prefs = NetworkPrefs.Shared;
            if (prefs.Plan.StartDay == c.Value) return;
            prefs.Plan.StartDay = c.Value;
            prefs.Plan.Warned75 = null;
            prefs.Plan.Warned100 = null;
            prefs.Save();
        };
        countUploadBox.Click += (_, _) => { if (!filling) { var p = NetworkPrefs.Shared; p.Plan.CountUpload = countUploadBox.IsChecked == true; p.Save(); } };
        countLanBox.Click += (_, _) => { if (!filling) { var p = NetworkPrefs.Shared; p.Plan.CountLan = countLanBox.IsChecked == true; p.Save(); } };
        countTailscaleBox.Click += (_, _) => { if (!filling) { var p = NetworkPrefs.Shared; p.Plan.CountTailscale = countTailscaleBox.IsChecked == true; p.Save(); } };
        whileAwayBox.Click += (_, _) => { if (!filling) { var p = NetworkPrefs.Shared; p.WhileAway = whileAwayBox.IsChecked == true; p.Save(); } };
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        NetworkPrefs.Changed -= OnPrefsChanged;
        NetworkPrefs.Changed += OnPrefsChanged;
        ApplyPrefs();
    }

    void OnUnloaded(object sender, RoutedEventArgs e) => NetworkPrefs.Changed -= OnPrefsChanged;

    void OnPrefsChanged()
    {
        if (Dispatcher.CheckAccess()) ApplyPrefs();
        else Dispatcher.BeginInvoke(ApplyPrefs);
    }

    internal async Task RefreshAsync()
    {
        long version = ++requestVersion;
        try
        {
            var options = await NetworkOptions.ReadAsync(client, CancellationToken.None);
            if (version < appliedVersion) return;
            appliedVersion = version;
            if (options == null)
            {
                serviceAvailable = false;
                SetProblem(client.LastError ?? "The network monitor service is not running.");
            }
            else
            {
                serviceAvailable = true;
                lastOptions = options;
                SetProblem(null);
            }
            ApplyServiceState();
        }
        catch (Exception error)
        {
            if (version < appliedVersion) return;
            appliedVersion = version;
            serviceAvailable = false;
            SetProblem(error.Message);
            ApplyServiceState();
        }
    }

    async Task SetKindAsync(string kind, bool on)
    {
        long version = ++requestVersion;
        inFlightKinds.Add(kind);
        ApplyServiceState();
        try
        {
            var options = await NetworkOptions.SetAsync(client, new { alerts = new Dictionary<string, bool> { [kind] = on } }, CancellationToken.None);
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                serviceAvailable = true;
                lastOptions = options;
                SetProblem(null);
            }
        }
        catch (Exception error)
        {
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                SetProblem(string.IsNullOrEmpty(error.Message) ? client.LastError : error.Message);
            }
        }
        finally
        {
            inFlightKinds.Remove(kind);
            ApplyServiceState();
        }
    }

    async Task SetEventLogAsync(bool on)
    {
        long version = ++requestVersion;
        eventLogInFlight = true;
        ApplyServiceState();
        try
        {
            var options = await NetworkOptions.SetAsync(client, new { event_log = on }, CancellationToken.None);
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                serviceAvailable = true;
                lastOptions = options;
                SetProblem(null);
            }
        }
        catch (Exception error)
        {
            if (version >= appliedVersion)
            {
                appliedVersion = version;
                SetProblem(string.IsNullOrEmpty(error.Message) ? client.LastError : error.Message);
            }
        }
        finally
        {
            eventLogInFlight = false;
            ApplyServiceState();
        }
    }

    async Task SetSuspiciousListAsync(bool on)
    {
        var prefs = NetworkPrefs.Shared;
        if (on)
        {
            SuspiciousList.ForgetFailure();
            prefs.SuspiciousChecked = 0;
            prefs.SuspiciousList = true;
            prefs.Save();
            return;
        }
        prefs.SuspiciousList = false;
        prefs.SuspiciousChecked = 0;
        prefs.Save();
        string problem = await SuspiciousList.RemoveAsync(client, CancellationToken.None);
        if (!string.IsNullOrEmpty(problem)) SetProblem(problem);
    }

    void SaveNotify(string kind, bool on)
    {
        if (filling) return;
        var prefs = NetworkPrefs.Shared;
        if (on) prefs.Notify.Add(kind);
        else prefs.Notify.Remove(kind);
        prefs.Save();
    }

    void CommitPlanLimit()
    {
        if (filling) return;
        string raw = planLimitBox.Text?.Trim() ?? "";
        if (!double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out double value)
            || !double.IsFinite(value) || value <= 0 || value > 1_000_000)
        {
            planLimitInvalid = true;
            planLimitError.Visibility = Visibility.Visible;
            return;
        }
        planLimitInvalid = false;
        planLimitError.Visibility = Visibility.Collapsed;
        var prefs = NetworkPrefs.Shared;
        if (prefs.Plan.LimitGb == value) return;
        prefs.Plan.LimitGb = value;
        prefs.Plan.Warned75 = null;
        prefs.Plan.Warned100 = null;
        prefs.Save();
    }

    void ApplyServiceState()
    {
        filling = true;
        try
        {
            bool anyKindOn = false;
            foreach (var (id, row) in kindRows)
            {
                bool on = lastOptions != null && lastOptions.Alerts.Contains(id);
                if (on) anyKindOn = true;
                row.Switch.IsChecked = on;
                row.Switch.IsEnabled = serviceAvailable && !inFlightKinds.Contains(id);
                row.Details.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

                string prob = lastOptions != null && lastOptions.Problems.TryGetValue(id, out string text) ? text : null;
                row.Problem.Text = prob ?? "";
                row.Problem.Visibility = string.IsNullOrEmpty(prob) ? Visibility.Collapsed : Visibility.Visible;
            }

            if (lastOptions?.Suspicious is { } s)
            {
                suspiciousInfo.Text = $"{s.Name}, {s.Date}: {s.Ranges:N0} address ranges";
                suspiciousInfo.Visibility = Visibility.Visible;
            }
            else
            {
                suspiciousInfo.Text = "";
                suspiciousInfo.Visibility = Visibility.Collapsed;
            }

            eventLogBox.IsChecked = lastOptions?.EventLog == true;
            eventLogBox.IsEnabled = serviceAvailable && !eventLogInFlight;
            eventLogBox.Visibility = anyKindOn ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { filling = false; }
    }

    void ApplyPrefs()
    {
        filling = true;
        try
        {
            var prefs = NetworkPrefs.Shared;
            foreach (var (id, row) in kindRows)
                row.Notify.IsChecked = prefs.Notify.Contains(id);

            scanMinutesCombo.SelectedItem = scanMinutesCombo.Items.OfType<Choice<int>>().FirstOrDefault(c => c.Value == prefs.ScanMinutes);
            scanParallelCombo.SelectedItem = scanParallelCombo.Items.OfType<Choice<int>>().FirstOrDefault(c => c.Value == prefs.ScanParallel);
            onlyUnknownBox.IsChecked = prefs.OnlyUnknownDevices;
            suspiciousListBox.IsChecked = prefs.SuspiciousList;

            planOnBox.IsChecked = prefs.Plan.On;
            planDetails.Visibility = prefs.Plan.On ? Visibility.Visible : Visibility.Collapsed;
            if (!planLimitInvalid)
            {
                planLimitBox.Text = prefs.Plan.LimitGb.ToString("G", CultureInfo.CurrentCulture);
                planLimitError.Visibility = Visibility.Collapsed;
            }
            int day = Math.Clamp(prefs.Plan.StartDay, 1, 31);
            planDayCombo.SelectedItem = planDayCombo.Items.OfType<Choice<int>>().FirstOrDefault(c => c.Value == day);
            countUploadBox.IsChecked = prefs.Plan.CountUpload;
            countLanBox.IsChecked = prefs.Plan.CountLan;
            countTailscaleBox.IsChecked = prefs.Plan.CountTailscale;
            whileAwayBox.IsChecked = prefs.WhileAway;
        }
        finally { filling = false; }
    }

    void SetProblem(string text)
    {
        problemText.Text = text ?? "";
        problemText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    static string FormatMinutes(int minutes) =>
        minutes < 60 ? $"{minutes} minutes"
        : minutes == 60 ? "1 hour"
        : minutes < 1440 ? $"{minutes / 60} hours"
        : "1 day";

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
    internal IReadOnlyDictionary<string, CheckBox> KindSwitchesForVerification =>
        kindRows.ToDictionary(p => p.Key, p => p.Value.Switch, StringComparer.Ordinal);
    internal CheckBox NotifyBoxForVerification(string kind) => kindRows[kind].Notify;
    internal FrameworkElement KindDetailsForVerification(string kind) => kindRows[kind].Details;
    internal CheckBox EventLogSwitchForVerification => eventLogBox;
    internal string ProblemTextForVerification => problemText.Visibility == Visibility.Visible ? problemText.Text : "";
    internal CheckBox PlanOnSwitchForVerification => planOnBox;
    internal TextBox PlanLimitBoxForVerification => planLimitBox;
    internal bool PlanLimitErrorShownForVerification => planLimitError.Visibility == Visibility.Visible;
    internal CheckBox WhileAwaySwitchForVerification => whileAwayBox;
    internal Task PendingWorkForVerification => pendingWork;
    internal void CommitPlanLimitForVerification() => CommitPlanLimit();
#endif
}
