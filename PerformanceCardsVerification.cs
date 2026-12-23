#if DEBUG
namespace FileExplorer;

public partial class MainWindow
{
    void VerifyPerformanceCards238(Action<bool, string> check)
    {
        string savedOrder = Settings.PerformanceCardOrder;
        string savedHidden = Settings.PerformanceCardHidden;
        try
        {
            performance.ResetCardsForVerification();
            var initial = performance.VisibleCardIdsForVerification;
            check(initial.Length >= 5 && performance.CardColumnsForVerification == initial.Length,
                "OSD-04 Performance cards start visible with matching column count");

            performance.MoveCardForVerification("ram", -1);
            var moved = performance.VisibleCardIdsForVerification;
            check(moved[0] == "ram" && moved[1] == "cpu", "OSD-04 moving RAM left swaps it ahead of CPU");

            performance.HideCardForVerification("gpu");
            var afterHide = performance.VisibleCardIdsForVerification;
            check(!afterHide.Contains("gpu") && performance.CardColumnsForVerification == afterHide.Length,
                "OSD-04 hiding GPU removes it and updates column count");

            var merged = PerformancePanel.MergeCardOrder(["cpu", "ram", "gpu", "drive", "folder", "future_card"], "ram,cpu,drive,folder,gpu");
            check(merged.Length == 6 && merged[5] == "future_card",
                "OSD-04 a card added by a later version appears at its default place");

            performance.ResetCardsForVerification();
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
