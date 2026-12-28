#if DEBUG
// GAME-08, GAME-09, GAME-12b to GAME-12e (docs/GAMES-PICTURES.md): what nothing may open, and what changes while a list or a card shows it.
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Games;
using FileExplorer.Preview;

namespace FileExplorer;

public partial class MainWindow
{
    /// Files that are online only: known from a list, from the index, or named by a sheet.
    async Task CheckClosedGames(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-closed")).FullName;
        string Put(string name, byte[] data, bool online)
        {
            string path = Path.Combine(folder, name); File.WriteAllBytes(path, data);
            if (online) File.SetAttributes(path, FileAttributes.Offline);
            return path;
        }
        byte[] game = SampleGame3ds("Orbit Example"), track = SampleDreamcast("COMET DISC");
        for (int i = 0; i < 520; i++) Put($"a{i:D3}.txt", [], false);
        string online = Put("online.3dsx", game, true), notes = Put("notes.txt", [1], false);
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>(); var made = new System.Collections.Concurrent.ConcurrentQueue<string>();
        GameFiles.OpenedForVerification = opened.Enqueue; Thumbnails.MadeForVerification = made.Enqueue;
        try
        {
            GamePictures.ForgetForVerification();
            // a hit of the index says nothing of where the file is
            var hit = new Entry { Path = online, Name = "online.3dsx", Size = game.Length, Modified = File.GetLastWriteTime(online) };
            check(await Task.Run(() => GamePictures.For(hit, 32, CancellationToken.None) == null && GamePictures.LeaveClosed(hit)) && opened.IsEmpty, "GAME-12b: an online game found by the index is not opened for its picture");
            await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
            Left.SetView(PaneView.ViewMode.IconsL); await Left.ThumbsCompletionForVerification;
            check(opened.IsEmpty && made.Contains(notes) && !made.Contains(online) && await GameUntil(() => Left.Items.Single(e => e.Path == online).Thumb != null),
                $"GAME-12b: Windows is not asked to make the tile of an online game, and it shows its type's icon ({opened.Count} opened, others made: {made.Contains(notes)}, this one: {made.Contains(online)})");
            check(GamePicturesFolder(Left, []) == folder && GamePicturesFolder(Left, [GameFolderEntry(folder)]) == folder, "GAME-12d: an online game behind 500 other files is enough for the command");

            string sheet = Put("disc.gdi", "1\r\n1 45000 4 2048 track03.raw 0\r\n"u8.ToArray(), false), data = Put("track03.raw", track, true);
            using (var cancel = new CancellationTokenSource())
            {
                var run = await Task.Run(() => GamePicturesRun.Plan(folder, CancellationToken.None));
                GameFiles.OpenedForVerification = path => { opened.Enqueue(path); if (path == sheet) cancel.Cancel(); };
                await run.Run(() => { }, cancel.Token); await Task.Delay(200);
                check(run.Work.Count == 2 && opened.Contains(sheet) && !opened.Contains(data), "GAME-12d: cancelled while a sheet is read, its online track is not opened any more");
                bool ended = false;
                try { await Task.Run(() => GamePicturesRun.Plan(folder, cancel.Token)); } catch (OperationCanceledException) { ended = true; }
                check(ended, "GAME-12d: Cancel also ends the look at the folder");
            }
            GameFiles.OpenedForVerification = opened.Enqueue; opened.Clear();
            var changed = await Task.Run(() => GamePicturesRun.Plan(folder, CancellationToken.None));
            File.SetAttributes(data, FileAttributes.Normal); File.WriteAllBytes(data, [.. track, 0]);
            await changed.Run(() => { }, CancellationToken.None);
            check(!opened.Contains(data) && changed.LeftOut == 1, $"GAME-12d: a track that changed after the question is left out, also when it is here now ({changed.LeftOut} left out)");
        }
        finally
        {
            GameFiles.OpenedForVerification = null; Thumbnails.MadeForVerification = null;
            foreach (string file in Directory.GetFiles(folder)) File.SetAttributes(file, FileAttributes.Normal);
            Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, root);
        }
    }

    /// The folder on screen while its games are rewritten.
    async Task CheckRewrittenGames(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-rewritten")).FullName;
        string orbit = Path.Combine(folder, "orbit.3dsx"), sheet = Path.Combine(folder, "comet.gdi"), track = Path.Combine(folder, "track03.bin");
        File.WriteAllBytes(orbit, SampleGame3ds("Orbit Example")); File.WriteAllText(sheet, "1\r\n1 45000 4 2048 track03.bin 0\r\n"); File.WriteAllBytes(track, SampleDreamcast("COMET DISC"));
        GamePictures.ForgetForVerification();
        Entry Row(string path) => Left.Items.Single(e => e.Path == path);
        bool Both(string path, bool own) => GamePictures.Own(Row(path).SmallIcon) == own && GamePictures.Own(Row(path).Thumb) == own;
        try
        {
            await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
            Left.SetView(PaneView.ViewMode.IconsL); await Left.ThumbsCompletionForVerification;
            check(await GameUntil(() => Both(orbit, true) && Both(sheet, true)), "GAME-08: rows and tiles show the games' pictures");
            File.WriteAllBytes(orbit, new byte[5000]); Left.Refresh();
            check(await GameUntil(() => Both(orbit, false) && Row(orbit).SmallIcon != null) && Both(sheet, true), "GAME-08: rewritten without a picture, the file's row and tile show the type's icon again");
            File.WriteAllBytes(track, new byte[8192]); Left.Refresh();
            check(await GameUntil(() => Both(sheet, false)), "GAME-08: so do a sheet's when its track was rewritten");
            File.WriteAllBytes(orbit, SampleGame3ds("Orbit Example")); File.WriteAllBytes(track, SampleDreamcast("COMET DISC")); Left.Refresh();
            check(await GameUntil(() => Both(orbit, true) && Both(sheet, true)), "GAME-08: and written with one again, they show it");
        }
        finally { Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, root); }
    }

    /// GAME-09: cards of Switch games while the key file changes and the kept pictures are cleared.
    async Task CheckSwitchCards(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-cards")).FullName, keys = Path.Combine(root, "cards.keys"), game = Path.Combine(folder, "orbit.nsp"), archive = Path.Combine(folder, "one.zip"), before = Settings.SwitchKeyFile;
        File.WriteAllBytes(game, SampleSwitch("Orbit Switch")); Archive.Create(archive, new() { ["orbit.nsp"] = game });
        File.WriteAllText(keys, SwitchKeyText.Replace("header_key = 0001", "header_key = ffff"));
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        GameFiles.OpenedForVerification = opened.Enqueue;
        async Task Use(string path) { Settings.SwitchKeyFile = path; await Task.Run(SwitchKeyFile.Chose); }
        string Reason() => GameFiles.Read(game, CancellationToken.None).Rows.FirstOrDefault(r => r.Name == "Keys").Value;
        try
        {
            GamePictures.ForgetForVerification();
            await Use("");
            check(await Task.Run(Reason) == "No key file is chosen (Settings, Previews)", "GAME-09f: without a key file the card says where to choose one");
            await Use(Path.Combine(root, "gone.keys"));
            check(await Task.Run(Reason) == "The key file chosen in Settings cannot be used. The file is not there.", "GAME-09f: with one that cannot be used it says why");
            await Use(keys);
            check(await Task.Run(() => GameRow(game) == null && Reason() == "The key file does not fit"), "GAME-09f: keys that do not fit give no picture, and the card says so");
            File.WriteAllText(keys, SwitchKeyText); KeptPictures.ForgetMemoryForVerification();
            check(await Task.Run(() => GameRow(game)) != null, "GAME-12a: that there was no picture does not hold for a key file replaced while Pathweft was closed");

            await S1Verification.Navigate(Left, Directory.CreateDirectory(Path.Combine(root, "game-empty")).FullName);
            var body = new ContentControl(); Settings.Preview = true; ApplyPreview(); PreviewBody.Content = body;
            using var session = new PreviewSession(this, body, _ => { });
            session.Show(GameEntry(archive)); await session.Completion;
            check(await GameUntil(() => GameTexts(body.Content).Contains("Orbit Switch")), "GAME-13: an archive with one Switch game shows its card");
            await Use("");
            check(await GameUntil(() => !GameTexts(body.Content).Contains("Orbit Switch")), "GAME-09: and the card follows another key file");
            await Use(keys);
            check(await GameUntil(() => GameTexts(body.Content).Contains("Orbit Switch")), "GAME-09: also back");
            session.Show(GameEntry(game)); await session.Completion;
            await Task.Delay(100); await session.Completion;
            opened.Clear(); await Task.Run(() => KeptPictures.Clear()); await Task.Delay(300); await session.Completion;
            check(opened.IsEmpty && GameTexts(body.Content).Contains("Orbit Switch"), "GAME-12c: Clear leaves the card on screen and does not open its file again");
            session.Clear(); await PreviewSession.DrainAsync();
        }
        finally { GameFiles.OpenedForVerification = null; await Use(before); Settings.Preview = false; ApplyPreview(); await S1Verification.Navigate(Left, root); }
    }
}
#endif
