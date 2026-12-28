// GAME-17, GAME-07 (docs/GAMES-PICTURES.md): Xbox 360 packages (STFS) that hold a game or an add-on; the files mostly have no extension.
// Ported from rom-properties v2.9 (Console/Xbox360_STFS.cpp, xbox360_stfs_structs.h, data/Xbox360_STFS_ContentType.cpp).
using System.Globalization;
using System.Text;

namespace FileExplorer.Games;

/// Reads the package's own description only, under 40 KB; no program in it.
internal static class Xbox360Package
{
    const int DescriptionSize = 0x1712, OwnPictureAt = 0x171A, TitlePictureAt = 0x571A;
    const uint AddOn = 2;

    /// What is a game's; saved games, profiles, themes and films are not here.
    static readonly Dictionary<uint, string> Types = new()
    {
        [AddOn] = "Add-on",
        [0x1000] = "Xbox 360 game",
        [0x4000] = "Installed game",
        [0x5000] = "Original Xbox game",
        [0x7000] = "Game on demand",
        [0x80000] = "Game demo",
        [0xA0000] = "Game",
        [0xD0000] = "Arcade game",
        [0xE0000] = "XNA game",
        [0x2000000] = "Community game",
    };
    static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// The console keeps packages in a folder named by their content type, "000D0000".
    internal static bool ContentFolder(string folderName) => folderName is { Length: 8 }
        && uint.TryParse(folderName, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint type) && Types.ContainsKey(type);

    internal static GameInfo Read(GameBytes file)
    {
        byte[] magic = file?.Take(0, 4);
        if (magic is null || !(magic.AsSpan().SequenceEqual("CON "u8) || magic.AsSpan().SequenceEqual("LIVE"u8) || magic.AsSpan().SequenceEqual("PIRS"u8))) return null;
        byte[] d = file.Take(0, DescriptionSize);
        if (d is null || !Signed(d) || !Types.TryGetValue(GameText.U32Big(d, 0x344), out string type)) return null;

        string named = Enumerable.Range(0, 18).Select(language => Text(d, 0x411 + language * 128)).FirstOrDefault(text => text != null);
        string game = Text(d, 0x1691), title = named ?? game;
        uint media = GameText.U32Big(d, 0x354), version = GameText.U32Big(d, 0x358), id = GameText.U32Big(d, 0x360);
        int disc = d[0x366], discs = d[0x367];

        // from the second version of the description on, more names take the end of each picture's place
        int most = GameText.U32Big(d, 0x348) < 2 ? 0x4000 : 0x3D00;
        var picture = GameBytes.Optional(() => Picture(file, TitlePictureAt, most));
        if (!GamePictures.Shows(picture?.Icon, picture?.Banner)) picture = GameBytes.Optional(() => Picture(file, OwnPictureAt, most));
        return new GameInfo("Xbox 360", title) { Icon = picture?.Icon, Banner = picture?.Banner }
            .With("Type", type)
            .With("Belongs to", type == Types[AddOn] && game != title ? game : null)
            .With("Title ID", id == 0 ? null : $"{id:X8} ({XboxPublishers.Letters((char)d[0x360], (char)d[0x361])}-{id & 0xFFFF:D4})")
            .With("Media ID", media == 0 ? null : $"{media:X8}")
            .With("Version", version == 0 ? null : $"{version >> 28}.{version >> 24 & 15}.{version >> 8 & 0xFFFF}.{version & 255}")
            .With("Publisher", Text(d, 0x1611))
            .With("Disc", disc > 0 && disc <= discs ? $"{disc}/{discs}" : null);
    }

    /// A DS cartridge can start with the same letters: what the signature leaves empty, or its date, tells them apart.
    static bool Signed(byte[] d) => d[0] == (byte)'C'
        ? d[0x1F] is 1 or 2 && d[0x22] == (byte)'-' && d[0x25] == (byte)'-'
        : d.AsSpan(0x104, 0x128).IndexOfAnyExcept((byte)0) < 0;

    static TitlePicture Picture(GameBytes file, int at, int most) => TitlePicture.Png(file.Take(at, (int)Math.Clamp(file.Length - at, 0, most)));

    /// 64 characters. Some packages hold UTF-8 that was taken for Windows' western letters; only text that is valid UTF-8 when undone is undone.
    static string Text(byte[] d, int at)
    {
        string text = Encoding.BigEndianUnicode.GetString(d, at, 128);
        int end = text.IndexOf('\0');
        if (end >= 0) text = text[..end];
        if (text.Any(c => c >= 0x80))
        {
            byte[] raw = GameText.Western.GetBytes(text);
            if (GameText.Western.GetString(raw) == text)
                try { text = StrictUtf8.GetString(raw); }
                catch (DecoderFallbackException) { }
        }
        return GameText.Clean(Encoding.Unicode.GetBytes(text), Encoding.Unicode);
    }
}
