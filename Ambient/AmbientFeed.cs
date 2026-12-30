// AMB-26 (docs/AMBILIGHT.md), AMB-65 (docs/AMBILIGHT-PARITY.md): the picture of the screen and the lights' colours, read for the canvas that
// shows them: the Light map tab and the first tab have one each, and only the one that is seen asks.
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed class AmbientFeed
{
    readonly Func<AmbientClient> client;
    readonly AmbientMapCanvas canvas;
    readonly AmbientDrafts drafts = AmbientDrafts.Shared;
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(200) };
    int asks; // an answer that was asked for before a command says nothing about what is there after it

    /// It has asked, whatever came of it.
    internal event Action Read;

    internal bool Reading { get; private set; }
    internal string Generation { get; private set; } = "";
    /// The light program does not answer.
    internal string Unreachable { get; private set; }
    /// What is the matter with its answer: the map in it, or why there is no picture.
    internal string Trouble => broken ?? drafts.Unread ?? noPicture;
    string broken, noPicture;
    internal string Testing { get; private set; } = "";
    /// The light program of the last answer.
    internal AmbientEndpoint Latest { get; private set; }
    /// Which lights of the map are connected.
    internal bool[] There { get; private set; } = [];

    /// away: the view is left, or its window is minimized.
    internal AmbientFeed(Func<AmbientClient> client, AmbientMapCanvas canvas, FrameworkElement view, Action away = null)
    {
        (this.client, this.canvas) = (client, canvas);
        poll.Tick += (_, _) => { if (Window.GetWindow(view)?.WindowState != WindowState.Minimized) _ = ReadAsync(); else away?.Invoke(); };
        view.IsVisibleChanged += (_, _) =>
        {
            if (view.IsVisible) { poll.Start(); _ = ReadAsync(); }
            else { poll.Stop(); away?.Invoke(); }
        };
    }

    /// Before and after a command.
    internal void Changing() => asks++;

    /// Also when it was asking already.
    internal async Task ReadyAsync()
    {
        while (Reading) await Task.Delay(20);
        await ReadAsync();
    }

    /// The state and the picture, when it is another one than the last.
    internal async Task ReadAsync()
    {
        if (Reading || drafts.Saving) return;
        Reading = true;
        try
        {
            int asked = asks, saved = drafts.Saves;
            var request = new JsonObject { ["command"] = "snapshot", ["preview"] = true, ["preview_generation"] = Generation };
            if (drafts.LightsChanged && drafts.Output.Now.Number("blur") is { } trying) request["preview_blur"] = trying;
            var (root, at) = await client().LookAsync(request);
            if (asked != asks || saved != drafts.Saves) return;
            Unreachable = root == null ? AmbientPlace.Missing() : null;
            if (root == null) drafts.Lost();
            else Show(root, at);
        }
        catch (InvalidOperationException error) { Unreachable = error.Message; drafts.Lost(); }
        finally { Reading = false; }
        Read?.Invoke();
    }

    void Show(JsonNode root, AmbientEndpoint at)
    {
        (Latest, Testing, broken) = (at, root.Text("test_mode") ?? "", null);
        There = [.. (root.At("online") as JsonArray ?? []).Select(o => o is JsonValue v && v.TryGetValue(out bool b) && b)];
        try
        {
            bool ours = drafts.Load(root, at); // else the draft was begun on the lights of another program
            var shows = (root.At("colors") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(c => Color.FromRgb((byte)c[0], (byte)c[1], (byte)c[2])).ToArray()).ToArray();
            var used = (root.At("effective_regions") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(MapArea.Read).ToArray()).ToArray();
            if (ours) canvas.SetLive(shows, used, There); else canvas.SetLive([], [], []);
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException)
        {
            broken = "The light map could not be read.";
            return;
        }
        noPicture = root.Text("preview_error") is { Length: > 0 } why ? char.ToUpper(why[0], CultureInfo.CurrentCulture) + why[1..] + "." : null;
        if (root.Text("preview_png") is { Length: > 0 } png && Decode(png) is { } image) canvas.SetPicture(image);
        if (root.Text("preview_generation") is { Length: > 0 } next) Generation = next;
        else canvas.SetPicture(null);
    }

    static BitmapSource Decode(string base64)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or IOException or ArgumentException) { return null; }
    }
}
