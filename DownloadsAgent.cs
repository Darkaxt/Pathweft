using System.IO;
using System.Text.Json.Serialization;

namespace FileExplorer;

// DL-11: Agent downloads settings ("agent": {"enabled": false, "dir": ""}) and real-path containment test.
internal sealed class DownloadsAgentSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("dir")] public string Dir { get; set; } = "";
}

internal static class DownloadsAgent
{
    internal static string EffectiveDir(DownloadsSettings settings)
    {
        string baseDir = string.IsNullOrWhiteSpace(settings?.Dir) ? DownloadsSettings.DefaultDir() : settings.Dir.Trim();
        string custom = settings?.Agent?.Dir;
        return string.IsNullOrWhiteSpace(custom) ? Path.Combine(baseDir, "Agent") : custom.Trim();
    }

    // DL-11: only http, https and ftp links qualify for direct agent adds.
    internal static bool IsDirectScheme(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "ftp";

    // DL-11: true when candidateFolder (or absent) resolves inside agentFolder.
    // Rejects <agent>\..\X, trailing dot/space tricks, and junctions/symlinks leading outside.
    // Accepts different casing and non-existent subfolders whose nearest existing parent is inside.
    internal static bool IsInsideAgentFolder(string candidateFolder, string agentFolder, out string targetDir)
    {
        targetDir = null;
        string agentFull = DownloadsClient.FullOrNull(agentFolder);
        if (agentFull == null) return false;
        string agentReal = ResolveRealDirectory(agentFull);
        if (agentReal == null) return false;

        if (string.IsNullOrWhiteSpace(candidateFolder))
        {
            targetDir = agentFull;
            return true;
        }

        string candReal = RealCandidate(candidateFolder, out string candFull);
        if (candReal == null) return false;

        bool inside = candReal.Equals(agentReal, StringComparison.OrdinalIgnoreCase)
            || candReal.StartsWith(agentReal, StringComparison.OrdinalIgnoreCase);
        if (!inside) return false;
        targetDir = candFull;
        return true;
    }

    /// The real path of a folder a program names, or null when the name itself is not to be trusted.
    internal static string RealCandidate(string candidateFolder, out string full)
    {
        full = null;
        if (HasTrailingDotOrSpaceSegment(candidateFolder)) return null;
        full = DownloadsClient.FullOrNull(candidateFolder);
        // Windows takes a \\?\ or \\.\ path as given, dot segments included, so it is never treated as inside.
        if (full == null || full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        return ResolveRealDirectory(full);
    }

    static bool HasTrailingDotOrSpaceSegment(string rawPath)
    {
        foreach (string part in rawPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or "..") continue;
            if (part.EndsWith('.') || part.EndsWith(' ')) return true;
        }
        return false;
    }

    // Resolves the real path of dir by calling DownloadsClient.FinalDirectoryOrNull on dir or its
    // nearest existing parent, then re-attaching any non-existent trailing segments.
    internal static string ResolveRealDirectory(string fullPath)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        if (string.IsNullOrEmpty(trimmed)) trimmed = fullPath;

        var missing = new Stack<string>();
        string current = trimmed;
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current))
            {
                string realBase = DownloadsClient.FinalDirectoryOrNull(current);
                if (realBase == null) return null;
                string combined = realBase;
                while (missing.Count > 0)
                    combined = Path.Combine(combined, missing.Pop());
                return DownloadsClient.WithSeparator(combined);
            }
            string parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent == current) return null;
            string leaf = Path.GetFileName(current);
            if (string.IsNullOrEmpty(leaf)) return null;
            missing.Push(leaf);
            current = parent;
        }
        return null;
    }
}
