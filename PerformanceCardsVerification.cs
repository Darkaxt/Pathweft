#if DEBUG
namespace FileExplorer;

public partial class MainWindow
{
    void VerifyPerformanceCards238(Action<bool, string> check)
    {
        string savedOrder = Settings.PerformanceCardOrder;
        string savedHidden = Settings.PerformanceCardHidden;
        // A laptop shows the Battery card (and a PC with the service the Thermals card) from the start.
        bool thermals = performance.IsCardAvailable("thermals"), battery = performance.IsCardAvailable("battery");
        try
        {
            performance.ResetCardsForVerification();
            var initial = performance.VisibleCardIdsForVerification;
            check(initial.Length >= 5 && performance.CardColumnsForVerification == initial.Length,
                "OSD-04 Performance cards start visible with matching column count");

            // Select GPU, move it left, then hide it: details must close (Selected == -1) and card must be removed.
            performance.Select(PerformancePanel.Gpu);
            check(performance.Selected == PerformancePanel.Gpu, "OSD-04 GPU card can be selected");
            performance.MoveCardForVerification("gpu", -1);
            var moved = performance.VisibleCardIdsForVerification;
            check(moved[1] == "gpu" && moved[2] == "ram", "OSD-04 moving selected GPU left reorders strip without losing selection");

            performance.HideCardForVerification("gpu");
            var afterHide = performance.VisibleCardIdsForVerification;
            check(!afterHide.Contains("gpu") && performance.Selected == -1 && performance.CardColumnsForVerification == afterHide.Length,
                "OSD-04 hiding the selected card closes its details and updates column count");

            // Thermals and Battery cards coming and going while hidden must stay hidden.
            performance.SetCardAvailableForVerification("thermals", true);
            performance.SetCardAvailableForVerification("battery", true);
            check(performance.ThermalsCardShownForVerification && performance.BatteryCardShownForVerification,
                "OSD-04 Thermals and Battery cards appear when available");
            performance.HideCardForVerification("thermals");
            performance.HideCardForVerification("battery");
            performance.SetCardAvailableForVerification("thermals", false);
            performance.SetCardAvailableForVerification("thermals", true);
            performance.SetCardAvailableForVerification("battery", false);
            performance.SetCardAvailableForVerification("battery", true);
            check(!performance.ThermalsCardShownForVerification && !performance.BatteryCardShownForVerification,
                "OSD-04 hidden Thermals and Battery cards stay hidden when availability toggles");

            // MergeCardOrder inserts a newly added card after its default predecessor.
            var merged = PerformancePanel.MergeCardOrder(["cpu", "ram", "gpu", "drive", "folder", "future_card"], "ram,cpu,drive,folder,gpu");
            int folderAt = Array.IndexOf(merged, "folder");
            int futureAt = Array.IndexOf(merged, "future_card");
            check(merged.Length == 6 && futureAt == folderAt + 1,
                "OSD-04 a card added by a later version appears right after its default predecessor");

            performance.ResetCardsForVerification();
            performance.SetCardAvailableForVerification("thermals", thermals);
            performance.SetCardAvailableForVerification("battery", battery);
            check(performance.VisibleCardIdsForVerification.SequenceEqual(initial),
                "OSD-04 Reset restores default card order and visibility");
        }
        finally
        {
            performance.ApplyCardOrderForVerification(savedOrder, savedHidden);
        }
    }
}
#endif
