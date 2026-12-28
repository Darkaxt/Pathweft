#if DEBUG
// GAME-01 to GAME-08 (docs/GAMES.md): the readers, then the card, archives, lists and tiles as the app builds them.
// Every sample is made here, with made-up titles.
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Games;
using FileExplorer.Preview;

namespace FileExplorer;

public partial class MainWindow
{
    internal Task VerifyGames242(string root, Action<bool, string> check) => EveryPart(check,
        c => Task.Run(() => HandheldsChecks.Run(c)), c => Task.Run(() => ConsolesChecks.Run(c)), c => Task.Run(() => DiscsChecks.Run(c)), c => Task.Run(() => PackagesChecks.Run(c)),
        c => Task.Run(() => DiscPicturesChecks.Run(c)), c => Task.Run(() => SwitchChecks.Run(c)), c => Task.Run(() => XboxChecks.Run(c)),
        c => { CheckGameNames(c); return Task.CompletedTask; }, c => CheckGameHostile(c), c => CheckGameCards(root, c), c => CheckGameArchives(root, c), c => CheckGameLists(root, c),
        c => CheckGameFormatRows(root, c), c => CheckKeptPictures(root, c), c => CheckFarRows(root, c), c => CheckGamePicturesCommand(root, c), c => CheckGameDetails(root, c), c => CheckPicturesInArchives(root, c), c => CheckSwitchKeysChosen(root, c),
        c => CheckClosedGames(root, c), c => CheckRewrittenGames(root, c), c => CheckSwitchCards(root, c));

    static void Put16(byte[] to, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(to.AsSpan(at), (ushort)value);
    static void Put32(byte[] to, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(to.AsSpan(at), value);
    static void Put32Big(byte[] to, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(to.AsSpan(at), value);

    /// A homebrew program for the 3DS with its title and a 48 pixel icon: left half red, right half blue.
    static byte[] SampleGame3ds(string title)
    {
        var file = new byte[0x200 + 0x36C0];
        "3DSX"u8.CopyTo(file); Put16(file, 4, 44); Put32(file, 0x20, 0x200); Put32(file, 0x24, 0x36C0);
        "SMDH"u8.CopyTo(file.AsSpan(0x200));
        int english = 0x200 + 8 + 512;
        Encoding.Unicode.GetBytes(title).CopyTo(file, english); Encoding.Unicode.GetBytes(title).CopyTo(file, english + 128); Encoding.Unicode.GetBytes("Example Works").CopyTo(file, english + 384);
        Put32(file, 0x200 + 0x2008 + 16, 0x7F);
        int icon = 0x200 + 0x2040 + 24 * 24 * 2;
        for (int tile = 0; tile < 36; tile++)
            for (int i = 0; i < 64; i++) Put16(file, icon + (tile * 64 + i) * 2, tile % 6 < 3 ? 0xF800 : 0x001F);
        return file;
    }
    /// A GameCube disc with a 96 x 32 banner in green.
    static byte[] SampleGameCube(string title)
    {
        var disc = new byte[0x4000];
        "GTSE01"u8.CopyTo(disc); Put32Big(disc, 0x1C, 0xC2339F3D); Encoding.ASCII.GetBytes(title).CopyTo(disc, 0x20);
        Put32Big(disc, 0x424, 0x1000); Put32Big(disc, 0x428, 0x40); Put32Big(disc, 0x458, 1);
        Put32Big(disc, 0x1008, 2); Put32Big(disc, 0x1010, 0x2000); Put32Big(disc, 0x1014, 0x1960); "opening.bnr"u8.CopyTo(disc.AsSpan(0x1018));
        "BNR1"u8.CopyTo(disc.AsSpan(0x2000));
        for (int i = 0; i < 96 * 32; i++) { disc[0x2020 + i * 2] = 0x83; disc[0x2021 + i * 2] = 0xE0; }
        return disc;
    }
    static byte[] SampleMegaDrive(string title)
    {
        var rom = new byte[64 * 1024];
        Encoding.ASCII.GetBytes("SEGA MEGA DRIVE (C)SEGA 1990.JAN").CopyTo(rom, 0x100);
        Encoding.ASCII.GetBytes(title.PadRight(48)).CopyTo(rom, 0x120); Encoding.ASCII.GetBytes(title.PadRight(48)).CopyTo(rom, 0x150);
        Encoding.ASCII.GetBytes("GM 00000000-00").CopyTo(rom, 0x180); Encoding.ASCII.GetBytes("JUE             ").CopyTo(rom, 0x1F0);
        return rom;
    }

    static void CheckGameNames(Action<bool, string> check)
    {
        check(GameFiles.IsGameName("a.CCI") && GameFiles.IsGameName("a.nes") && GameFiles.IsGameName("a.chd") && GameFiles.IsGameName("a.xci") && !GameFiles.IsGameName("a.txt") && !GameFiles.IsGameName("a.7z"),
            "GAME-01: a game file is known by its extension, in any case; an archive is not one");
        check(GameFiles.SharedType("readme.md") && GameFiles.SharedType("windows.iso") && GameFiles.SharedType("bus.sv") && !GameFiles.SharedType("a.nes"), "GAME-07: types other programs use too are known");
        check(GameFiles.TrackName(["FILE \"Game (Track 1).bin\" BINARY", "  TRACK 01 MODE1/2352", "    INDEX 01 00:00:00", "FILE \"Game (Track 2).bin\" BINARY", "  TRACK 02 AUDIO"], ".cue") == "Game (Track 1).bin"
            && GameFiles.TrackName(["FILE \"a.bin\" BINARY", " TRACK 01 AUDIO", "FILE \"b.bin\" BINARY", " TRACK 02 MODE2/2352"], ".cue") == "b.bin"
            && GameFiles.TrackName(["FILE a.wav WAVE", " TRACK 01 AUDIO"], ".cue") == null, "GAME-04: a .cue sheet leads to the file of its first data track; a music disc has none");
        check(GameFiles.TrackName(["3", "1 0 4 2352 track01.bin 0", "2 756 0 2352 track02.raw 0", "3 45000 4 2352 \"track 03.bin\" 0"], ".gdi") == "track 03.bin", "GAME-04: a .gdi sheet leads to the track at sector 45000");
        check(GameFiles.TrackName(["REM SINGLE-DENSITY AREA", "FILE \"a (Track 1).bin\" BINARY", " TRACK 01 MODE1/2352", "FILE \"a (Track 2).bin\" BINARY", " TRACK 02 AUDIO", "REM HIGH-DENSITY AREA", "FILE \"a (Track 3).bin\" BINARY", " TRACK 03 MODE1/2352"], ".cue") == "a (Track 3).bin", "GAME-04: a Dreamcast .cue leads to the data track of its high-density area");
        check(!new[] { ".nsp", ".xci", ".pkg", ".wbfs" }.Any(e => GameFiles.MayHavePicture("a" + e)) && new[] { ".cci", ".vpk", ".cue", ".gdi", ".cdi", ".xbe", ".rvz", ".ZSO" }.All(e => GameFiles.MayHavePicture("a" + e)), "GAME-08: a type whose reader never gives a picture is not opened for a list");
        var source = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("module bus(input wire clk);\r\n  // lines\r\n", 200)))[..4096];
        check(GameFiles.Read(new GameInArchive.Beginning(source, 4096, 4096), "bus.sv") == null && GameFiles.Read(new GameInArchive.Beginning(new byte[4096], 4096, 4096), "game.sv") != null, "GAME-07: source code with a cartridge's extension is no game");
        var megaCd = SampleMegaDrive("METEOR EXAMPLE"); "SEGADISCSYSTEM"u8.CopyTo(megaCd);
        check(GameFiles.Read(new GameInArchive.Beginning(megaCd, megaCd.Length, megaCd.Length), "disc.bin")?.Console == "Sega Mega-CD", "GAME-04: a Mega-CD disc in plain sectors is not taken for a cartridge");
        var opened = new GameInArchive.Beginning(new byte[0x9000], 0x9000, 0x9000);
        check(ReferenceEquals(DiscImages.Open(opened), DiscImages.Open(opened)), "GAME-07: a disc is opened once for all its readers");
        CheckGameCache(check);
        foreach (var (name, size, console) in new[] { ("a.a26", 4096, "Atari 2600"), ("a.gg", 32768, "Sega Game Gear"), ("a.sms", 1000, null) })
            check(GameFiles.Read(new GameInArchive.Beginning(new byte[size], size, size), name)?.Console == console, $"GAME-03: a file without a header of its own ({name}, {size} bytes) shows {console ?? "nothing"}");
        var stream = new GameStream(new MemoryStream(new byte[GameStream.Budget + (8 << 20)]), CancellationToken.None);
        bool stopped = false;
        try { for (int i = 0; i < 10; i++) stream.Take(i * 1000, GameBytes.MostAtOnce); } catch (InvalidDataException) { stopped = true; }
        check(stopped && stream.Used <= GameStream.Budget, "GAME-07: one file never costs more than 16 MB of reading");
    }

    static void CheckGameCache(Action<bool, string> check)
    {
        static BitmapSource Icon() { var b = BitmapSource.Create(48, 48, 96, 96, PixelFormats.Bgra32, null, new byte[48 * 48 * 4], 48 * 4); b.Freeze(); return b; }
        long one = new GameImages(Icon(), null).Bytes;
        var wide = BitmapSource.Create(144, 80, 96, 96, PixelFormats.Bgra32, null, new byte[144 * 80 * 4], 144 * 4); wide.Freeze();
        var images = new GameImages(wide, null);
        check(images.Row.PixelWidth == 48 && ReferenceEquals(images.Row, images.Row) && images.Bytes > new GameImages(null, null).Bytes + 144 * 80 * 4, "GAME-08: a larger icon is made smaller once for the rows, and counted");
        check(new GameImages(null, wide).Row is { PixelWidth: 48 }, "GAME-08: a game with only a banner shows it in the rows too");
        var cache = new PictureCache(one * 100);
        long most = 0;
        for (int i = 0; i < 1000; i++) { cache.Add("file " + i, new(Icon(), null)); cache.Get("file 0"); most = Math.Max(most, cache.Bytes); }
        check(most <= one * 100 && cache.Get("file 0") != null && cache.Get("file 1") == null && cache.Get("file 999") != null, $"GAME-08: the kept pictures stay within their budget ({most:N0} of {one * 100:N0} bytes); the least recently used go first");
        for (int i = 0; i < 200_000; i++) cache.Add("none " + i, new(null, null));
        check(cache.Bytes <= one * 100, "GAME-08: files without a picture count too");
    }

    /// Every reader with noise behind every known beginning: an answer or none, never an exception, and quickly.
    static async Task CheckGameHostile(Action<bool, string> check)
    {
        var samples = new List<byte[]> { SampleGame3ds("A"), SampleGameCube("B"), SampleMegaDrive("C") };
        foreach (string magic in new[] { "NES\u001a", "CISO", "WBFS", "WUX0", "RVZ\u0001", "ZISO", "MComprHD", "PFS0", "HFS0", "BPS1", "UPS1", "PATCH", "PPF30", "\u007fPKG", "LYNX", "Z3DS", "PK\u0003\u0004", "NCCH", "NCSD", "XBEH", "LIVE", "PIRS", "CON ", "DAX\0", "CSO\0", "PVRT", "SEGA SEGAKATANA ", "WIA\u0001" })
            samples.Add(Encoding.Latin1.GetBytes(magic));
        var failures = await Task.Run(() =>
        {
            var random = new Random(242); var failed = new List<string>();
            foreach (string extension in GameFiles.Extensions)
                foreach (byte[] sample in samples)
                    foreach (int length in new[] { 40, 0x9000, 0x18000 })
                    {
                        var data = new byte[length];
                        random.NextBytes(data);
                        sample.AsSpan(0, Math.Min(sample.Length, length)).CopyTo(data);
                        // damage in what would be sizes and offsets
                        for (int i = 0; i < 12 && sample.Length > 64; i++) data[random.Next(Math.Min(length, 0x2100))] = (byte)(random.Next(2) * 255);
                        long started = Environment.TickCount64;
                        try { GameFiles.ReadStrictForVerification(new GameInArchive.Beginning(data, length, random.Next(3) == 0 ? long.MaxValue / 2 : length), "x" + extension); }
                        catch (InvalidDataException) { }
                        catch (Exception ex) { failed.Add($"{extension} after {Encoding.Latin1.GetString(sample, 0, Math.Min(4, sample.Length))}: {ex.GetType().Name} in {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }
                        if (Environment.TickCount64 - started > 2000) failed.Add(extension + " took " + (Environment.TickCount64 - started) + " ms");
                    }
            return failed.Distinct().ToList();
        });
        check(failures.Count == 0, "GAME-07: damaged and hostile files end in no answer, without an exception or a hang (" + failures.Count + ": " + string.Join("; ", failures.Take(12)) + ")");
    }

    static IEnumerable<T> GameParts<T>(DependencyObject from) where T : DependencyObject
    {
        if (from is T found) yield return found;
        foreach (object child in LogicalTreeHelper.GetChildren(from)) if (child is DependencyObject next) foreach (var part in GameParts<T>(next)) yield return part;
    }
    static string GameTexts(object content) => content is DependencyObject d ? string.Join("|", GameParts<TextBlock>(d).Select(t => t.Text).Concat(GameParts<TextBox>(d).Select(t => t.Text))) : "";

    async Task CheckGameCards(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-cards")).FullName;
        var body = new ContentControl(); Settings.Preview = true; ApplyPreview(); PreviewBody.Content = body;
        using var session = new PreviewSession(this, body, _ => { });
        async Task Show(string name, byte[] data, string module = null)
        {
            string path = Path.Combine(folder, name); File.WriteAllBytes(path, data);
            session.Show(new Entry { Path = path, Name = name, Size = data.Length }, module);
            await session.Completion;
        }
        await Show("homebrew.3dsx", SampleGame3ds("Orbit Example"));
        string texts = GameTexts(body.Content);
        check(session.ModuleId == "game" && texts.Contains("Orbit Example") && texts.Contains("Nintendo 3DS") && texts.Contains("Example Works") && texts.Contains(Fmt(0x200 + 0x36C0)),
            "GAME-01: a 3DS file shows its title, console, publisher and size instead of hexadecimal (" + texts + ")");
        check(GameParts<Image>((DependencyObject)body.Content).SingleOrDefault()?.Source is BitmapSource { PixelWidth: 144 }, "GAME-01: its own 48 pixel icon stands above, three times as large with sharp pixels");
        LoosePicture((FrameworkElement)((ScrollViewer)body.Content).Content, 360, "game-3ds");
        session.Menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        check(session.Menu.Items.OfType<MenuItem>().Any(i => (string)i.Header == "Hex and text") && session.Menu.Items.OfType<MenuItem>().Any(i => (string)i.Header == "Game files" && i.IsChecked), "GAME-01: hexadecimal stays in the view menu");
        await Show("homebrew.3dsx", SampleGame3ds("Orbit Example"), "binary");
        check(session.ModuleId == "binary", "GAME-01: and shows when it is chosen");

        await Show("disc.iso", SampleGameCube("Comet Example"));
        check(session.ModuleId == "game" && GameTexts(body.Content).Contains("Comet Example"), "GAME-04: a GameCube .iso shows its card");
        LoosePicture((FrameworkElement)((ScrollViewer)body.Content).Content, 360, "game-gamecube");
        var windows = new byte[64 * 1024]; windows[0x8000] = 1; "CD001"u8.CopyTo(windows.AsSpan(0x8001));
        await Show("windows.iso", windows);
        session.Menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        check(session.ModuleId is not (null or "game") && !session.Menu.Items.OfType<MenuItem>().Any(i => (string)i.Header == "Game files"), "GAME-07: a disc image that is no game keeps its earlier view (" + session.ModuleId + ") and its menu does not offer the card");

        await Show("rom.md", SampleMegaDrive("METEOR EXAMPLE"));
        check(session.ModuleId == "game" && GameTexts(body.Content).Contains("METEOR EXAMPLE"), "GAME-03: a Mega Drive .md shows its card");
        await Show("notes.md", "# Notes\n\nSEGA MEGA DRIVE is mentioned here."u8.ToArray());
        check(session.ModuleId == "markdown", "GAME-07: a Markdown .md is still formatted text (" + session.ModuleId + ")");
        await Show("cut.3dsx", SampleGame3ds("Orbit Example")[..100]);
        check(session.State == "ready", "GAME-07: a cut-off game file still shows something (" + session.ModuleId + ")");
        var locked = new GameInfo("Nintendo 3DS") { Encrypted = true };
        var card = GameViewer.Card(locked.With("Product code", "CTR-P-TEST"), null, 5_000_000);
        check(GameTexts(card).Contains("Encrypted") && GameTexts(card).Contains("CTR-P-TEST"), "GAME-02: an encrypted game shows what its header holds and that the rest is encrypted");
        LoosePicture(card, 360, "game-encrypted");
        Settings.DisabledPreviewModules.Add("game");
        try { await Show("homebrew.3dsx", SampleGame3ds("Orbit Example")); check(session.ModuleId == "binary", "GAME-01: switched off in Settings, a game file shows as before"); }
        finally { Settings.DisabledPreviewModules.Remove("game"); }
        session.Clear(); await PreviewSession.DrainAsync();
    }

    async Task CheckGameArchives(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-archives")).FullName;
        string Pack(string name, params (string Name, byte[] Data)[] files)
        {
            string from = Directory.CreateDirectory(Path.Combine(folder, name + "-files")).FullName;
            foreach (var (file, data) in files) File.WriteAllBytes(Path.Combine(from, file), data);
            string archive = Path.Combine(folder, name);
            Archive.Create(archive, files.ToDictionary(f => f.Name, f => Path.Combine(from, f.Name)));
            return archive;
        }
        var body = new ContentControl(); PreviewBody.Content = body;
        using var session = new PreviewSession(this, body, _ => { });
        async Task Show(string path) { session.Show(new Entry { Path = path, Name = Path.GetFileName(path), Size = new FileInfo(path).Length }); await session.Completion; }
        byte[] text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Read me. ", 400)));
        foreach (string type in new[] { "7z", "zip" })
        {
            string one = Pack("one." + type, ("readme.txt", text), ("notes.md", text), ("orbit.3dsx", SampleGame3ds("Orbit Example")));
            Archive.ListingsForVerification = 0; // making it lists it too
            await Show(one);
            check(session.ModuleId == "archive" && GameTexts(body.Content).Contains("Orbit Example") && GameParts<TreeView>((DependencyObject)body.Content).Any(t => t.Items.Count == 3),
                $"GAME-06: a {type} with one game shows that game above its tree");
            check(Archive.ListingsForVerification == 1, $"GAME-07: for both the archive is listed once ({Archive.ListingsForVerification})");
        }
        var above = (FrameworkElement)body.Content; var tree = GameParts<TreeView>(above).Single();
        PreviewBody.Content = null; body.Content = null; // laid out by itself, in the size of a small preview
        for (int i = 0; i < 2; i++) { above.Measure(new Size(300, 290)); above.Arrange(new Rect(0, 0, 300, 290)); above.UpdateLayout(); }
        check(tree.ActualHeight >= 100, $"GAME-06: in a small preview the archive's tree keeps its room ({tree.ActualHeight:0})");
        LaptopPicture(above, 300, 290, "game-archive");
        PreviewBody.Content = body;
        await Show(Pack("two.7z", ("a.3dsx", SampleGame3ds("Orbit Example")), ("b.3dsx", SampleGame3ds("Second Example"))));
        check(body.Content is TreeView, "GAME-06: an archive with several games shows its tree alone");
        await Show(Pack("source.zip", ("README.md", text), ("main.txt", text)));
        check(body.Content is TreeView, "GAME-07: a README.md is not unpacked to look for a game");
        await Show(Pack("none.zip", ("readme.txt", text)));
        check(body.Content is TreeView, "GAME-06: an archive without a game too");
        await Show(Pack("patched.zip", ("rom.md", SampleMegaDrive("METEOR EXAMPLE")), ("fix.ips", "PATCHEOF"u8.ToArray())));
        check(GameTexts(body.Content).Contains("METEOR EXAMPLE"), "GAME-06: a patch beside the game does not hide it");
        session.Clear(); await PreviewSession.DrainAsync();

        Archive.Raw File_(int index, string name, long size, bool encrypted = false) => new(index, name, false, size, default, encrypted);
        var big = new[] { File_(0, "manual.pdf", GameInArchive.MostBefore + 1), File_(1, "game.nds", 1000) };
        check(GameInArchive.Find(big) == big[1] && GameInArchive.FarInside(big, big[1]) && !GameInArchive.FarInside([big[1]], big[1]), "GAME-06: a game far inside a solid archive is not unpacked for its title; in one with separate files it is");
        check(GameInArchive.Find([File_(0, "game.nds", 1000, true)]) == null, "GAME-06: no password is asked for a title");
        check(GameInArchive.Find([File_(0, "Game.cue", 200), File_(1, "Game (Track 01).bin", 5000), File_(2, "Game (Track 02).bin", 90000)])?.Path == "Game (Track 01).bin"
            && GameInArchive.Find([File_(0, "disc.gdi", 200), File_(1, "track01.bin", 5000), File_(2, "track03.bin", 90000)])?.Path == "track03.bin", "GAME-06: a disc in several tracks is one game");
        // a large game: only its start comes out
        var large = new byte[GameStream.Budget + (4 << 20)]; SampleGame3ds("Orbit Example").CopyTo(large, 0);
        string stored = Pack("large.7z", ("large.3dsx", large));
        var game = await Task.Run(() => { var listed = Archive.Read(stored); return GameInArchive.Read(stored, listed, GameInArchive.Find(listed), CancellationToken.None); });
        check(game?.Title == "Orbit Example" && game.Icon != null, "GAME-07: of a game larger than 16 MB inside an archive only the start is unpacked, and it is enough");
        // a .tar.gz whose end is damaged: the game before it still reads, so the rest was not unpacked
        string tar = Path.Combine(folder, "early.tgz");
        using (var packed = new MemoryStream())
        {
            using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.NoCompression, leaveOpen: true))
            using (var writer = new System.Formats.Tar.TarWriter(gzip))
                foreach (var (name, data) in new[] { ("orbit.3dsx", SampleGame3ds("Orbit Example")), ("rest.dat", new byte[8 << 20]) })
                    writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
            File.WriteAllBytes(tar, packed.ToArray()[..(4 << 20)]);
        }
        var first = File_(0, "orbit.3dsx", SampleGame3ds("Orbit Example").Length);
        var early = await Task.Run(() => GameInArchive.Read(tar, [first], first, CancellationToken.None));
        check(early?.Title == "Orbit Example" && Archive.IsSolid(tar), "GAME-07: of a .tar.gz nothing behind the game is unpacked");
        // the track of a sheet that is only online
        string sheet = Path.Combine(folder, "disc.cue"), track = Path.Combine(folder, "disc.bin");
        File.WriteAllText(sheet, "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2048\r\n"); var disc = SampleMegaDrive("METEOR EXAMPLE"); "SEGADISCSYSTEM"u8.CopyTo(disc); File.WriteAllBytes(track, disc);
        check(GameFiles.Read(sheet, CancellationToken.None)?.Title == "METEOR EXAMPLE", "GAME-04: a .cue shows the game of its track");
        File.SetAttributes(track, FileAttributes.Offline);
        try { check(GameFiles.Read(sheet, CancellationToken.None) == null, "GAME-07: a track that is only online is not downloaded for its sheet"); }
        finally { File.SetAttributes(track, FileAttributes.Normal); }
    }

    async Task CheckGameLists(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "game-lists")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "orbit.3dsx"), SampleGame3ds("Orbit Example"));
        File.WriteAllBytes(Path.Combine(folder, "comet.iso"), SampleGameCube("Comet Example"));
        File.WriteAllBytes(Path.Combine(folder, "other.iso"), new byte[70_000]);
        File.WriteAllBytes(Path.Combine(folder, "rom.nes"), new byte[70_000]);
        async Task<bool> Until(Func<bool> done)
        {
            for (int i = 0; i < 200; i++) { if (done()) return true; await Task.Delay(50); }
            return done();
        }
        static bool Red(ImageSource image) => image is BitmapSource { PixelWidth: 48 } b && Pixel(b, 4, 4) is var p && p[2] > 200 && p[0] < 60 && Pixel(b, 44, 4)[0] > 200;
        static byte[] Pixel(BitmapSource source, int x, int y) { var one = new byte[4]; new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), one, 4, 0); return one; }
        static bool IsBanner(ImageSource image) => image is BitmapSource { PixelWidth: 48, PixelHeight: 16 } b && Pixel(b, 10, 8) is var p && p[1] > 200 && p[0] < 60 && p[2] < 60;
        Entry Row(string name) => Left.AssetEntries().Single(e => e.Name == name);
        Settings.Preview = false; ApplyPreview(); // it would open the first file by itself
        GamePictures.ForgetForVerification();
        Left.SetView(PaneView.ViewMode.Details);
        await S1Verification.Navigate(Left, folder);
        check(await Until(() => Red(Row("orbit.3dsx").SmallIcon)), "GAME-08: in the list a 3DS file shows its own icon");
        await Left.IconsCompletionForVerification;
        await Until(() => Row("other.iso").SmallIcon != null);
        check(Row("other.iso").SmallIcon is { } type && !IsBanner(type) && IsBanner(Row("comet.iso").SmallIcon), "GAME-08: a disc that is no game keeps its type's icon, and one with only a banner shows it");
        int reads = GamePictures.ReadsForVerification;
        check(reads == 3, "GAME-08: a type that holds no picture is not read for the list (" + reads + " files read)");
        Left.SetView(PaneView.ViewMode.List); Left.SetView(PaneView.ViewMode.Details);
        await Left.IconsCompletionForVerification;
        await S1Verification.Navigate(Left, root); await S1Verification.Navigate(Left, folder); await Left.IconsCompletionForVerification;
        check(GamePictures.ReadsForVerification == reads, "GAME-08: shown again, the files are not read again");
        Left.SetView(PaneView.ViewMode.IconsL);
        check(await Until(() => Row("comet.iso").Thumb is BitmapSource { PixelHeight: >= 32 } b && b.PixelWidth == b.PixelHeight * 3 && Pixel(b, 10, 10) is var p && p[1] > 200 && p[0] < 60 && p[2] < 60), "GAME-08: in large tiles a GameCube disc shows its banner");
        check(await Until(() => Row("comet.iso").IsReadOnly && Row("other.iso").IsReadOnly) && ReferenceEquals(Row("comet.iso").DisplayThumb, Row("comet.iso").Thumb) && !ReferenceEquals(Row("other.iso").DisplayThumb, Row("other.iso").Thumb), "GAME-08: in its own colors, although a disc image cannot be changed; the icon of a type is gray then");
        check(await Until(() => Row("orbit.3dsx").Thumb is BitmapSource { PixelWidth: > 48 } b && b.PixelWidth % 48 == 0), "GAME-08: and a 3DS file its icon, larger");
        LaptopPicture(this, (int)ActualWidth, (int)ActualHeight, "game-tiles");
        Left.SetView(PaneView.ViewMode.Details);
        // CORE-51: on a cloud drive nothing is read for a list
        GamePictures.ForgetForVerification();
        var left = new Entry { Path = Path.Combine(folder, "orbit.3dsx"), Name = "orbit.3dsx", Size = 100, Modified = DateTime.Now };
        check(GamePictures.For(left, 32, new CancellationToken(true)) == null && GamePictures.For(left, 32, CancellationToken.None) != null, "GAME-08: a folder left while its icons are read ends that quietly, and the file is asked again later");
        CloudVolumes.GoogleDrivesForVerification(Path.GetPathRoot(folder));
        try
        {
            GamePictures.ForgetForVerification();
            var entry = new Entry { Path = Path.Combine(folder, "orbit.3dsx"), Name = "orbit.3dsx", Size = 100, Modified = DateTime.Now };
            check(GamePictures.For(entry, 32, CancellationToken.None) == null && GamePictures.ReadsForVerification == 0, "GAME-07: on a cloud drive no file is read for its icon");
        }
        finally { CloudVolumes.GoogleDrivesForVerification(null); }
        check(GamePictures.For(new Entry { Path = Path.Combine(folder, "gone.3dsx"), Name = "gone.3dsx", Size = 100 }, 32, CancellationToken.None) == null, "GAME-08: a file that is gone gives no picture");
    }
}
#endif
