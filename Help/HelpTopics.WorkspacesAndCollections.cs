namespace FileExplorer;

// Help topics, section "Workspaces and collections" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) WorkspacesAndCollections =
    ("Workspaces and collections", new[]
    {
        ("Workspaces", "Sets of tabs for a project. In the sidebar's Workspaces section, the save button keeps the open tabs of both panes, which pane is active and linked roots under a name you choose. Click a workspace to replace the unpinned tabs with it (pinned tabs stay); middle-click it to add its tabs to the open ones. Right-click it to update it with the open tabs, rename or remove it. A saved folder that no longer exists opens at the nearest folder that does, and the pane says so"),
        ("Link panes", "Right-click a folder's background → Tools → Link panes: both panes' current folders become roots, and going into a folder below one takes the other pane to the same folder below the other root. Handy for comparing a project with its backup or two versions of a tree. A folder missing on the other side is reported, nothing is created. Leaving a root pauses the link until you come back; Re-link at current folders moves both roots; Unlink panes ends it"),
        ("Collections", "Named lists of files and folders from anywhere, for work that cuts across folders; the files stay where they are. Right-click items → Add to collection → a collection or New collection…, or press Save as collection in the Drop bin. The sidebar's Collections section opens one as a listing; right-click it to show it in the other pane, rename it, forget missing items or remove it. Remove from collection, in a collection's item menu, only takes the item off the list"),
        ("Path aliases", "Short names for folders you go to often. Right-click a folder's background → Tools → Add alias for this folder…, then type @name (or @name\\subfolder) in the address bar; suggestions appear as you type @. Path aliases… in the same menu lists, renames and removes them. A real file or folder of that name wins, and an alias whose folder is gone says so"),
    });
}
