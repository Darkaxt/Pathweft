// AMB-54 (docs/AMBILIGHT-PARITY.md): the lights in the notification area, for the window's icon and the helper's alike: what the tooltip
// says of them, and their entries in the menu.
using System.Windows.Forms;

namespace FileExplorer.Ambient;

internal static class AmbientTray
{
    const int Longest = 127; // Windows takes no longer tooltip
    internal const string Waiting = "Waiting for the lights\u2026";
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

    static AmbientState known;
    static string trouble; // why the last look brought nothing
    static long looked;
    static Task reading;
    static bool again; // something was changed during it, so its answer may be older

#if DEBUG
    internal static void ForgetForVerification() => (known, trouble, looked, reading) = (null, null, 0, null);
#endif

    static bool Ended => known == null && AmbientEnd.Is;
    static bool Reading => reading is { IsCompleted: false };
    static bool Answered => looked != 0 && Environment.TickCount64 - looked < Fresh.TotalMilliseconds;

    /// The tooltip is read anew when the mouse comes to the icon, so nothing is asked while nobody looks.
    internal static void Attach(NotifyIcon tray, string name)
    {
        void Show() { try { tray.Text = Tip(name); } catch (ObjectDisposedException) { } }
        tray.MouseMove += (_, _) => _ = LookAsync(Show);
        _ = LookAsync(Show);
    }

    /// Whoever asks while the light program is being asked waits for the same answer. anew: what is known is older than a change.
    internal static async Task LookAsync(Action then, bool anew = false)
    {
        if (Reading) again |= anew;
        else if (Answered && !anew) return;
        else reading = ReadAsync();
        await reading;
        then?.Invoke();
    }

    static async Task ReadAsync()
    {
        try
        {
            do
            {
                again = false;
                try
                {
                    var now = await AmbientClient.Shared.StateAsync();
                    if (!again) (known, trouble) = (now, now == null ? AmbientClient.NotRunning : null);
                }
                catch (InvalidOperationException) { trouble = AmbientClient.NotAnswering; } // it runs but did not answer: what was known stays
            } while (again);
        }
        finally { looked = Environment.TickCount64; }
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

    /// The entries stand there while there are lights, or some that were ended. An answer that comes while the menu is open changes them in it.
    internal static void AddTo(ContextMenuStrip menu, Action openPage)
    {
        bool waits = Reading || !Answered;
        var before = menu.Items.Count > 0 ? menu.Items[^1] : null;
        var (shown, at) = (Entries(openPage, waits), known?.At);
        menu.Items.AddRange(shown);
        if (!waits || shown.Length == 0 && !Reading) return;
        _ = LookAsync(() =>
        {
            if (menu.IsHandleCreated && menu.InvokeRequired) menu.BeginInvoke(Refill);
            else Refill();
        });

        void Refill()
        {
            // built anew since then, or one of its submenus is being read
            if (menu.IsDisposed || before != null && before.Owner != menu || shown.Any(i => i.Owner != menu)
                || shown.OfType<ToolStripMenuItem>().Any(i => i.HasDropDownItems && i.DropDown.Visible)) return;
            var now = Entries(openPage, waits: false);
            if (known?.At == at && shown.Select(Shape).SequenceEqual(now.Select(Shape))) return;
            int index = before == null ? 0 : menu.Items.IndexOf(before) + 1, bottom = menu.Bottom;
            menu.SuspendLayout();
            foreach (var old in shown) { menu.Items.Remove(old); old.Dispose(); }
            foreach (var item in now) menu.Items.Insert(index++, item);
            TrayLink.Dress(menu);
            menu.ResumeLayout(true);
            // it opened upwards from the clock, and grows upwards
            if (menu.Visible && menu.Bottom - Math.Max(bottom, Screen.FromControl(menu).WorkingArea.Bottom) is > 0 and var over) menu.Top -= over;
        }
    }

    static string Shape(ToolStripItem item) => item.Text + item.Enabled
        + (item is ToolStripMenuItem more ? more.Checked + (more.HasDropDownItems ? "(" + string.Join("|", more.DropDownItems.Cast<ToolStripItem>().Select(Shape)) + ")" : "") : "-");

    static ToolStripItem[] Entries(Action openPage, bool waits)
    {
        static ToolStripItem Item(string text, Action run) => new ToolStripMenuItem(text, null, (_, _) => run());
        static ToolStripItem Line(string text) => new ToolStripMenuItem(text) { Enabled = false };
        if (known is { } state) return !waits && trouble != null ? [.. Submenus(state, openPage), Line(trouble)] : Submenus(state, openPage);
        if (Ended) return [Item("Lights", openPage), Item(AmbientEnd.Start, () => _ = TurnAsync(true))];
        if (!Thermals.ThermalsSettings.Read().Ambient) return [];
        return [Item("Lights", openPage), Line(waits ? Waiting : trouble ?? AmbientClient.NotRunning), Item(AmbientEnd.End, () => _ = TurnAsync(false))];
    }

    static ToolStripItem[] Submenus(AmbientState state, Action openPage)
    {
        static ToolStripMenuItem Submenu(string text, params AmbientMenuEntry[] entries)
        {
            var menu = new ToolStripMenuItem(text);
            AmbientMenus.FillForms(menu.DropDownItems, entries);
            return menu;
        }
        void Run(Func<AmbientClient, Task> change) => _ = ChangeAsync(state.At, change);
        return
        [
            Submenu("Lights", AmbientMenus.Lights(state, Run, () => _ = TurnAsync(false), openPage)),
            Submenu("Warm screen", AmbientMenus.Screen(state, Run)),
            Submenu("Keep awake", [.. AmbientMenus.Awake(state, Run, () => AskAwake(state)), .. AmbientMenus.AwakeTold(state)]),
        ];
    }

    static async Task ChangeAsync(AmbientEndpoint at, Func<AmbientClient, Task> change)
    {
        try { await change(AmbientClient.For(at)); }
        catch (InvalidOperationException error) { TrayLink.Notice("Could not change the lights", error.Message, ToolTipIcon.Warning); }
        await LookAsync(null, anew: true);
    }

    static void AskAwake(AmbientState state)
    {
        if (state.Awake is not { } awake) return;
        void Ask() => AmbientWhen.Ask(null, awake, async until =>
        {
            await AmbientWhen.KeepAsync(AmbientClient.For(state.At), until);
            _ = LookAsync(null, anew: true);
        });
        if (System.Windows.Application.Current is { Dispatcher: { } d }) d.Invoke(Ask); else Ask();
    }

    static async Task TurnAsync(bool start)
    {
        try { await (start ? AmbientEnd.StartAsync() : AmbientEnd.EndAsync()); }
        catch (InvalidOperationException error) { TrayLink.Notice(start ? "The lights did not start" : "The lights did not end", error.Message, ToolTipIcon.Warning); }
        await LookAsync(null, anew: true);
    }
}
