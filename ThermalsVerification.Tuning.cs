#if DEBUG
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Tuning;

namespace FileExplorer;

// TUNE-01 to TUNE-06 (docs/TUNING.md): the decisions and the cards, with a pretend card, pretend plans and a pretend clock.
public partial class MainWindow
{
    static readonly Guid BalancedPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e"), FastPlan = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    static TuningVerificationPlans.FakePowerPlans PretendPlans()
    {
        var plans = new TuningVerificationPlans.FakePowerPlans { ActiveId = BalancedPlan };
        plans.Schemes.Add((BalancedPlan, "Balanced")); plans.Schemes.Add((FastPlan, "High performance"));
        foreach (var plan in new[] { BalancedPlan, FastPlan })
            foreach (bool battery in new[] { false, true })
            {
                plans.Values[(plan, ProcessorSettings.BoostMode, battery)] = 2;
                foreach (var each in ProcessorSettings.AllCores(ProcessorSettings.MaxProcessorState)) plans.Values[(plan, each, battery)] = 100;
                var energy = ProcessorSettings.AllCores(ProcessorSettings.EnergyPreference);
                for (int i = 0; i < energy.Length; i++) plans.Values[(plan, energy[i], battery)] = (uint)(33 + 10 * i);
            }
        return plans;
    }

    /// No scenario asks this PC's plans or graphics driver, not even to read.
    static void PretendTuning()
    {
        ModePlansSection.Source = PretendPlans;
        var card = new TuningVerification.FakeGraphicsTuner();
        GraphicsTuneHost.Live = () => new(card.State, card.Ranges, card.Current, null);
    }

    async Task VerifyTuning240Async(Action<bool, string> check)
    {
        TuningVerificationPlans.RunPlans(check);
        TuningVerification.RunGraphics(check);
        await VerifyPlanCard240(check);
        await VerifyGraphicsTune240(check);
    }

    static Task<bool> Soon(Func<bool> done) => UntilTrue(() => Task.FromResult(done()), 5000);

    async Task VerifyPlanCard240(Action<bool, string> check)
    {
        var plans = PretendPlans(); var before = plans.Values.ToDictionary();
        var saved = new PlanSettingsData();
        var card = new PowerPlanCard(plans, () => saved, d => saved = d, () => true);
        card.SetActive(true);
        try
        {
            var box = card.PlanBoxForVerification; var max = card.MaxAcForVerification;
            bool filled = await Soon(() => box.Items.Count == 2 && max.SelectedItem != null);
            check(filled && plans.ActivateCalls == 0 && plans.Values.SequenceEqual(before) && !card.UndoVisibleForVerification, "TUNE-01, TUNE-03 the card shows the plans and Windows' own values and writes nothing by itself");
            LoosePicture(card, 760, "tuning-plans-closed");
            card.OpenForVerification(true);
            LoosePicture(card, 760, "tuning-plans"); LoosePicture(card, 420, "tuning-plans-narrow");
            box.SelectedIndex = 1;
            bool active = await Soon(() => plans.ActiveId == FastPlan);
            plans.ActiveId = BalancedPlan; await card.RefreshAsync();
            check(active && await Soon(() => box.SelectedIndex == 0), "TUNE-01 choosing a plan makes it active, and one made active elsewhere shows");
            plans.RefuseActivate = true; box.SelectedIndex = 1;
            check(await Soon(() => card.StatusTextForVerification.Contains("refused") && box.SelectedIndex == 0), "TUNE-01 a refused plan is said and the active one stays marked");
            max.SelectedIndex = 16;
            var classes = ProcessorSettings.AllCores(ProcessorSettings.MaxProcessorState);
            bool all = await Soon(() => classes.All(c => plans.Values[(BalancedPlan, c, false)] == 80)) && classes.All(c => plans.Values[(BalancedPlan, c, true)] == 100);
            check(all && await Soon(() => card.UndoVisibleForVerification), "TUNE-03 a largest state is set for every kind of core, for its power source only");
            LoosePicture(card, 760, "tuning-plans-changed");
            await card.UndoForVerification();
            check(plans.Values.OrderBy(v => v.Key).SequenceEqual(before.OrderBy(v => v.Key)) && saved.GetUndoBaseline(BalancedPlan) == null && await Soon(() => !card.UndoVisibleForVerification), "TUNE-03 Undo puts every value back, also where the kinds of cores differed");
            plans.RefuseValues = true; max.SelectedIndex = 10;
            check(await Soon(() => card.StatusTextForVerification.Contains("refused")), "TUNE-03 a refused value is said");
        }
        finally { card.OpenForVerification(false); card.SetActive(false); }

        // As Performance builds it: without plans handed in.
        var windows = PretendPlans(); ModePlansSection.Source = () => windows;
        var bare = new PowerPlanCard();
        bare.SetActive(true);
        try
        {
            var box = bare.PlanBoxForVerification;
            bool filled = await Soon(() => box.Items.Count == 2);
            if (filled) box.SelectedIndex = 1;
            check(filled && await Soon(() => windows.ActiveId == FastPlan) && bare.StatusTextForVerification == "", "TUNE-01 choosing a plan works on the card as Performance builds it");
        }
        finally { bare.SetActive(false); ModePlansSection.Source = PretendPlans; }
    }

    async Task VerifyGraphicsTune240(Action<bool, string> check)
    {
        var pc = new TuningVerification.Bench();
        var view = new GraphicsTuneView(() => pc.State, () => new(pc.Card.State, pc.Card.Ranges, pc.Card.Current, pc.Other), (command, tune) => { pc.Do(command, tune); return Task.CompletedTask; }, () => pc.Now);
        void Toggle() { var c = view.SwitchForVerification; c.IsChecked = c.IsChecked != true; c.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        view.SetActive(true);
        try
        {
            bool offered = await Soon(() => view.Visibility == Visibility.Visible);
            check(offered && view.SwitchForVerification.IsChecked == false, "TUNE-04 overclocking is offered and off at first");
            Toggle();
            await view.RefreshAsync();
            view.CoreForVerification.Value = 100;
            LoosePicture(view, 760, "tuning-graphics");
            await view.AskForVerification("try");
            check(pc.Card.Current.CoreMhz == 100 && await Soon(() => view.KeepForVerification.Visibility == Visibility.Visible && !view.TryForVerification.IsEnabled), "TUNE-04 Try sets it and offers Keep");
            LoosePicture(view, 760, "tuning-graphics-trial"); LoosePicture(view, 420, "tuning-graphics-trial-narrow");
            await view.AskForVerification("keep");
            check(pc.State.Enabled && await Soon(() => view.KeepForVerification.Visibility != Visibility.Visible && view.ActualForVerification.Contains("+100 MHz")), "TUNE-04 Keep keeps it: " + view.ActualForVerification);
            pc.Other = "Lenovo Vantage";
            check(await UntilTrue(() => Task.FromResult(view.NoticeForVerification.Contains("Lenovo Vantage") && !view.TryForVerification.IsEnabled), 9000), "TUNE-06 the page names the other program and offers no Try");
            LoosePicture(view, 760, "tuning-graphics-other");
            pc.Other = null;
            pc.Do("try", new(50, 0, 0, 0)); pc.Now = pc.Now.AddSeconds(40); // the helper was ended: no Tick
            check(await UntilTrue(() => Task.FromResult(pc.State.Trial == null && pc.Card.Current.CoreMhz == 100), 9000), "TUNE-04 a trial nobody ended goes back when the page sees it");
            Toggle();
            check(await Soon(() => !pc.State.Enabled && pc.Card.Current.IsZero), "TUNE-05 the switch turned off puts the card back");
        }
        finally { view.SetActive(false); }
        var none = new GraphicsTuneView(() => new(), () => new(GraphicsTunerState.Unsupported, GraphicsTuneRanges.None, null, null), (_, _) => Task.CompletedTask);
        none.SetActive(true); await none.RefreshAsync(); await Task.Delay(300);
        check(none.Visibility != Visibility.Visible, "TUNE-04 without a card whose driver reports ranges there is no such card");
        none.SetActive(false);
    }

    /// TUNE-02 in the laptop's page, on the pretend laptop.
    async Task VerifyLaptopPlans240(Thermals.LaptopView view, Action<bool, string> check)
    {
        var combo = view.ModePlansForVerification.ModeForVerification("performance"); var preset = view.PresetPlanForVerification;
        combo.SelectedIndex = 2; preset.SelectedIndex = 1;
        await view.RefreshAsync();
        var saved = PlanSettings.Read(); string id = view.InfoForVerification.Config.ActivePreset.Id;
        check(saved.GetModePlan("performance")?.PlanId == FastPlan && saved.GetPresetPlan(id)?.PlanId == BalancedPlan && saved.AnyModePlan && combo.SelectedIndex == 2,
            "TUNE-02 a power mode and a Custom preset can each have a plan, chosen on the laptop's page");
        combo.SelectedIndex = 0; preset.SelectedIndex = 0;
        check(!PlanSettings.Read().AnyModePlan, "TUNE-02 Leave as it is takes it away again");
    }
}
#endif
