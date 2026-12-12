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
    // MONITOR-36/37: a window held still away from now, and the window's average and peak.
    static readonly Regex Frozen = new(@"^Frozen at (?<at>[^·]+?) · ", RegexOptions.CultureInvariant);
    static readonly Regex Summary = new(@"^Average (?<avg>[^·]+?) · peak (?<peak>[^·]+?) · ", RegexOptions.CultureInvariant);
    static readonly Regex Truncated = new(@" Showing (?<shown>[\d\p{Zs},.']+) of (?<total>[\d\p{Zs},.']+) rows; refine the range\.", RegexOptions.CultureInvariant);
    static readonly Regex Lost = new(@" · (?<lost>[\d\p{Zs},.']+) observations lost$", RegexOptions.CultureInvariant);
    static readonly Regex Markers = new(@" · (?<shown>[\d\p{Zs},.']+) of (?<total>[\d\p{Zs},.']+) markers$", RegexOptions.CultureInvariant);

    readonly TextBlock status;
    readonly Action clearSelection;
    readonly StackPanel pills = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock note = new() { FontSize = 11, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 4) };
    // MONITOR-41: after chips, the explanatory note is an info icon with the note as its tooltip, not a sentence.
    readonly TextBlock info = new() { Text = "", FontFamily = new("Segoe Fluent Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 0, 4), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Help, Visibility = Visibility.Collapsed };

    internal FrameworkElement Root { get; }
    string noteText = "";

    internal PerformanceDetailBar(TextBlock status, Action clearSelection = null)
    {
        this.status = status;
        this.clearSelection = clearSelection;
        status.Visibility = Visibility.Collapsed;
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        info.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        ToolTipService.SetInitialShowDelay(info, 200);
        DockPanel.SetDock(info, Dock.Left);
        var root = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(pills, Dock.Left);
        root.Children.Add(pills);
        root.Children.Add(info);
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
        foreach (var pill in parsed.Pills)
        {
            var chip = Chip(pill.Text, pill.Tone);
            // MONITOR-36: the Selected pill clears the selection.
            if (clearSelection != null && pill.Text.StartsWith("Selected ", StringComparison.Ordinal))
            {
                var label = (TextBlock)chip.Child;
                chip.Child = null;
                var cross = new TextBlock { Text = "✕", FontSize = 10, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                cross.SetResourceReference(TextBlock.ForegroundProperty, pill.Tone);
                chip.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, cross } };
                chip.Cursor = System.Windows.Input.Cursors.Hand;
                chip.ToolTip = "Clear the selection";
                System.Windows.Automation.AutomationProperties.SetName(chip, "Clear the selection");
                chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; clearSelection(); };
            }
            pills.Children.Add(chip);
        }
        // A line without chips (reading, measuring) stays text; after chips the note moves into the info icon.
        bool icon = parsed.Pills.Length > 0 && parsed.Note.Length > 0;
        note.Text = icon ? "" : parsed.Note;
        noteText = parsed.Note;
        info.Visibility = icon ? Visibility.Visible : Visibility.Collapsed;
        info.ToolTip = icon ? parsed.Note : null;
        System.Windows.Automation.AutomationProperties.SetName(info, icon ? parsed.Note : "");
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
        if (Frozen.Match(rest) is { Success: true } frozen)
        {
            pills.Add(new("Frozen at " + frozen.Groups["at"].Value.Trim(), "TransferWarn"));
            rest = rest[frozen.Length..];
        }
        if (Summary.Match(rest) is { Success: true } summary)
        {
            pills.Add(new("Average " + summary.Groups["avg"].Value.Trim(), "Accent"));
            pills.Add(new("Peak " + summary.Groups["peak"].Value.Trim(), "Accent"));
            rest = rest[summary.Length..];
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
    internal readonly record struct Shown(string[] Pills, string[] Tones, Brush[] Brushes, string Note, bool NoteIcon, bool PillsTrim);
    internal Shown ForVerification()
    {
        var chips = pills.Children.OfType<Border>().ToArray();
        static TextBlock Label(Border chip) => chip.Child as TextBlock ?? ((Panel)chip.Child).Children.OfType<TextBlock>().First();
        return new(chips.Select(c => Label(c).Text).ToArray(), chips.Select(c => (string)c.Tag).ToArray(), chips.Select(c => c.BorderBrush).ToArray(),
            noteText, info.Visibility == Visibility.Visible && note.Text.Length == 0 && Equals(info.ToolTip, noteText), chips.Any(c => Label(c).TextTrimming != TextTrimming.None || c.DesiredSize.Width - c.Margin.Left - c.Margin.Right > c.ActualWidth + 0.5));
    }
#endif
}

// #46 item 10 (MONITOR-32): the investigation table's columns. A Signal chip marks spikes (RiskHigh) and steady
// growth (TransferWarn); process start time, handle count and the parent-ended flag have their own columns; a RAM
// moment's working set is shown in KB/MB/GB; a boot row lists its slow starters as chips after the note.
internal static class PerformanceCells
{
    internal const string SignalTag = "Signal", SlowedTag = "SlowedBy";

    // MONITOR-39: Average and Peak in the unit of the row: bytes for a process's memory, bytes/s for drive I/O,
    // a handle count for handle growth and percent for usage. The bound value stays the number, so sorting is numeric.
    sealed class Amount(string metric, bool peak) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is PerformanceFact fact ? Format(fact, metric, peak) : "";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    internal static string Format(PerformanceFact fact, string metric, bool peak)
    {
        if ((peak ? fact.Peak : fact.Average) is not double value) return "";
        if (fact.Name == "Handle growth") return value.ToString("N0", CultureInfo.CurrentCulture) + " handles";
        if (metric == "disk" || fact.Name.Contains("bytes/s", StringComparison.Ordinal)) return MainWindow.Fmt((long)Math.Max(0, value)) + "/s";
        if (metric == "ram" && fact.Pid != null && fact.Name != "Usage spike") return MainWindow.Fmt((long)Math.Max(0, value));
        return value.ToString("0.#", CultureInfo.CurrentCulture) + "%";
    }

    // MONITOR-40: the table's kind names its time and name columns ("Peak at" and "Process" over a window,
    // "Observed" for a moment, "Time" and "Event" for events); Signal, Started, Handles, Parent and Details appear only
    // when a row has something to show in them.
    internal enum Kind { Window, Moment, Events }

    internal static string Shape(Kind kind, string metric, PerformanceFact[] rows) =>
        $"{kind}|{metric}|{rows.Any(x => x.Signal.Length > 0)}|{rows.Any(x => x.Started > 0)}|{rows.Any(x => x.Handles != null)}|{rows.Any(x => x.ParentEnded == true)}|{rows.Any(x => x.Note.Length > 0 || x.SlowedBy.Length > 0)}";

    internal static GridView HistoryView(Kind kind, string metric, PerformanceFact[] rows)
    {
        rows ??= [];
        var view = new GridView { AllowsColumnReorder = false };
        if (rows.Any(x => x.Signal.Length > 0)) view.Columns.Add(new() { Header = Header("Signal", SignalTag), Width = 80, CellTemplate = SignalCell() });
        string when = kind switch { Kind.Moment => "Observed", Kind.Events => "Time", _ => "Peak at" };
        view.Columns.Add(new() { Header = new GridViewColumnHeader { Content = when, ToolTip = kind == Kind.Window ? "When the process peaked in the window" : null }, Width = 130, DisplayMemberBinding = new Binding("When") });
        view.Columns.Add(new() { Header = kind == Kind.Events ? "Event" : "Process", Width = 170, DisplayMemberBinding = new Binding("Name") });
        if (kind != Kind.Events || rows.Any(x => x.Pid != null)) view.Columns.Add(new() { Header = "PID", Width = 58, DisplayMemberBinding = new Binding("Pid") });
        bool workingSet = kind == Kind.Moment && metric == "ram";
        view.Columns.Add(new() { Header = Header(kind == Kind.Moment ? workingSet ? "Working set" : "Usage" : "Average", "Average"), Width = 92, DisplayMemberBinding = new Binding { Converter = new Amount(metric, false) } });
        view.Columns.Add(new() { Header = Header("Peak", "Peak"), Width = 92, DisplayMemberBinding = new Binding { Converter = new Amount(metric, true) } });
        view.Columns.Add(new() { Header = "Samples", Width = 68, DisplayMemberBinding = new Binding("Observations") });
        if (rows.Any(x => x.Started > 0)) view.Columns.Add(new() { Header = Header("Started", "Started"), Width = 130, DisplayMemberBinding = new Binding(nameof(PerformanceFact.StartedText)) });
        if (rows.Any(x => x.Handles != null)) view.Columns.Add(new() { Header = Header("Handles", "Handles"), Width = 70, DisplayMemberBinding = new Binding(nameof(PerformanceFact.HandlesText)) });
        if (rows.Any(x => x.ParentEnded == true)) view.Columns.Add(new() { Header = Header("Parent", "ParentEnded"), Width = 60, DisplayMemberBinding = new Binding(nameof(PerformanceFact.ParentText)) });
        if (rows.Any(x => x.Note.Length > 0 || x.SlowedBy.Length > 0)) view.Columns.Add(new() { Header = Header("Details", "Details"), Width = 380, CellTemplate = DetailsCell() });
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
