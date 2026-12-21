namespace FileExplorer;

// Help topics, section "The window" (split from HelpWindow.xaml.cs, audit issue 122).
internal static partial class HelpTopics
{
    internal static readonly (string Section, (string Key, string What)[] Rows) TheWindow =
    ("The window", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(
        System.Linq.Enumerable.Concat(HelpRowsTheWindow1.Rows,
            new[] {
                ("RTSS on-screen display", "Turn it on in Settings → Thermals to show the measured cooler fan speed in RivaTuner Statistics Server. Choose a refresh rate and Default or Custom position; Reset position sets the custom coordinates to zero. The overlay clears when no cooler reading is available."),
                ("Cooler lights: Windows accent colour", "Pick Windows accent colour in any custom light swatch, then Apply lights. A marked swatch follows the Windows colour and the preview shows it immediately. The cooler waits for the colour to settle for 10 minutes and applies at most 10 automatic changes a day to limit flash writes. Device information shows how many light programs Pathweft saved to the cooler. By temperature still uses the cooler's built-in presets."),
                ("Cooler maintenance", "In Settings → Thermals → Cooler → Device information, the Maintenance group offers Initialize, Clear initialization latch and Factory re-initialize for BS2/BS3 coolers. Each asks for confirmation first; Initialize and Factory re-initialize replay Pathweft's own settings and refresh Device information afterwards, while Clear initialization latch refreshes without replaying."),
                ("Temperature monitoring", "In Settings → Thermals → Cooler → Device information, Test sensors shows the selected CPU and GPU readings, their sources and ages, and the last failure. Reinitialize temperature monitoring closes and reopens Pathweft’s reader; the Cooling tab also offers it when readings fail. Reinstall PawnIO appears only when a PawnIO installer is already on the PC, and asks before pausing the hardware service to repair the driver."),
                ("Cooler debug mode", "Turn on Debug mode in Settings → Thermals → Cooler to enable verbose hardware service logging and capture the last 100 HID frames of the current cooler connection in the Debug panel under Device information. Use the read presets or enter a hex command; commands that write to the cooler's firmware state ask for confirmation first. Identity bytes are masked, and the history is cleared when Debug mode is turned off.") }),
        HelpRowsTheWindow2.Rows)));
}
