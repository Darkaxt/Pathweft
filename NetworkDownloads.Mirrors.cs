using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

/// One address of a file and what it did. State: used, next, failed, wait, captcha or open.
internal sealed record DownloadMirror(string Site, string Link, string State, long Seconds, string Said);

/// DL-44, DL-47: where a download's file comes from, and whether TorBox fetches it (null: not known). Link is the address the user gave, not the short-lived one behind it.
internal sealed record DownloadSource(string Site, string Link, DownloadMirror[] Mirrors, bool? TorBox = null)
{
    internal static readonly DownloadSource Torrent = new("Torrent", null, []), ByTorBox = new("TorBox", null, [], true);

    internal string Text => Mirrors.Length > 1 ? $"{Site} +{Mirrors.Length - 1}" : Site;
    internal string Tip => (TorBox switch { true => "Through TorBox", false => this is { Site: "Torrent", Link: null } ? "Directly, as a torrent" : $"Directly from {Site}", _ => Site }) + (Mirrors.Length > 1 ? $"\nMirrors: {string.Join(", ", Mirrors.Select(m => m.Site))}" : "");
    /// The Source line of Details; `address` stands in when the service gave no link.
    internal string Line(string address, bool withAccount = false)
    {
        string link = Shown(Link is { Length: > 0 } ? Link : address ?? ""), way = TorBox switch { true => "Through TorBox", false => withAccount ? "Direct, with your account" : "Direct", _ => withAccount ? "With your account" : "" };
        return way.Length == 0 ? link : link.Length == 0 ? way : $"{way} · {link}";
    }

    internal static DownloadSource Of(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Host.Length > 0 ? new(Short(u.Host), Shown(address), []) : null;

    /// Without a sign-in typed into it, including in addresses carried inside its query.
    internal static string Shown(string address)
    {
        if (string.IsNullOrEmpty(address) || !Uri.TryCreate(address, UriKind.Absolute, out var u)) return address;
        string shown = u.UserInfo.Length > 0 ? new UriBuilder(u) { UserName = "", Password = "" }.Uri.AbsoluteUri : address;
        int q = shown.IndexOf('?');
        if (q < 0) return shown;
        int end = shown.IndexOf('#', q);
        string query = end < 0 ? shown[(q + 1)..] : shown[(q + 1)..end];
        if (query.Length == 0) return shown;
        string[] parts = query.Split('&');
        bool changed = false;
        for (int i = 0; i < parts.Length; i++)
        {
            int eq = parts[i].IndexOf('=');
            if (eq < 0) continue;
            string decoded;
            try { decoded = Uri.UnescapeDataString(parts[i][(eq + 1)..]); } catch (UriFormatException) { continue; }
            if (!Uri.TryCreate(decoded, UriKind.Absolute, out var inner) || inner.UserInfo.Length == 0) continue;
            parts[i] = parts[i][..(eq + 1)] + Uri.EscapeDataString(Shown(decoded));
            changed = true;
        }
        return changed ? shown[..(q + 1)] + string.Join('&', parts) + (end < 0 ? "" : shown[end..]) : shown;
    }

    static string Short(string site) => site.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site[4..] : site;

    /// What the service says of a row; null from a service before 1.1.288.
    internal static DownloadSource Read(JsonElement from)
    {
        if (from.ValueKind != JsonValueKind.Object || Str(from, "site") is not { Length: > 0 } site) return null;
        DownloadMirror[] mirrors = from.TryGetProperty("mirrors", out var all) && all.ValueKind == JsonValueKind.Array
            ? [.. all.EnumerateArray().Select(m => new DownloadMirror(Short(Str(m, "site") ?? ""), Shown(Str(m, "link") ?? ""), Str(m, "state") ?? "",
                m.TryGetProperty("seconds", out var s) && s.TryGetInt64(out long n) ? n : 0, Str(m, "said") ?? ""))] : [];
        return new(Short(site), Shown(Str(from, "link")), mirrors, Route(from));
    }

    /// Whether TorBox fetches it, as far as the service says.
    internal static bool? Route(JsonElement of) => of.TryGetProperty("torbox", out var t) ? t.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// DL-45: a line of Details, Mirrors.
internal sealed record DownloadMirrorRow(string Site, string StateText, string Link)
{
    internal static DownloadMirrorRow[] Of(DownloadItem item) => [.. (item.From?.Mirrors ?? []).Select(m => new DownloadMirrorRow(m.Site, State(m, item.Status), m.Link))];

    static string TrimSite(string site, string said)
    {
        if (string.IsNullOrEmpty(said) || string.IsNullOrEmpty(site)) return said ?? "";
        int colon = said.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0) return said;
        string head = said[..colon];
        if (head.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) head = head[4..];
        string rowSite = site.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site[4..] : site;
        return string.Equals(head, rowSite, StringComparison.OrdinalIgnoreCase) && said.Length > colon + 2 ? char.ToUpperInvariant(said[colon + 2]) + said[(colon + 3)..] : said;
    }

    static string State(DownloadMirror m, string status)
    {
        string said = TrimSite(m.Site, m.Said);
        return m.State switch
        {
            "failed" => said.Length > 0 ? said : "Gave no file",
            "used" => status switch { "complete" => "Gave the file", "error" => "Failed", _ => "In use" },
            "wait" => $"{(said.Length > 0 ? said : "Makes you wait")} · {Clock(TimeSpan.FromSeconds(m.Seconds))}",
            "next" => said.Length > 0 ? said : "Next",
            "captcha" => "Wants a CAPTCHA",
            _ => status == "complete" ? "Not needed" : "Not needed yet"
        };
    }

    static string Clock(TimeSpan left) => (left.Days switch { 0 => "", 1 => "1 day ", var days => $"{days} days " }) + left.ToString("h\\:mm\\:ss");
}

internal sealed partial class PerformancePanel
{
    readonly ListView detailsMirrorsList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadMirrorRow> detailsMirrorRows = new();

    UIElement BuildMirrorsTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Site", CellTemplate = TextCell(nameof(DownloadMirrorRow.Site)), Width = 150 });
        view.Columns.Add(new GridViewColumn { Header = "State", CellTemplate = TextCell(nameof(DownloadMirrorRow.StateText)), Width = 300 });
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell(nameof(DownloadMirrorRow.Link)), Width = 420 });
        detailsMirrorsList.View = view;
        detailsMirrorsList.ItemsSource = detailsMirrorRows;
        AutomationProperties.SetName(detailsMirrorsList, "Download mirrors");
        ClickToCopy.Attach(detailsMirrorsList);
        return detailsMirrorsList;
    }

    void ShowMirrors(DownloadItem item)
    {
        var rows = DownloadMirrorRow.Of(item);
        for (int i = 0; i < rows.Length; i++)
            if (i == detailsMirrorRows.Count) detailsMirrorRows.Add(rows[i]);
            else if (detailsMirrorRows[i] != rows[i]) detailsMirrorRows[i] = rows[i];
        while (detailsMirrorRows.Count > rows.Length) detailsMirrorRows.RemoveAt(detailsMirrorRows.Count - 1);
    }

    /// The site in the look of PerformanceDetailBar.Chip; nothing for a row without one.
    static DataTemplate SourceCell()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(DownloadRow.SourceText)));
        text.SetValue(TextBlock.FontSizeProperty, 11.0);
        text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var chip = new FrameworkElementFactory(typeof(Border));
        chip.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        chip.SetValue(Border.PaddingProperty, new Thickness(8, 1, 8, 2));
        chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        chip.SetResourceReference(Border.BorderBrushProperty, "Accent");
        chip.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        chip.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chip.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(DownloadRow.SourceTip)));
        chip.AppendChild(text);
        var none = new DataTrigger { Binding = new Binding(nameof(DownloadRow.SourceText)), Value = "" };
        var template = new DataTemplate { VisualTree = chip };
        none.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        var style = new Style(typeof(Border)); style.Triggers.Add(none);
        chip.SetValue(FrameworkElement.StyleProperty, style);
        return template;
    }

#if DEBUG
    internal bool MirrorsTabShownForVerification => detailsTabButtons[(int)DetailsTab.Mirrors].Visibility == Visibility.Visible;
    internal DownloadMirrorRow[] MirrorRowsForVerification => [.. detailsMirrorRows];
    internal void ShowMirrorsTabForVerification() => SelectDetailsTab(DetailsTab.Mirrors);
#endif
}
