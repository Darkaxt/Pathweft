namespace FileExplorer;

// Help topics, section "Panes and tabs" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) PanesAndTabs =
    ("Panes and tabs", new[]
    {
        ("Tab", "Switch to the other pane"),
        ("Ctrl+P", "One pane or two (also in Settings and the bottom bar)"),
        ("Ctrl+U", "Swap the two panes"),
        ("Ctrl+T", "New tab, at This PC; the + right after the last tab does the same, on the last row when the tabs wrap"),
        ("Ctrl+W", "Close the tab (pinned tabs stay)"),
        ("Ctrl+Shift+T", "Reopen the tab you closed last; the history button has the rest"),
        ("Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab"),
        ("Middle-click a folder", "Open it in a new tab behind this one (a shortcut to a folder too): in the list, the sidebar, the folder tree, the path, and on Back, Forward and Up. On the empty part of the path: the folder above"),
        ("Middle-click a tab", "Close it"),
        ("Right-click a tab", "Pin or unpin it, or close the other tabs. Pinned tabs sit at the left, have no close button, are remembered and stay open"),
        ("Drag a tab", "Reorder, or drop it on the other pane to move it there"),
        ("Many tabs", "Below 120 px each they wrap into more rows, which stay where they are when you switch tabs"),
        ("A folder opened from outside", "From Explorer, another app, a shortcut or Win+E: if a tab already shows it, Pathweft switches to that tab instead of opening a second one"),
        ("Double-click the splitter", "Make the two panes equal again"),
        ("Settings → Close the second pane with its last tab", "Closing the right pane's last tab (its ×, Ctrl+W or a middle click) hides the pane; Ctrl+P brings it back with that tab"),
        ("Tabs are remembered", "Every pane's tabs come back the next time Pathweft starts"),
    });
}
