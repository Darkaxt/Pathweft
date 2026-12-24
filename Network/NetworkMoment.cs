using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// NET-94: a click on the graph opens the programs and hosts of that moment, in the look of a country's hosts.
internal sealed partial class PerformancePanel
{
    readonly Popup networkMomentPopup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Relative, PopupAnimation = PopupAnimation.Fade };
    readonly StackPanel networkMomentRows = new();
    readonly TextBlock networkMomentTitle = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    CancellationTokenSource networkMomentCancel;
    Task networkMomentLoad = Task.CompletedTask;
    string networkTier = "minute";

    void BuildNetworkMoment()
    {
        static TextBlock Head(string text) { var t = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return t; }
        var card = new Border { CornerRadius = new(8), BorderThickness = new(1), Padding = new(0, 6, 0, 6), Width = 460, Margin = new(0, 0, 8, 8), Focusable = true };
        card.SetResourceReference(Border.BackgroundProperty, "Palette.1C2029"); card.SetResourceReference(Border.BorderBrushProperty, "Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Palette.E8EEF6");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.45 };
        var stack = new StackPanel(); card.Child = stack;
        var clock = new TextBlock { Text = "\uE823", FontFamily = new("Segoe Fluent Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var head = CountryRow(clock, networkMomentTitle, null, Head("\u2193"), Head("\u2191")); head.Margin = new(12, 0, 12, 4); Grid.SetColumnSpan(networkMomentTitle, 2); stack.Children.Add(head);
        stack.Children.Add(new ScrollViewer { Content = networkMomentRows, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { networkMomentPopup.IsOpen = false; e.Handled = true; } };
        networkMomentPopup.Child = card; networkMomentPopup.PlacementTarget = networkChart; networkMomentPopup.Closed += (_, _) => networkMomentCancel?.Cancel();
        networkChart.MomentClicked += (bucket, end, at) =>
        {
            networkMomentCancel?.Cancel(); var cancel = networkMomentCancel = new();
            networkMomentTitle.Text = PeriodText(bucket.Start, end); networkMomentRows.Children.Clear();
            networkMomentRows.Children.Add(MomentNote(bucket.In == null ? "Nothing was recorded then" : "Reading…"));
            networkMomentPopup.HorizontalOffset = Math.Max(0, Math.Min(at.X - 40, networkChart.ActualWidth - 470)); networkMomentPopup.VerticalOffset = at.Y + 14;
            networkMomentPopup.IsOpen = true; networkMomentPopup.Child?.Focus();
            networkMomentLoad = bucket.In == null ? Task.CompletedTask : LoadNetworkMomentAsync(bucket.Start, end, cancel.Token);
        };
    }

    static TextBlock MomentNote(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 12, Margin = new(12, 4, 12, 4), TextWrapping = TextWrapping.Wrap }; note.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return note;
    }

    async Task LoadNetworkMomentAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken token)
    {
        try
        {
            // The graph's own unit: 5-second slices are asked from the per-second rows, everything else as the graph was.
            string tier = networkTier == "fine" ? "fine" : null; long f = from.ToUnixTimeSeconds(), t = to.ToUnixTimeSeconds(); long? app = networkApp;
            var identities = await NetworkIdentitiesAsync(token);
            var (start, end) = NetworkWindow(); var filter = await NetworkFilterAsync(start, end, identities, token);
            var usage = await HoverReader.RequestAsync("usage", new { start = f, end = t, tier, filter }, token);
            var hosts = await HoverReader.RequestAsync("hosts", new { start = f, end = t, app, limit = 100, filter }, token);
            if (token.IsCancellationRequested || disposed) return;
            if (usage == null || hosts == null) { ShowMoment(MomentNote(HoverReader.LastError ?? "The network monitor service is not running.")); return; }
            var apps = NetworkAppRow.ParseUsage(usage.Value).Where(r => r.Kind != "tunnel" && (app == null || r.App == app)).Select(r => r.Only(networkFilters.Direction)).Where(r => r.In + r.Out > 0).OrderByDescending(r => r.In + r.Out).ToArray();
            var far = await Task.Run(() => NetworkHostRow.Parse(hosts.Value), token);
            var places = far.Select(h => h.Only(networkFilters.Direction)).Where(h => h.In + h.Out > 0).OrderByDescending(h => h.In + h.Out).ToArray();
            var paths = identities.Where(i => i.Path != null).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First().Path);
            int Icons() { foreach (var row in apps) row.Icon = paths.TryGetValue(row.App, out var p) ? Thumbnails.AppIcon(p) : null; return 0; }
            if (apps.All(r => !paths.TryGetValue(r.App, out var p) || Thumbnails.AppIconRead(p))) Icons(); else await PaneView.RunSta(Icons);
            if (token.IsCancellationRequested || disposed) return;
            if (apps.Length == 0 && places.Length == 0) { ShowMoment(MomentNote("No traffic")); return; }
            var rows = new List<UIElement> { MomentRow(null, "\uE774", "All", null, apps.Sum(r => r.In), apps.Sum(r => r.Out)) };
            rows.Add(MomentNote("Programs")); rows.AddRange(apps.Take(100).Select(r => MomentRow(r.Icon, "\uE71D", r.Name ?? "Unknown app", null, r.In, r.Out)));
            if (places.Length > 0) { rows.Add(MomentNote("Hosts")); rows.AddRange(places.Select(h => MomentRow(NetworkGeo.Flag(h.Country), null, h.Host, h.Host == h.Address ? null : h.Address, h.In, h.Out))); }
            else rows.Add(MomentNote("The hosts of this time are no longer kept"));
            ShowMoment([.. rows]);
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException error) { if (!token.IsCancellationRequested && !disposed) ShowMoment(MomentNote(error.Message)); }
        catch (Exception error) when (error is IOException or TimeoutException or JsonException) { if (!token.IsCancellationRequested && !disposed) ShowMoment(MomentNote("The network monitor service did not answer.")); }
    }

    void ShowMoment(params UIElement[] rows) { networkMomentRows.Children.Clear(); foreach (var row in rows) networkMomentRows.Children.Add(row); }

    static Grid MomentRow(ImageSource icon, string glyph, string name, string tip, long down, long up)
    {
        static TextBlock Text(string t) => new() { Text = t, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        FrameworkElement mark = icon != null ? new Image { Source = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center }
            : glyph == null ? null : new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var label = Text(name); label.ToolTip = tip == null ? name : name + "\n" + tip; Grid.SetColumnSpan(label, 2);
        var row = CountryRow(mark, label, null, Text(MainWindow.Fmt(down)), Text(MainWindow.Fmt(up)));
        AutomationProperties.SetName(row, $"{name}: download {MainWindow.Fmt(down)}, upload {MainWindow.Fmt(up)}");
        return row;
    }

#if DEBUG
    internal Popup NetworkMomentPopupForVerification => networkMomentPopup;
    internal Task NetworkMomentLoadForVerification => networkMomentLoad;
    internal string NetworkMomentTitleForVerification => networkMomentTitle.Text;
    internal string[] NetworkMomentRowsForVerification => networkMomentRows.Children.OfType<FrameworkElement>().Select(e => e is TextBlock t ? "# " + t.Text : AutomationProperties.GetName(e)).ToArray();
#endif
}
