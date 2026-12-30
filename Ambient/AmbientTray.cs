// AMB-54 (docs/AMBILIGHT-PARITY.md): the lights in the notification area, for the window's icon and the helper's alike: what the tooltip
// says of them, and their entries in the menu.
using System.Windows.Forms;

namespace FileExplorer.Ambient;

internal static class AmbientTray
{
    const int Longest = 127; // Windows takes no longer tooltip
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

    static AmbientState known;
    static long looked;
    static bool looking;

#if DEBUG
    internal static void ForgetForVerification() => (known, looked) = (null, 0);
#endif

    static bool Ended => known == null && AmbientEnd.Is;

    /// The tooltip is read anew when the mouse comes to the icon, so nothing is asked while nobody looks.
    internal static void Attach(NotifyIcon tray, string name)
    {
        void Show() { try { tray.Text = Tip(name); } catch (ObjectDisposedException) { } }
        tray.MouseMove += (_, _) => _ = LookAsync(Show);
        _ = LookAsync(Show);
    }

    internal static async Task LookAsync(Action then)
    {
        if (looking || looked != 0 && Environment.TickCount64 - looked < Fresh.TotalMilliseconds) return;
        looking = true;
        try { known = await AmbientClient.Shared.StateAsync(); }
        catch (InvalidOperationException) { } // it runs but did not answer: what was known stays
        finally { (looking, looked) = (false, Environment.TickCount64); }
        then?.Invoke();
    }

    internal static string Tip(string name)
    {
        string text = name;
        if (known is { } now)
        {
            var screen = now.Screen;
            string values = $"{screen.Temperature:0} K, {screen.Brightness * 100:0}%";
            text += "\nLights: " + (now.LightsSay == "On" ? $"on, {now.Levels.All:0}%" : now.LightsSay.ToLowerInvariant());
            text += "\nWarm screen: " + (screen.Managed && !screen.Pause.Active && screen.PausedBy == "" ? "on, " + values : $"{char.ToLowerInvariant(screen.Say[0])}{screen.Say[1..]} ({values})");
        }
        else if (Ended) text += "\nLights: ended";
        return text.Length <= Longest ? text : text[..Longest];
    }

    /// The entries stand there while there are lights, or some that were ended.
    internal static void AddTo(ContextMenuStrip menu, Action openPage)
    {
        bool ended = Ended;
        if (known == null && !ended && !Thermals.ThermalsSettings.Read().Ambient) return;
        if (known is { } state)
        {
            AddSubmenus(menu, state, openPage);
            return;
        }
        if (ended)
        {
            menu.Items.Add("Lights", null, (_, _) => openPage());
            menu.Items.Add(AmbientEnd.Start, null, (_, _) => _ = TurnAsync(true));
            return;
        }
        // State has not been read yet: add placeholder items and fill the submenus as soon as it arrives.
        var openItem = menu.Items.Add("Lights", null, (_, _) => openPage());
        var endItem = menu.Items.Add(AmbientEnd.End, null, (_, _) => _ = TurnAsync(false));
        _ = LookAsync(() =>
        {
            if (known is not { } now || menu.IsDisposed) return;
            void Replace()
            {
                if (menu.IsDisposed) return;
                int at = menu.Items.IndexOf(openItem);
                if (at < 0) return;
                menu.Items.Remove(openItem);
                menu.Items.Remove(endItem);
                AddSubmenus(menu, now, openPage, at);
            }
            if (menu.IsHandleCreated && menu.InvokeRequired) menu.BeginInvoke(Replace);
            else Replace();
        });
    }

    static void AddSubmenus(ContextMenuStrip menu, AmbientState state, Action openPage, int insertAt = -1)
    {
        var lights = new ToolStripMenuItem("Lights");
        AmbientMenus.FillForms(lights.DropDownItems, AmbientMenus.Lights(state, change => _ = ChangeAsync(state.At, change), () => _ = TurnAsync(false), openPage));
        var screen = new ToolStripMenuItem("Warm screen");
        AmbientMenus.FillForms(screen.DropDownItems, AmbientMenus.Screen(state, change => _ = ChangeAsync(state.At, change)));
        var awake = new ToolStripMenuItem("Keep awake");
        AmbientMenus.FillForms(awake.DropDownItems, AmbientMenus.Awake(state, change => _ = ChangeAsync(state.At, change), () => AskAwake(state)));
        ToolStripItem[] added = [lights, screen, awake];
        if (insertAt < 0 || insertAt >= menu.Items.Count) menu.Items.AddRange(added);
        else for (int i = 0; i < added.Length; i++) menu.Items.Insert(insertAt + i, added[i]);
    }

    static async Task ChangeAsync(AmbientEndpoint at, Func<AmbientClient, Task> change)
    {
        try { await change(AmbientClient.For(at)); }
        catch (InvalidOperationException error) { TrayLink.Notice("Could not change the lights", error.Message, ToolTipIcon.Warning); }
        looked = 0;
        await LookAsync(null);
    }

    static void AskAwake(AmbientState state)
    {
        if (state?.Awake is not { } awake) return;
        DateTime? until = System.Windows.Application.Current is { Dispatcher: { } d } ? d.Invoke(() => AmbientWhen.Ask(null, awake)) : AmbientWhen.Ask(null, awake);
        if (until is { } chosen) _ = ChangeAsync(state.At, c => c.AwakeAsync("expiration", until: new DateTimeOffset(chosen).ToUnixTimeMilliseconds()));
    }

    static async Task TurnAsync(bool start)
    {
        try { await (start ? AmbientEnd.StartAsync() : AmbientEnd.EndAsync()); }
        catch (InvalidOperationException error) { TrayLink.Notice(start ? "The lights did not start" : "The lights did not end", error.Message, ToolTipIcon.Warning); }
        looked = 0;
        await LookAsync(null);
    }
}
