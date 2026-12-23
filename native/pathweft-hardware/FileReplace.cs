namespace Pathweft.Hardware;

// Replacing a file fails with "access denied" or a sharing violation while another process (a reader, an
// antivirus scan) holds it open for a moment, so the service's saves retry briefly before reporting the error.
internal static class FileReplace
{
    public static void Move(string temporary, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { File.Move(temporary, path, overwrite: true); return; }
            catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }
}
