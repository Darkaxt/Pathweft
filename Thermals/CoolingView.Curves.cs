using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Thermals;

// THERM-44: curve management, gear speeds and the changes sent to the service, with the verification hooks (split from
// CoolingView.cs, audit issue 145).
internal sealed partial class CoolingView
{
    // ------------------------------------------------------------------ THERM-44: curves and gear speeds (THRM's profile actions)

    Window Owner => Window.GetWindow(this);
    string AskName(string title, string text) => AskForVerification != null ? AskForVerification(title, text) : PromptDialog.Ask(Owner, title, "Name", text, title == "New curve" ? "Create" : "Rename", selectAll: true);
    int Choose(string question, string detail, params string[] buttons) => ChooseForVerification != null ? ChooseForVerification(question, buttons) : PromptDialog.Choose(Owner, question, detail, buttons);

    async Task NewCurve()
    {
        string name = AskName("New curve", "Curve " + ((info?.Config?.Profiles.Length ?? 0) + 1));
        if (name == null) return;
        await Curve(new { name = name.Length > 32 ? name[..32] : name, points = chart.Points, activate = true });
    }

    /// Audit issue 134: the curve the picker shows (the edited one while it has unsaved points), as stored now.
    CoolerCurveInfo ShownCurve => info?.Config?.Profiles.FirstOrDefault(p => p.Id == shownProfile?.Id) ?? info?.Config?.Active;

    async Task RenameCurve()
    {
        if (ShownCurve is not { } c) return;
        string name = AskName("Rename curve", c.Name);
        if (name == null || name == c.Name) return;
        await Curve(new { profile = c.Id, name = name.Length > 32 ? name[..32] : name }, clearsDraft: false);
    }

    async Task ResetCurve()
    {
        if (ShownCurve is not { } c) return;
        if (Choose($"Reset {c.Name} to the default curve?", "Its points become the default curve's; learned adjustments stay only for points that don't change.", "Reset", "Cancel") != 0) return;
        await Curve(new { profile = c.Id, points = CoolerClient.DefaultCurve }, clearsDraft: (editedProfile ?? c.Id) == c.Id);
    }

    async Task DeleteCurve()
    {
        if (ShownCurve is not { } c) return;
        if (Choose($"Delete the curve {c.Name}?", "Its points and learned adjustments are removed. This can't be undone.", "Delete", "Cancel") != 0) return;
        await Curve(new { profile = c.Id, delete = true }, clearsDraft: (editedProfile ?? c.Id) == c.Id);
    }

    /// THRM's unsaved-curve prompt: an edited curve is saved or discarded before another curve becomes active; Cancel stays.
    async Task SwitchCurve(CoolerCurveInfo next)
    {
        if (dirty && info?.Config?.Profiles.FirstOrDefault(p => p.Id == (editedProfile ?? info.Config.ActiveProfile)) is { } edited && edited.Id != next.Id)
        {
            int answer = Choose($"Save the changes to {edited.Name}?", "You changed this curve's points.", "Save", "Discard", "Cancel");
            if (answer is not (0 or 1))
            {
                filling = true;
                try { profile.SelectedItem = shownProfile; }
                finally { filling = false; }
                return;
            }
            // Audit issue 133: the switch happens only once the save is confirmed; otherwise the draft and its curve stay.
            if (answer == 0 && !await SaveCurve())
            {
                filling = true;
                try { profile.SelectedItem = edited; }
                finally { filling = false; }
                return;
            }
            dirty = false; editedProfile = null;
        }
        else if (!dirty || next.Id != (editedProfile ?? info?.Config?.ActiveProfile)) { dirty = false; editedProfile = null; }
        await Send(new { profile = next.Id });
    }

    /// THERM-44 (THRM customSpeedDialog): a fixed speed turns automatic control off; it is confirmed first.
    Task PickMode(string id)
    {
        if (id == "fixed" && mode != "fixed" && Choose("Run the fan at a fixed speed?",
            "Automatic temperature control turns off and the fan runs at one speed, so cooling may not be enough under load.", "Fixed speed", "Cancel") != 0) return Task.CompletedTask;
        ShowMode(id);
        return Send(new { mode = id });
    }

    async Task SaveSpeeds()
    {
        var table = new int[4][];
        for (int r = 0; r < 4; r++)
        {
            table[r] = new int[3];
            for (int c = 0; c < 3; c++)
            {
                if (ParseRpm(gearSpeeds[r][c].Text) is not int v || v is < 800 or > 5000)
                {
                    Show($"{CoolerClient.GearNames[r]} {CoolerClient.LevelName(CoolerClient.Levels[c])}: a speed from 800 to 5,000 RPM", "RiskHigh");
                    gearSpeeds[r][c].Focus();
                    return;
                }
                table[r][c] = v;
            }
        }
        var submitted = SpeedTexts();
        if (await Send(new { gear_rpm = table })) ClearSpeedEdits(submitted);
    }

    async Task ResetSpeeds()
    {
        var submitted = SpeedTexts();
        if (await Send(new { gear_rpm = CoolerClient.DefaultGearRpm })) ClearSpeedEdits(submitted);
    }

    string[][] SpeedTexts() => gearSpeeds.Select(row => row.Select(b => b.Text).ToArray()).ToArray();

    /// Audit issue 136: a cell typed in while the request was on its way keeps its text; the others show the cooler's.
    void ClearSpeedEdits(string[][] submitted)
    {
        for (int r = 0; r < speedEdited.Length; r++)
            for (int c = 0; c < speedEdited[r].Length; c++)
                if (gearSpeeds[r][c].Text == submitted[r][c]) speedEdited[r][c] = false;
        shownConfig = null;
        Fill();
    }

    /// Audit issue 135: plain digits, or one thousands group ("4,000", "4.000", "4 000"), ASCII digits without a leading
    /// zero; anything else (450.0, 1,2,00, 0.900, full-width digits) is refused.
    internal static int? ParseRpm(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text?.Trim() ?? "", @"^(?:([1-9][0-9]{0,4})|([1-9])[.,\u00A0\u202F' ]([0-9]{3}))$");
        if (!m.Success) return null;
        return int.TryParse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value + m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    Task<bool> SaveCurve() => (editedProfile ?? info?.Config?.ActiveProfile) is { } id && info?.Config?.Profiles.Any(p => p.Id == id) == true
        ? Curve(new { profile = id, points = chart.Points }) : Task.FromResult(false);

    /// One curve change; true when the service took it. A rename (clearsDraft false) keeps unsaved points.
    async Task<bool> Curve(object fields, bool clearsDraft = true)
    {
        bool ok = await Ask(() => CoolerClient.CurveAsync(fields, CancellationToken.None));
        if (ok) { if (clearsDraft) { dirty = false; editedProfile = null; } shownConfig = null; }
        await RefreshAsync();
        return ok;
    }

    async Task<bool> Send(object fields)
    {
        if (filling) return false;
        bool ok;
        sending++;
        try { ok = await Ask(() => CoolerClient.SetAsync(fields, CancellationToken.None)); }
        finally { sending--; }
        shownConfig = null;
        await RefreshAsync();
        return ok;
    }

    async Task Import()
    {
        string text;
        try { text = await System.IO.File.ReadAllTextAsync(CoolerClient.ThrmConfigPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Show("THRM's settings could not be read: " + ex.Message, "RiskHigh"); return; }
        if (await Ask(() => CoolerClient.ImportAsync(text, CancellationToken.None))) { dirty = false; editedProfile = null; shownConfig = null; }
        await RefreshAsync();
    }

    /// One change; its answer replaces the result chip: applied, saved for when the cooler is controlled, or the refusal.
    async Task<bool> Ask(Func<Task<CoolerAnswer>> request)
    {
        try
        {
            var answer = await request();
            if (answer == null) { Show(HardwareClient.Shared.LastError ?? "The hardware service is not running", "RiskHigh"); return false; }
            Show(answer.Outcome == "applied" ? "Applied" : "Saved; it applies while Pathweft controls a connected cooler", answer.Outcome == "applied" ? "NetworkAllowed" : "Muted");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            Show(ex.Message, "RiskHigh");
            return false;
        }
    }

    void Show(string text, string tone)
    {
        result.Children.Clear();
        result.Children.Add(PerformanceDetailBar.Chip(text, tone));
    }

#if DEBUG
    internal CheckBox LaptopFollowForVerification => laptopFollow;
    internal CheckBox FnQForVerification => fnq;
    internal Task NewCurveForVerification() => NewCurve();
    internal Task RenameCurveForVerification() => RenameCurve();
    internal Task ResetCurveForVerification() => ResetCurve();
    internal Task DeleteCurveForVerification() => DeleteCurve();
    internal bool[] CurveButtonsShownForVerification => [renameCurve.IsEnabled, resetCurve.IsEnabled, deleteCurve.Visibility == Visibility.Visible];
    /// The profile picker's change, as a click on another curve does it.
    internal Task PickCurveForVerification(string name)
    {
        var next = profile.Items.Cast<CoolerCurveInfo>().First(p => p.Name == name);
        filling = true;
        try { profile.SelectedItem = next; }
        finally { filling = false; }
        return SwitchCurve(next);
    }
    internal string PickedCurveForVerification => (profile.SelectedItem as CoolerCurveInfo)?.Name;
    internal TextBox GearSpeedForVerification(int gear, int level) => gearSpeeds[gear][level];
    internal Task SaveSpeedsForVerification() => SaveSpeeds();
    internal Task ResetSpeedsForVerification() => ResetSpeeds();
    internal string PickedCurveIdForVerification => (profile.SelectedItem as CoolerCurveInfo)?.Id;
    internal string[] LearnedChipsForVerification => learnedChips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal Task PickModeForVerification(string id) => PickMode(id);
    internal ComboBox FnQChoiceForVerification(string mode) => fnqChoices[mode];
    internal CheckBox LearningForVerification => learning;
    internal string TargetForVerification => (targetTemp.SelectedItem as Choice)?.Id;
    internal async Task SensorsForVerificationAsync() { sensorsPanel.Visibility = Visibility.Visible; sensorShape = null; await RefreshAsync(); }
    internal string[] CpuSensorRowsForVerification => cpuChecks.Keys.ToArray();
    internal string[] GpuCardsForVerification => gpuCard.Items.Cast<Choice>().Select(c => c.Id).ToArray();
    internal bool ForgetLearnedShownForVerification => resetLearning.Visibility == Visibility.Visible;
    internal CoolerInfo InfoForVerification => info;
    internal Task DeviceForVerificationAsync(bool refresh) { devicePanel.Visibility = Visibility.Visible; return LoadDeviceAsync(refresh); }
    internal string[] DeviceRowsForVerification => deviceRows;
    internal bool DeviceButtonShownForVerification => deviceInfo.Visibility == Visibility.Visible;
    internal bool SettingsPageForVerification => settingsPage;
    // THERM-34: which parts each layout shows (a control outside the layout has no parent).
    internal bool ShowsCurveForVerification => body.Parent == this;
    internal bool ShowsLowerForVerification => lower.Parent == this;
    internal bool ImportShownForVerification => import.Parent != null;
    internal CheckBox EnableForVerification => enable;
    internal bool ImportEnabledForVerification => import.IsEnabled;
    internal bool LowerEnabledForVerification => lower.IsEnabled;
    internal Button SettingsLinkForVerification => settingsLink.Parent != null ? settingsLink : null;
    internal string ConnectionButtonForVerification => connection.Visibility == Visibility.Visible ? (string)connection.Content : null;
    internal bool FollowButtonShownForVerification => followButton.Visibility == Visibility.Visible;
    internal string BrightnessTextForVerification => brightnessText.Visibility == Visibility.Visible ? brightnessText.Text : null;
    internal string[] ChipsForVerification => chips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray();
    internal string ResultForVerification => result.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).FirstOrDefault();
    internal CoolerCurveChart ChartForVerification => chart;
    internal string ModeForVerification => mode;
    internal bool ProfilePickerShownForVerification => profile.Visibility == Visibility.Visible;
    internal bool[] GearsEnabledForVerification => gearButtons.Select(b => b.IsEnabled).ToArray();
    internal Task SaveCurveForVerification() => SaveCurve();
    internal Task ModeForVerificationAsync(string id) { ShowMode(id); return Send(new { mode = id }); }
    internal Task GearForVerificationAsync(string gear) => Send(new { gear });
    internal Task ImportForVerification() => Import();
    internal async Task SchedulesForVerificationAsync() { schedulesPanel.Visibility = Visibility.Visible; scheduleShape = null; await RefreshAsync(); }
    internal string[] ScheduleRowsForVerification => rules.Select(x => $"{x.Name.Text}|{string.Join(",", x.Days.Select((d, i) => d.IsChecked == true ? i : -1).Where(i => i >= 0))}|{x.Start.Text}|{x.End.Text}|{(x.Curve.SelectedItem as Choice)?.Id}|{x.On.IsChecked == true}").ToArray();
    internal bool ScheduleOnForVerification => scheduleOn.IsChecked == true;
    internal Task AddPeriodForVerificationAsync() { addRule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return RefreshAsync(); }
    internal Task RemovePeriodForVerificationAsync(int index)
    {
        var current = Collect();
        string id = rules[index].Id;
        SendSchedule(current with { Rules = current.Rules.Where(x => x.Id != id).ToArray() });
        return RefreshAsync();
    }
    internal Task SetPeriodTimesForVerificationAsync(int index, string start, string end) { rules[index].Start.Text = start; rules[index].End.Text = end; SendSchedule(); return RefreshAsync(); }
    /// Show code only (never Copy, which would replace the owner's clipboard).
    internal async Task<string> ShowCodeForVerificationAsync()
    {
        sharePanel.Visibility = Visibility.Visible;
        exportCode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 50 && string.IsNullOrEmpty(shareCode.Text); i++) await Task.Delay(100);
        return shareCode.Text;
    }
    internal Task ImportCodeForVerificationAsync(string code) { pasteCode.Text = code; return ImportShared(); }
    internal bool CopyEnabledForVerification => copyCode.IsEnabled;
    internal bool FlydigiSettingShownForVerification => flydigiCompat.Visibility == Visibility.Visible;
    internal string FlydigiStateForVerification => flydigiState.Text;
    internal bool FlydigiUndoShownForVerification => flydigiUndo.Visibility == Visibility.Visible;
    internal Task FlydigiUndoForVerificationAsync() { flydigiUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return flydigiUndoing; }
    internal bool PasteKeepsLinesForVerification => pasteCode.AcceptsReturn && pasteCode.MaxLength == CoolerClient.MaxShareCode;
    internal void MarkCurveEditedForVerification() => chart.Move(0, chart.Points[0][0], chart.Points[0][1] + 50);
    internal bool DirtyForVerification => dirty;
    internal string EditedProfileForVerification => editedProfile;
#endif
}
