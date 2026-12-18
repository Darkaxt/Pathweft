namespace FileExplorer;

// Help topics, section "The window" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) TheWindow =
    ("The window", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(HelpRowsTheWindow1.Rows, HelpRowsTheWindow2.Rows)));
}
