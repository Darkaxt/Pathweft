// AMB-27 (docs/AMBILIGHT.md): the Day and night tab of the Lights page: the day as a ring, pauses and a preview beside it, and the
// warm screen's and the lights' night levels, which are the same rows as in Settings.
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed class AmbientDayTab : ScrollViewer
{
    readonly Func<AmbientClient> client;
    readonly AmbientSundial dial = new();
    readonly AmbientSettings rows = new(AmbientParts.Screen | AmbientParts.Night);
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Button pause = new() { MinHeight = 28, Padding = new(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 10, 0, 0) };
    bool reading;

    internal AmbientDayTab(Func<AmbientClient> client, Func<ContextMenu> screenMenu)
    {
        this.client = client;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        AutomationProperties.SetName(this, "Day and night");
        pause.Content = "Change \u25BE";
        pause.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(pause, "Warm screen: change");
        pause.Click += (_, _) =>
        {
            var menu = screenMenu();
            (menu.PlacementTarget, menu.Placement) = (pause, PlacementMode.Bottom);
            menu.IsOpen = true;
        };
        var ring = Card(new StackPanel { Children = { dial, pause } });
        var values = Card(rows);
        var body = new WrapPanel { Children = { ring, values } };
        SizeChanged += (_, e) => values.Width = Math.Min(620, Math.Max(300, e.NewSize.Width - 26 - (e.NewSize.Width >= 720 ? ring.ActualWidth + 12 : 0)));
        Content = body;
        poll.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) _ = ReadAsync(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { poll.Start(); _ = ReadAsync(); } else poll.Stop(); };
    }

#if DEBUG
    internal AmbientSundial DialForVerification => dial;
    internal AmbientSettings RowsForVerification => rows;
    internal Task ReadForVerification() => ReadAsync();
#endif

    static Border Card(UIElement part)
    {
        var card = new Border { Child = part, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 12, 12) };
        card.SetResourceReference(StyleProperty, "AuxiliaryCard");
        return card;
    }

    async Task ReadAsync()
    {
        if (reading) return;
        reading = true;
        try { if (await client().AskAsync(new() { ["command"] = "snapshot" }) is JsonObject root) dial.Show(root.At("screen")); }
        catch (InvalidOperationException) { } // the rows beside it say what is wrong
        finally { reading = false; }
    }
}
