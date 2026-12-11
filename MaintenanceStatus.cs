using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Typography = System.Windows.Documents.Typography;

namespace FileExplorer;

// #46 item 9 (MAINT-93): the Maintenance footer is a status bar. A batch step ("Cleaning 2 of 6 · name…") shows a
// determinate Accent bar with an "i / N" label; a summary shows its counts as outlined pills in a semantic colour
// instead of one muted string. The status TextBlock keeps the full text, so the panel's State stays readable.
sealed class MaintenanceStatusBar
{
    internal readonly record struct Pill(string Text, string Tone);
    internal readonly record struct Summary(string Text, Pill[] Pills, string Note);

    static readonly Regex Step = new(@"^\S+ (\d+) of (\d+) · .+…$", RegexOptions.CultureInvariant);
    readonly TextBlock status;
    readonly Func<string, string, FrameworkElement> chip;
    readonly ProgressBar bar = new() { Minimum = 0, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock step = new() { FontSize = 11, Margin = new(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Grid progress = new() { Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    readonly WrapPanel pills = new() { Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 4) };
    Summary? pending;

    internal FrameworkElement Root { get; }

    internal MaintenanceStatusBar(TextBlock status, Func<string, string, FrameworkElement> chip)
    {
        this.status = status;
        this.chip = chip;
        step.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Typography.SetNumeralAlignment(step, FontNumeralAlignment.Tabular);
        progress.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        progress.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(step, 1);
        progress.Children.Add(bar);
        progress.Children.Add(step);
        var root = new StackPanel();
        root.Children.Add(progress);
        root.Children.Add(status);
        root.Children.Add(pills);
        Root = root;
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(status, (_, _) => Refresh());
    }

    /// A summary with its own pills and a note after them; the status text keeps the whole sentence.
    internal void Show(Summary summary)
    {
        pending = summary;
        if (status.Text == summary.Text) Refresh(); else status.Text = summary.Text;
    }

    void Refresh()
    {
        string text = status.Text ?? "";
        var match = Step.Match(text);
        progress.Visibility = match.Success ? Visibility.Visible : Visibility.Collapsed;
        if (match.Success)
        {
            int index = int.Parse(match.Groups[1].Value), total = int.Parse(match.Groups[2].Value);
            bar.Maximum = Math.Max(1, total);
            bar.Value = Math.Min(index, total);
            step.Text = $"{index:N0} / {total:N0}";
        }
        var summary = pending is { } explicitSummary && explicitSummary.Text == text ? explicitSummary : Parse(text);
        pending = null;
        pills.Children.Clear();
        foreach (var pill in summary.Pills) pills.Children.Add(chip(pill.Text, pill.Tone));
        note.Text = summary.Note;
        if (summary.Note.Length > 0) pills.Children.Add(note);
        bool shown = summary.Pills.Length > 0;
        pills.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // ClearValue rather than Visible keeps a style that hides an empty status (Protect's).
        if (shown) status.Visibility = Visibility.Collapsed; else status.ClearValue(UIElement.VisibilityProperty);
    }

    /// A " · "-separated summary becomes one pill per part; a step, a sentence or a message stays text.
    internal static Summary Parse(string text)
    {
        if (!text.Contains(" · ", StringComparison.Ordinal) || text.EndsWith('…') || Step.IsMatch(text)) return new(text, [], "");
        return new(text, text.Split(" · ").Select(part => new Pill(part, Tone(part))).ToArray(), "");
    }

    internal static string Tone(string part)
    {
        string p = part.ToLowerInvariant();
        if (p.StartsWith("0 ", StringComparison.Ordinal) || p.StartsWith("no ", StringComparison.Ordinal)) return "Muted";
        if (p.Contains("failed") || p.Contains("not met") || p.Contains("not cleaned") || p.Contains("not changed")) return "RiskHigh";
        if (p.Contains("skipped") || p.Contains("cancelled") || p.Contains("not removed")) return "TransferWarn";
        if (p.Contains("can be applied")) return "Accent";
        if (p.Contains("removed") || p.Contains("cleaned") || p.Contains("made") || p.Contains("applied") || p.Contains("uninstalled") || p.Contains("restored") || p.Contains(" set")) return "NetworkAllowed";
        return "Muted";
    }

    static Pill Count(int count, string words, string tone) => new($"{count:N0} {words}", count == 0 ? "Muted" : tone);

    static string Failures(string label, List<string> failures) =>
        failures.Count == 0 ? "" : " " + label + ": " + string.Join("; ", failures.Take(3)) + (failures.Count > 3 ? $" and {failures.Count - 3} more" : "");

    internal static Summary Leftovers(int cleaned, int total, List<string> failures)
    {
        string text = $"{cleaned:N0} of {total:N0} leftover startup records cleaned; each can be restored." + Failures("Not cleaned", failures);
        Pill[] parts = failures.Count > 0 ? [Count(cleaned, "cleaned", "NetworkAllowed"), Count(failures.Count, "not cleaned", "RiskHigh")] : [Count(cleaned, "cleaned", "NetworkAllowed")];
        return new(text, parts, (cleaned > 0 ? "Each can be restored." : "") + Failures("Not cleaned", failures));
    }

    internal static Summary LeftoversRestored(int restored, int total, List<string> failures)
    {
        string text = $"{restored:N0} of {total:N0} leftover startup records restored." + Failures("Not restored", failures);
        Pill[] parts = failures.Count > 0 ? [Count(restored, "restored", "NetworkAllowed"), Count(failures.Count, "not restored", "RiskHigh")] : [Count(restored, "restored", "NetworkAllowed")];
        return new(text, parts, Failures("Not restored", failures));
    }

    internal static Summary Security(bool apply, int done, int total, List<string> failures)
    {
        string text = $"{done:N0} of {total:N0} setting{(total == 1 ? "" : "s")} " + (apply ? "set to the recommended value; each can be restored." : "restored to the original value.") + Failures("Not changed", failures);
        var first = Count(done, apply ? "set to the recommended value" : "restored", "NetworkAllowed");
        Pill[] parts = failures.Count > 0 ? [first, Count(failures.Count, "not changed", "RiskHigh")] : [first];
        return new(text, parts, (apply && done > 0 ? "Each can be restored." : "") + Failures("Not changed", failures));
    }

    internal static Summary Uninstalled(int removed, int failed, int total)
    {
        string text = $"{removed:N0} of {total:N0} apps uninstalled. Select a removed app to find its leftovers.";
        var parts = new List<Pill> { Count(removed, "uninstalled", "NetworkAllowed") };
        if (failed > 0) parts.Add(Count(failed, "failed", "RiskHigh"));
        if (total - removed - failed > 0) parts.Add(Count(total - removed - failed, "not removed", "TransferWarn"));
        return new(text, parts.ToArray(), removed > 0 ? "Select a removed app to find its leftovers." : "");
    }

#if DEBUG
    internal readonly record struct Shown(bool Progress, double Value, double Maximum, string Step, string[] Pills, string[] Tones, Brush[] Brushes, string Note, bool TextShown);
    internal Shown ForVerification()
    {
        var chips = pills.Children.OfType<Border>().ToArray();
        return new(progress.Visibility == Visibility.Visible, bar.Value, bar.Maximum, step.Text,
            chips.Select(c => ((TextBlock)c.Child).Text).ToArray(), chips.Select(c => (string)c.Tag).ToArray(), chips.Select(c => c.BorderBrush).ToArray(),
            pills.Children.Contains(note) ? note.Text : "", status.Visibility == Visibility.Visible);
    }
#endif
}
