using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TextElement = System.Windows.Documents.TextElement;

namespace FileExplorer;

// #46 item 10 (MONITOR-32): the line under the Performance graph is a detail bar. The time range is a pill, and
// Paused, truncated rows, lost observations and errors are coloured chips that never disappear behind "…"; only the
// muted note after them trims. The hidden status TextBlock keeps the whole sentence for State and the checks.
sealed class PerformanceDetailBar
{
    internal readonly record struct Pill(string Text, string Tone);
    internal readonly record struct Parsed(Pill[] Pills, string Note);

    static readonly Regex Paused = new(@"^Paused at (?<at>[^·]+?) · (?<rest>.*)$", RegexOptions.CultureInvariant);
    static readonly Regex Failure = new(@"^(?<what>History unavailable|App charts unavailable|Export failed|Physical-drive history is unavailable for this path|File I/O measurement unavailable for this path)(?:: (?<rest>.*)|\.?)$", RegexOptions.CultureInvariant);
    static readonly Regex Range = new(@"^(?<selected>Selected )?(?<range>[^·–]+? – [^·]+?) · ", RegexOptions.CultureInvariant);
    static readonly Regex Truncated = new(@" Showing (?<shown>[\d\p{Zs},.']+) of (?<total>[\d\p{Zs},.']+) rows; refine the range\.", RegexOptions.CultureInvariant);
    static readonly Regex Lost = new(@" · (?<lost>[\d\p{Zs},.']+) observations lost$", RegexOptions.CultureInvariant);
    static readonly Regex Markers = new(@" · (?<shown>[\d\p{Zs},.']+) of (?<total>[\d\p{Zs},.']+) markers$", RegexOptions.CultureInvariant);

    readonly TextBlock status;
    readonly StackPanel pills = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock note = new() { FontSize = 11, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 4) };

    internal FrameworkElement Root { get; }

    internal PerformanceDetailBar(TextBlock status)
    {
        this.status = status;
        status.Visibility = Visibility.Collapsed;
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var root = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(pills, Dock.Left);
        root.Children.Add(pills);
        root.Children.Add(status);
        root.Children.Add(note);
        Root = root;
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(status, (_, _) => Refresh());
        Refresh();
    }

    void Refresh()
    {
        string text = status.Text ?? "";
        var parsed = Parse(text);
        pills.Children.Clear();
        foreach (var pill in parsed.Pills) pills.Children.Add(Chip(pill.Text, pill.Tone));
        note.Text = parsed.Note;
        // The whole sentence stays one hover away; the chips themselves never trim.
        Root.ToolTip = text.Length > 0 ? text : null;
    }

    /// Splits a detail sentence into a range pill, state chips and the remaining note.
    internal static Parsed Parse(string text)
    {
        text ??= "";
        var pills = new List<Pill>();
        var chips = new List<Pill>();
        string rest = text;
        // State chips at the end of the sentence first, then the prefixes.
        if (Markers.Match(rest) is { Success: true } markers)
        {
            chips.Add(new($"{markers.Groups["shown"].Value} of {markers.Groups["total"].Value} markers", "Accent"));
            rest = rest[..markers.Index];
        }
        if (Lost.Match(rest) is { Success: true } lost)
        {
            chips.Insert(0, new($"{lost.Groups["lost"].Value} observations lost", "TransferWarn"));
            rest = rest[..lost.Index];
        }
        if (Truncated.Match(rest) is { Success: true } truncated)
        {
            chips.Insert(0, new($"Showing {truncated.Groups["shown"].Value} of {truncated.Groups["total"].Value} rows", "TransferWarn"));
            rest = rest.Remove(truncated.Index, truncated.Length);
        }
        if (Paused.Match(rest) is { Success: true } paused)
        {
            pills.Add(new("Paused at " + paused.Groups["at"].Value.Trim(), "TransferWarn"));
            rest = paused.Groups["rest"].Value;
        }
        if (Failure.Match(rest) is { Success: true } failure)
        {
            pills.Add(new(failure.Groups["what"].Value, "RiskHigh"));
            rest = failure.Groups["rest"].Value;
        }
        if (Range.Match(rest) is { Success: true } range)
        {
            pills.Add(new((range.Groups["selected"].Success ? "Selected " : "") + range.Groups["range"].Value, "Muted"));
            rest = rest[range.Length..];
        }
        pills.AddRange(chips);
        return new(pills.ToArray(), pills.Count == 0 ? text : rest.Trim().Trim('·').Trim());
    }

    internal static Border Chip(string text, string tone)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap };
        var chip = new Border { Child = label, CornerRadius = new(9), Padding = new(8, 1, 8, 2), Margin = new(0, 0, 6, 4), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center, Tag = tone };
        chip.SetResourceReference(Border.BorderBrushProperty, tone);
        label.SetResourceReference(TextBlock.ForegroundProperty, tone);
        return chip;
    }

#if DEBUG
    internal readonly record struct Shown(string[] Pills, string[] Tones, Brush[] Brushes, string Note, bool NoteTrims, bool PillsTrim);
    internal Shown ForVerification()
    {
        var chips = pills.Children.OfType<Border>().ToArray();
        return new(chips.Select(c => ((TextBlock)c.Child).Text).ToArray(), chips.Select(c => (string)c.Tag).ToArray(), chips.Select(c => c.BorderBrush).ToArray(),
            note.Text, note.TextTrimming != TextTrimming.None, chips.Any(c => ((TextBlock)c.Child).TextTrimming != TextTrimming.None || c.DesiredSize.Width - c.Margin.Left - c.Margin.Right > c.ActualWidth + 0.5));
    }
#endif
}

// #46 item 10 (MONITOR-32): the investigation table's columns. A Signal chip marks spikes (RiskHigh) and steady
// growth (TransferWarn); process start time, handle count and the parent-ended flag have their own columns; a RAM
// moment's working set is shown in KB/MB/GB; a boot row lists its slow starters as chips after the note.
internal static class PerformanceCells
{
    internal const string SignalTag = "Signal", SlowedTag = "SlowedBy";

    sealed class Bytes : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double bytes ? MainWindow.Fmt((long)Math.Max(0, bytes)) : "—";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    internal static GridView HistoryView(bool moment, string metric)
    {
        var view = new GridView { AllowsColumnReorder = false };
        view.Columns.Add(new() { Header = Header("Signal", SignalTag), Width = 92, CellTemplate = SignalCell() });
        foreach (var (title, property, width) in new[] { ("Observed / peak time", "When", 135d), ("Metric / app / event", "Name", 200d), ("PID", "Pid", 65d) })
            view.Columns.Add(new() { Header = title, Width = width, DisplayMemberBinding = new Binding(property) });
        bool workingSet = moment && metric == "ram";
        view.Columns.Add(new() { Header = Header(moment ? workingSet ? "Working set" : "Usage (%)" : "Average", "Average"), Width = 105,
            DisplayMemberBinding = workingSet ? new Binding("Average") { Converter = new Bytes() } : new Binding("Average") { StringFormat = "{0:0.##}" } });
        view.Columns.Add(new() { Header = "Peak", Width = 85, DisplayMemberBinding = new Binding("Peak") { StringFormat = "{0:0.##}" } });
        view.Columns.Add(new() { Header = "Samples", Width = 75, DisplayMemberBinding = new Binding("Observations") });
        view.Columns.Add(new() { Header = Header("Started", "Started"), Width = 140, DisplayMemberBinding = new Binding(nameof(PerformanceFact.StartedText)) });
        view.Columns.Add(new() { Header = Header("Handles", "Handles"), Width = 78, DisplayMemberBinding = new Binding(nameof(PerformanceFact.HandlesText)) });
        view.Columns.Add(new() { Header = Header("Parent", "ParentEnded"), Width = 68, DisplayMemberBinding = new Binding(nameof(PerformanceFact.ParentText)) });
        view.Columns.Add(new() { Header = Header("Details", "Details"), Width = 420, CellTemplate = DetailsCell() });
        return view;
    }

    static GridViewColumnHeader Header(string text, string sort) => new() { Content = text, Tag = sort };

    // The signal word in an outlined chip of its tone; empty rows show nothing.
    static DataTemplate SignalCell()
    {
        var chip = new FrameworkElementFactory(typeof(Border));
        chip.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        chip.SetValue(Border.PaddingProperty, new Thickness(7, 0, 7, 1));
        chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        chip.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        chip.SetValue(FrameworkElement.TagProperty, SignalTag);
        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        foreach (var (signal, tone) in new[] { ("Spike", "RiskHigh"), ("Growing", "TransferWarn") })
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(PerformanceFact.Signal)), Value = signal };
            trigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
            trigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(tone)));
            trigger.Setters.Add(new Setter(TextElement.ForegroundProperty, new DynamicResourceExtension(tone)));
            style.Triggers.Add(trigger);
        }
        chip.SetValue(FrameworkElement.StyleProperty, style);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(PerformanceFact.Signal)));
        text.SetValue(TextBlock.FontSizeProperty, 11d);
        text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        chip.AppendChild(text);
        return new DataTemplate { VisualTree = chip };
    }

    // The note, then a boot row's slow starters as amber chips.
    static DataTemplate DetailsCell()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(PerformanceFact.Note)));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(PerformanceFact.Details)));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        panel.AppendChild(text);
        var chips = new FrameworkElementFactory(typeof(ItemsControl));
        chips.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(PerformanceFact.SlowedBy)));
        chips.SetValue(FrameworkElement.TagProperty, SlowedTag);
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        chips.SetValue(ItemsControl.ItemsPanelProperty, new ItemsPanelTemplate(row));
        var chip = new FrameworkElementFactory(typeof(Border));
        chip.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        chip.SetValue(Border.PaddingProperty, new Thickness(7, 0, 7, 1));
        chip.SetValue(Border.MarginProperty, new Thickness(0, 0, 4, 0));
        chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        chip.SetResourceReference(Border.BorderBrushProperty, "TransferWarn");
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding());
        label.SetValue(TextBlock.FontSizeProperty, 11d);
        label.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        chip.AppendChild(label);
        chips.SetValue(ItemsControl.ItemTemplateProperty, new DataTemplate { VisualTree = chip });
        panel.AppendChild(chips);
        return new DataTemplate { VisualTree = panel };
    }
}
