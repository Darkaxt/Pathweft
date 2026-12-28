// GAME-09a, GAME-12 (docs/GAMES-PICTURES.md): Settings, Previews, Game files: the user's own Switch key file, and the pictures kept.
using System.IO;
using System.Windows;
using FileExplorer.Games;

namespace FileExplorer;

public partial class SettingsWindow
{
#if DEBUG
    internal Task GameFilesForVerification = Task.CompletedTask;
#endif
    int gameFilesAsked;
    /// Pictures come and go while Settings is open: the count and Clear follow, a few times a second at most.
    void FollowGameFiles()
    {
        int waiting = 0;
        void Changed()
        {
            if (Interlocked.Exchange(ref waiting, 1) == 1) return;
            Dispatcher.BeginInvoke(async () => { await Task.Delay(300); Volatile.Write(ref waiting, 0); RefreshGameFiles(); });
        }
        KeptPictures.Changed += Changed;
        Closed += (_, _) => KeptPictures.Changed -= Changed;
    }
    void RefreshGameFiles()
    {
        var work = Show();
#if DEBUG
        GameFilesForVerification = work;
#endif
        async Task Show()
        {
            string path = Settings.SwitchKeyFile;
            int asked = ++gameFilesAsked;
            SwitchKeysRemove.IsEnabled = path != "";
            SwitchKeysText.ToolTip = path == "" ? null : path;
            SwitchKeysText.Text = path == "" ? "None chosen" : Path.GetFileName(path);
            // the file can be on a drive that takes its time
            var (problem, kept) = await Task.Run(() => (path == "" ? null : SwitchKeyFile.Problem(), KeptPictures.OnDisk()));
            if (path != Settings.SwitchKeyFile || asked != gameFilesAsked) return;
            if (path != "") SwitchKeysText.Text = $"{Path.GetFileName(path)} · {problem ?? "the keys needed were found"}";
            bool stay = KeptPictures.NotCleared;
            GamePicturesUsed.Text = stay ? "Not cleared on disk: Windows does not let the kept files be changed now" : kept.Count == 0 ? "No game pictures kept" : $"{kept.Count:N0} game files remembered, {MainWindow.Fmt(kept.Bytes)}";
            GamePicturesClear.IsEnabled = stay || kept.Count > 0;
        }
    }

    void SwitchKeysChoose_Click(object s, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Switch key file", Filter = "Key files|*.keys;*.txt|All files|*.*" };
        if (pick.ShowDialog(this) == true) UseSwitchKeys(pick.FileName);
    }
    void SwitchKeysRemove_Click(object s, RoutedEventArgs e) => UseSwitchKeys("");
    internal void UseSwitchKeys(string path)
    {
        Settings.SwitchKeyFile = path;
        Settings.Save();
        SwitchKeysChanged();
    }
    /// What Switch files showed came from the keys before.
    async void SwitchKeysChanged()
    {
        await Task.Run(SwitchKeyFile.Chose);
        RefreshGameFiles();
    }

    async void GamePicturesClear_Click(object s, RoutedEventArgs e)
    {
        GamePicturesClear.IsEnabled = false;
        await Task.Run(() => KeptPictures.Clear());
        RefreshGameFiles();
    }
}
