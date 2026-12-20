namespace FileExplorer;

// Help topics, section "The window" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) TheWindow =
    ("The window", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(
        System.Linq.Enumerable.Concat(HelpRowsTheWindow1.Rows,
            new[] {
                ("RTSS on-screen display", "Turn it on in Settings → Thermals to show the measured cooler fan speed in RivaTuner Statistics Server. Choose a refresh rate and Default or Custom position; Reset position sets the custom coordinates to zero. The overlay clears when no cooler reading is available."),
                ("Cooler lights: Windows accent colour", "Pick Windows accent colour in any custom light swatch, then Apply lights. A marked swatch follows the Windows colour and the preview shows it immediately. The cooler waits for the colour to settle for 10 minutes and applies at most 10 automatic changes a day to limit flash writes. Device information shows how many light programs Pathweft saved to the cooler. By temperature still uses the cooler's built-in presets.") }),
        HelpRowsTheWindow2.Rows)));
}
