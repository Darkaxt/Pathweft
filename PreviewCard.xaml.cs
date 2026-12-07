using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileExplorer.Preview;

namespace FileExplorer;

/// PREVIEW-41: one preview card and the state of what it shows. The card belongs to a pane and follows that pane's
/// selection; MainWindow places it (docked in the pane, picture in picture over its list, or its own window).
public partial class PreviewCard : Border
{
    readonly MainWindow owner;
    internal PaneView Pane { get; }
    internal PreviewSession Session { get; }
    internal bool Pinned;
    internal string Shown;
    internal MainWindow.PreviewMode Mode;
    internal Window Window;
    internal bool Detached; // PREVIEW-43: the floating window a double-clicked picture opened
    internal MainWindow.PreviewMode DetachedFrom; // PREVIEW-45: where the card was before the picture's window
    internal Window SpareWindow; // PREVIEW-45: the card's floating window while hidden, shown again in place

    internal PreviewCard(MainWindow owner, PaneView pane, Action<PreviewCard, string> heading)
    {
        InitializeComponent();
        this.owner = owner; Pane = pane;
        Session = new(owner, PreviewBody, text => heading(this, text));
        PreviewTitle.ContextMenu = Session.Menu; PreviewTitle.ToolTip = "Right-click to choose a preview module";
    }

    void Close_Click(object sender, RoutedEventArgs e) => owner.ClosePreviewFrom(this);
    void Window_Click(object sender, RoutedEventArgs e) => owner.ToggleCardWindow(this);
    void Pip_Click(object sender, RoutedEventArgs e) => owner.ToggleCardPip(this);
    void Pin_Click(object sender, RoutedEventArgs e) => owner.TogglePin(this);
    void Mark_Click(object sender, RoutedEventArgs e) => owner.ToggleMark(this);
    void MarkPrev_Click(object sender, RoutedEventArgs e) => owner.StepMarked(Pane, -1);
    void MarkNext_Click(object sender, RoutedEventArgs e) => owner.StepMarked(Pane, 1);

    // PREVIEW-47: picture in picture can be sized from its free corner and edges (it sits in the pane's bottom right).
    internal void ShowPipGrips(bool show)
    {
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PipCornerGrip.Visibility = PipLeftGrip.Visibility = PipTopGrip.Visibility = visibility;
    }
    void PipCorner_DragDelta(object sender, DragDeltaEventArgs e) => Pane.ResizePip(this, e.HorizontalChange, e.VerticalChange);
    void PipLeft_DragDelta(object sender, DragDeltaEventArgs e) => Pane.ResizePip(this, e.HorizontalChange, 0);
    void PipTop_DragDelta(object sender, DragDeltaEventArgs e) => Pane.ResizePip(this, 0, e.VerticalChange);
    void PipGrip_DragCompleted(object sender, DragCompletedEventArgs e) => Pane.SavePipSize(this);
    void PipGrip_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) { Pane.ResetPipSize(this); e.Handled = true; }
}
