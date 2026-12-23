// GAME-03 (docs/GAMES.md): cartridges whose files have no header of their own, or not in this file: the console, and the size the page adds.
// It is asked last, so a file with a header never gets here.
namespace FileExplorer.Games;

internal sealed class PlainCartridge : IGameFormat
{
    static readonly Dictionary<string, string> Consoles = new(StringComparer.OrdinalIgnoreCase)
    {
        [".a26"] = "Atari 2600", [".a52"] = "Atari 5200", [".pce"] = "PC Engine / TurboGrafx-16", [".sgx"] = "SuperGrafx", [".sg"] = "Sega SG-1000",
        [".sms"] = "Sega Master System", [".gg"] = "Sega Game Gear", [".col"] = "ColecoVision", [".vec"] = "Vectrex", [".sfc"] = "Super Nintendo",
        [".smc"] = "Super Nintendo", [".sv"] = "Watara Supervision", [".mgw"] = "Game & Watch",
    };
    const long Largest = 16 << 20;
    public string[] Extensions { get; } = [.. Consoles.Keys];
    public GameInfo Read(GameBytes file, string name)
    {
        // a dump is made of whole 512-byte blocks, some with a copier's 512 bytes before them; a text file by that name is not
        if (file.Length is < 2048 or > Largest || file.Length % 512 != 0 || Text(file.Take(0, 512))) return null;
        return Consoles.TryGetValue(System.IO.Path.GetExtension(name), out string console) ? new GameInfo(console) : null;
    }
    /// Source code by the same extension (.sv, .vec): lines without a control character among them; no program looks so.
    static bool Text(byte[] start) => start != null && start.Contains((byte)10) && start.All(b => b >= 32 || b is 9 or 10 or 13);
}
