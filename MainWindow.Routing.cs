using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileExplorer;

public partial class MainWindow : Window
{

    // Windows only lets a window it didn't see clicked come to the front if its process has just had
    // input. An empty mouse event is input and does nothing else (PowerToys does the same). The Alt tap
    // used before could reach this window once it was already in front, and the next Space then opened
    // its system menu instead of Quick View.
    void TakeForeground()
    {
        int size = IntPtr.Size == 8 ? 40 : 28; // one INPUT; all zero = a mouse event that moves nothing
        SendInput(1, new byte[size], size);
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);


    /// An open Settings, Help, What's new or update offer to the front. Activate alone leaves a window minimized to the taskbar
    /// where it is, so the gear did nothing then (1.0.48 report).
    internal static void Bring(Window w)
    {
#if DEBUG
        if(HiddenTrialPresentation.SuppressFocus(w))return;
#endif
        if (w.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(w); // as its taskbar button does: maximized again if it was
        w.Activate();
    }

    SettingsWindow settingsWindow;
    void OpenSettings()
    {
        if (settingsWindow != null) { Bring(settingsWindow); return; }
        settingsWindow = new SettingsWindow(this);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }
    void Settings_Click(object s, RoutedEventArgs e) => OpenSettings();
    /// THERM-34: the Cooling tab's Cooler settings.
    internal void OpenCoolerSettings()
    {
        OpenSettings();
        settingsWindow?.SelectCooler();
    }
    internal void OpenStorageSettings()
    {
        OpenSettings();
        settingsWindow.SelectStorage();
    }

    HelpWindow helpWindow;
    internal void OpenHelp()
    {
        if (helpWindow != null) { Bring(helpWindow); return; }
        helpWindow = new HelpWindow(this);
        helpWindow.Closed += (_, _) => helpWindow = null;
        helpWindow.Show();
    }
    void Help_Click(object s, RoutedEventArgs e) => OpenHelp();
    void OpenHelp(string word) { OpenHelp(); helpWindow?.Look(word); }


    public void OpenFromOutside(string path)
    {
#if DEBUG
        if(S8ShellTrial.Enabled&&path=="--s8-close"){Quit();return;}
#endif
        if (startHidden) FinishHiddenStart(); // opened before the sign-in start finished drawing
        // SAB-09: a Start menu result previewed with Space: the preview window alone comes to the front
        if (path != null && path.StartsWith(PreviewRequest, StringComparison.Ordinal)) { PreviewFound(path[PreviewRequest.Length..]); return; }
        if (!IsVisible) Show(); // hidden to the notification area
        if (!string.IsNullOrEmpty(path)) OpenPath(active, path);
#if DEBUG
        if(S8ShellTrial.Enabled){CaptureShellRequest(path);return;}
        if(HiddenTrialPresentation.SuppressFocus(this))return;
#endif
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // Win+E arrives straight from the agent now, which can't pass on the right to take focus (a
        // process started only to relay it could, at ~175 ms a press).
        TakeForeground();
        // a brief Topmost flip gets the window above others even when Windows refuses a plain Activate
        Topmost = true; Topmost = false;
        Activate();
        active.FocusList();
    }

    /// THERM-06: the taskbar readout's Settings (Settings, Thermals) and "Open Thermals page" (Performance, Thermals).
    async void OpenThermals(string what)
    {
        if (what == "settings") { OpenSettings(); settingsWindow?.SelectThermals(); }
        else if (what == "page")
        {
            if (Mode != SpecialMode.Performance) await ToggleMode(SpecialMode.Performance);
            performance.Select(PerformancePanel.Thermals);
        }
    }

    /// SAB-06: "?search=<text>" opens a new This PC tab searching the index for the text.
    internal const string SearchRequest = "?search=";
    /// SAB-09: the Start menu's See more results with its match toggles on: "?search-match=<flags>;<text>".
    internal const string MatchedSearchRequest = "?search-match=";
    /// SAB-09: Space on a Start menu search result: "?preview=<path>" shows it in Pathweft's preview window.
    internal const string PreviewRequest = "?preview=";
    /// THERM-06: the taskbar readout (Pathweft helper) asks for "?thermals=settings" or "?thermals=page".
    internal const string ThermalsRequest = "?thermals=";
    /// AMB-29: the light engine's shortcut that shows the Lights page, passed on by the Pathweft helper.
    /// AMB-56: also "map", "day", "devices" and "settings".
    internal const string LightsRequestFor = "?lights=", LightsRequest = LightsRequestFor + "page";
    internal static string SearchRequestFor(string text, FileExplorer.Search.SearchMatchOptions match) =>
        match == FileExplorer.Search.SearchMatchOptions.None ? SearchRequest + text : MatchedSearchRequest + (int)match + ";" + text;

    /// A folder opens as a new tab; a file opens its folder with the file selected — what "show in
    /// folder" asks for (the agent passes those on from Explorer windows other programs open). A folder
    /// already open in a tab, in either pane, is switched to instead of opened twice.
    void OpenPath(PaneView pane, string path)
    {
        // SAB-06 (S6b): the Start menu's Computer and "See more results" ('?' is never in a path)
        if (path == PaneView.ThisPC) { pane.NewStartTab(); SetActive(pane); return; }
        if (path.StartsWith(SearchRequest, StringComparison.Ordinal))
        {
            pane.NewStartTab(); SetActive(pane);
            if (path.Length > SearchRequest.Length) pane.Search(path[SearchRequest.Length..]);
            return;
        }
        if (path.StartsWith(MatchedSearchRequest, StringComparison.Ordinal))
        {
            var rest = path[MatchedSearchRequest.Length..];
            int semi = rest.IndexOf(';');
            if (semi <= 0 || !int.TryParse(rest[..semi], out int flags)) return;
            pane.NewStartTab(); SetActive(pane);
            if (rest.Length > semi + 1) pane.SearchMatching(rest[(semi + 1)..], (FileExplorer.Search.SearchMatchOptions)(flags & 15));
            return;
        }
        if (path.StartsWith(ThermalsRequest, StringComparison.Ordinal))
        {
            var what = path[ThermalsRequest.Length..];
            Dispatcher.BeginInvoke(() => OpenThermals(what), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        if (path.StartsWith(LightsRequestFor, StringComparison.Ordinal))
        {
            Dispatcher.BeginInvoke(() => _ = ShowLightsPageAsync(path[LightsRequestFor.Length..]), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        // at a first start the window is shown first, so the preview opens over it
        if (path.StartsWith(PreviewRequest, StringComparison.Ordinal))
        {
            var target = path[PreviewRequest.Length..];
            Dispatcher.BeginInvoke(() => PreviewFound(target), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        string folder, select = null;
        try
        {
            if (File.Exists(path)) { folder = Path.GetDirectoryName(Path.GetFullPath(path)); select = Path.GetFileName(path); }
            else if (PaneView.IsRemote(path) || Directory.Exists(path)) folder = Path.GetFullPath(path);
            else { Status.Text="Location unavailable: "+path;return; }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        if (TabShowing(folder) is var (open, i))
        {
            open.ShowTab(i, select);
            SetActive(open);
            return;
        }
        pane.NewTab();
        pane.Navigate(folder, select);
    }

    /// SAB-09: a file or folder the Start menu's search found, in the preview window (Space or Esc closes it). Owned by
    /// the main window only while that is on screen, so a preview from the menu shows when Pathweft is hidden or minimized.
    void PreviewFound(string target)
    {
        int missing = 0;
        var entry = PaneView.MemberEntry(target, ref missing);
        if (missing > 0) { if (IsVisible) Status.Text = entry.Message + ": " + target; return; }
        InspectShellClass(active, entry, IsVisible && WindowState != WindowState.Minimized ? this : null, standalone: true);
    }

    /// A file found elsewhere in Pathweft (Find duplicates): its folder, with it selected, in the active pane.
    internal void ShowFile(string path)
    {
        OpenPath(active, path);
#if DEBUG
        if (!HiddenTrialPresentation.Enabled)
#endif
        { active.FocusList(); Activate(); }
    }

    /// Find duplicates in this folder (and its subfolders, if asked in the window), in a window of its own.
    void FindDuplicates(params string[] folders) => new DuplicatesWindow(this, folders).Show();

    // An explicit Explorer action bypasses the default folder verb; no watcher takes it over.
    static void OpenInExplorer(string arguments) => Process.Start("explorer.exe", arguments);

}
