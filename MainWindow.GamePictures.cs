// GAME-12 (docs/GAMES-PICTURES.md): the panes and the preview follow the kept game pictures; "Get game pictures" for a cloud folder.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Games;
using FileExplorer.Preview;

namespace FileExplorer;

public partial class MainWindow
{
    /// The folders whose pictures are being fetched.
    readonly Dictionary<string, CancellationTokenSource> gamePictureRuns = new(StringComparer.OrdinalIgnoreCase);

    void FollowGamePictures()
    {
        void Arrived(string path) => Dispatcher.BeginInvoke(() => { Left.GamePictureArrived(path); Right.GamePictureArrived(path); });
        // a card on screen stays: read again for it, an online file would be downloaded and its picture kept anew
        void Cleared(bool switches) => Dispatcher.BeginInvoke(() => { Left.GamePicturesCleared(); Right.GamePicturesCleared(); });
        void OtherKeys() => Dispatcher.BeginInvoke(PreviewSession.RefreshSwitch);
        KeptPictures.Arrived += Arrived; KeptPictures.Cleared += Cleared; SwitchKeyFile.Changed += OtherKeys;
        Closed += (_, _) =>
        {
            KeptPictures.Arrived -= Arrived; KeptPictures.Cleared -= Cleared; SwitchKeyFile.Changed -= OtherKeys;
            foreach (var run in gamePictureRuns.Values) run.Cancel();
        };
    }

    /// The folder whose games the command would read: the one selected, or the pane's own when nothing is. Null: nothing in it is online only.
    /// A folder that does not answer in time has the command: its plan looks at every file, and says so when there is nothing to do.
    string GamePicturesFolder(PaneView p, List<Entry> selected)
    {
        if (selected.Count > 1) return null;
        if (selected.Count == 0)
            return !p.InSearch && !PaneView.IsVirtual(p.Dir) && p.Items.Any(e => !e.IsDir && CloudVolumes.OnlineOnly(e.Path, e.Attributes)) ? p.Dir : null;
        string folder = selected[0].FolderTarget;
        if (folder == null || PaneView.IsVirtual(folder) || RemoteAddress.IsRemote(folder)) return null;
        return CloudVolumes.OnGoogleDrive(folder) || BrowsedPath.Ask(() => AnyOnline(folder), true) ? folder : null;
    }
    /// A folder that is gone or closed to the user has no command, and its menu opens as before.
    static bool AnyOnline(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles().Any(f => HashCache.IsPlaceholder(f.Attributes)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    MenuItem GamePicturesItem(string folder) => Item("Get game pictures…", "\uE7FC", "", () => GetGamePictures(folder), !gamePictureRuns.ContainsKey(folder));

#if DEBUG
    internal Func<string, string, bool> GamePicturesAnswerForVerification;
    internal Task GamePicturesForVerification = Task.CompletedTask;
#endif
    void GetGamePictures(string folder)
    {
        var work = GetGamePicturesAsync(folder);
#if DEBUG
        GamePicturesForVerification = work;
#endif
    }
    async Task GetGamePicturesAsync(string folder)
    {
        if (gamePictureRuns.ContainsKey(folder)) return;
        var cancel = gamePictureRuns[folder] = new CancellationTokenSource();
        var text = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320, Text = "Looking for games…" };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var stop = new Button { Content = "Cancel", Padding = new(8, 2, 8, 2), Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Ghost") };
        System.Windows.Automation.AutomationProperties.SetName(stop, "Cancel getting game pictures");
        stop.Click += (_, _) => { cancel.Cancel(); stop.IsEnabled = false; };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 0, 0, 0), Children = { text, stop } };
        GamePicturesLines.Children.Add(line);
        string outcome = null;
        try
        {
            var plan = Task.Run(() => GamePicturesRun.Plan(folder, cancel.Token));
            if (await Task.WhenAny(plan, Task.Delay(Timeout.Infinite, cancel.Token)) != plan)
            {
                _ = plan.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return;
            }
            var run = await plan;
            if (run.Work.Count == 0) { outcome = "Every game here has its picture already, or no file here can have one"; return; }
            string games = run.Work.Count == 1 ? "1 game" : $"{run.Work.Count:N0} games";
            if (!Ask($"Get the pictures of {games}?", $"Pathweft reads at most 16 MB of each. The cloud drive may download whole files for it: up to {Fmt(run.Bytes)} ({run.Bytes:N0} bytes).")) return;
            await run.Run(() => text.Text = $"Game pictures: {run.Done:N0} of {run.Work.Count:N0}", cancel.Token);
            outcome = (cancel.IsCancellationRequested ? "Cancelled. " : run.Stopped != null ? $"Stopped, as {run.Stopped} " : "")
                + $"Game pictures: {run.Found:N0} found in {games}" + (run.LeftOut > 0 ? $", {run.LeftOut:N0} left out (changed or not readable)" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { outcome = "Game pictures: " + ex.Message; }
        finally
        {
            gamePictureRuns.Remove(folder);
            GamePicturesLines.Children.Remove(line);
            if (outcome != null) Status.Text = outcome;
        }

        bool Ask(string question, string detail)
        {
#if DEBUG
            if (GamePicturesAnswerForVerification is { } answer) return answer(question, detail);
#endif
            return PromptDialog.Choose(this, question, detail, "Get pictures", "Cancel") == 0;
        }
    }
}
