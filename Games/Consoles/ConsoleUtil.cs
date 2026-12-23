// Shared helpers for home-console readers (Games/Consoles).
namespace FileExplorer.Games;

internal static class ConsoleUtil
{
    internal static bool IsAlphaNum(char c) =>
        (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    internal static bool IsAlphaNumByte(byte b) =>
        (b >= '0' && b <= '9') || (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z');
}
