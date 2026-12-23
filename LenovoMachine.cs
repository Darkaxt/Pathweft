using Microsoft.Win32;

namespace FileExplorer;

// LN-19, LN-24 (docs/LENOVO.md): which machine this is, from the description Windows writes at every start. No WMI, no firmware call,
// no serial number. On Lenovo PCs SystemProductName is the machine type and model number ("16ABC8" style names are in SystemVersion).
internal sealed record LenovoMachine(string Maker, string Model, string MachineType, string BiosVersion, string BiosDate)
{
    internal bool IsLenovo => Maker.StartsWith("LENOVO", StringComparison.OrdinalIgnoreCase);

#if DEBUG
    /// Set by checks: a made-up machine in place of this one.
    internal static LenovoMachine ForVerification;
#endif

    internal static LenovoMachine Read()
    {
#if DEBUG
        if (ForVerification != null) return ForVerification;
#endif
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string Text(string name) => (key?.GetValue(name) as string ?? "").Trim();
        string product = Text("SystemProductName");
        return new(Text("SystemManufacturer"), Text("SystemVersion"), TypeOf(product), Text("BIOSVersion"), Text("BIOSReleaseDate"));
    }

    /// The machine type is the first four letters and digits; anything else is not one, and nothing is asked with it.
    internal static string TypeOf(string product) =>
        product.Length >= 4 && product.Take(4).All(char.IsAsciiLetterOrDigit) ? product[..4].ToUpperInvariant() : null;
}
