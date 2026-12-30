using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileExplorer.Preview;

namespace FileExplorer;

// All preview surfaces use the same built-in module selection/lifecycle.
public partial class MainWindow
{
    Window quick;
    ContentControl quickBody;
    PaneView quickSource;
    PreviewSession sidePreview, quickPreview; // sidePreview: the left (or only) pane's card's session
    string quickShown;
    Entry quickExplicit;
    bool closingPreviews, previewCloseAccepted;
    static HashSet<string> Set(params string[] extensions) => new(extensions, StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> ZipExt = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".jar", ".nupkg", ".apk", ".vsix", ".whl" };

    void InitializePreviews()
    {
        primary = new PreviewCard(this, Left, UpdatePreviewHeading);
        sidePreview = primary.Session;
        RefreshPreviewHosts();
        // Await actual owned work before the application's dispatcher exits.
        Closing += async (_, change) =>
        {
            if (previewCloseAccepted) return;
            closingPreviews = true;
            foreach(var card in Cards){card.Pinned=false;card.Shown=null;}
            PreviewSession.ClearAll();
            quickShown = null;
            if (change.Cancel) { ResetPreviewHosts();closingPreviews = false; return; } // normal notification-area hide
            change.Cancel = true;
            await StopUpdateChecks();
            await Task.WhenAll(Left.DrainSpaceAndSizesAsync(),Right.DrainSpaceAndSizesAsync());
            await PreviewSession.DrainAsync();
            await driveRefreshWork;
            await Task.WhenAll(Left.driveListingWork,Right.driveListingWork);
            await Task.WhenAll(jobs.Select(job => job.Completion));
            // Finished dispatches precede this turn's barrier; drain durable undo
            // saves before the dispatcher and its completion handlers disappear.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            await FinishUndoWork();
            await ClosePanelsAsync();
            ResetPreviewHosts();
            // Only a real exit gets here. Quit has given its mark back since, and the notification area would keep the window without it.
            previewCloseAccepted = quitting = true;
            _ = Dispatcher.BeginInvoke(Close);
        };
        Closed += (_, _) => { foreach(var card in Cards)card.Session.Dispose(); Archive.ForgetPasswords(); ArchiveContent.ReleaseNested(); }; // nested archives were written back as they changed
    }
    void ApplyPreview()
    {
        UpdateCommandStates();
        foreach(var card in Cards)if(card.Mode==PreviewMode.Sidebar&&!card.Pinned)card.Shown=null;
        if(Settings.Preview)PreviewFollow();
        // PREVIEW-45: off hides every card where it is; a floating window stays a window and comes back with the preview.
        // A picture's own window (PREVIEW-43) ends and its card returns to where it was.
        else foreach(var card in Cards){if(card.Detached){MoveHost(card,card.DetachedFrom);card.Detached=false;}card.Pinned=false;card.Shown=null;SetPreviewVisible(card,false);card.Session.Clear();UpdatePreviewModeButtons(card);}
    }
    void TogglePreview() { Settings.Preview = !Settings.Preview; Settings.Save(); ApplyPreview(); }
    void Preview_Click(object sender, RoutedEventArgs e) { TogglePreview(); active.FocusList(); }
    void PreviewFollow()
    {
        if (closingPreviews) return;
        if (quick != null)
        {
            foreach(var card in Cards)SetPreviewVisible(card,false);
            var selected = quickExplicit??quickSource?.List.SelectedItem as Entry;
            if (PreviewHeld(selected?.Path)) return;
            if (selected?.Path != quickShown) { quickShown = selected?.Path; quickPreview.Show(selected); }
            return;
        }
        // PREVIEW-43: a picture's own window keeps following the selection with the preview off.
        foreach(var card in Cards)if(Settings.Preview||card.Detached)Follow(card);
    }
    /// PREVIEW-41: each card shows its own pane's selection.
    void Follow(PreviewCard card)
    {
        var entry = card.Pane.List.SelectedItem as Entry;
        if(entry?.IsUp==true||PreviewHeld(entry?.Path))entry=null;
        if(card.Pinned&&card.Session.Entry!=null){SetPreviewVisible(card,true);return;}
        SetPreviewVisible(card,entry!=null);
        if (entry?.Path == card.Shown) return;
        card.Shown = entry?.Path; card.Session.Show(entry);UpdatePreviewModeButtons(card);
    }
    /// PREVIEW-42: "The previewer shouldn't hold files captive" (owner, 2026-11-30). Before Pathweft moves, renames or
    /// deletes items, every preview showing one of them (or something inside a folder among them) closes and its
    /// renderer lets go of the file; the operation starts once that release finished (at most 5 s, so a stuck renderer
    /// can't hold the operation forever). Until EndPreviewHold, those items aren't previewed again. Null: nothing to release.
    readonly List<string> previewHeld = new();
    static bool Within(string path, IEnumerable<string> roots) => path != null && roots.Any(root =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
    internal Task ReleasePreviews(IEnumerable<string> paths)
    {
        var roots = paths.Select(p => System.IO.Path.TrimEndingDirectorySeparator(p)).ToList();
        bool released = false;
        foreach (var card in Cards)
            if (Within(card.Session.Entry?.Path, roots)) { card.Pinned = false; card.Shown = null; card.Session.Clear(); UpdatePreviewModeButtons(card); released = true; }
        if (quickPreview != null && Within(quickPreview.Entry?.Path, roots)) { quickPreview.Clear(); quickShown = null; released = true; }
        if (!released) return null;
        previewHeld.AddRange(roots);
        return Task.WhenAny(PreviewSession.DrainAsync(), Task.Delay(TimeSpan.FromSeconds(5)));
    }
    internal void EndPreviewHold(IEnumerable<string> paths)
    {
        foreach (var root in paths.Select(p => System.IO.Path.TrimEndingDirectorySeparator(p))) previewHeld.Remove(root);
        PreviewFollow();
    }
    bool PreviewHeld(string path) => previewHeld.Count > 0 && Within(path, previewHeld);
    void QuickView() => ToggleQuickView(active, this);
    /// An explicit entry in the preview window. Standalone (SAB-09, a Start menu result): without an owner when none is
    /// given, centred on the screen and brought to the front.
    internal void InspectShellClass(PaneView source,Entry entry,Window previewOwner=null,bool standalone=false)
    {
        if(quick!=null)quick.Close();
        ToggleQuickView(source,standalone?previewOwner:previewOwner??this);
        quickExplicit=entry;quickShown=entry.Path;quickPreview.Show(entry);
        if(standalone){quick.Topmost=true;quick.Topmost=false;quick.Activate();}
    }
    internal void ToggleQuickView(PaneView source, Window owner)
    {
        ResetPreviewHosts();
        if (quick != null) { quick.Close(); return; }
        foreach(var card in Cards){card.Session.Clear();card.Pinned=false;card.Shown=null;}
        quickSource = source;UpdatePreviewModeButtons();
        quickBody = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        quick = new Window
        {
            Owner = owner, Width = 1000, Height = 720, MinWidth = 420, MinHeight = 320,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, Content = quickBody,
            Foreground = Foreground, FontFamily = FontFamily, FontSize = 12, ShowInTaskbar = false
        };
        quick.SetResourceReference(Control.BackgroundProperty, "Palette.161B24");
        AuxiliaryWindows.Prepare(quick,quickBody,scaleContent:false);
#if DEBUG
        HiddenTrialPresentation.Prepare(quick);
#endif
        quick.SourceInitialized += (_, _) => ApplyAcrylic(quick);
        quickPreview = new(this, quickBody, text => { if (quick != null){quick.Title = text;quick.Icon=PreviewControls.RendererIcon(quickPreview?.RendererId)??quickPreview?.Entry?.SmallIcon;} }, autoplay: true);
        void Follow() => PreviewFollow();
        source.StatsChanged += Follow;
        quick.Closed += (_, _) =>
        {
            source.StatsChanged -= Follow;
            quickPreview.Dispose(); quickPreview = null;
            quick = null; quickBody = null; quickSource = null; quickShown = null;
            quickExplicit=null;
#if DEBUG
            if (!HiddenTrialPresentation.Enabled)
#endif
                if(source.IsVisible)source.FocusList();
            PreviewFollow();
        };
        quick.PreviewKeyDown += (_, key) =>
        {
            if(key.Key!=Key.Escape&&IsPreviewInput(key.OriginalSource as DependencyObject))return;
            if (key.Key is Key.Space or Key.Escape) { quick.Close(); key.Handled = true; }
            else if(quickExplicit!=null)return;
            else if (MarkKey(key.Key)) key.Handled = true; // OPUS-08
            else if (quickPreview.HandleKey(key.Key)) key.Handled = true;
            else if (key.Key is Key.Up or Key.Down)
            {
                var list = source.List;
                if (list.Items.Count > 0)
                {
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + (key.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
                    list.ScrollIntoView(list.SelectedItem); PreviewFollow();
                }
                key.Handled = true;
            }
        };
        ApplyPreviewAppearance(); quick.Show(); PreviewFollow();
    }
    static bool IsPreviewInput(DependencyObject value)
    {
        for(var current=value;current!=null;current=current is Visual||current is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(current):LogicalTreeHelper.GetParent(current))
            if(current is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox or DataGrid)return true;
        return false;
    }
    internal void RefreshPreviewModules() { ApplyPreviewAppearance(); PreviewSession.RefreshAll(); }
    void ApplyPreviewAppearance()
    {
        if (quickBody != null) quickBody.LayoutTransform = Settings.TextScale > 1 ? new ScaleTransform(Settings.TextScale, Settings.TextScale) : null;
        foreach(var card in Cards)card.LayoutTransform=card.Mode==PreviewMode.Windowed&&Settings.TextScale>1?new ScaleTransform(Settings.TextScale,Settings.TextScale):null;
        UpdatePreviewModeButtons();
    }
}
