#if DEBUG
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    internal Task VerifyModes238Async(Action<bool, string> check)
    {
        var prevDisplayCalls = DisplayActions.CallsForVerification;
        var prevDisplayRates = DisplayActions.RatesForVerification;
        var prevDynSup = DisplayActions.DynamicSupportedForVerification;
        var prevDynAct = DisplayActions.DynamicActiveForVerification;
        var prevAutoCalls = AutomationSteps.CallsForVerification;
        var prevBrightSup = AutomationDisplay.BrightnessSupportedForVerification;
        bool prevSync = AutomationDisplay.SyncBrightnessAcrossPlans;

        try
        {
            // MODE-03: dynamic refresh rate, left-out rates, NextRate()
            DisplayActions.CallsForVerification = [];
            DisplayActions.RatesForVerification = (60, [60, 120, 240]);
            DisplayActions.DynamicSupportedForVerification = true;
            DisplayActions.DynamicActiveForVerification = false;

            // Cannot exclude all rates (at least one must stay)
            check(!DisplayActions.SetExcludedRates([60, 120, 240], skipDynamic: true),
                "MODE-03 refuses to exclude every refresh rate");

            // Exclude 120 Hz; NextRate cycles 60 -> 240 -> Dynamic -> 60
            check(DisplayActions.SetExcludedRates([120], skipDynamic: false),
                "MODE-03 excludes 120 Hz while keeping others");
            var step1 = DisplayActions.NextRate();
            check(step1.Error == null && step1.Chosen == "240 Hz", "MODE-03 NextRate skips excluded 120 Hz to 240 Hz");
            var step2 = DisplayActions.NextRate();
            check(step2.Error == null && step2.Chosen == "Dynamic" && DisplayActions.IsDynamicRateActive(),
                "MODE-03 NextRate cycles to Dynamic");
            var step3 = DisplayActions.NextRate();
            check(step3.Error == null && step3.Chosen == "60 Hz" && !DisplayActions.IsDynamicRateActive(),
                "MODE-03 NextRate cycles from Dynamic back to 60 Hz");

            // MODE-03: automation step display.rate dynamic
            AutomationSteps.CallsForVerification = [];
            string dynErr = AutomationDisplay.SetRateDynamic();
            check(dynErr == null && AutomationSteps.CallsForVerification.Contains("display.rate dynamic"),
                "MODE-03 automation display.rate supports dynamic");

            // MODE-04: brightness sync switch (off by default)
            AutomationDisplay.BrightnessSupportedForVerification = true;
            AutomationDisplay.SyncBrightnessAcrossPlans = false;
            AutomationSteps.CallsForVerification.Clear();
            check(AutomationDisplay.SetBrightness(70) == null
                && AutomationSteps.CallsForVerification.Contains("display.brightness 70")
                && !AutomationSteps.CallsForVerification.Contains("display.brightness.sync 70"),
                "MODE-04 brightness sync is off by default");

            AutomationDisplay.SyncBrightnessAcrossPlans = true;
            AutomationSteps.CallsForVerification.Clear();
            check(AutomationDisplay.SetBrightness(80) == null
                && AutomationSteps.CallsForVerification.Contains("display.brightness 80")
                && AutomationSteps.CallsForVerification.Contains("display.brightness.sync 80"),
                "MODE-04 brightness sync writes across power plans when enabled");
        }
        finally
        {
            DisplayActions.SetExcludedRates([], skipDynamic: false);
            DisplayActions.CallsForVerification = prevDisplayCalls;
            DisplayActions.RatesForVerification = prevDisplayRates;
            DisplayActions.DynamicSupportedForVerification = prevDynSup;
            DisplayActions.DynamicActiveForVerification = prevDynAct;
            AutomationSteps.CallsForVerification = prevAutoCalls;
            AutomationDisplay.BrightnessSupportedForVerification = prevBrightSup;
            AutomationDisplay.SyncBrightnessAcrossPlans = prevSync;
        }

        return Task.CompletedTask;
    }
}
#endif
