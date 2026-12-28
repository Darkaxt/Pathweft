// GAME-15, GAME-17 (docs/GAMES-PICTURES.md): the title picture of an Xbox or Xbox 360 game, put where its size belongs.
using System.Buffers.Binary;

namespace FileExplorer.Games;

/// One of the two is set: a picture larger than an icon may be is still a good wide one.
internal sealed record TitlePicture(GamePicture Icon, GamePicture Banner)
{
    internal const int MostBytes = 9 << 20;
    static ReadOnlySpan<byte> PngMagic => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// Null when it is too large for both.
    internal static TitlePicture Of(GamePicture picture, uint width, uint height)
    {
        if (picture is null || width == 0 || height == 0) return null;
        if (width <= 512 && height <= 512 && picture.Bgra.Length <= 1 << 20) return new(picture, null);
        return width <= 1920 && height <= 1088 && picture.Bgra.Length <= MostBytes ? new(null, picture) : null;
    }

    internal static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.StartsWith(PngMagic);

    /// The PNG these bytes start with, without what follows it. Null when one of its parts is missing, so that another picture can take its place.
    internal static TitlePicture Png(ReadOnlySpan<byte> bytes)
    {
        const int Frame = 12; // length, name and checksum of a part
        if (!IsPng(bytes) || bytes.Length < 8 + Frame + 13) return null;
        if (GameText.U32Big(bytes, 8) != 13 || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        uint width = GameText.U32Big(bytes, 16), height = GameText.U32Big(bytes, 20);
        bool pixels = false;
        for (int at = 8; at <= bytes.Length - Frame;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]);
            if (length > bytes.Length - at - Frame) return null;
            var kind = bytes.Slice(at + 4, 4);
            at += Frame + (int)length;
            if (kind.SequenceEqual("IDAT"u8)) pixels = true;
            else if (kind.SequenceEqual("IEND"u8)) return pixels ? Of(new GamePicture(0, 0, bytes[..at].ToArray()), width, height) : null;
        }
        return null;
    }
}
