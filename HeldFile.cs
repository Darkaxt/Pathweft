// A file that stands for "this is going on in another Pathweft process" (recording a macro, waiting for a key). It is held
// open while it lasts, and Windows deletes it when its owner ends for any reason, so a crash never leaves it behind.
using System.IO;

namespace FileExplorer;

internal static class HeldFile
{
    /// The hold, or null when the file cannot be made; dispose it to end.
    internal static IDisposable Hold(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool IsHeld(string path)
    {
        if (!File.Exists(path)) return false;
        try { File.Delete(path); return false; } // left by a power cut: nobody holds it
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}
