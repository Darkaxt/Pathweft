#if DEBUG
// GAME-12d, GAME-13, GAME-16, GAME-09a (docs/GAMES-PICTURES.md): the command for a cloud folder, the MCP details, games in archives and the key file.
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Games;

namespace FileExplorer;

public partial class MainWindow
{
    async Task CheckGamePicturesCommand(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-cloud")).FullName;
        string Put(string name, byte[] data, bool online = false)
        {
            string path = Path.Combine(folder, name); File.WriteAllBytes(path, data);
            if (online) File.SetAttributes(path, FileAttributes.Offline);
            return path;
        }
        byte[] game = SampleGame3ds("Orbit Example"), track = SampleDreamcast("COMET DISC");
        Put("local.3dsx", game); string hidden = Put("private.3dsx", game);
        string online = Put("online.3dsx", game, true), changed = Put("changed.3dsx", game, true);
        string sheet = Put("disc.gdi", "2\r\n1 0 4 2048 track01.raw 0\r\n2 45000 4 2048 track03.raw 0\r\n"u8.ToArray());
        Put("track01.raw", new byte[4096], true); string picture = Put("track03.raw", track, true); Put("unnamed.raw", new byte[8192], true);
        Put("outside.gdi", "1\r\n1 45000 4 2048 ..\\elsewhere.raw 0\r\n"u8.ToArray());
        long sum = game.Length * 2L + 4096 + track.Length + 8192;
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        GameSource.ForVerification = path => path == hidden ? GameOrigin.Private : null;
        string[] Opened() => [.. opened.Select(p => Path.GetFileName(p)).Distinct().Order()];
        Entry Row(string path) => Left.Items.Single(e => e.Path == path);
        try
        {
            GamePictures.ForgetForVerification();
            Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
            Left.SetView(PaneView.ViewMode.IconsL); await Left.ThumbsCompletionForVerification;
            check(await GameUntil(() => GamePictures.Own(Row(hidden).SmallIcon)) && !GamePictures.Own(Row(online).SmallIcon) && !GamePictures.Own(Row(sheet).SmallIcon), "GAME-12d: before the command online games and a sheet with online tracks show their type's icon");
            Left.List.UnselectAll();
            check(GamePicturesFolder(Left, []) == folder && MenuCommands(FolderMenu(Left)).Any(i => i.Header as string == "Get game pictures…"), "GAME-12d: the menu of a folder with online files offers the command");
            await S1Verification.Navigate(Left, root);
            check(MenuCommands(ItemMenu(Left, [Row(folder)])).Any(i => i.Header as string == "Get game pictures…"), "GAME-12d: and so does the menu of the folder itself");
            string plain = Directory.CreateDirectory(Path.Combine(root, "game-plain")).FullName; File.WriteAllBytes(Path.Combine(plain, "a.3dsx"), game);
            check(GamePicturesFolder(Left, [GameFolderEntry(plain)]) == null, "GAME-12d: a folder with nothing online has no such command");
            await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification; await Left.ThumbsCompletionForVerification;

            string question = null, detail = null; bool quietBefore = false;
            GameFiles.OpenedForVerification = opened.Enqueue;
            GamePicturesAnswerForVerification = (q, d) => { (question, detail, quietBefore) = (q, d, opened.IsEmpty); return false; };
            GetGamePictures(folder); await GamePicturesForVerification;
            check(question == "Get the pictures of 3 games?" && detail.Contains($"{Fmt(sum)} ({sum:N0} bytes)") && quietBefore && opened.IsEmpty, $"GAME-12d: the question names the games and all that may be downloaded, and nothing is opened before or after a No ({question} {detail} {string.Join(", ", Opened())})");
            GamePicturesAnswerForVerification = (_, _) =>
            {
                File.SetAttributes(changed, FileAttributes.Normal); File.WriteAllBytes(changed, [.. game, 0]); File.SetAttributes(changed, FileAttributes.Offline);
                return true;
            };
            GetGamePictures(folder); await GamePicturesForVerification;
            check(Opened().SequenceEqual(new[] { "disc.gdi", "online.3dsx", "track03.raw" }), "GAME-12d: only what was confirmed is opened: not the private or changed file, nor a track no sheet names (" + string.Join(", ", Opened()) + ")");
            check(Status.Text.Contains("2 found in 3 games") && Status.Text.Contains("1 left out"), "GAME-12d: the status line says what came of it (" + Status.Text + ")");
            check(await GameUntil(() => new[] { online, sheet }.All(p => GamePictures.Own(Row(p).SmallIcon) && GamePictures.Own(Row(p).Thumb))), "GAME-12d: rows and tiles of the open folder get the pictures");
            opened.Clear(); KeptPictures.ForgetMemoryForVerification();
            await S1Verification.Navigate(Left, root); await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification; await Left.ThumbsCompletionForVerification;
            check(GamePictures.Own(Row(sheet).SmallIcon) && GamePictures.Own(Row(online).SmallIcon) && !Opened().Any(n => n.EndsWith(".raw") || n is "disc.gdi" or "online.3dsx" or "changed.3dsx"), "GAME-12d: opened again, the folder shows them without opening a file (" + string.Join(", ", Opened()) + ")");
            check((File.GetAttributes(picture) & FileAttributes.Offline) != 0, "GAME-12d: the files themselves stay as they are");

            // Cancel in the window while a drive takes its time
            using var slow = new ManualResetEventSlim();
            GameFiles.OpenedForVerification = path => { if (path == changed) slow.Wait(20_000); };
            GamePicturesAnswerForVerification = (_, _) => true;
            GetGamePictures(folder);
            check(await GameUntil(() => GamePicturesLines.Children.Count == 1 && GameTexts(GamePicturesLines).Contains("0 of 1")), "GAME-12d: a line at the bottom shows how far it is");
            GameParts<Button>(GamePicturesLines).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool ended = await Task.WhenAny(GamePicturesForVerification, Task.Delay(5000)) == GamePicturesForVerification;
            slow.Set();
            check(ended && GamePicturesLines.Children.Count == 0 && Status.Text.StartsWith("Cancelled."), "GAME-12d: Cancel ends it at once, also while a file does not answer");
            await CheckGamePicturesRuns(root, game, check);
        }
        finally
        {
            GameSource.ForVerification = null; GameFiles.OpenedForVerification = null; GamePicturesAnswerForVerification = null;
            foreach (string file in Directory.GetFiles(folder)) File.SetAttributes(file, FileAttributes.Normal);
            Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, root);
        }
    }
    static Entry GameFolderEntry(string path) => new() { Path = path, Name = Path.GetFileName(path), IsDir = true };

    static async Task CheckGamePicturesRuns(string root, byte[] game, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-runs")).FullName;
        var files = Enumerable.Range(0, 12).Select(i => Path.Combine(folder, $"g{i:D2}.3dsx")).ToList();
        foreach (string file in files) { File.WriteAllBytes(file, game); File.SetAttributes(file, FileAttributes.Offline); }
        try
        {
            using var cancel = new CancellationTokenSource();
            int opens = 0;
            GameFiles.OpenedForVerification = _ => { if (Interlocked.Increment(ref opens) == 3) cancel.Cancel(); };
            var run = GamePicturesRun.Plan(folder, CancellationToken.None);
            await run.Run(() => { }, cancel.Token);
            await Task.Delay(300);
            int kept = files.Count(f => GameRow(f) != null);
            check(run.Work.Count == 12 && run.Found == 2 && kept == 2, $"GAME-12d: cancelled in the middle, what was read before stays ({kept} of {run.Work.Count})");
            GameFiles.OpenedForVerification = null;
            check(GamePicturesRun.Plan(folder, CancellationToken.None).Work.Count == 10, "GAME-12d: started again, only the rest is asked for");
            var locks = files.Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
            try
            {
                run = GamePicturesRun.Plan(folder, CancellationToken.None);
                await run.Run(() => { }, CancellationToken.None);
                check(run.Stopped != null && run.LeftOut == 10 && run.Found == 0, "GAME-12d: after ten files in a row that cannot be read it stops and says why (" + run.Stopped + ")");
            }
            finally { foreach (var one in locks) one.Dispose(); }
        }
        finally { GameFiles.OpenedForVerification = null; foreach (string file in files) File.SetAttributes(file, FileAttributes.Normal); }
    }

    /// GAME-16: get_file_details, without and with "game".
    static async Task CheckGameDetails(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-details")).FullName;
        string Put(string name, byte[] data) { string path = Path.Combine(folder, name); File.WriteAllBytes(path, data); return path; }
        string orbit = Put("orbit.3dsx", SampleGame3ds("Orbit Example")), sheet = Put("comet.gdi", "1\r\n1 45000 4 2048 track03.bin 0\r\n"u8.ToArray()), notes = Put("notes.txt", "Notes"u8.ToArray()), key = Put("orbit.nsp", SampleSwitch("Orbit Switch"));
        string track = Put("track03.bin", SampleDreamcast("COMET DISC"));
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var origins = new Dictionary<string, GameOrigin>();
        async Task<JsonElement> Ask(string path, bool? game)
        {
            string arguments = game is { } g ? JsonSerializer.Serialize(new { path, game = g }) : JsonSerializer.Serialize(new { path });
            return JsonDocument.Parse(JsonSerializer.Serialize(await McpTools.Query("get_file_details", JsonDocument.Parse(arguments).RootElement, CancellationToken.None))).RootElement;
        }
        var keys = SwitchFormat.Keys;
        SwitchFormat.Keys = () => SwitchKeys.Parse(SwitchKeyText);
        GameFiles.OpenedForVerification = opened.Enqueue; GameSource.ForVerification = path => origins.TryGetValue(path, out var origin) ? origin : null;
        try
        {
            var plain = await Ask(orbit, null); var no = await Ask(sheet, false);
            check(!plain.TryGetProperty("game", out _) && !no.TryGetProperty("game", out _) && opened.IsEmpty, "GAME-16: without \"game\" the tool opens no content");
            var asked = await Ask(orbit, true);
            check(asked.GetProperty("size_bytes").GetInt64() == new FileInfo(orbit).Length && asked.GetProperty("game") is var g && g.GetProperty("console").GetString() == "Nintendo 3DS" && g.GetProperty("title").GetString() == "Orbit Example"
                && !g.GetProperty("encrypted").GetBoolean() && g.GetProperty("rows").EnumerateArray().Any(r => r.GetProperty("value").GetString() == "Example Works") && opened.Count == 1, "GAME-16: with it the game's console, title and rows stand beside the file's own details");
            opened.Clear();
            check((await Ask(sheet, true)).GetProperty("game").GetProperty("title").GetString() == "COMET DISC" && opened.Count == 2, $"GAME-16: a sheet leads to its track ({opened.Count} opened)");
            string text = (await Ask(key, true)).GetProperty("game").ToString();
            check(text.Contains("Orbit Switch") && !text.Contains("Title key", StringComparison.OrdinalIgnoreCase) && !text.Contains("202122232425", StringComparison.OrdinalIgnoreCase), "GAME-16: no key of a Switch game is given out");
            async Task<string> Reason(string path) => (await Ask(path, true)).GetProperty("game").GetProperty("reason").GetString();
            check(await Reason(notes) == "not_a_game" && await Reason(folder) == "not_a_game", "GAME-16: another file and a folder say that they are no game");
            opened.Clear();
            origins[orbit] = GameOrigin.Online; string online = await Reason(orbit);
            origins[orbit] = GameOrigin.Private; string privately = await Reason(orbit);
            origins[orbit] = GameOrigin.Vault; string vault = await Reason(orbit);
            check(online == "online_only" && privately == "private_drive" && vault == "private_drive" && opened.IsEmpty, "GAME-16: an online file and one on a private drive are not opened, and it says so");
            origins[track] = GameOrigin.Online;
            check(await Reason(sheet) == "online_only", "GAME-16: nor is a sheet's online track");
            origins.Clear();
            using (new FileStream(orbit, FileMode.Open, FileAccess.Read, FileShare.None)) check(await Reason(orbit) == "unreadable", "GAME-16: a file in use is unreadable");
        }
        finally { SwitchFormat.Keys = keys; GameFiles.OpenedForVerification = null; GameSource.ForVerification = null; }
    }

    /// GAME-13: how far a picture may lie in an archive, by the way it is packed.
    static Task CheckPicturesInArchives(string root, Action<bool, string> check) => Task.Run(() =>
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-packed")).FullName, ds = Path.Combine(folder, "far.nds"), noisy = Path.Combine(folder, "noise.nds");
        const int Far = 32 << 20;
        byte[] Sample(bool noise)
        {
            var rom = new byte[Far + (4 << 20)];
            if (noise) new Random(13).NextBytes(rom.AsSpan(0x200));
            Encoding.ASCII.GetBytes("FAR GAME\0\0\0\0ATGE01\0\0").CopyTo(rom, 0);
            rom.AsSpan(0x14, 0xAC).Clear(); Put32(rom, 0x68, Far);
            new byte[] { 0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21, 0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD }.CopyTo(rom, 0xC0); Put16(rom, 0x15C, 0xCF56);
            rom.AsSpan(Far, 0x1000).Clear(); Put16(rom, Far, 1); rom[Far + 0x20] = 0x10; Put16(rom, Far + 0x222, 0x7C00); Encoding.Unicode.GetBytes("Far Example").CopyTo(rom, Far + 0x340);
            return rom;
        }
        File.WriteAllBytes(ds, Sample(false)); File.WriteAllBytes(noisy, Sample(true));
        GameInfo Read(string archive) { GameInArchive.UsedForVerification = 0; var listed = Archive.Read(archive); return GameInArchive.Find(listed) is { } entry ? GameInArchive.Read(archive, listed, entry, CancellationToken.None) : null; }
        string Zip(string name, string file, CompressionLevel level)
        {
            string path = Path.Combine(folder, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create); zip.CreateEntryFromFile(file, Path.GetFileName(file), level);
            return path;
        }
        string Tar(string name, string file)
        {
            string path = Path.Combine(folder, name);
            using var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest); using var tar = new System.Formats.Tar.TarWriter(gzip);
            tar.WriteEntry(file, Path.GetFileName(file));
            return path;
        }
        string seven = Path.Combine(folder, "far.7z"); Archive.Create(seven, new() { ["far.nds"] = ds });
        foreach (string archive in new[] { seven, Zip("far.zip", ds, CompressionLevel.Fastest), Tar("far.tgz", ds) })
            check(Read(archive) is { Title: "Far Example", Icon: not null }, $"GAME-13: a DS game whose picture lies 32 MB in shows it out of {Path.GetFileName(archive)}");
        check(Read(Zip("stored.zip", noisy, CompressionLevel.NoCompression)) is { Title: "Far Example", Icon: not null }, "GAME-13: out of a ZIP that stores it, the picture is read in place");
        foreach (string archive in new[] { Zip("noise.zip", noisy, CompressionLevel.Fastest), Tar("noise.tgz", noisy) })
            check(Read(archive) is { Title: "FAR GAME", Icon: null } && GameInArchive.UsedForVerification is > 0 and <= 16 << 20, $"GAME-13: where 16 MB of {Path.GetFileName(archive)} do not reach the picture, the card stands without it ({GameInArchive.UsedForVerification:N0} read)");
        string packed = Path.Combine(folder, "noise.7z"); Archive.Create(packed, new() { ["noise.nds"] = noisy });
        var noise = Read(packed);
        check(noise is { Title: "FAR GAME", Icon: null } && GameInArchive.UsedForVerification is > 0 and <= 16 << 20, $"GAME-13: no more than 16 MB of a 7z are read either, and the title stays ({GameInArchive.UsedForVerification:N0} read, {noise?.Title})");
        // a GD-ROM whose tracks are all named .raw: the third is the game, also beside longer music
        string discs = Path.Combine(folder, "raw.zip");
        using (var zip = ZipFile.Open(discs, ZipArchiveMode.Create))
            foreach (var (name, data) in new[] { ("disc.gdi", Encoding.ASCII.GetBytes("3\r\n1 0 4 2048 track01.raw 0\r\n2 600 0 2352 track02.raw 0\r\n3 45000 4 2048 track03.raw 0\r\n")), ("track01.raw", new byte[4096]), ("track02.raw", new byte[2352 * 900]), ("track03.raw", SampleDreamcast("COMET RAW")) })
                using (var to = zip.CreateEntry(name, CompressionLevel.Fastest).Open()) to.Write(data);
        check(GameInArchive.Find(Archive.Read(discs))?.Path == "track03.raw" && Read(discs) is { Title: "COMET RAW", Banner: not null }, "GAME-13: a packed GD-ROM shows its third track's picture, however the tracks are named");
        // names that do not count: the sheet says which track is the game
        string Disc(string name, string note, string music, string data)
        {
            string path = Path.Combine(folder, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (file, content) in new[] { ("a/disc.gdi", Encoding.ASCII.GetBytes($"3\r\n1 0 4 2048 {note} 0\r\n2 600 0 2352 {music} 0\r\n3 45000 4 2048 {data} 0\r\n")), ("a/" + note, new byte[2048 * 40]), ("a/" + music, new byte[2352 * 900]), ("a/" + data, SampleDreamcast("COMET NAMED")) })
                using (var to = zip.CreateEntry(file, CompressionLevel.Fastest).Open()) to.Write(content);
            return path;
        }
        foreach (string archive in new[] { Disc("named.zip", "intro.bin", "music.raw", "main.raw"), Disc("image.zip", "track01.bin", "track02.raw", "track03.img"), Disc("order.zip", "end3.bin", "music2.raw", "game1.bin") })
            check(Read(archive) is { Title: "COMET NAMED", Banner: not null } && GameInArchive.UsedForVerification is > 0 and <= 16 << 20, $"GAME-13: the sheet of a packed GD-ROM says which track is the game ({Path.GetFileName(archive)})");
        // a solid archive is unpacked from its start for the sheet and again for the track: 64 MB for both
        string Solid(string name, int before)
        {
            string path = Path.Combine(folder, name);
            using var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest); using var tar = new System.Formats.Tar.TarWriter(gzip);
            foreach (var (file, content) in new[] { ("notes.txt", new byte[before]), ("disc.gdi", Encoding.ASCII.GetBytes("3\r\n1 0 4 2048 intro.bin 0\r\n2 600 0 2352 music.raw 0\r\n3 45000 4 2048 main.raw 0\r\n")), ("intro.bin", new byte[2048 * 40]), ("music.raw", new byte[2352 * 90]), ("main.raw", SampleDreamcast("COMET SOLID")) })
                tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, file) { DataStream = new MemoryStream(content) });
            return path;
        }
        check(Read(Solid("near.tgz", 20 << 20)) is { Title: "COMET SOLID" }, "GAME-13: a sheet and its track behind 20 MB of a solid archive show the card");
        var far = Read(Solid("twice.tgz", 40 << 20));
        check(far == null, "GAME-13: behind 40 MB they do not: what is unpacked for both counts together");
        const int sheetSize = 80; // of the sheet above
        far = Read(Solid("edge.tgz", 64 << 20));
        check(far == null && GameInArchive.UnpackedForVerification == "", "GAME-13: right behind 64 MB nothing is unpacked, the sheet neither (" + GameInArchive.UnpackedForVerification + ")");
        far = Read(Solid("fits.tgz", (64 << 20) - sheetSize));
        check(far == null && GameInArchive.UnpackedForVerification == "disc.gdi;", "GAME-13: where the sheet just fits it is read, and its track is left alone (" + GameInArchive.UnpackedForVerification + ")");
        // two volumes: only the first is read
        string early = Path.Combine(folder, "early.3dsx"), rest = Path.Combine(folder, "rest.dat");
        File.WriteAllBytes(early, SampleGame3ds("Orbit Example")); var random = new byte[600_000]; new Random(14).NextBytes(random); File.WriteAllBytes(rest, random);
        string first = Path.Combine(folder, Archive.Create(Path.Combine(folder, "volumes.rar"), new() { ["early.3dsx"] = early, ["rest.dat"] = rest }, options: new() { VolumeSize = 400_000 }).Order().First());
        check(Directory.GetFiles(folder, "volumes*").Length > 1 && Read(first)?.Title == "Orbit Example", "GAME-13: a game in the first volume of a RAR shows");
        string late = Path.Combine(folder, Archive.Create(Path.Combine(folder, "late.rar"), new() { ["a.dat"] = rest, ["late.3dsx"] = early }, options: new() { VolumeSize = 400_000 }).Order().First());
        check(Read(late) == null, "GAME-13: one that lies in a later volume shows none");
        string half = Path.Combine(folder, "half.dat"), split = Path.Combine(folder, "split.3dsx"); File.WriteAllBytes(half, random[..340_000]); File.WriteAllBytes(split, [.. SampleGame3ds("Split Example"), .. random[..200_000]]);
        string both = Path.Combine(folder, Archive.Create(Path.Combine(folder, "split.rar"), new() { ["a.dat"] = half, ["split.3dsx"] = split }, options: new() { VolumeSize = 400_000 }).Order().First());
        string[] others = [.. Directory.GetFiles(folder, "split*.rar").Where(f => f != both)];
        // the tree lists all volumes; the game is then looked for in the first alone
        void Splits(string archive, string[] more, string what)
        {
            var listed = Archive.Read(archive); var game = GameInArchive.Find(listed);
            GameInArchive.UsedForVerification = 0;
            var held = more.Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
            try { check(more.Length > 0 && game != null && GameInArchive.Read(archive, listed, game, CancellationToken.None) == null && GameInArchive.UsedForVerification > 0, $"GAME-13: {what} shows none ({more.Length} more volumes, {GameInArchive.UsedForVerification:N0} read)"); }
            finally { foreach (var one in held) one.Dispose(); }
        }
        Splits(both, others, "one that begins in this volume and ends in another");
        string vast = Path.Combine(folder, "vast.3dsx"); var much = new byte[24 << 20]; new Random(15).NextBytes(much); File.WriteAllBytes(vast, [.. SampleGame3ds("Vast Example"), .. much]);
        string whole = Path.Combine(folder, Archive.Create(Path.Combine(folder, "whole.rar"), new() { ["vast.3dsx"] = vast }).Single());
        check(Read(whole)?.Title == "Vast Example", "GAME-13: a game larger than 16 MB in one RAR shows its card");
        string parts = Path.Combine(folder, Archive.Create(Path.Combine(folder, "vast.rar"), new() { ["vast.3dsx"] = vast }, options: new() { VolumeSize = 20_000_000 }).Order().First());
        Splits(parts, [.. Directory.GetFiles(folder, "vast*.rar").Where(f => f != parts)], "one whose first 16 MB are here but that ends in another volume");
        File.Delete(ds); File.Delete(noisy);
    });

    /// GAME-09a: the key file through Settings, with what can be wrong with it, and the rows and card it changes.
    async Task CheckSwitchKeysChosen(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-switch")).FullName, keys = Path.Combine(root, "made-up.keys"), large = Path.Combine(root, "large.keys"), part = Path.Combine(root, "part.keys");
        string game = Path.Combine(folder, "orbit.nsp"); File.WriteAllBytes(game, SampleSwitch("Orbit Switch"));
        File.WriteAllText(keys, "; made up\r\n" + SwitchKeyText.ToUpperInvariant()); File.WriteAllText(part, "titlekek_00 = 000102030405060708090a0b0c0d0e0f\r\n");
        using (var file = File.Create(large)) file.SetLength(2 << 20);
        string before = Settings.SwitchKeyFile;
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        GamePictures.ForgetForVerification(); GameFiles.OpenedForVerification = opened.Enqueue;
        Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
        Entry Row() => Left.Items.Single();
        var settings = new SettingsWindow(this); settings.Show();
        try
        {
            check(await GameUntil(() => settings.SwitchKeysText.Text == "None chosen") && !settings.SwitchKeysRemove.IsEnabled && !GamePictures.Own(Row().SmallIcon) && opened.IsEmpty, "GAME-09a: without a key file no list opens a Switch file");
            foreach (var (path, says) in new[] { (folder, "This is a folder."), (Path.Combine(root, "gone.keys"), "The file is not there."), (large, "too large"), (part, "A key is missing: header_key") })
            {
                settings.UseSwitchKeys(path);
                check(await GameUntil(() => settings.SwitchKeysText.Text.Contains(says)), $"GAME-09a: Settings says what is wrong with a key file ({settings.SwitchKeysText.Text})");
            }
            check(opened.IsEmpty, "GAME-09a: and no Switch file is opened with it");
            settings.UseSwitchKeys(keys);
            check(await GameUntil(() => settings.SwitchKeysText.Text.Contains("were found")) && settings.SwitchKeysRemove.IsEnabled, "GAME-09a: a key file with Windows line ends, comments and capitals is taken");
            check(await GameUntil(() => GamePictures.Own(Row().SmallIcon)), "GAME-09b: the folder on screen then shows the game's own icon");
            check(await GameUntil(() => settings.GamePicturesUsed.Text.StartsWith("1 ") && settings.GamePicturesClear.IsEnabled), "GAME-12: its picture is kept, and Settings, open meanwhile, counts it and lets it be cleared");
            check(!File.ReadAllText(Path.Combine(DataFolder.Cache, "game-pictures", Path.GetFileName(KeptPictures.FilesForVerification.Single()))).Contains("header_key", StringComparison.OrdinalIgnoreCase), "GAME-09a: no key is kept with it");
            settings.ShowPage(SettingsWindow.SettingsPage.Previews); settings.GamePicturesClear.BringIntoView(); await Task.Delay(300); settings.UpdateLayout();
            LaptopPicture(settings, (int)settings.ActualWidth, (int)settings.ActualHeight, "game-settings");
            string store = Path.Combine(DataFolder.Cache, "game-pictures"), state = Path.Combine(store, "switch.state"), kept = KeptPictures.FilesForVerification.Single(), gone = Path.Combine(store, File.ReadAllText(state) + ".gone");
            void Clear() => settings.GamePicturesClear.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Directory.CreateDirectory(gone); // no file can be written there
            using (new FileStream(state, FileMode.Open, FileAccess.Read, FileShare.Read)) using (new FileStream(kept, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Clear();
                check(await GameUntil(() => settings.GamePicturesUsed.Text.StartsWith("Not cleared on disk") && settings.GamePicturesClear.IsEnabled), $"GAME-12c: when nothing of the kept pictures can be changed, Settings says so and Clear can be pressed again ({settings.GamePicturesUsed.Text})");
            }
            Directory.Delete(gone);
            Clear();
            check(await GameUntil(() => !KeptPictures.NotCleared && !File.Exists(kept) && !settings.GamePicturesUsed.Text.StartsWith("Not cleared")), $"GAME-12c: then it clears them ({settings.GamePicturesUsed.Text})");
            check(await GameUntil(() => GamePictures.Own(Row().SmallIcon)), "GAME-12c: and the list shows its own again");
            settings.UseSwitchKeys("");
            check(await GameUntil(() => !GamePictures.Own(Row().SmallIcon) && KeptPictures.OnDisk().Count == 0 && settings.SwitchKeysText.Text == "None chosen"), "GAME-09a: removed, the icon goes and nothing is kept");
        }
        finally { settings.UseSwitchKeys(before); await settings.GameFilesForVerification; settings.Close(); GameFiles.OpenedForVerification = null; await S1Verification.Navigate(Left, root); }
    }
}
#endif
