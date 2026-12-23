// KEY-01 (docs/TOOLKIT.md): "Special keys" section on Settings, Laptop.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Windows/Settings/KeyDiscoveryWindow.xaml.cs, SpecialKeyDetailWindow.xaml.cs.
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer.Thermals;

internal sealed partial class LaptopView
{
    readonly CheckBox specialKeysOn = new() { Content = "Handle special laptop keys", Margin = new(0, 3, 0, 5) };
    readonly TextBlock specialKeysHotkeysNote = new() { Text = "Lenovo Hotkeys is running; Pathweft leaves special keys alone while it runs.", TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
    readonly StackPanel specialKeysList = new() { Margin = new(0, 4, 0, 6) };
    readonly Button addSpecialKeyBtn = new() { Content = "Add key", Padding = new(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left };
    CancellationTokenSource discoverCancel;

    void BuildSpecialKeys()
    {
        AutomationProperties.SetName(specialKeysOn, "Handle special laptop keys");
        specialKeysHotkeysNote.SetResourceReference(TextBlock.StyleProperty, "Hint");
        addSpecialKeyBtn.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(addSpecialKeyBtn, "Add special key");

        specialKeysOn.Click += (_, _) =>
        {
            var cur = SpecialKeyStore.Read();
            SpecialKeyStore.Write(cur with { On = specialKeysOn.IsChecked == true });
            SpecialKeys.SyncLoop();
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
            discoverCancel.Dispose();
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
        page.Children.Add(Section("Special keys", panel));
        RefreshSpecialKeys();
    }

    void RefreshSpecialKeys()
    {
        var store = SpecialKeyStore.Read();
        specialKeysOn.IsChecked = store.On;
        specialKeysHotkeysNote.Visibility = SpecialKeys.IsLenovoHotkeysRunning() ? Visibility.Visible : Visibility.Collapsed;
        specialKeysList.Children.Clear();

        var automations = Automations.AutomationStore.Read().Items;
        var singleChoices = new List<Choice> { new("", "Default"), new("none", "Nothing") };
        var doubleChoices = new List<Choice> { new("none", "Nothing") };
        foreach (var a in automations)
        {
            singleChoices.Add(new("automation:" + a.Id, a.Name));
            doubleChoices.Add(new("automation:" + a.Id, a.Name));
        }

        foreach (var binding in store.Keys)
        {
            var row = new Grid { Margin = new(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var label = new TextBlock { Text = SpecialKeys.KeyName(binding.Key), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
            var singleCombo = Combo("Single press for " + SpecialKeys.KeyName(binding.Key));
            singleCombo.Width = 130;
            singleCombo.Margin = new(0, 0, 6, 0);
            Fill(singleCombo, singleChoices, binding.Single ?? "");
            singleCombo.SelectionChanged += (_, _) =>
            {
                if (singleCombo.SelectedItem is Choice c) SaveBinding(binding.Key, c.Id, null, changeSingle: true);
            };

            var doubleCombo = Combo("Double press for " + SpecialKeys.KeyName(binding.Key));
            doubleCombo.Width = 130;
            doubleCombo.Margin = new(0, 0, 6, 0);
            Fill(doubleCombo, doubleChoices, string.IsNullOrEmpty(binding.Double) ? "none" : binding.Double);
            doubleCombo.SelectionChanged += (_, _) =>
            {
                if (doubleCombo.SelectedItem is Choice c) SaveBinding(binding.Key, null, c.Id, changeSingle: false);
            };

            var remove = new Button { Content = "Remove", Padding = new(8, 3, 8, 3) };
            remove.SetResourceReference(StyleProperty, "Tab");
            remove.Click += (_, _) =>
            {
                var cur = SpecialKeyStore.Read();
                SpecialKeyStore.Write(cur with { Keys = cur.Keys.Where(b => b.Key != binding.Key).ToArray() });
                RefreshSpecialKeys();
            };

            row.Children.Add(label);
            Grid.SetColumn(singleCombo, 1); row.Children.Add(singleCombo);
            Grid.SetColumn(doubleCombo, 2); row.Children.Add(doubleCombo);
            Grid.SetColumn(remove, 3); row.Children.Add(remove);
            specialKeysList.Children.Add(row);
        }
    }

    static void SaveBinding(int key, string single, string dbl, bool changeSingle)
    {
        var cur = SpecialKeyStore.Read();
        var updated = cur.Keys.Select(b => b.Key != key ? b : changeSingle ? b with { Single = single } : b with { Double = dbl }).ToArray();
        SpecialKeyStore.Write(cur with { Keys = updated });
    }
}
