// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Controllers/WindowsPowerPlanController.cs.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FileExplorer.Thermals;

namespace FileExplorer.Tuning;

// TUNE-02: Settings, Laptop section for assigning a Windows power plan to each laptop mode and Custom preset.
internal sealed class ModePlansSection : StackPanel
{
    sealed record Choice(Guid Id, string Name);

    internal static Func<IPowerPlans> Source = () => new WindowsPowerPlans();

    readonly IPowerPlans plans;
    readonly Func<PlanSettingsData> readSettings;
    readonly Action<PlanSettingsData> writeSettings;
    readonly StackPanel modeRows = new();
    readonly TextBlock missingNote = new() { FontSize = 11, Margin = new(0, 4, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    readonly Dictionary<string, ComboBox> modeCombos = new(StringComparer.OrdinalIgnoreCase);

#if DEBUG
    internal ComboBox ModeForVerification(string id) => modeCombos.GetValueOrDefault(id);
#endif

    string builtShape;
    bool filling;

    internal ModePlansSection(
        IPowerPlans plans = null,
        Func<PlanSettingsData> readSettings = null,
        Action<PlanSettingsData> writeSettings = null)
    {
        this.plans = plans ?? Source();
        this.readSettings = readSettings ?? PlanSettings.Read;
        this.writeSettings = writeSettings ?? PlanSettings.Write;

        Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetName(this, "Power plans");
        Children.Add(new TextBlock { Text = "Power plans", FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 6) });
        Children.Add(modeRows);
        missingNote.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Children.Add(missingNote);
    }

    internal void Update(string[] modes)
    {
        modes ??= [];
        string shape = string.Join(",", modes);
        if (shape != builtShape)
        {
            builtShape = shape;
            modeRows.Children.Clear();
            modeCombos.Clear();
            foreach (string modeId in modes)
            {
                string label = LaptopClient.ModeName(modeId);
                var combo = MakeCombo("Power plan in " + label);
                string captured = modeId;
                combo.SelectionChanged += (_, _) =>
                {
                    if (filling || combo.SelectedItem is not Choice c) return;
                    var current = readSettings() ?? new PlanSettingsData();
                    var assignment = c.Id == Guid.Empty ? null : new PlanAssignment(c.Id, c.Name);
                    Save(current.WithModePlan(captured, assignment));
                };
                modeCombos[modeId] = combo;
                modeRows.Children.Add(MakeRow(label, combo));
            }
        }

        var available = plans.List();
        var choices = BuildChoices(available);
        var settings = readSettings() ?? new PlanSettingsData();
        var missing = new List<string>();

        filling = true;
        try
        {
            foreach (var (modeId, combo) in modeCombos)
            {
                if (combo.IsDropDownOpen) continue;
                var assigned = settings.GetModePlan(modeId);
                Guid selectedId = Guid.Empty;
                if (assigned != null && assigned.PlanId != Guid.Empty)
                {
                    if (available.Any(p => p.Id == assigned.PlanId))
                        selectedId = assigned.PlanId;
                    else
                        missing.Add(string.IsNullOrWhiteSpace(assigned.PlanName) ? assigned.PlanId.ToString("D") : assigned.PlanName);
                }
                Fill(combo, choices, selectedId);
            }
        }
        finally { filling = false; }

        if (missing.Count > 0)
        {
            missingNote.Text = "Missing power plan: " + string.Join(", ", missing.Distinct(StringComparer.OrdinalIgnoreCase));
            missingNote.Visibility = Visibility.Visible;
        }
        else
        {
            missingNote.Text = "";
            missingNote.Visibility = Visibility.Collapsed;
        }
    }

    /// Creates a ThermalsChoice-style row for one Custom preset's power plan override.
    internal FrameworkElement CreatePresetPlanRow(string presetId)
    {
        var combo = MakeCombo("Power plan for this preset");
        var available = plans.List();
        var choices = BuildChoices(available);
        var settings = readSettings() ?? new PlanSettingsData();
        var assigned = settings.GetPresetPlan(presetId);
        Guid selectedId = assigned != null && available.Any(p => p.Id == assigned.PlanId) ? assigned.PlanId : Guid.Empty;

        filling = true;
        try { Fill(combo, choices, selectedId); }
        finally { filling = false; }

        combo.SelectionChanged += (_, _) =>
        {
            if (filling || combo.SelectedItem is not Choice c) return;
            var current = readSettings() ?? new PlanSettingsData();
            var assignment = c.Id == Guid.Empty ? null : new PlanAssignment(c.Id, c.Name);
            Save(current.WithPresetPlan(presetId, assignment));
        };
        return MakeRow("Power plan", combo);
    }

    internal void Forget(string presetId)
    {
        var current = readSettings();
        if (current?.GetPresetPlan(presetId) != null) Save(current.WithPresetPlan(presetId, null));
    }

    void Save(PlanSettingsData data)
    {
        try { writeSettings(data); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            missingNote.Text = ex.Message;
            missingNote.Visibility = Visibility.Visible;
            return;
        }
        Changed?.Invoke();
    }

    /// The helper sets the plans, so it starts with the first one chosen.
    internal event Action Changed;

    static Choice[] BuildChoices(IReadOnlyList<PowerPlanInfo> available)
    {
        var list = new List<Choice>(available.Count + 1) { new(Guid.Empty, "Leave as it is") };
        foreach (var p in available)
            list.Add(new Choice(p.Id, p.Name));
        return list.ToArray();
    }

    static ComboBox MakeCombo(string name)
    {
        var c = new ComboBox { DisplayMemberPath = "Name", Width = 160 };
        c.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(c, name);
        return c;
    }

    static Grid MakeRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    static void Fill(ComboBox combo, Choice[] wanted, Guid selectedId)
    {
        if (!combo.Items.Cast<Choice>().SequenceEqual(wanted))
        {
            combo.Items.Clear();
            foreach (var c in wanted) combo.Items.Add(c);
        }
        combo.SelectedItem = wanted.FirstOrDefault(c => c.Id == selectedId) ?? wanted[0];
    }
}
