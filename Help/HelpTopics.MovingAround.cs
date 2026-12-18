namespace FileExplorer;

// Help topics, section "Moving around" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) MovingAround =
    ("Moving around", new[]
    {
        ("Enter / F3", "Open"),
        ("Backspace / Alt+Up", "Up one folder; the folder you left stays selected"),
        ("Alt+Left / Alt+Right", "Back / Forward (also the mouse side buttons)"),
        ("Right-click Back or Forward", "The tab's earlier (or later) folders, nearest first, as in Explorer. Click one to go straight there; middle-click opens it in a new tab. Back and Forward are dimmed while there is no folder to go back or forward to"),
        ("Ctrl+L", "Type a path; matching folders are suggested, Tab completes, Down picks one. %USERPROFILE% and other variables work, and typing % suggests the variables that name a folder"),
        ("Chevron after a path segment", "The folders inside it, to jump sideways"),
        ("Ctrl+F / Ctrl+L", "Use the address/search field. Enter resolves an existing path first; otherwise it searches the Pathweft index in this folder. Search from This PC for all indexed files."),
        ("Esc", "Leave search results"),
        ("Type a name", "Letters typed in the file list jump to the first name starting with them; letters typed within a second of each other make one prefix, so t then r goes to the names starting with tr. The same letter again steps to the next name starting with it."),
        ("Changes made elsewhere", "The list shows changes made outside Pathweft within 5 seconds (F5 at once). If the folder you are in is moved, deleted or sent to the Recycle Bin elsewhere, the pane goes to the nearest folder that still exists; if it is renamed, the pane follows the new name."),
        ("Ctrl+D", "Pin the folder (or the selected folders) to Quick access; drag a pinned folder to reorder, right-click it to move or remove it"),
        ("Quick access lists", "Several lists with names you choose: the ··· on Quick access' header, or a right-click on the header, switches between them and adds, renames, reorders or deletes them. Ctrl+D pins to the list shown"),
        ("Pin by dragging", "Drag a folder, a shortcut to one, or a tab onto Quick access: it is pinned where the line shows. Nothing is copied or moved"),
        ("Portable copy", "The portable zip runs from any folder or stick: its settings stay in Data beside it and nothing is installed. Its updates open the release page; unpack the new zip over the folder"),
        ("Middle-click empty space", "With Settings → Middle-click autoscroll on: a round marker where you clicked, and the list scrolls toward the pointer, faster the further it is. A left or middle click stops it (or letting go, if you held the button). Settings can keep it to up and down"),
        ("\\\\server", "Type a server's name to see its shared folders; going up from a share comes back to that list"),
    });
}
