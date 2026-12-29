using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// MEGA-R1, MEGA-R7 to MEGA-R9 (docs/DOWNLOADS-MEGA.md): the account and the four settings.
internal sealed partial class DownloadsSettingsView
{
    TextBlock megaAccount, megaState;
    Button megaCheck;
    DockPanel megaCodeRow;
    TextBox megaCode, megaMinutes;
    CheckBox megaAllWait, megaLargeNeedPaid;
    ComboBox megaDamaged;
    SiteAccount megaAnswer;
    string megaAnswerRevision;
    int megaCheckSeq;
    bool megaAsking;

    void BuildMegaSection()
    {
        SectionHeading("Mega");
        var account = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        megaCheck = new Button { Content = "Check", Margin = new Thickness(6, 0, 0, 0) };
        megaCheck.Does("settings.do=check_sign_ins").SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(megaCheck, "Check the Mega account");
        megaCheck.Click += (_, _) => _ = CheckMegaAsync();
        DockPanel.SetDock(megaCheck, Dock.Right);
        account.Children.Add(megaCheck);
        account.Children.Add(megaAccount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        optionsPanel.Children.Add(account);

        megaState = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(megaState, "Mega account");
        optionsPanel.Children.Add(megaState);

        megaCodeRow = new DockPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
        var send = new Button { Content = "Sign in", Margin = new Thickness(6, 0, 0, 0) };
        send.Does("owner:sign_in_code").SetResourceReference(StyleProperty, "Tab");
        send.Click += (_, _) => SendMegaCode();
        megaCode = new TextBox { Tag = "Code from your authenticator app", MaxLength = 12, VerticalContentAlignment = VerticalAlignment.Center }.Does("owner:sign_in_code");
        megaCode.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(megaCode, "Code from your authenticator app");
        megaCode.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; SendMegaCode(); } };
        DockPanel.SetDock(send, Dock.Right);
        megaCodeRow.Children.Add(send);
        megaCodeRow.Children.Add(megaCode);
        optionsPanel.Children.Add(megaCodeRow);

        CheckBox Switch(string text, string id)
        {
            var box = new CheckBox { Content = text, Margin = new Thickness(0, 2, 0, 4) }.Sets(id);
            AutomationProperties.SetName(box, text);
            box.Click += (_, _) => SaveMega();
            optionsPanel.Children.Add(box);
            return box;
        }
        megaAllWait = Switch("At the transfer limit, all files of Mega wait", "mega.allWait");
        megaLargeNeedPaid = Switch("Start files over 5 GB only with a paid account", "mega.largeNeedPaid");
        megaMinutes = MakeTextBox("Keep a folder's list (minutes)", "5", _ => SaveMega(), "0 to 60; 0 asks Mega each time").Sets("mega.folderMinutes");
        LabeledRow("Keep a folder's list (minutes)", megaMinutes, 160);
        megaDamaged = MakeStringCombo("A file that arrives damaged", DownloadsRules.MegaDamaged, SaveMega).Sets("mega.damaged");
        LabeledRow("A file that arrives damaged", megaDamaged, 220);
    }

    void LoadMega(DownloadsMegaSettings s)
    {
        (megaAllWait.IsChecked, megaLargeNeedPaid.IsChecked) = (s.AllWait, s.LargeNeedPaid);
        megaMinutes.Text = s.FolderMinutes.ToString(CultureInfo.InvariantCulture);
        SelectKey(megaDamaged, s.Damaged);
    }

    void SaveMega()
    {
        int minutes = int.TryParse(megaMinutes.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 0, 60) : Client.ReadSettings().Mega.FolderMinutes;
        megaMinutes.Text = minutes.ToString(CultureInfo.InvariantCulture);
        MutateSettings(s => s.Mega = new() { AllWait = megaAllWait.IsChecked == true, LargeNeedPaid = megaLargeNeedPaid.IsChecked == true, FolderMinutes = minutes, Damaged = SelectedKey(megaDamaged, "keep") });
    }

    /// running: the service, which is what asks Mega.
    void ShowMega(bool running)
    {
        string savedRev = DownloadSignIns.MegaRevision(Client);
        var site = DownloadSignIns.List(Client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega);
        if (site == null || !string.Equals(megaAnswerRevision, savedRev, StringComparison.Ordinal))
        {
            megaAnswer = null;
            megaAnswerRevision = null;
        }
        string trouble = running ? lastState?.Accounts?.GetValueOrDefault(DownloadSignIns.Mega) : null;
        megaAccount.Text = site == null ? "No account; add a site sign-in for mega.nz above" : site.User;
        megaCheck.Visibility = site == null ? Visibility.Collapsed : Visibility.Visible;
        megaCheck.IsEnabled = running && !megaAsking;
        string[] lines = megaAsking ? ["Asking Mega…"] : site == null ? [] : megaAnswer != null ? [.. megaAnswer.Lines()] : trouble != null ? ["Needs your attention: " + trouble] : [];
        megaState.Text = string.Join("\n", lines);
        megaState.Visibility = lines.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        megaState.SetResourceReference(TextBlock.ForegroundProperty, !megaAsking && (megaAnswer?.Ok == false || megaAnswer == null && trouble != null) ? "RiskHigh" : "Palette.B4BFCE");
        megaCodeRow.Visibility = site != null && !megaAsking && megaAnswer?.Code == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void SendMegaCode()
    {
        string code = megaCode.Text.Trim();
        megaCode.Clear();
        if (code.Length > 0) _ = CheckMegaAsync(code);
    }

    async Task CheckMegaAsync(string code = null)
    {
        int seq = ++megaCheckSeq;
        string rev = DownloadSignIns.MegaRevision(Client);
        megaAsking = true;
        megaAnswer = null;
        megaAnswerRevision = null;
        ShowMega(true);
        SiteAccount answer;
        try
        {
            if (code == null)
            {
                answer = await DownloadSignIns.CheckAfterSaveAsync(DownloadSignIns.Mega, rev, Client, quietOnError: false);
                if (answer == null)
                {
                    if (seq == megaCheckSeq) { megaAsking = false; await RefreshStateAsync(); RebuildSitesList(); }
                    return;
                }
            }
            else
            {
                await DownloadSignIns.Ending;
                if (seq != megaCheckSeq || !string.Equals(rev, DownloadSignIns.MegaRevision(Client), StringComparison.Ordinal))
                {
                    if (seq == megaCheckSeq) { megaAsking = false; await RefreshStateAsync(); RebuildSitesList(); }
                    return;
                }
                answer = await Client.CheckSiteAsync(DownloadSignIns.Mega, code);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { answer = new(false, false, ex.Message, Revision: rev); }
        if (seq != megaCheckSeq) return;
        string answerRev = answer.Revision ?? rev;
        if (string.Equals(answerRev, DownloadSignIns.MegaRevision(Client), StringComparison.Ordinal))
        {
            megaAnswer = answer;
            megaAnswerRevision = answerRev;
        }
        megaAsking = false;
        await RefreshStateAsync();
        RebuildSitesList();
    }

#if DEBUG
    internal string MegaForVerification => megaAccount.Text + "\n" + megaState.Text;
    internal bool MegaCodeShownForVerification => megaCodeRow.Visibility == Visibility.Visible;
    internal Task CheckMegaForVerification(string code = null) => CheckMegaAsync(code);
    internal (CheckBox AllWait, CheckBox Large, TextBox Minutes, ComboBox Damaged) MegaBoxesForVerification => (megaAllWait, megaLargeNeedPaid, megaMinutes, megaDamaged);
#endif
}
