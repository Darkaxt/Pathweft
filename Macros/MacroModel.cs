// KEY-02 (docs/TOOLKIT.md): numpad macro data model. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): LenovoLegionToolkit.Lib.Macro/Structs.cs, Enums.cs.
using System.Windows.Input;

namespace FileExplorer.Macros;

internal enum MacroEventKind
{
    KeyDown,
    KeyUp,
    MouseDown,
    MouseUp,
    MouseMove,
    MouseWheel,
    MouseHWheel,
}

internal sealed record MacroStep(
    MacroEventKind Kind,
    int DelayMs,
    uint Key = 0,
    uint ScanCode = 0,
    bool Extended = false,
    int Button = 0,
    int X = 0,
    int Y = 0,
    int Delta = 0)
{
    internal const int MaxSteps = 20_000, MaxDelayMs = 60_000;

    internal string Describe() => Kind switch
    {
        MacroEventKind.KeyDown => $"Key down: {KeyName(Key)}",
        MacroEventKind.KeyUp => $"Key up: {KeyName(Key)}",
        MacroEventKind.MouseDown => $"Mouse down ({ButtonName(Button)})",
        MacroEventKind.MouseUp => $"Mouse up ({ButtonName(Button)})",
        MacroEventKind.MouseMove => $"Mouse move ({X}, {Y})",
        MacroEventKind.MouseWheel => $"Wheel {Delta}",
        MacroEventKind.MouseHWheel => $"Horizontal wheel {Delta}",
        _ => Kind.ToString(),
    };

    internal static string KeyName(uint vk)
    {
        var k = KeyInterop.KeyFromVirtualKey((int)vk);
        return k != System.Windows.Input.Key.None ? k.ToString() : $"Key 0x{vk:X2}";
    }

    static string ButtonName(int b) => b switch { 1 => "Left", 2 => "Right", 3 => "Middle", 4 => "X1", 5 => "X2", _ => "#" + b };
}

internal sealed record MacroSequence(
    int Digit,
    MacroStep[] Steps,
    int Repeat = 1,
    bool IgnoreDelays = false,
    bool BreakOnKey = true);

internal sealed record MacroData(bool On, MacroSequence[] Sequences);
