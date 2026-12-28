#if DEBUG
// GAME-08 to GAME-17 (docs/GAMES-PICTURES.md): the pictures of every format in rows and tiles, what is kept of them, and rows far down a list.
// Every sample is made here, with made-up titles.
using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Games;
using FileExplorer.Preview;

namespace FileExplorer;

public partial class MainWindow
{
    static Entry GameEntry(string path)
    {
        var file = new FileInfo(path);
        return new Entry { Path = path, Name = file.Name, Size = file.Length, Modified = file.LastWriteTime, Attributes = file.Attributes };
    }
    static BitmapSource GameRow(string path, int size = 32) => GamePictures.For(GameEntry(path), size, CancellationToken.None);
    static async Task<bool> GameUntil(Func<bool> done)
    {
        for (int i = 0; i < 300; i++) { if (done()) return true; await Task.Delay(50); }
        return done();
    }
    /// Blue, green, red at a place given in parts of the picture.
    static (byte B, byte G, byte R) GameColor(BitmapSource source, double x = 0.5, double y = 0.5)
    {
        var one = new byte[4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(new((int)(source.PixelWidth * x), (int)(source.PixelHeight * y), 1, 1), one, 4, 0);
        return (one[0], one[1], one[2]);
    }
    /// A real PNG of one color.
    static byte[] GamePng(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255; }
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var png = new MemoryStream(); encoder.Save(png);
        return png.ToArray();
    }
    static byte[] GameTga(int width, int height, Color color)
    {
        var tga = new byte[18 + width * height * 3];
        tga[2] = 2; Put16(tga, 12, width); Put16(tga, 14, height); tga[16] = 24;
        for (int i = 18; i < tga.Length; i += 3) { tga[i] = color.B; tga[i + 1] = color.G; tga[i + 2] = color.R; }
        return tga;
    }
    /// The high-density track of a Dreamcast disc with a red picture of 8 x 8 pixels.
    static byte[] SampleDreamcast(string title)
    {
        var red = new byte[8 * 8 * 2];
        for (int i = 0; i < 64; i++) Put16(red, i * 2, 0xF800);
        return DiscPicturesChecks.BuildDreamcastTrack(title, 45000, 45018, 45020, DiscPicturesChecks.BuildPvr(true, 1, 0x09, 8, 8, red), includeSelfDot: true);
    }
    static byte[] SamplePsp(params (string Name, byte[] Data)[] pictures) => DiscsChecks.BuildMinimalIso("PSP", [], "PSP_GAME",
        [("PARAM.SFO;1", DiscsChecks.BuildTestSfo([("DISC_ID", "ULUS90001"), ("DISC_VERSION", "1.00"), ("TITLE", "Lunar Example")])), .. pictures]);
    const string SwitchKeyText = "header_key = 000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f\r\nkey_area_key_application_04 = 202122232425262728292a2b2c2d2e2f\r\ntitlekek_04 = 303132333435363738393a3b3c3d3e3f\r\n";
    static byte[] SampleSwitch(string title)
    {
        byte[] header = [.. Enumerable.Range(0, 32).Select(i => (byte)i)], area = [.. Enumerable.Range(32, 16).Select(i => (byte)i)];
        return SwitchChecks.BuildPfs0(("meta.cnmt.nca", SwitchChecks.BuildMetaNca(header, area, null, 5, 0x0100AABBCCDDEE00UL, 65536, 0x80, 0)),
            ("ctrl.nca", SwitchChecks.BuildControlNca(header, area, null, 5, 3, SwitchChecks.BuildNacp(false, (title, "Example Works")), ("icon_AmericanEnglish.dat", GamePng(256, 256, Colors.Red)), 0x0100AABBCCDDEE00UL)));
    }

    /// One row and one tile per format, as a list asks for them.
    static Task CheckGameFormatRows(string root, Action<bool, string> check) => Task.Run(() =>
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-formats")).FullName, content = Directory.CreateDirectory(Path.Combine(folder, "000D0000")).FullName;
        string Put(string name, byte[] data) { string path = Path.Combine(folder, name); File.WriteAllBytes(path, data); return path; }
        GamePictures.ForgetForVerification();
        var keys = SwitchFormat.Keys;
        SwitchFormat.Keys = () => SwitchKeys.Parse(SwitchKeyText);
        try
        {
            Put("track03.bin", SampleDreamcast("COMET DISC")); Put("track01.bin", new byte[4096]);
            byte[] disc = DiscsChecks.MakeGcnDisc(0x8000, "Rvz Example", 0x2000);
            var gray = new byte[32 * 32]; Array.Fill(gray, (byte)0x77);
            byte[] xml = Encoding.UTF8.GetBytes("<menu><title_id>0005000010200000</title_id><title_version>32</title_version><longname_en>Wide Example</longname_en></menu>");
            byte[] icon = GamePng(144, 80, Colors.Blue), wide = GamePng(480, 272, Colors.Red), package = XboxChecks.Package("LIVE", 0xD0000, 2, XboxChecks.Png(64, 64), null);
            foreach (var (path, tileIsWide) in new[]
            {
                (Put("orbit.3dsx", SampleGame3ds("Orbit Example")), false),
                (Put("lunar.iso", SamplePsp(("ICON0.PNG;1", icon), ("PIC0.PNG;1", wide))), true),
                (Put("comet.gdi", "2\r\n1 0 4 2048 track01.bin 0\r\n2 45000 4 2048 track03.bin 0\r\n"u8.ToArray()), false),
                (Put("comet.cue", "REM HIGH-DENSITY AREA\r\nFILE \"track03.bin\" BINARY\r\n  TRACK 03 MODE1/2048\r\n"u8.ToArray()), false),
                (Put("comet.cdi", DiscPicturesChecks.BuildMinimalCdi(SampleDreamcast("COMET CDI"), 45000)), false),
                (Put("default.xbe", XboxChecks.Xbe(XboxChecks.Xpr(0x00, 5, 5, gray))), false),
                (Put("orbit.nsp", SampleSwitch("Orbit Switch")), false),
                (Put("wide.wua", DiscPicturesChecks.BuildWuaWithBanner("0005000010200000_v32", xml, GameTga(128, 128, Colors.Blue), GameTga(320, 180, Colors.Red))), true),
                (Put("packed.rvz", DiscsChecks.BuildRvzWia(true, 5, 0x8000, disc, [disc], null)), true),
                (Put(@"000D0000\5A5A0007", package), false),
            })
            {
                string name = Path.GetFileName(path);
                BitmapSource row = GameRow(path), tile = GameRow(path, 256);
                check(row is { PixelWidth: 48 or 32 } && GamePictures.Own(row) && tile is { PixelWidth: > 48 and <= 256 }, $"GAME-08: {name} has its own picture in a row and in a tile ({row?.PixelWidth} and {tile?.PixelWidth} pixels wide)");
                check(tile == null || tileIsWide == tile.PixelWidth > tile.PixelHeight, $"GAME-11: the tile of {name} shows its {(tileIsWide ? "wide picture" : "icon")}");
            }
            check(GameColor(GameRow(Path.Combine(folder, "lunar.iso"))).B > 200 && GameColor(GameRow(Path.Combine(folder, "lunar.iso"), 256)).R > 200, "GAME-11: a PSP disc without PIC1 shows its icon in the row and PIC0 in the tile");
            check(GameRow(Put("broken.iso", SamplePsp(("ICON0.PNG;1", icon), ("PIC1.PNG;1", [.. wide[..60], 1, 2, 3]))), 256) is { } left && GameColor(left).B > 200, "GAME-11: a damaged wide picture leaves the icon in the tile");
            check(GameRow(Put("large.iso", SamplePsp(("ICON0.PNG;1", GamePng(600, 600, Colors.Blue))))) == null, "GAME-11: an icon larger than any console's is not shown");

            var opened = new List<string>();
            string elsewhere = Put("5A5A0007", package);
            GameFiles.OpenedForVerification = opened.Add;
            check(GameRow(elsewhere) == null && opened.Count == 0, "GAME-17: a file without extension is opened for a list only in a folder named by its content type");
            foreach (string name in new[] { "plain.bin", "plain.img", "plain.iso" }) check(GameRow(Put(name, new byte[70_000])) == null, $"GAME-07: {name}, which is no game, keeps the icon of its type");
            opened.Clear();
            check(GameRow(Put("music.cue", "FILE \"track01.bin\" BINARY\r\n  TRACK 01 MODE1/2048\r\n"u8.ToArray())) == null && opened.Count == 2, $"GAME-08: a sheet whose track is no game with a picture keeps the icon of its type ({opened.Count} opened)");
            check(GameRow(Put("bare.cue", "FILE \"track03.bin\" BINARY\r\n  TRACK 01 MODE1/2048\r\n    INDEX 01 00:00:00\r\n"u8.ToArray())) != null, "GAME-08: a Dreamcast track shows its picture through a sheet that does not say what disc it is");
            check(GameRow(Put("cut.iso", SamplePsp(("ICON0.PNG;1", icon), ("PIC0.PNG;1", wide[..60]), ("PIC1.PNG;1", GamePng(480, 272, Colors.Lime)))), 256) is { } second && GameColor(second).G > 200, "GAME-11: a PIC0 that cannot be shown gives its place to PIC1");
            byte[] unread = XboxChecks.Png(64, 64); unread.AsSpan(unread.AsSpan().IndexOf("IDAT"u8) + 4, 8).Fill(0xFF);
            check(GameRow(Put(@"000D0000\5A5A0008", XboxChecks.Package("LIVE", 0xD0000, 2, unread, GamePng(64, 64, Colors.Red))), 256) is { } own && GameColor(own).R > 200, "GAME-17: a title's picture that cannot be shown gives its place to the package's own");
        }
        finally { SwitchFormat.Keys = keys; GameFiles.OpenedForVerification = null; }
    });

    /// What is kept: after a restart, after Clear, when a file or a track changed, and where nothing may be kept.
    async Task CheckKeptPictures(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-kept")).FullName;
        string orbit = Path.Combine(folder, "orbit.3dsx"), sheet = Path.Combine(folder, "comet.gdi"), track = Path.Combine(folder, "track03.bin");
        File.WriteAllBytes(orbit, SampleGame3ds("Orbit Example")); File.WriteAllBytes(track, SampleDreamcast("COMET DISC")); File.WriteAllText(sheet, "1\r\n1 45000 4 2048 track03.bin 0\r\n");
        var origins = new Dictionary<string, GameOrigin>(StringComparer.OrdinalIgnoreCase);
        GameSource.ForVerification = path => origins.TryGetValue(path, out var origin) ? origin : null;
        try
        {
            await Task.Run(() =>
            {
                int Reads(Action work) { int before = GamePictures.ReadsForVerification; work(); return GamePictures.ReadsForVerification - before; }
                BitmapSource shown = null;
                GamePictures.ForgetForVerification();
                check(Reads(() => shown = GameRow(orbit)) == 1 && shown != null && KeptPictures.OnDisk().Count == 1, "GAME-12a: a picture read once is kept on disk");
                KeptPictures.ForgetMemoryForVerification();
                check(Reads(() => shown = GameRow(orbit)) == 0 && shown != null && GameColor(shown, 0.1).R > 200, "GAME-12a: after a restart it shows without reading the file");
                check(!KeptPictures.FilesForVerification.Any(f => Path.GetFileName(f).Contains("orbit", StringComparison.OrdinalIgnoreCase)), "GAME-12a: the kept files' names tell nothing of the game files");
                string kept = KeptPictures.FilesForVerification.Single();
                File.WriteAllBytes(kept, [.. File.ReadAllBytes(kept)[..50]]); KeptPictures.ForgetMemoryForVerification();
                check(Reads(() => shown = GameRow(orbit)) == 1 && shown != null, "GAME-12a: a damaged kept picture is read anew");

                check(Reads(() => shown = GameRow(sheet)) == 1 && shown != null, "GAME-10: a .gdi shows the picture in its track");
                KeptPictures.ForgetMemoryForVerification();
                check(Reads(() => GameRow(sheet)) == 0, "GAME-12a: and is not read again");
                File.WriteAllBytes(track, new byte[8192]);
                check(Reads(() => shown = GameRow(sheet)) == 1 && shown == null, "GAME-12a: when its track changed, it is read again although the sheet is the same");

                // Clear while a file is being read
                GamePictures.ForgetForVerification();
                GameFiles.OpenedForVerification = _ => { GameFiles.OpenedForVerification = null; KeptPictures.Clear(quiet: true); };
                check(GameRow(orbit) == null && KeptPictures.OnDisk().Count == 0, "GAME-12c: a picture read while Clear is pressed does not come back");
                shown = GameRow(orbit);
                check(shown != null && !GamePictures.Forgotten(shown), "GAME-12c: asked again it is read again");
                KeptPictures.Clear(switches: true, quiet: true);
                check(!GamePictures.Forgotten(shown) && KeptPictures.OnDisk().Count == 1, "GAME-12c: another key file forgets the Switch pictures alone");
                KeptPictures.Clear(quiet: true);
                check(GamePictures.Forgotten(shown) && KeptPictures.OnDisk().Count == 0, "GAME-12c: Clear forgets the picture also where it is still on screen");

                // a kept file that cannot be deleted, and an answer looked up across Clear
                var asked = KeptPictures.Ask(orbit, File.GetLastWriteTime(orbit), new FileInfo(orbit).Length, GameOrigin.Local);
                GameRow(orbit); check(KeptPictures.Get(asked) != null, "GAME-12a: a kept answer is found by its question");
                using (new FileStream(KeptPictures.FilesForVerification.Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    KeptPictures.Clear(quiet: true);
                    check(KeptPictures.Get(asked) == null && KeptPictures.OnDisk().Count == 0 && KeptPictures.FilesForVerification.Length == 1, "GAME-12c: a kept file in use while Clear is pressed is not found any more");
                    KeptPictures.ForgetMemoryForVerification();
                    check(KeptPictures.OnDisk().Count == 0 && Reads(() => shown = GameRow(orbit)) == 1 && shown != null, "GAME-12c: nor after a restart");
                }
                KeptPictures.Clear(quiet: true);
                check(KeptPictures.FilesForVerification.Length == 0, "GAME-12c: the next Clear removes it");
                GameRow(orbit);
                using (new FileStream(KeptPictures.FilesForVerification.Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (new FileStream(Path.Combine(DataFolder.Cache, "game-pictures", "games.state"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    KeptPictures.Clear(quiet: true); KeptPictures.ForgetMemoryForVerification();
                    check(KeptPictures.OnDisk().Count == 0 && KeptPictures.Get(KeptPictures.Ask(orbit, File.GetLastWriteTime(orbit), new FileInfo(orbit).Length, GameOrigin.Local)) == null, "GAME-12c: with the file that says which answers hold in use as well, the old ones are not found after a restart");
                    check(Reads(() => shown = GameRow(orbit)) == 1 && shown != null, "GAME-12c: the picture is read again meanwhile");
                }
                check(!KeptPictures.NotCleared, "GAME-12c: which counts as cleared");
                KeptPictures.ForgetMemoryForVerification();
                check(KeptPictures.OnDisk().Count == 0 && Reads(() => GameRow(orbit)) == 1 && KeptPictures.OnDisk().Count == 1, "GAME-12c: nor once both are free, and the next answer is kept");
                KeptPictures.ForgetMemoryForVerification();
                check(Reads(() => GameRow(orbit)) == 0 && Directory.GetFiles(Path.Combine(DataFolder.Cache, "game-pictures"), "*.gone").Length == 0, "GAME-12a: that one holds after a restart, and nothing is left of the old state");
                KeptPictures.Clear(quiet: true);

                // where the file is
                var opened = new List<string>(); GameFiles.OpenedForVerification = opened.Add;
                foreach (var origin in new[] { GameOrigin.Vault, GameOrigin.Online, GameOrigin.Server, GameOrigin.InArchive })
                {
                    origins[orbit] = origin;
                    check(GameRow(orbit) == null && opened.Count == 0, $"GAME-12b: no list opens a file there ({origin})");
                }
                origins[orbit] = GameOrigin.Private;
                check(GameRow(orbit) != null && opened.Count == 1 && KeptPictures.OnDisk().Count == 0, "GAME-12b: on a private drive the picture shows and nothing of it is written to disk");
                KeptPictures.Clear(quiet: true); origins.Remove(orbit); GameRow(orbit); opened.Clear(); origins[orbit] = GameOrigin.Online; KeptPictures.ForgetMemoryForVerification();
                check(GameRow(orbit) != null && opened.Count == 0, "GAME-12e: an online file whose picture is kept shows it without being opened");
            });

            // a preview: an online file gives its row the picture, a server's or an archive's leaves nothing
            // the window's own preview has nothing to open meanwhile
            await S1Verification.Navigate(Left, Directory.CreateDirectory(Path.Combine(root, "game-empty")).FullName);
            GamePictures.ForgetForVerification();
            var body = new ContentControl(); Settings.Preview = true; ApplyPreview(); PreviewBody.Content = body;
            using var session = new PreviewSession(this, body, _ => { });
            async Task Show(Entry entry) { session.Show(entry); await session.Completion; }
            foreach (var origin in new[] { GameOrigin.Server, GameOrigin.InArchive, GameOrigin.Vault, GameOrigin.Private })
            {
                origins[orbit] = origin;
                await Show(GameEntry(orbit));
                check(session.ModuleId == "game" && GameParts<Image>((System.Windows.DependencyObject)body.Content).Any() && KeptPictures.OnDisk().Count == 0, $"GAME-12b: chosen, the file shows its picture and nothing is kept ({origin})");
                session.Clear();
            }
            string archive = Path.Combine(folder, "one.zip");
            Archive.Create(archive, new() { ["orbit.3dsx"] = orbit });
            await Show(new Entry { Path = Path.Combine(archive, "orbit.3dsx"), Name = "orbit.3dsx", Size = new FileInfo(orbit).Length, Modified = File.GetLastWriteTime(orbit) });
            check(session.ModuleId == "game" && KeptPictures.OnDisk().Count == 0, "GAME-12b: a game chosen inside an archive shows its card and leaves nothing kept (" + session.ModuleId + ")");
            string saved = Path.Combine(folder, "saved"), arcade = Path.Combine(folder, "arcade");
            File.WriteAllBytes(arcade, XboxChecks.Package("LIVE", 0xD0000, 2, XboxChecks.Png(64, 64), null)); File.WriteAllBytes(saved, XboxChecks.Package("CON ", 1, 2, XboxChecks.Png(64, 64), null));
            await Show(GameEntry(arcade));
            check(session.ModuleId == "game" && GameTexts(body.Content).Contains("Comet Example"), "GAME-17: an Xbox 360 package without extension shows its card (" + session.ModuleId + ")");
            await Show(GameEntry(saved));
            check(session.ModuleId != "game", "GAME-17: a saved game does not");
            session.Clear();

            origins[orbit] = GameOrigin.Online;
            GamePictures.ForgetForVerification();
            Entry Row() => Left.AssetEntries().Single(e => e.Name == "orbit.3dsx");
            Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
            Left.SetView(PaneView.ViewMode.IconsL); await Left.ThumbsCompletionForVerification;
            check(!GamePictures.Own(Row().SmallIcon) && !GamePictures.Own(Row().Thumb), "GAME-12e: an online game shows its type's icon as long as nothing is known of it");
            await Show(GameEntry(orbit));
            check(await GameUntil(() => GamePictures.Own(Row().SmallIcon) && GamePictures.Own(Row().Thumb)), "GAME-12e: when its preview was opened, its row and tile get the picture");
            // Clear with the folder in this tab, and in one behind another
            Left.NewTab(); await S1Verification.Navigate(Left, root);
            KeptPictures.Clear();
            Left.SwitchTab(0);
            check(await GameUntil(() => Left.Dir.TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase) && !GamePictures.Own(Row().SmallIcon) && !GamePictures.Own(Row().Thumb)), "GAME-12c: after Clear a folder in a tab behind shows no forgotten picture");
            Left.SwitchTab(1); Left.CloseTab();
            session.Clear(); await PreviewSession.DrainAsync();
        }
        finally { GameSource.ForVerification = null; GameFiles.OpenedForVerification = null; Left.SetView(PaneView.ViewMode.Details); Settings.Preview = false; ApplyPreview(); }
    }

    /// GAME-12e: rows beyond the first 5,000 get their icons and pictures when they come into view, by scrolling and by sorting.
    async Task CheckFarRows(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-far")).FullName, online = Path.Combine(folder, "b-online.3dsx"), last = Path.Combine(folder, "z-last.3dsx");
        await Task.Run(() =>
        {
            for (int i = 0; i < 6000; i++) File.WriteAllBytes(Path.Combine(folder, $"a{i:D5}.txt"), []);
            for (int i = 0; i < 300; i++) File.WriteAllBytes(Path.Combine(folder, $"c{i:D5}.txt"), []);
            File.WriteAllBytes(online, SampleGame3ds("Orbit Example")); File.WriteAllBytes(last, SampleGame3ds("Last Example"));
            GamePictures.ForgetForVerification(); GameRow(online);
        });
        var opened = new System.Collections.Concurrent.ConcurrentBag<string>();
        GameSource.ForVerification = path => path == online ? GameOrigin.Online : null;
        GameFiles.OpenedForVerification = opened.Add;
        try
        {
            Left.SetSort("Name", false); Left.SetView(PaneView.ViewMode.Details);
            await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
            Entry Row(string path) => Left.Items.Single(e => e.Path == path);
            check(!GamePictures.Own(Row(online).SmallIcon) && !GamePictures.Own(Row(last).SmallIcon) && opened.IsEmpty, "GAME-12e: rows after the first 5,000 wait until they are in view");
            Left.List.ScrollIntoView(Row(online));
            check(await GameUntil(() => GamePictures.Own(Row(online).SmallIcon)) && opened.IsEmpty, "GAME-12e: scrolled to, an online game at place 6,000 shows its kept picture without being opened");
            check(!GamePictures.Own(Row(last).SmallIcon), "GAME-12e: rows still out of view are not asked for");
            Left.List.UnselectAll(); // the sort keeps the selected row in sight
            Left.SetSort("Name", true); Left.List.ScrollIntoView(Left.List.Items[0]);
            check(await GameUntil(() => GamePictures.Own(Row(last).SmallIcon)) && opened.Count == 1, $"GAME-12e: sorted the other way, the row now in view is read, once ({opened.Count} opened)");
            Left.SetSort("Name", false); Left.SetView(PaneView.ViewMode.IconsL); await Left.ThumbsCompletionForVerification;
            Left.List.ScrollIntoView(Row(online));
            check(await GameUntil(() => GamePictures.Own(Row(online).Thumb)) && opened.Count == 1, "GAME-12e: and so does its tile");
            // filtered to a row nobody served yet
            static bool Fresh(ImageSource image) => GamePictures.Own(image) && !GamePictures.Forgotten(image);
            foreach (var view in new[] { PaneView.ViewMode.IconsL, PaneView.ViewMode.Details })
            {
                Left.SetView(view); KeptPictures.Clear(); await Task.Delay(100); await Left.IconsCompletionForVerification; await Left.ThumbsCompletionForVerification;
                bool before = Fresh(Row(last).SmallIcon) || Fresh(Row(last).Thumb);
                Left.StartLiveFilter(); Left.FilterBox.Text = "z-last";
                check(!before && await GameUntil(() => Fresh(view == PaneView.ViewMode.Details ? Row(last).SmallIcon : Row(last).Thumb)), $"GAME-12e: a game far down the list gets its picture when a filter leaves it alone in view ({view})");
                Left.StopLiveFilter();
            }
        }
        finally
        {
            GameSource.ForVerification = null; GameFiles.OpenedForVerification = null;
            Left.SetSort("Name", false); Left.SetView(PaneView.ViewMode.Details); await S1Verification.Navigate(Left, root);
        }
    }
}
#endif
