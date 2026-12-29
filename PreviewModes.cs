using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Preview;

namespace FileExplorer;

/// PREVIEW-41: the preview cards and where they are. One pane: one card, docked inside the pane under its tab row
/// (Sidebar), or picture in picture over its list, or in its own window. Two panes: each pane has its own card showing
/// its own selection, both at once, as picture in picture (a docked card would take half of an already halved pane);
/// either can still float in a window. Moving a card keeps its session, content, native windows, playback and leases.
public partial class MainWindow
{
    internal enum PreviewMode { Sidebar, PictureInPicture, Windowed }
    PreviewCard primary, secondary; // the left (or only) pane's, and the right pane's in two panes
    bool changingPreviewHost;
    IEnumerable<PreviewCard> Cards => primary == null ? Array.Empty<PreviewCard>() : secondary == null ? new[] { primary } : new[] { primary, secondary };
    PreviewCard ActiveCard => Cards.FirstOrDefault(card => card.Pane == active) ?? primary;

    // The left pane's card keeps the names the rest of the code and the verification use.
    PreviewCard PreviewPane => primary;
    DockPanel PreviewHeader => primary?.PreviewHeader;
    TextBlock PreviewTitle => primary?.PreviewTitle;
    Image PreviewAppIcon => primary?.PreviewAppIcon;
    ContentControl PreviewBody => primary?.PreviewBody;
    Button PreviewCloseButton => primary?.PreviewCloseButton;
    Button PreviewWindowButton => primary?.PreviewWindowButton;
    Button PreviewPipButton => primary?.PreviewPipButton;
    Button PreviewPinButton => primary?.PreviewPinButton;
    Button PreviewMarkButton => primary?.PreviewMarkButton;
    Button PreviewMarkNextButton => primary?.PreviewMarkNextButton;
    Button PreviewMarkPrevButton => primary?.PreviewMarkPrevButton;
    bool previewPinned { get => primary?.Pinned == true; set { if (primary != null) primary.Pinned = value; } }
    string previewShown { get => primary?.Shown; set { if (primary != null) primary.Shown = value; } }
    PreviewMode previewMode => primary?.Mode ?? PreviewMode.Sidebar;
    Window previewWindow => primary?.Window;

    /// One pane or two, a card added or retired: every card goes where its mode puts it now.
    void RefreshPreviewHosts()
    {
        if (primary == null) return;
        if (Settings.SinglePane && secondary is { } retired)
        {
            secondary = null;
            foreach (var window in new[] { retired.Window, retired.SpareWindow })
                if (window != null) { releasingPreviewWindows.Add(window); window.Content = null; window.Close(); }
            retired.Window = retired.SpareWindow = null;
            PaneView.Detach(retired); retired.Session.Dispose();
            Right.UpdatePreviewSlot();
        }
        else if (!Settings.SinglePane && secondary == null) secondary = new PreviewCard(this, Right, UpdatePreviewHeading);
        foreach (var card in Cards) { if (card.Window == null) PlaceCard(card); UpdatePreviewModeButtons(card); }
        PreviewFollow();
    }

    /// Docked inside the pane in one pane; picture in picture over the pane's list otherwise.
    void PlaceCard(PreviewCard card) => card.Pane.HostPreview(card, card.Mode == PreviewMode.Sidebar && Settings.SinglePane);

    internal void TogglePin(PreviewCard card)
    {
        if (card.Session.Entry == null) return;
        card.Pinned = !card.Pinned; UpdatePreviewModeButtons(card);
        if (!card.Pinned) PreviewFollow();
    }

    void UpdatePreviewHeading(PreviewCard card, string text)
    {
        card.PreviewTitle.Text = text; card.PreviewHeader.DataContext = text.Length > 0 ? card.Session.Entry : null;
        var icon = PreviewControls.RendererIcon(card.Session.RendererId);
        if (icon != null) card.PreviewAppIcon.Source = icon;
        else card.PreviewAppIcon.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(Entry.SmallIcon)) { Source = card.PreviewHeader.DataContext });
        card.PreviewAppIcon.ToolTip = card.Session.RendererDescription;
        AutomationProperties.SetName(card.PreviewAppIcon, card.Session.RendererDescription ?? "Preview icon");
        if (card.Window != null) { card.Window.Title = text; card.Window.Icon = icon ?? card.Session.Entry?.SmallIcon; }
        UpdatePreviewModeButtons(card);
    }

    internal void ToggleCardWindow(PreviewCard card) => MoveHost(card, card.Mode == PreviewMode.Windowed ? PreviewMode.Sidebar : PreviewMode.Windowed);
    internal void ToggleCardPip(PreviewCard card) => MoveHost(card, card.Mode == PreviewMode.PictureInPicture ? PreviewMode.Sidebar : PreviewMode.PictureInPicture);
    /// The card's close button, and its floating window's own close (title bar, Alt+F4).
    /// PREVIEW-45 (owner on 1.1.153): "why should this window close? Isn't it dependent on the preview pane toggle? It should only hide when nothing is focused, not close".
    /// The floating window follows the preview toggle: closing it turns the preview off and hides it, and turning the
    /// preview on shows the same window again. A picture's own window (PREVIEW-43) hides and its card returns to where
    /// it was; the preview stays on or off as it was.
    internal void ClosePreviewFrom(PreviewCard card)
    {
        if (card.Detached && !(Settings.Preview && card.DetachedFrom == PreviewMode.Windowed))
        {
            if (card.DetachedFrom != card.Mode) MoveHost(card, card.DetachedFrom);
            else
            {
                card.Detached = false;
                if (!Settings.Preview) { card.Pinned = false; card.Shown = null; SetPreviewVisible(card, false); card.Session.Clear(); UpdatePreviewModeButtons(card); }
            }
        }
        else if (Settings.Preview) TogglePreview();
        else SetPreviewVisible(card, false);
        card.Pane.FocusList();
    }

    /// PREVIEW-43 (owner on 1.1.152, asked whether double-clicking a picture opens Pathweft's viewer or Windows'): "I would like it to just decouple the image previewer and show it instead, so that the arrows still allow me to browse other files without having to go back and forward".
    /// Double-clicking a picture shows it in the preview's floating window instead of the Windows app. The list keeps
    /// the keyboard, so the arrows move on and the window follows the selection, with the preview on or off. Closing
    /// the window hides it and the card returns to where it was (PREVIEW-45).
    internal bool OpenImageDetached(PaneView pane, Entry entry)
    {
        if (quick != null || PreviewModules.Candidates(entry).FirstOrDefault()?.Id != "image") return false;
        if (Cards.FirstOrDefault(c => c.Pane == pane) is not { } card) return false;
        if (!card.Detached) card.DetachedFrom = card.Mode;
        card.Detached = true; card.Pinned = false;
        if (card.Session.Entry?.Path != entry.Path) { card.Shown = entry.Path; card.Session.Show(entry); UpdatePreviewModeButtons(card); }
        if (card.Mode != PreviewMode.Windowed) MoveHost(card, PreviewMode.Windowed);
        else SetPreviewVisible(card, true);
        pane.FocusList();
        return true;
    }

    void MovePreviewHost(PreviewMode destination) { if (primary != null) MoveHost(primary, destination); }
    void ResetPreviewHosts() { foreach (var card in Cards) MoveHost(card, PreviewMode.Sidebar); }

    // PREVIEW-44: a floating preview window inside its Closing, or between Closing and Closed, must not be shown or
    // hidden; a focus change while it closes (the owner window takes the keyboard back) re-runs the selection follow,
    // and Show() then ended Pathweft. PREVIEW-45: the windows Pathweft itself closes (a retired card's, at exit);
    // any other close of a floating preview window is turned into hiding it.
    readonly HashSet<Window> closingPreviewWindows = new(), releasingPreviewWindows = new();
    void MoveHost(PreviewCard card, PreviewMode destination)
    {
        if (changingPreviewHost || card.Mode == destination) return;
        if (destination != PreviewMode.Sidebar && card.Session.Entry == null) return;
        changingPreviewHost = true;
        try
        {
            // Move the whole existing card. The session, content, HWND, native document,
            // playback and archive lease keep their identities.
            // PREVIEW-45: the floating window is hidden, not closed, and shown again in its place and size.
            if (card.Window is { } previous) { card.Window = null; previous.Content = null; previous.Hide(); card.SpareWindow = previous; }
            else PaneView.Detach(card);
            card.Mode = destination;
            card.Pane.UpdatePreviewSlot();
            if (destination == PreviewMode.Windowed)
            {
                card.Width = card.Height = double.NaN; card.Margin = new Thickness(0); card.ShowPipGrips(false);
                card.HorizontalAlignment = HorizontalAlignment.Stretch; card.VerticalAlignment = VerticalAlignment.Stretch;
                var window = card.SpareWindow ?? NewPreviewWindow(card);
                card.SpareWindow = null; card.Window = window;
                window.Content = card; window.Title = card.PreviewTitle.Text;
                window.Icon = PreviewControls.RendererIcon(card.Session.RendererId) ?? card.Session.Entry.SmallIcon;
                ApplyPreviewAppearance(); ShowPreviewWindow(window);
            }
            else
            {
                PlaceCard(card);
                if (destination == PreviewMode.Sidebar) card.Shown = card.Session.Entry?.Path;
            }
            UpdatePreviewModeButtons(card); SetPreviewVisible(card, card.Session.Entry != null);
            if (destination != PreviewMode.Windowed && card.Detached)
            {
                card.Detached = false;
                if (!Settings.Preview) { card.Pinned = false; card.Shown = null; SetPreviewVisible(card, false); card.Session.Clear(); UpdatePreviewModeButtons(card); }
            }
        }
        finally { changingPreviewHost = false; }
    }

    Window NewPreviewWindow(PreviewCard card)
    {
        var window = new Window
        {
            Owner = this, Width = 840, Height = 680, MinWidth = 360, MinHeight = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ShowActivated = false,
            Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize
        };
        window.SetResourceReference(Control.BackgroundProperty, "Palette.F2161B24");
        AuxiliaryWindows.Prepare(window, card, scaleContent: false);
#if DEBUG
        HiddenTrialPresentation.Prepare(window);
#endif
        window.SourceInitialized += (_, _) => ApplyAcrylic(window);
        window.Closing += (_, change) =>
        {
            // Listed first, so a focus change or another handler inside this Closing never shows or hides it.
            closingPreviewWindows.Add(window);
            if (change.Cancel || closingPreviews || previewCloseAccepted || releasingPreviewWindows.Contains(window))
            {
                if (change.Cancel) Dispatcher.BeginInvoke(() => closingPreviewWindows.Remove(window));
                return;
            }
            change.Cancel = true;
            Dispatcher.BeginInvoke(() =>
            {
                closingPreviewWindows.Remove(window);
                if (card.Window == window) ClosePreviewFrom(card);
                else if (window.IsVisible) window.Hide();
            });
        };
        window.Closed += (_, _) =>
        {
            closingPreviewWindows.Remove(window); releasingPreviewWindows.Remove(window);
            if (card.SpareWindow == window) card.SpareWindow = null;
            if (card.Window != window) return;
            // Windows closed it anyway (session end, application shutdown).
            card.Window = null; window.Content = null;
            if (!closingPreviews) MoveHost(card, PreviewMode.Sidebar);
        };
        return window;
    }

    void SetPreviewVisible(PreviewCard card, bool visible)
    {
        bool appearing = visible && card.Visibility != Visibility.Visible;
        card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (appearing) Motion.Enter(card, ms: 120); // a fade only: hosted viewers draw in their own windows
        if (card.Window is { } window && !closingPreviewWindows.Contains(window))
        {
            if (!visible) window.Hide();
            else if (!window.IsVisible) ShowPreviewWindow(window);
        }
        card.Pane.UpdatePreviewSlot();
    }

    // PREVIEW-50 (owner on 1.1.171, "Pathweft just crashed"): WPF throws when a window with ShowActivated = false is shown
    // maximized, and a floating preview window hidden while maximized keeps that state. Show it activated, then give the
    // keyboard back to Pathweft's window (the preview window is owned, so it stays above) so the arrows keep browsing.
    void ShowPreviewWindow(Window window)
    {
        if (window.WindowState != WindowState.Maximized) { window.Show(); return; }
        window.ShowActivated = true;
        try { window.Show(); }
        finally { window.ShowActivated = false; }
        Activate();
    }

    void UpdatePreviewModeButtons() { foreach (var card in Cards) UpdatePreviewModeButtons(card); }
    void UpdatePreviewModeButtons(PreviewCard card)
    {
        string pin = card.Pinned ? "Unpin preview and follow selection" : "Pin this preview";
        card.PreviewPinButton.ToolTip = pin; AutomationProperties.SetName(card.PreviewPinButton, pin);
        AutomationProperties.SetItemStatus(card.PreviewPinButton, card.Pinned ? "Pinned" : "Following selection");
        card.PreviewPinButton.Tag = card.Pinned ? "on" : null; card.PreviewPinButton.IsEnabled = card.Session.Entry != null;
        UpdateMarkButtons(card); // OPUS-08
        string back = Settings.SinglePane ? "Return preview to the pane" : "Return preview to picture in picture";
        string floating = card.Mode == PreviewMode.Windowed ? back : "Open preview in a floating window";
        string pip = card.Mode == PreviewMode.PictureInPicture ? "Return preview to the pane" : "Picture in picture inside Pathweft";
        card.PreviewWindowButton.ToolTip = floating; AutomationProperties.SetName(card.PreviewWindowButton, floating);
        card.PreviewPipButton.ToolTip = pip; AutomationProperties.SetName(card.PreviewPipButton, pip);
        // two panes: picture in picture is the only in-app place, so there is nothing to switch to
        card.PreviewPipButton.Visibility = Settings.SinglePane ? Visibility.Visible : Visibility.Collapsed;
        card.PreviewWindowButton.Content = card.Mode == PreviewMode.Windowed ? "\uE73F" : "\uE8A7";
        // docked it is part of the pane's surface; over the list or in a window it needs a solid one
        if (card.Window == null && card.Mode == PreviewMode.Sidebar && Settings.SinglePane) card.SetResourceReference(Border.BackgroundProperty, "Palette.0DFFFFFF");
        else card.SetResourceReference(Border.BackgroundProperty, "Palette.F2161B24");
    }
}
