namespace FileExplorer;

// Help topics, section "Files" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) Files =
    ("Files", new[]
    {
        ("Ctrl+C / Ctrl+X / Ctrl+V", "Copy, cut, paste, also with Explorer. Right-click a folder, or a shortcut to one, → Paste into folder puts the files in it"),
        ("F2", "Rename in place; with several selected, rename them all: a pattern with [N] name, [C] counter and [E] extension, find and replace (PowerRename's options: regular expressions, match case, every occurrence, ${} enumeration, name or extension only, a case change, files or folders, and date tokens from the created, modified or accessed time), and a preview of every new name; it remembers the options. Right-click a folder's background → Tools → Rename all… renames everything in it. When a drive holds a rename back (a cloud drive can take a minute), the row shows the new name dimmed until it is done"),
        ("Click a selected name", "Rename it, as in Explorer: a slow second click, not a double-click"),
        ("Drag files", "Same drive: move. Other drive: copy. Ctrl copies, Shift moves — to the other pane, Explorer or another app. The folder they would go into lights up; a shortcut to a folder takes them into that folder. The wheel scrolls the list while you drag. A drag starts only when the mouse moves; dropping files into the folder they are already in does nothing"),
        ("Drop on the drive strip", "The thin bar between the path and the files: whatever is dropped there goes into the folder shown, whatever is selected"),
        ("Ctrl+drag in the same folder", "Duplicate, as in Explorer: “name - Copy.ext”, then “name - Copy (2).ext”; folders too. Pasting copied files into their own folder does the same"),
        ("F7 / Ctrl+Shift+N", "New folder"),
        ("Ctrl+N", "New file: the types Explorer's New menu offers, plus text, Markdown, JSON, CSV, PowerShell and batch, and your own templates"),
        ("F8 / Del", "Delete to the Recycle Bin; on a drive with its Recycle Bin turned off, it asks first, since that delete is for good"),
        ("Shift+Del, Enter", "Delete permanently; the next file is selected, to carry on from there"),
        ("Ctrl+Z", "Undo the latest copy, move, rename, delete, new file or folder, zip, extract or shortcut in this tab's folder: something made, renamed, moved or deleted there. The folder's right-click menu names it as Undo …. Operations in other folders wait for their own tab, and History → Operation history… can undo any of them"),
        ("Ctrl+Shift+C", "Copy the selected paths, quoted like Explorer's Copy as path; Copy name is in the right-click menu. When another program is using the clipboard, the status bar says nothing was copied: try again"),
        ("Alt+Enter", "Properties; with several items selected, Windows' combined dialog with their total size"),
        ("Enter on a web page", "Opens .html, .htm and .svg files in your browser (their Windows app), as Explorer does, also with \"Open code and text files in the Pathweft editor\" on; F4 edits them"),
        ("Enter on a script", "Runs .bat and .cmd files in their own folder, as Explorer does; F4 edits them. .ps1 opens in the editor"),
        ("Recycle Bin", "In Favorites: what was deleted, from where and when; Restore puts items back, and it can delete them for good or empty the bin"),
    });
}
