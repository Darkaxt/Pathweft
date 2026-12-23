// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Controllers/WindowsPowerPlanController.cs.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer.Tuning;

// TUNE-01, TUNE-03: Performance, CPU card for Windows power plans and processor settings.
internal sealed class PowerPlanCard : Border
{
    sealed record PlanChoice(Guid Id, string Name);
    sealed record ValueChoice(uint Value, string Name);

    sealed record Snapshot(
        IReadOnlyList<PowerPlanInfo> Plans,
        Guid? ActiveId,
        IReadOnlyList<PowerSettingOption> BoostOptions,
        uint? BoostAc,
        uint? BoostDc,
        uint? MaxAc,
        uint? MaxDc,
        uint? EnergyAc,
        uint? EnergyDc,
        bool HasUndo);

    readonly Lazy<IPowerPlans> source;
    IPowerPlans plans => source.Value;
    readonly Func<PlanSettingsData> readSettings;
    readonly Action<PlanSettingsData> writeSettings;
    readonly Func<bool> hasBattery;

    readonly ComboBox planBox = MakeCombo("Windows power plan");
    readonly ComboBox boostAc = MakeCombo("Processor boost mode, plugged in");
    readonly ComboBox boostDc = MakeCombo("Processor boost mode, on battery");
    readonly ComboBox maxAc = MakeCombo("Maximum processor state, plugged in");
    readonly ComboBox maxDc = MakeCombo("Maximum processor state, on battery");
    readonly ComboBox energyAc = MakeCombo("Energy preference, plugged in");
    readonly ComboBox energyDc = MakeCombo("Energy preference, on battery");
    readonly Button undoButton = new() { Content = "Undo", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock statusText = new() { FontSize = 11, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    readonly Grid processorGrid = new() { Margin = new(0, 4, 0, 0) };
    // The process list stays in sight until the values are asked for; they stay open until Pathweft closes.
    static bool opened;
    readonly StackPanel processorRows = new() { Margin = new(0, 4, 0, 0) };
    readonly Button moreButton = new() { Margin = new(0, 0, 8, 0) };
    void ShowProcessor()
    {
        processorRows.Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
        moreButton.Content = opened ? "Processor settings ▾" : "Processor settings ▸";
    }

    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    Guid? activePlanId;
    bool filling;
    bool refreshing;
    bool activePage;

#if DEBUG
    internal string StatusTextForVerification => statusText.Text;
    internal bool UndoVisibleForVerification => undoButton.Visibility == Visibility.Visible;
    internal ComboBox PlanBoxForVerification => planBox;
    internal ComboBox MaxAcForVerification => maxAc;
    internal void OpenForVerification(bool open) { opened = open; ShowProcessor(); }
    internal Task UndoForVerification() => UndoAsync();
#endif

    internal PowerPlanCard(
        IPowerPlans pretend = null,
        Func<PlanSettingsData> readSettings = null,
        Action<PlanSettingsData> writeSettings = null,
        Func<bool> hasBattery = null)
    {
        source = new(() => pretend ?? ModePlansSection.Source());
        this.readSettings = readSettings ?? PlanSettings.Read;
        this.writeSettings = writeSettings ?? PlanSettings.Write;
        this.hasBattery = hasBattery ?? DetectBattery;

        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 6, 0, 8);
        Padding = new Thickness(12, 10, 12, 10);
        SetResourceReference(StyleProperty, "AuxiliaryCard");
        SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        undoButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(undoButton, "Undo processor changes for this power plan");

        planBox.SelectionChanged += async (_, _) =>
        {
            if (filling || planBox.SelectedItem is not PlanChoice choice || choice.Id == activePlanId) return;
            await ChangeAsync($"Windows refused to activate \"{choice.Name}\".", () => plans.Activate(choice.Id) && plans.Active == choice.Id);
        };

        HookValue(boostAc, ProcessorSettings.BoostMode, onBattery: false);
        HookValue(boostDc, ProcessorSettings.BoostMode, onBattery: true);
        HookValue(maxAc, ProcessorSettings.MaxProcessorState, onBattery: false);
        HookValue(maxDc, ProcessorSettings.MaxProcessorState, onBattery: true);
        HookValue(energyAc, ProcessorSettings.EnergyPreference, onBattery: false);
        HookValue(energyDc, ProcessorSettings.EnergyPreference, onBattery: true);
        undoButton.Click += async (_, _) => await UndoAsync();

        var root = new StackPanel();
        root.Children.Add(MakeChoiceRow("Power plan", planBox, moreButton));
        BuildProcessorGrid();
        processorRows.Children.Add(processorGrid);
        processorRows.Children.Add(undoButton);
        root.Children.Add(processorRows);
        moreButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        moreButton.Click += (_, _) => { opened = !opened; ShowProcessor(); };
        ShowProcessor();
        root.Children.Add(statusText);
        Child = root;

        pollTimer.Tick += (_, _) => _ = SafeRefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && activePage) StartPolling();
            else pollTimer.Stop();
        };
    }

    internal void SetActive(bool active)
    {
        activePage = active;
        if (active)
        {
            Visibility = Visibility.Visible;
            StartPolling();
            _ = SafeRefreshAsync();
        }
        else
        {
            pollTimer.Stop();
            Visibility = Visibility.Collapsed;
        }
    }

    void StartPolling()
    {
        if (!pollTimer.IsEnabled) pollTimer.Start();
    }

    async Task SafeRefreshAsync()
    {
        try { await RefreshAsync(); }
        catch { }
    }

    internal async Task RefreshAsync()
    {
        if (refreshing || AnyDropDownOpen()) return;
        refreshing = true;
        try
        {
            bool battery = hasBattery();
            var snap = await Task.Run(() => ReadSnapshot(battery));
            ApplySnapshot(snap, battery);
        }
        finally { refreshing = false; }
    }

    Snapshot ReadSnapshot(bool battery)
    {
        var list = plans.List();
        var active = plans.Active ?? list.FirstOrDefault(p => p.Active)?.Id;
        var boostOptions = plans.PossibleValues(ProcessorSettings.BoostMode);
        uint? bAc = null, bDc = null, mAc = null, mDc = null, eAc = null, eDc = null;
        if (active is Guid id)
        {
            bAc = plans.ReadProcessorValue(id, ProcessorSettings.BoostMode, false);
            mAc = plans.ReadProcessorValue(id, ProcessorSettings.MaxProcessorState, false);
            eAc = plans.ReadProcessorValue(id, ProcessorSettings.EnergyPreference, false);
            if (battery)
            {
                bDc = plans.ReadProcessorValue(id, ProcessorSettings.BoostMode, true);
                mDc = plans.ReadProcessorValue(id, ProcessorSettings.MaxProcessorState, true);
                eDc = plans.ReadProcessorValue(id, ProcessorSettings.EnergyPreference, true);
            }
        }
        bool hasUndo = active is Guid pid && readSettings()?.GetUndoBaseline(pid) != null;
        return new Snapshot(list, active, boostOptions, bAc, bDc, mAc, mDc, eAc, eDc, hasUndo);
    }

    void ApplySnapshot(Snapshot snap, bool battery)
    {
        filling = true;
        try
        {
            activePlanId = snap.ActiveId;
            UpdateBatteryColumnVisibility(battery);

            var planChoices = snap.Plans.Select(p => new PlanChoice(p.Id, p.Name)).ToArray();
            Fill(planBox, planChoices, c => c.Id == snap.ActiveId);

            var boostChoices = snap.BoostOptions.Select(o => new ValueChoice(o.Value, o.Name)).ToArray();
            FillValue(boostAc, boostChoices, snap.BoostAc);
            FillValue(maxAc, PercentChoices(5, snap.MaxAc), snap.MaxAc);
            FillValue(energyAc, PercentChoices(10, snap.EnergyAc), snap.EnergyAc);

            if (battery)
            {
                FillValue(boostDc, boostChoices, snap.BoostDc);
                FillValue(maxDc, PercentChoices(5, snap.MaxDc), snap.MaxDc);
                FillValue(energyDc, PercentChoices(10, snap.EnergyDc), snap.EnergyDc);
            }

            undoButton.Visibility = snap.HasUndo ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { filling = false; }
    }

    void HookValue(ComboBox box, Guid settingGuid, bool onBattery)
    {
        box.SelectionChanged += async (_, _) =>
        {
            if (filling || box.SelectedItem is not ValueChoice choice || activePlanId is not Guid planId) return;
            await WriteValueAsync(planId, settingGuid, onBattery, choice.Value);
        };
    }

    Task WriteValueAsync(Guid planId, Guid settingGuid, bool onBattery, uint value) => ChangeAsync("Windows refused that processor value.", () =>
    {
        var settings = readSettings() ?? new PlanSettingsData();
        if (settings.GetUndoBaseline(planId) == null) writeSettings(settings.WithUndoBaselineIfMissing(planId, Before(planId)));
        bool ok = true;
        foreach (var setting in ProcessorSettings.AllCores(settingGuid))
            if (plans.ReadProcessorValue(planId, setting, onBattery) != null) ok &= Set(planId, setting, onBattery, value);
        return ok;
    });

    async Task UndoAsync()
    {
        if (activePlanId is not Guid planId) return;
        await ChangeAsync("Windows refused to restore one or more processor values.", () =>
        {
            var settings = readSettings() ?? new PlanSettingsData();
            bool ok = true;
            foreach (var before in settings.GetUndoBaseline(planId) ?? []) ok &= Set(planId, before.Setting, before.Battery, before.Value);
            if (ok) writeSettings(settings.WithoutUndoBaseline(planId));
            return ok;
        });
    }

    async Task ChangeAsync(string refused, Func<bool> change)
    {
        SetStatus(null);
        try { if (!await Task.Run(change)) SetStatus(refused); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { SetStatus(ex.Message); } // without the values to go back to, nothing is written
        await SafeRefreshAsync();
    }

    bool Set(Guid planId, Guid setting, bool onBattery, uint value) =>
        plans.WriteProcessorValue(planId, setting, onBattery, value) && plans.ReadProcessorValue(planId, setting, onBattery) == value;

    ProcessorValue[] Before(Guid planId) =>
        [.. from setting in ProcessorSettings.All
            from battery in new[] { false, true }
            let value = plans.ReadProcessorValue(planId, setting, battery)
            where value != null
            select new ProcessorValue(setting, battery, value.Value)];

    void BuildProcessorGrid()
    {
        processorGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1.4, GridUnitType.Star) });
        for (int i = 0; i < 2; i++) processorGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 168 });
        for (int i = 0; i < 4; i++)
            processorGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });

        AddCell(new TextBlock { Text = "Plugged in", FontSize = 11, Margin = new(8, 0, 0, 4) }, 0, 1, muted: true);
        AddCell(new TextBlock { Text = "On battery", FontSize = 11, Margin = new(8, 0, 0, 4), Tag = "dc" }, 0, 2, muted: true);

        AddRow(1, "Boost", boostAc, boostDc, "How far the processor may go above its base speed");
        AddRow(2, "Maximum processor state", maxAc, maxDc, "The highest speed allowed, as a share of the full one, for every kind of core");
        AddRow(3, "Energy preference", energyAc, energyDc, "0% favours speed, 100% favours saving energy");
    }

    void AddRow(int row, string label, ComboBox ac, ComboBox dc, string tip)
    {
        AddCell(new TextBlock { Text = label, ToolTip = tip, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 2, 4, 4) }, row, 0);
        ac.Width = dc.Width = double.NaN;
        ac.Margin = dc.Margin = new(8, 2, 0, 4);
        dc.Tag = "dc";
        AddCell(ac, row, 1);
        AddCell(dc, row, 2);
    }

    void AddCell(FrameworkElement element, int row, int col, bool muted = false)
    {
        if (muted && element is TextBlock tb)
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetRow(element, row);
        Grid.SetColumn(element, col);
        processorGrid.Children.Add(element);
    }

    void UpdateBatteryColumnVisibility(bool battery)
    {
        var vis = battery ? Visibility.Visible : Visibility.Collapsed;
        processorGrid.ColumnDefinitions[2].Width = new GridLength(battery ? 1 : 0, GridUnitType.Star);
        foreach (UIElement child in processorGrid.Children)
            if (child is FrameworkElement fe && Equals(fe.Tag, "dc"))
                fe.Visibility = vis;
    }

    void SetStatus(string message)
    {
        statusText.Text = message ?? "";
        statusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    bool AnyDropDownOpen() =>
        planBox.IsDropDownOpen || boostAc.IsDropDownOpen || boostDc.IsDropDownOpen
        || maxAc.IsDropDownOpen || maxDc.IsDropDownOpen || energyAc.IsDropDownOpen || energyDc.IsDropDownOpen;

    static ComboBox MakeCombo(string name)
    {
        var c = new ComboBox { DisplayMemberPath = "Name", Width = 160 };
        c.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(c, name);
        return c;
    }

    static Grid MakeChoiceRow(string label, FrameworkElement control, FrameworkElement beside)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(beside, 1);
        row.Children.Add(beside);
        Grid.SetColumn(control, 2);
        row.Children.Add(control);
        return row;
    }

    static ValueChoice[] PercentChoices(uint step, uint? current)
    {
        var list = new List<ValueChoice>();
        for (uint v = 0; v <= 100; v += step)
            list.Add(new ValueChoice(v, v + "%"));
        if (current is uint c && list.All(x => x.Value != c))
            list.Add(new ValueChoice(c, c + "%"));
        list.Sort((a, b) => a.Value.CompareTo(b.Value));
        return list.ToArray();
    }

    static void FillValue(ComboBox combo, ValueChoice[] choices, uint? selected)
    {
        combo.IsEnabled = selected.HasValue && choices.Length > 0;
        Fill(combo, choices, c => selected.HasValue && c.Value == selected.Value);
    }

    static void Fill<T>(ComboBox combo, T[] wanted, Func<T, bool> isSelected)
    {
        if (!combo.Items.Cast<T>().SequenceEqual(wanted))
        {
            combo.Items.Clear();
            foreach (var item in wanted) combo.Items.Add(item);
        }
        combo.SelectedItem = wanted.FirstOrDefault(isSelected);
    }

    static bool DetectBattery() =>
        System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;
}
