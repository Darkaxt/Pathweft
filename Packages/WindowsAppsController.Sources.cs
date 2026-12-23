using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// The filter pane's managers and sources tree and the automatic-updates line (split from WindowsAppsController.cs,
// audit issue 143).
internal sealed partial class WindowsAppsController
{
    // MAINT-109: the automatic updates' line, and their exceptions in the banner once the lists are loaded.
    void ShowAutoUpdate()
    {
        autoUpdateSummary.Text = PackageAutoUpdate.Summary();
        autoWarnings = Settings.PackagesAutoUpdate ? PackageAutoUpdate.Exceptions() : [];
        if (IsLoaded) RenderCurrentTab();
    }
    string[] autoWarnings = [];
    internal string AutoUpdateSummaryForVerification => autoUpdateSummary.Text;

    void BuildSourcesTree()
    {
        sourcesPanel.Children.Clear();
        sourceTreeBoxes.Clear();
        searchInChecks.Children.Clear();
        searchInBoxes.Clear();

        foreach (var status in Statuses)
        {
            string stateText = status.State switch
            {
                PackageManagerState.Ready => string.IsNullOrWhiteSpace(status.Version) ? "Ready" : $"Ready · {status.Version}",
                PackageManagerState.Disabled => "Disabled",
                _ => "Not found",
            };

            // Two-column row: column 0 has manager name + muted state/version line; column 1 has the Settings-style enable toggle.
            var mgrRow = new Grid { Margin = new(0, 5, 0, 2) };
            mgrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mgrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labelStack.Children.Add(new TextBlock
            {
                Text = status.DisplayName,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var stateLine = new TextBlock
            {
                Text = stateText,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new(0, 1, 0, 0),
            };
            stateLine.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
            labelStack.Children.Add(stateLine);

            var parentCheck = new CheckBox
            {
                Content = labelStack,
                IsChecked = true,
                IsThreeState = true,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"{status.DisplayName} — {stateText}",
            };
            sourceTreeBoxes[status.Id.ToString()] = parentCheck;

            var enableToggle = new CheckBox
            {
                IsChecked = status.State != PackageManagerState.Disabled,
                ToolTip = $"Enable {status.DisplayName} ({stateText})",
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new(8, 2, 0, 0),
            };
            AutomationProperties.SetName(enableToggle, $"Enable {status.DisplayName}");
            var stCapture = status;
            enableToggle.Click += (_, _) =>
            {
                PackageEngine.SetManagerEnabled(stCapture.Id, enableToggle.IsChecked == true);
                _ = ReloadAfterEnableToggleAsync();
            };

            var childPanel = new StackPanel { Margin = new(22, 0, 0, 4) };
            var childChecks = new List<CheckBox>();
            var sources = status.SourceList.Concat(InstalledEntries.Concat(UpdateEntries).Concat(DiscoverEntries).Where(e => e.Manager == status.Id && e.Source.Length > 0).Select(e => e.Source))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string src in sources)
            {
                var cb = new CheckBox { Content = src, IsChecked = true, Margin = new(0, 1, 0, 1) };
                string key = $"{status.Id}:{src}";
                sourceTreeBoxes[key] = cb;
                childChecks.Add(cb);
                cb.Click += (_, _) =>
                {
                    if (updatingChecks) return;
                    updatingChecks = true;
                    bool allOn = childChecks.All(c => c.IsChecked == true);
                    bool allOff = childChecks.All(c => c.IsChecked == false);
                    parentCheck.IsChecked = allOn ? true : allOff ? false : null;
                    updatingChecks = false;
                    ApplyViewFilter();
                };
                childPanel.Children.Add(cb);
            }

            parentCheck.Click += (_, _) =>
            {
                if (updatingChecks) return;
                bool target = parentCheck.IsChecked == true;
                updatingChecks = true;
                foreach (var cb in childChecks) cb.IsChecked = target;
                updatingChecks = false;
                ApplyViewFilter();
            };

            Grid.SetColumn(parentCheck, 0);
            Grid.SetColumn(enableToggle, 1);
            mgrRow.Children.Add(parentCheck);
            mgrRow.Children.Add(enableToggle);
            sourcesPanel.Children.Add(mgrRow);
            if (childChecks.Count > 0) sourcesPanel.Children.Add(childPanel);

            if (status.State == PackageManagerState.Ready)
            {
                var si = new CheckBox { Content = status.DisplayName, IsChecked = true, Margin = new(0, 2, 8, 2) };
                searchInBoxes[status.Id] = si;
                searchInChecks.Children.Add(si);
            }
        }
    }

    async Task ReloadAfterEnableToggleAsync()
    {
        try
        {
            var token = hostToken;
            var s47b = await Task.Run(() => MaintenanceApps.Read(token), token);
            await LoadAllAsync(s47b, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowRefreshFailure(ex); }
    }

    void SetAllSourcesChecked(bool value)
    {
        updatingChecks = true;
        foreach (var cb in sourceTreeBoxes.Values) cb.IsChecked = value;
        updatingChecks = false;
        ApplyViewFilter();
    }
}
