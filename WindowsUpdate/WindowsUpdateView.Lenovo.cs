using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// LN-19 (docs/LENOVO.md): Lenovo as a further source of the Windows Update page, on Lenovo PCs only. Its list has rows, tabs and a
// status bar of its own (LenovoUpdatesView), which take the place of Windows Update's while it is chosen.
internal sealed partial class WindowsUpdateView
{
    readonly Button lenovoSource = new() { Content = "Lenovo", ToolTip = "Drivers, software and firmware from Lenovo for this PC" };
    LenovoUpdatesView lenovoView;
    bool lenovoMode;

#if DEBUG
    internal LenovoUpdatesView LenovoViewForVerification => lenovoView;
    internal bool LenovoSourceShownForVerification => lenovoSource.Visibility == Visibility.Visible;
    internal void ChooseLenovoForVerification() => EnterLenovo();
    internal void LeaveLenovoForVerification() => ChooseSource(Settings.WindowsUpdateSource);
#endif

    void BuildLenovoSource()
    {
        AutomationProperties.SetName(lenovoSource, "Search Lenovo updates");
        lenovoSource.Visibility = LenovoMachine.Read().IsLenovo ? Visibility.Visible : Visibility.Collapsed;
        lenovoSource.Click += (_, _) => EnterLenovo();
    }

    void EnterLenovo()
    {
        if (lenovoMode || operating || policyBusy) return;
        lenovoMode = true;
        if (lenovoView == null)
        {
            lenovoView = new LenovoUpdatesView();
            SetRow(lenovoView, 1);
            SetRowSpan(lenovoView, 6);
            Children.Add(lenovoView);
        }
        HideReview();
        operation.Visibility = Visibility.Collapsed;
        ShowWindowsUpdate(false);
        lenovoView.Visibility = Visibility.Visible;
        UpdateSource();
        lenovoView.EnsureSearched();
    }

    /// True when Lenovo was the source until now.
    bool LeaveLenovo()
    {
        if (!lenovoMode) return false;
        lenovoMode = false;
        lenovoView.Visibility = Visibility.Collapsed;
        ShowWindowsUpdate(true);
        UpdateSource();
        return true;
    }

    void ShowWindowsUpdate(bool show)
    {
        var v = show ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement part in new UIElement[] { tabStrip, searchAgain, options, intro, banners, scroll, actions, statusBar.Root }) part.Visibility = v;
    }
}
