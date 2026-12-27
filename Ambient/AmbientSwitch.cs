// AMB-10, AMB-24 (docs/AMBILIGHT.md): the switch for Pathweft's own light engine in Settings, Lights. It is offered on a PC with a USB
// light the engine knows. While the OpenRGB light program answers, which drives the same lights, the change-over from it is offered in
// its place, and afterwards the way back (AMB-32, AmbientMove.cs).
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed class AmbientSwitch : StackPanel
{
    const string Over = "Change over from the OpenRGB light program", OverWithout = "Change over without these effects";
    const string Waits = "The OpenRGB light program runs. Pathweft's ambient lights begin when it ends.";

    readonly CheckBox box = new() { Content = "Ambient lights", Margin = new(0, 4, 0, 6), ToolTip = "Lights show the colours of the screen; the warm screen and keep awake come with them" };
    readonly TextBlock said = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly Button over = Command(Over), back = Command("Back to the OpenRGB light program");
    readonly Action changed;
    AmbientOld old;
    AmbientTask before;
    /// What will not be taken over, as it stands beside the button that agrees to it.
    string without;
    bool busy;
    int asked;

    internal bool Offered => Visibility == Visibility.Visible;

    internal AmbientSwitch(Action changed)
    {
        this.changed = changed;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(box, "Ambient lights");
        said.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
        Children.Add(box); Children.Add(over); Children.Add(back); Children.Add(said);
        box.Click += async (_, _) => await SetAsync(box.IsChecked == true);
        over.Click += async (_, _) =>
        {
            if (AmbientMove.HasSettings) OverMenu().IsOpen = true;
            else await OverAsync(import: true);
        };
        back.Click += async (_, _) =>
        {
            object caption = back.Content;
            back.Content = "Going back\u2026"; // until the old program answers, which can take a minute
            try { await DoAsync(() => AmbientMove.BackAsync(before)); }
            finally { back.Content = caption; }
        };
    }

    static Button Command(string text)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = double.PositiveInfinity, Margin = new(0, 2, 0, 6), Visibility = Visibility.Collapsed }; // the style ends at 140, these captions do not
        button.SetResourceReference(StyleProperty, "Tab");
        return button;
    }

    /// The engine has settings of its own from an earlier time: they are not replaced without being asked.
    ContextMenu OverMenu()
    {
        var menu = new ContextMenu { PlacementTarget = over, Placement = PlacementMode.Bottom };
        foreach (var (text, import) in new[] { ("With its light map and settings", true), ("With the settings Pathweft has", false) })
        {
            var item = new MenuItem { Header = text };
            item.Click += async (_, _) => await OverAsync(import);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// What cannot be taken over is named first; the second click agrees to it. When it is no longer the same, it is named again.
    internal async Task OverAsync(bool import)
    {
        string left = null, agreed = without;
        bool ask = false;
        bool done = await DoAsync(async () =>
        {
            AmbientSame same = null;
            if (import)
            {
                (same, left) = await AmbientMove.CheckAsync(old);
                if (ask = left != null && left != agreed) return;
            }
            left = await AmbientMove.OverAsync(old, same);
        });
        Without(done && ask ? left : null);
        if (done && left != null) Say(ask ? $"These would not be taken over: {left}. Nothing has been changed yet." : $"Not taken over: {left}. Choose another under Lights.");
    }

    void Without(string what)
    {
        without = what;
        over.Content = what == null ? Over : OverWithout;
    }

#if DEBUG
    internal CheckBox BoxForVerification => box;
    internal Button OverForVerification => over;
    internal Button BackForVerification => back;
    internal string SaidForVerification => said.Visibility == Visibility.Visible ? said.Text : null;
#endif

    /// state: what the light program that runs has answered, or null.
    internal async Task OfferAsync(AmbientState state)
    {
        if (busy) return;
        int mine = ++asked;
        bool on = ThermalsSettings.Read().Ambient, other = state is { Own: false };
        var there = on && !other ? null : await AmbientEngine.ThereAsync();
        old = other && there != null ? await AmbientMove.FindAsync() : null;
        before = await AmbientMove.BeforeAsync();
        if (busy || mine != asked) return; // asked again since: that answer counts
        bool offered = on || !other && there is { Any: true };
        box.IsChecked = on;
        Show(box, offered); Show(over, old != null); Show(back, before != null && old == null);
        Show(this, offered || old != null || before != null);
        if (old == null && without != null) { Without(null); Show(said, false); } // that program ended meanwhile
        // both can be on when the other one was started by hand: the engine waits
        if (on && other) Say(Waits);
        else if (said.Text == Waits) Show(said, false);
    }

    static void Show(UIElement part, bool shown) => part.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    void Say(string text)
    {
        said.Text = text;
        Show(said, true);
    }

    /// AMB-22: Pathweft's own effects let go of what will follow the screen, and the helper follows the setting.
    internal static async Task UseAsync(bool on)
    {
        if (on)
        {
            RefuseAdministrator();
            if (await AmbientEngine.ThereAsync().ConfigureAwait(false) is not { Follow: var follow }) throw new InvalidOperationException("The light engine did not say which lights are there. Nothing was changed.");
            await AmbientOwner.TakeAsync(lamp => follow.Any(f => AmbientOwner.Same(lamp, f.Vendor, f.Kind)), follow.Length > 0, follow.Any(f => f.Kind == "keyboard")).ConfigureAwait(false);
        }
        ThermalsSettings.Set(ThermalsSettings.AmbientKey, on);
        if (Settings.Profile == null) // a test profile never registers the helper
            try
            {
                await Agent.ApplyAsync(Environment.ProcessPath).ConfigureAwait(false);
                if (on) await AmbientEngine.StartedAsync().ConfigureAwait(false);
            }
            catch { ThermalsSettings.Set(ThermalsSettings.AmbientKey, !on); throw; }
    }

    /// AMB-10: the helper it would start, and so the engine, would have the rights of an administrator.
    internal static void RefuseAdministrator()
    {
        if (Environment.IsPrivilegedProcess) throw new InvalidOperationException("Pathweft runs as administrator, and the light engine never does. Start Pathweft as usual for this.");
    }

    async Task SetAsync(bool on)
    {
        if (!await DoAsync(() => UseAsync(on))) box.IsChecked = !on;
    }

    /// False: it was not done, and why is said.
    async Task<bool> DoAsync(Func<Task> what)
    {
        if (busy) return false;
        busy = true;
        IsEnabled = false;
        Show(said, false);
        try
        {
            await what();
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException or Win32Exception)
        {
            Say(error.Message);
            return false;
        }
        finally
        {
            (busy, IsEnabled) = (false, true);
            changed();
        }
    }
}
