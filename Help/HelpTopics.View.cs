namespace FileExplorer;

// Help topics, section "View" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) View =
    ("View", new[]
    {
        ("Ctrl+Shift+1…5", "Details, List, icons M, L, XL"),
        ("Ctrl+wheel", "Zoom through the views"),
        ("Right-click empty space → View", "The same five views, from the menu"),
        ("Click a column header", "Sort; the selected file stays in sight. Each folder remembers its own order, and the folders below it open in that order too until you sort one of them differently"),
        ("Drag a column header", "Move the column to a new place in Details. Name stays first; the new order is kept for that kind of view in every pane"),
        ("Drag a column's edge", "Widen it; once you size Name yourself it stays, and a wide list scrolls sideways. Double-click any column's edge to fit it to its text; the width is kept. Right-click the header, Name fills the pane, gives Name back whatever the other columns leave"),
        ("A folder's date", "A folder shows the latest change anywhere inside it, from the Pathweft index, when that is later than the folder's own date: its Date modified, age badge, date group, sorting and the Latest change card. The tooltip also shows the folder's own date"),
        ("Content column", "Right-click a column header and choose Content. A folder shows how many folders and files are inside it at any depth; a folder tree with no file anywhere in it is marked in the warning colour. When some of it is inside folders you cannot open without administrator access, a shield shows and the tooltip says how many, so such a branch is never taken for empty. When something is added to or removed from a folder, its counts change with its size. A file shows what its first bytes say it is (HTML, Windows program, ZIP archive, JPEG image and so on), read by the Pathweft index in the background; it is marked when the extension says something else, such as an .exe that holds a web page. Text saved as UTF-16 shows as Text"),
        ("Colors by age", "The bar at the left of each row and the age badge go from red (minutes ago) through orange and yellow to blue-grey (a year): what changed lately stands out"),
        ("Sync badges", "Google Drive, Nextcloud and other apps' status icons, on the file icons as in Explorer, updated live"),
        ("Google Drive", "Files on its drive letter lie online, and Google marks none of them as such. Pathweft reads them only when you open, preview or ask for them: hash columns, text search, duplicates by content and folder comparison leave them out. A slow answer does not hold the window; commands of other programs that come late are under Other programs in the right-click menu"),
        ("Ctrl+H", "Show hidden files"),
        ("F5 / Ctrl+R", "Refresh and measure folder sizes again. Changes made by other programs show by themselves at most every 5 seconds; Pathweft's own copies, moves, deletes and renames show at once (in Analyze space, F5 takes the index's sizes and Ctrl+R measures on disk)"),
        ("Expandable folders", "Right-click empty space → View → Expandable folders: in Details, folders open in place under their row (the arrow, or Right/Left), to look into several at once without leaving the folder"),
        ("Flat view", "Right-click empty space → View → Flat view: every file below this folder in one list, with a Location column, to sort or select across subfolders. Copying or moving files from subfolders asks whether to keep the folder structure or put them all side by side. Choose it again to go back"),
        ("Copy as table / Export listing…", "Right-click selected items → Copy as table puts those rows on the clipboard with the columns shown, ready to paste into a spreadsheet. Right-click empty space → Copy listing has Copy as table for every row and Export listing…, which saves the listing as CSV or TSV"),
        ("Folder sizes", "Taken from the Pathweft index service where it covers the drive, otherwise measured in the background and remembered. A change inside a folder updates its size within about a second, also on a busy drive like C:\\. If the place where Pathweft keeps them can't be used (a profile on a network or mapped folder), sizes are remembered only until Pathweft closes, and startup.log says why. A directory junction or folder link shows the size and contents of the folder it points to, marked with an arrow (→); the folder holding it does not add them to its total"),
    });
}
