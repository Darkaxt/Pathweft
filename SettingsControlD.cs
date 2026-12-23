using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// CTRLD-01: Settings > Services > Control D. The API token (Read or Write) goes only to Windows Credential Manager;
// the box is cleared after Save. Check reads the account and its endpoints and shows them as chips.
public partial class SettingsWindow
{
    internal static readonly int[] ControlDDayChoices = { 1, 3, 7, 14, 30 };
    bool controlDShowing;
    internal Task ControlDCheckWork = Task.CompletedTask;

    void ShowControlD()
    {
        controlDShowing = true;
        try
        {
            ControlDBox.IsChecked = Settings.ControlD;
            ControlDDaysBox.ItemsSource = ControlDDayChoices.Select(d => d == 1 ? "1 day" : $"{d} days").ToArray();
            ControlDDaysBox.SelectedIndex = Math.Max(0, Array.IndexOf(ControlDDayChoices, Settings.ControlDDays));
            ShowControlDAccount(ControlDCollector.CachedAccount(), null);
        }
        finally { controlDShowing = false; }
    }

    void ShowControlDAccount(ControlDAccount account, string failure)
    {
        bool token = ControlDApi.HasToken;
        ControlDRemove.IsEnabled = ControlDCheck.IsEnabled = token;
        var chips = new List<ServiceChip> { new(token ? "Token saved" : "No token", token ? ServiceBrush("NetworkAllowed") : ServiceBrush("RiskCaution")) };
        if (failure != null) chips.Add(new(failure, ServiceBrush("RiskHigh")));
        else if (account != null)
        {
            chips.Add(new("Analytics region: " + account.Instance, ServiceBrush("Accent")));
            chips.Add(new(account.Endpoints.Length == 1 ? "1 endpoint" : $"{account.Endpoints.Length:N0} endpoints", null));
        }
        ControlDChips.ItemsSource = chips;
        bool was = controlDShowing; controlDShowing = true;
        try
        {
            var endpoints = account?.Endpoints ?? [];
            ControlDEndpointBox.ItemsSource = endpoints;
            // PC-26: never silently select the first of several endpoints as this PC.
            var confirmed = endpoints.FirstOrDefault(e => e.Id == Settings.ControlDEndpoint) ?? (endpoints.Length == 1 ? endpoints[0] : null);
            ControlDEndpointBox.SelectedItem = confirmed;
            ControlDEndpointBox.IsEnabled = endpoints.Length > 1;
            if (endpoints.Length > 1 && confirmed == null)
            {
                chips.Add(new(ChooseEndpoint, ServiceBrush("RiskCaution")));
                ControlDChips.ItemsSource = chips;
            }
        }
        finally { controlDShowing = was; }
    }

    void ControlD_Click(object s, RoutedEventArgs e)
    {
        Settings.ControlD = ControlDBox.IsChecked == true;
        Settings.Save();
        ControlDCollector.Apply();
    }

    void ControlDSave_Click(object s, RoutedEventArgs e)
    {
        string token = ControlDToken.Password.Trim();
        ControlDToken.Clear();
        if (token.Length == 0) { ShowControlDAccount(null, "Paste a token first"); return; }
        try { ControlDApi.SaveToken(token); }
        catch (System.ComponentModel.Win32Exception error) { ShowControlDAccount(null, "Credential Manager refused it: " + error.Message); return; }
        ControlDCheckWork = CheckControlD();
    }

    void ControlDRemove_Click(object s, RoutedEventArgs e)
    {
        try { ControlDApi.RemoveToken(); }
        catch (System.ComponentModel.Win32Exception error) { ShowControlDAccount(null, "Credential Manager refused it: " + error.Message); return; }
        ShowControlDAccount(null, null);
        ControlDCollector.Apply();
    }

    void ControlDCheck_Click(object s, RoutedEventArgs e) => ControlDCheckWork = CheckControlD();

    async Task CheckControlD()
    {
        var token = ControlDApi.Token();
        if (token == null) { ShowControlDAccount(null, null); return; }
        ControlDCheck.IsEnabled = false;
        ControlDChips.ItemsSource = new[] { new ServiceChip("Checking…", ServiceBrush("Accent")) };
        try
        {
            var account = await ControlDApi.Account(token, CancellationToken.None);
            ControlDCollector.StoreAccount(account);
            ShowControlDAccount(account, null);
        }
        catch (ControlDException error) { ShowControlDAccount(null, error.Message); }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException) { ShowControlDAccount(null, error.Message); }
        ControlDCollector.Apply();
    }

    const string ChooseEndpoint = "Choose which endpoint is this PC";
    void ControlDEndpoint_Changed(object s, SelectionChangedEventArgs e)
    {
        if (controlDShowing || ControlDEndpointBox.SelectedItem is not ControlDEndpoint endpoint || endpoint.Id == Settings.ControlDEndpoint) return;
        Settings.ControlDEndpoint = endpoint.Id; Settings.Save(); ControlDCollector.Apply();
        ControlDChips.ItemsSource = (ControlDChips.ItemsSource as IEnumerable<ServiceChip> ?? []).Where(c => c.Text != ChooseEndpoint).ToArray(); // answered
    }

    void ControlDDays_Changed(object s, SelectionChangedEventArgs e)
    {
        if (controlDShowing || ControlDDaysBox.SelectedIndex < 0) return;
        Settings.ControlDDays = ControlDDayChoices[ControlDDaysBox.SelectedIndex]; Settings.Save(); ControlDCollector.Apply();
    }

#if DEBUG
    internal string[] ControlDChipsForVerification => (ControlDChips.ItemsSource as IEnumerable<ServiceChip> ?? []).Select(c => c.Text).ToArray();
    internal void ShowControlDSectionForVerification() => ControlDBox.BringIntoView();
    internal string[] ControlDEndpointsForVerification => (ControlDEndpointBox.ItemsSource as ControlDEndpoint[] ?? []).Select(x => x.Name).ToArray();
    internal void ControlDSaveForVerification(string token) { ControlDToken.Password = token; ControlDSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
    internal void ControlDRemoveForVerification() => ControlDRemove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal string ControlDTokenBoxForVerification => ControlDToken.Password;
    internal void ControlDToggleForVerification(bool on) { ControlDBox.IsChecked = on; ControlDBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
#endif
}
