namespace FileExplorer;

// Help topics, section "Selecting" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) Selecting =
    ("Selecting", new[]
    {
        ("Drag on empty space", "Select with a rectangle; Ctrl adds to the selection. In the Recycle Bin, from anywhere, with either button"),
        ("Click on empty space", "Clears the selection; Up and Down carry on from the file you were on"),
        ("Right-drag", "Select with a rectangle from anywhere in the list; letting go opens the menu for what it selected. A plain right-click works as before"),
        ("Num +", "Select by pattern, like *.jpg;*.png"),
        ("Num −", "Deselect by pattern"),
        ("Num *", "Invert the selection"),
    });
}
