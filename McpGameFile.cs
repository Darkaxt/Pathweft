// GAME-16 (docs/GAMES-PICTURES.md): what a game file says of itself, for get_file_details when it is asked for.
using System.IO;
using FileExplorer.Games;

namespace FileExplorer;

internal static partial class McpTools
{
    static object GameDetails(string path, CancellationToken cancel)
    {
        static object None(string reason) => new { reason };
        if (!File.Exists(path)) return None("not_a_game");
        var origin = GameSource.Of(path, File.GetAttributes(path));
        if (origin is GameOrigin.Vault or GameOrigin.Private) return None("private_drive");
        if (origin == GameOrigin.Online) return None("online_only");
        if (origin != GameOrigin.Local) return None("not_a_game");
        // by itself this is no Pathweft window: the key file is the one saved last
        if (Environment.GetCommandLineArgs().Contains("--performance-mcp")) Settings.SwitchKeyFile = Settings.Saved("switchkeys") ?? "";
        try
        {
            var tracks = new SheetTracks(file => GameSource.Of(file.FullName, file.Attributes) == GameOrigin.Local);
            var game = GameFiles.Read(path, cancel, tracks: tracks);
            if (game == null) return None(tracks.Refused ? "online_only" : "not_a_game");
            return new
            {
                console = game.Console, title = game.Title, encrypted = game.Encrypted,
                rows = game.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Value) && !r.Name.StartsWith("Title key", StringComparison.Ordinal)).Select(r => new { name = r.Name, value = r.Value }).ToArray(),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return None("unreadable"); }
    }
}
