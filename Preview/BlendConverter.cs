// PREVIEW-BLEND: Blender files are previewed through the bundled pathweft-blend.exe
// (native/pathweft-blend, built from the MIT/Apache-2.0 blend-viewer crates). It turns the
// file's scene into a GLB that F3D renders, or, when the scene cannot be converted, writes
// the preview image Blender embeds in the file.
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FileExplorer.Preview;

internal static class BlendConverter
{
    internal sealed record Result(string Glb, string Thumbnail, string Reason);
    const int KeepConversions = 24;
    internal static string Executable => Path.Combine(AppContext.BaseDirectory, "Blend", "pathweft-blend.exe");
    internal static bool Available => File.Exists(Executable);
    internal static bool IsBlend(string path) => string.Equals(Path.GetExtension(path), ".blend", StringComparison.OrdinalIgnoreCase);
    static string Folder => Path.Combine(DataFolder.Cache, "preview-blend");

    /// The cached GLB for this exact file version, converted on first use. When the scene has
    /// nothing to show, the result carries the embedded thumbnail (if any) and the reason.
    internal static async Task<Result> Convert(string path, CancellationToken token)
    {
        var info = new FileInfo(path);
        string key = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Path.GetFullPath(path).ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..32];
        Directory.CreateDirectory(Folder);
        string glb = Path.Combine(Folder, key + ".glb"), png = Path.Combine(Folder, key + ".png"), failed = Path.Combine(Folder, key + ".txt");
        if (File.Exists(glb)) { Touch(glb); return new(glb, null, null); }
        string reason;
        if (File.Exists(failed)) reason = File.ReadAllText(failed);
        else
        {
            var (code, error) = await Run("glb", path, glb, token);
            if (code == 0 && File.Exists(glb)) { Trim(); return new(glb, null, null); }
            reason = string.IsNullOrWhiteSpace(error) ? "the converter could not read this file" : error.Trim();
            // Remember the failure for this file version, so the next selection goes straight to the thumbnail.
            if (code is 2 or 3) File.WriteAllText(failed, reason);
        }
        if (!File.Exists(png)) await Run("thumbnail", path, png, token);
        Trim();
        return new(null, File.Exists(png) ? png : null, reason);
    }

    static async Task<(int Code, string Error)> Run(string mode, string input, string output, CancellationToken token)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { mode, input, output }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The Blender converter did not start.");
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        return (process.ExitCode, await error);
    }

    static void Touch(string file) { try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    // Conversions are a cache: keep the most recently used files only.
    static void Trim()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepConversions * 3))
                try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
    }
}
