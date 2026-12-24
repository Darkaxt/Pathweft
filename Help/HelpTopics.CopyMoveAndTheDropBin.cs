namespace FileExplorer;

// Help topics, section "Copy, move and the Drop bin" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) CopyMoveAndTheDropBin =
    ("Copy, move and the Drop bin", new[]
    {
        ("Transfers", "Every copy and move is a card in the Transfers window, which opens with it and comes forward when files already exist (the Transfers button at the bottom brings it back): one scan first (so the time left is real), progress, speed over time as a chart, pause, cancel. Several to the same drive run one after another; to different drives, together"),
        ("Files already there", "One question for the whole transfer, inside its card: Keep both (the existing file stays as name.old.ext and the incoming one takes its name), Replace if newer, Replace, or Skip"),
        ("Interrupted transfers", "A copy or move that a restart, a crash or closing Pathweft cut off comes back as a card the next time Pathweft opens. Continue counts the files that had arrived, removes a half-written one and copies the rest; Dismiss forgets it. A transfer that failed, for example because a drive was unplugged, has Try again, which copies only what is missing"),
        ("Moving on one drive", "Instant at any size: nothing is copied, the files are renamed into place. A folder moved onto a folder of the same name is merged, file by file"),
        ("Moving to or from a server", "Every file is removed at its old place only after its copy was checked, and a folder only when it is empty. What was skipped, could not be read, changed meanwhile or came later stays, and the transfer names it."),
        ("Settings → Transfers → Verify", "Reads both copies back after copying and compares them (xxHash3)"),
        ("Settings → Transfers → Keep the old file until the new one is complete", "When you replace a file, the new one is written beside it and takes its place at the end, so a cancelled or failed copy leaves the old file as it was. It needs free space for both. Off at first"),
        ("Ctrl+F5 / F6", "Copy / move the selection to the other pane (with one pane, the first press brings it back)"),
        ("Right-click → Copy to / Move to", "The folders your copies and moves went to lately, or Choose a folder…"),
        ("Menu icons", "Every command in Pathweft's menus has an icon. Pictures other programs give their commands (Send with Tailscale…, the Open with entries) are drawn in the color of Pathweft's own icons, or in grey when the picture fills its square, so they follow light and dark; a ticked row shows its tick where the icon goes"),
        ("Right-click → Transfer → Send with…", "Programs that send files elsewhere, such as Send with Tailscale…, are in Transfer beside Copy to and Move to; other programs' entries are under More actions"),
        ("Right-click → Group into new folder…", "Makes a folder here, named as you like, and moves the selected items into it. Ctrl+Z puts them back"),
        ("Drop bin", "Collect files from several folders, then send them all at once: drag them onto the bin button at the bottom of the sidebar (or onto the open bin), or press Ctrl+B on a selection. Go to the destination and press Copy here or Move here. The bin only remembers the files; nothing moves until you press one of those"),
        ("Ctrl+B", "Add the selection to the Drop bin"),
    });
}
