// KEY-01 (docs/TOOLKIT.md): "Special keys" section on Settings, Laptop. Shown only when the laptop's firmware reports
// LENOVO_UTILITY_EVENT. Never starts the helper's reader loop inside the window process; only writes specialkeys.json
// and starts the helper if it is not yet running.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Windows/Settings/KeyDiscoveryWindow.xaml.cs, SpecialKeyDetailWindow.xaml.cs.
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

internal sealed partial class LaptopView
{
    static readonly int[] DefaultSpecialKeys = [SpecialKeys.FnR, SpecialKeys.FnPrtSc, SpecialKeys.FnF4, SpecialKeys.FnF8];

    readonly CheckBox specialKeysOn = new() { Content = "Handle special laptop keys", Margin = new(0, 3, 0, 5) };
    readonly TextBlock specialKeysHotkeysNote = new() { Text = "Lenovo Hotkeys is running; Pathweft leaves special keys alone while it runs.", TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly StackPanel specialKeysList = new() { Margin = new(0, 4, 0, 6) };
    readonly Button addSpecialKeyBtn = new() { Content = "Add key", Padding = new(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left };
    StackPanel specialKeysSection;
    CancellationTokenSource discoverCancel;

    void BuildSpecialKeys()
    {
        AutomationProperties.SetName(specialKeysOn, "Handle special laptop keys");
        specialKeysHotkeysNote.SetResourceReference(TextBlock.StyleProperty, "Hint");
        addSpecialKeyBtn.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(addSpecialKeyBtn, "Add special key");

        specialKeysOn.Click += (_, _) =>
        {
            bool on = specialKeysOn.IsChecked == true;
            var cur = SpecialKeyStore.Read();
            SpecialKeyStore.Write(cur with { On = on });
            if (on && !Agent.IsReady)
                _ = Agent.ApplyAsync(Environment.ProcessPath);
            RefreshSpecialKeys();
        };

        addSpecialKeyBtn.Click += async (_, _) =>
        {
            if (discoverCancel != null)
            {
                discoverCancel.Cancel();
                return;
            }
            discoverCancel = new CancellationTokenSource();
            addSpecialKeyBtn.Content = "Press a special key... (Cancel)";
            int? code = await SpecialKeys.DiscoverNextAsync(discoverCancel.Token);
            discoverCancel?.Dispose();
            discoverCancel = null;
            addSpecialKeyBtn.Content = "Add key";
            if (code is int k)
            {
                var cur = SpecialKeyStore.Read();
                if (cur.Keys.All(b => b.Key != k))
                    SpecialKeyStore.Write(cur with { Keys = [.. cur.Keys, new SpecialKeyBinding(k)] });
                RefreshSpecialKeys();
            }
        };

        var panel = new StackPanel();
        panel.Children.Add(specialKeysOn);
        panel.Children.Add(specialKeysHotkeysNote);
        panel.Children.Add(specialKeysList);
        panel.Children.Add(addSpecialKeyBtn);
        specialKeysSection = Section("Special keys", panel);
        specialKeysSection.Visibility = Visibility.Collapsed;
        page.Children.Add(specialKeysSection);

        Unloaded += (_, _) => discoverCancel?.Cancel();
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) discoverCancel?.Cancel(); };
        _ = CheckSpecialKeysSupportedAsync();
    }

    async Task CheckSpecialKeysSupportedAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        bool supported = await SpecialKeys.IsSupportedAsync(cts.Token);
        await Dispatcher.InvokeAsync(() =>
        {
            specialKeysSection.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
            if (supported) RefreshSpecialKeys();
        });
    }

    void RefreshSpecialKeys()
    {
        var store = SpecialKeyStore.Read();
        specialKeysOn.IsChecked = store.On;
        if (!store.On) discoverCancel?.Cancel();
        specialKeysList.Visibility = addSpecialKeyBtn.Visibility = store.On ? Visibility.Visible : Visibility.Collapsed;
        _ = Task.Run(SpecialKeys.IsLenovoHotkeysRunning).ContinueWith(t =>
            Dispatcher.BeginInvoke(() => specialKeysHotkeysNote.Visibility = t.Status == TaskStatus.RanToCompletion && t.Result ? Visibility.Visible : Visibility.Collapsed));

        specialKeysList.Children.Clear();
        var automations = Automations.AutomationStore.Read().Items;
        var automationIds = new HashSet<string>(automations.Select(a => "automation:" + a.Id), StringComparer.Ordinal);

        // Always show the 4 usual keys from the start, plus any user-added keys.
        var byKey = store.Keys.ToDictionary(b => b.Key);
        var displayed = new List<(SpecialKeyBinding Binding, bool Removable)>();
        foreach (int dk in DefaultSpecialKeys)
            displayed.Add((byKey.TryGetValue(dk, out var b) ? b : new SpecialKeyBinding(dk), false));
        foreach (var b in store.Keys)
            if (!DefaultSpecialKeys.Contains(b.Key))
                displayed.Add((b, true));

        foreach (var (binding, removable) in displayed)
        {
            string defText = SpecialKeys.DefaultDescription(binding.Key);
            var singleChoices = new List<Choice> { new("", defText == "Nothing" ? "Default" : $"Default ({defText})"), new("none", "Nothing") };
            var doubleChoices = new List<Choice> { new("none", "Nothing") };
            foreach (var a in automations)
            {
                singleChoices.Add(new("automation:" + a.Id, a.Name));
                doubleChoices.Add(new("automation:" + a.Id, a.Name));
            }
            string singleSel = binding.Single ?? "";
            string doubleSel = string.IsNullOrEmpty(binding.Double) ? "none" : binding.Double;
            if (singleSel.StartsWith("automation:", StringComparison.Ordinal) && !automationIds.Contains(singleSel))
                singleChoices.Add(new(singleSel, "Missing automation"));
            if (doubleSel.StartsWith("automation:", StringComparison.Ordinal) && !automationIds.Contains(doubleSel))
                doubleChoices.Add(new(doubleSel, "Missing automation"));

            var row = new Grid { Margin = new(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var label = new TextBlock { Text = SpecialKeys.KeyName(binding.Key), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
            var singleCombo = Combo("Single press for " + SpecialKeys.KeyName(binding.Key));
            singleCombo.Width = 225;
            singleCombo.Margin = new(0, 0, 6, 0);
            Fill(singleCombo, singleChoices, singleSel);
            singleCombo.SelectionChanged += (_, _) =>
            {
                if (singleCombo.SelectedItem is Choice c) SaveBinding(binding.Key, c.Id, null, changeSingle: true);
            };

            var doubleCombo = Combo("Double press for " + SpecialKeys.KeyName(binding.Key));
            doubleCombo.Width = 130;
            doubleCombo.Margin = new(0, 0, 6, 0);
            Fill(doubleCombo, doubleChoices, doubleSel);
            doubleCombo.SelectionChanged += (_, _) =>
            {
                if (doubleCombo.SelectedItem is Choice c) SaveBinding(binding.Key, null, c.Id, changeSingle: false);
            };

            row.Children.Add(label);
            Grid.SetColumn(singleCombo, 1); row.Children.Add(singleCombo);
            Grid.SetColumn(doubleCombo, 2); row.Children.Add(doubleCombo);
            if (removable)
            {
                var remove = new Button { Content = "Remove", Padding = new(8, 3, 8, 3) };
                remove.SetResourceReference(StyleProperty, "Tab");
                remove.Click += (_, _) =>
                {
                    var cur = SpecialKeyStore.Read();
                    SpecialKeyStore.Write(cur with { Keys = cur.Keys.Where(b => b.Key != binding.Key).ToArray() });
                    RefreshSpecialKeys();
                };
                Grid.SetColumn(remove, 3); row.Children.Add(remove);
            }
            specialKeysList.Children.Add(row);
        }
    }

    static void SaveBinding(int key, string single, string dbl, bool changeSingle)
    {
        var cur = SpecialKeyStore.Read();
        var list = cur.Keys.ToList();
        int idx = list.FindIndex(b => b.Key == key);
        if (idx >= 0)
            list[idx] = changeSingle ? list[idx] with { Single = single } : list[idx] with { Double = dbl };
        else
            list.Add(changeSingle ? new SpecialKeyBinding(key, Single: single) : new SpecialKeyBinding(key, Double: dbl));
        SpecialKeyStore.Write(cur with { Keys = [.. list] });
    }
}
