// MODE-01 (docs/TOOLKIT.md): while "Balance with games" is on, Pathweft's helper tells the hardware service which game runs. The service
// keeps the name for a minute only, so a helper that is gone ends the game's sub-mode by itself.
// After Lenovo Legion Toolkit's AIController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Diagnostics;
using FileExplorer.Automations;

namespace FileExplorer.Thermals;

internal static class GameBalance
{
    static readonly TimeSpan Look = TimeSpan.FromSeconds(5), Renew = TimeSpan.FromSeconds(20);
    static readonly object gate = new();
    static ProcessEventSource games;
    static Timer timer;
    static string told;
    static long toldAt;

    /// The helper's switch; called again at each change of the settings.
    internal static void Use(bool on)
    {
        lock (gate)
        {
            if (on == (games != null)) return;
            if (on)
            {
                games = new ProcessEventSource();
                timer = new Timer(_ => Tell(), null, TimeSpan.FromSeconds(1), Look);
                var source = games;
                // Its first look goes through every process: not on the helper's window thread.
                _ = Task.Run(() => source.Start([new AutomationPart("game.started", []), new AutomationPart("game.stopped", [])], _ => { }));
                return;
            }
            timer.Dispose(); timer = null;
            games.Dispose(); games = null;
            if (told != null) _ = SendAsync(null);
            told = null;
        }
    }

    static void Tell()
    {
        string game;
        lock (gate)
        {
            if (games == null) return;
            game = games.RunningGame;
            bool renew = game != null && Stopwatch.GetElapsedTime(toldAt) >= Renew;
            if (game == told && !renew) return;
            told = game;
            toldAt = Stopwatch.GetTimestamp();
        }
        _ = SendAsync(game);
    }

    static async Task SendAsync(string game)
    {
        try { await LaptopClient.AiModeAsync(null, game, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.IO.IOException or TimeoutException) { } // told again at the next look that renews it
    }
}
