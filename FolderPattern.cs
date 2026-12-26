using System.IO;
using System.IO.Enumeration;

namespace FileExplorer;

/// PROG-12 (docs/DOWNLOADS-PROGRAMS.md): a folder name with * in it (D:\Staging\Job-*) that stands for every folder it
/// matches, with everything in them. A * never reaches over a backslash.
internal static class FolderPattern
{
    const int Letters = 3;

    /// The pattern as it is kept, or what is wrong with it in a sentence.
    internal static (string Pattern, string Problem) Read(string text) => Read(text, out _);

    static (string Pattern, string Problem) Read(string text, out string realPrefix)
    {
        realPrefix = null;
        string typed = Path.TrimEndingDirectorySeparator((text ?? "").Trim().Trim('"').Replace('/', '\\'));
        if (!Path.IsPathFullyQualified(typed) || typed.StartsWith(@"\\?\", StringComparison.Ordinal) || typed.StartsWith(@"\\.\", StringComparison.Ordinal))
            return (null, @"Start with the drive, for example D:\Staging\Job-*.");
        var (before, names) = Split(typed);
        if (names.Length == 0) return (null, "There is no * in it. Use Add folder for one folder.");
        if (before.Contains('*')) return (null, "A * can only stand in the name of a folder.");
        string rest = typed[Path.GetPathRoot(typed)!.Length..];
        if (rest.Split('\\').Any(n => n.Length == 0 || n is "." or ".." || n.EndsWith('.') || n.EndsWith(' ') || n.Replace("*", "").IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return (null, "A folder in it has a name Windows does not allow.");
        realPrefix = DownloadsAgent.RealCandidate(before, out _);
        if (InsideSystem(before) || realPrefix != null && InsideSystem(AllowedPrograms.PlainScope(realPrefix)))
            return (null, "It would open Windows' or the installed programs' folders.");
        // "D:\*" is the whole drive and "C:\U*" the users; a few letters of the name say which folders are meant.
        if ((Path.GetDirectoryName(before) == null || AllowedPrograms.Broad(before)
            || realPrefix != null && !AllowedPrograms.IsNarrowScope(realPrefix)) && names[0].Replace("*", "").Length < Letters)
            return (null, $"It would open too much. Give at least {Letters} letters of the folder's name in {before}.");
        return (typed, null);
    }

    /// By the real path, as for a plain folder: a link or .. that leads out of the pattern's folders does not count.
    internal static bool Covers(string pattern, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || Read(pattern, out var start).Pattern is not { } kept || start == null) return false;
        var (_, names) = Split(kept);
        string real = DownloadsAgent.RealCandidate(folder, out _);
        if (real == null || !real.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return false;
        string[] inside = real[start.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (inside.Length < names.Length || names.Where((n, i) => !FileSystemName.MatchesSimpleExpression(n, inside[i], ignoreCase: true)).Any()) return false;
        return AllowedPrograms.IsNarrowScope(Path.Combine(start, Path.Combine(inside[..names.Length])));
    }

    /// The folder before the first name with a *, and the names from there on.
    static (string Before, string[] Names) Split(string pattern)
    {
        string root = Path.GetPathRoot(pattern) ?? "";
        string[] names = pattern[root.Length..].Split('\\');
        int first = Array.FindIndex(names, n => n.Contains('*'));
        return first < 0 ? (pattern, []) : (Path.Combine([root, .. names[..first]]), names[first..]);
    }

    internal static bool InsideSystem(string folder) => new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath)
        .Any(s => s.Length > 0 && (Path.TrimEndingDirectorySeparator(folder) + "\\").StartsWith(Path.TrimEndingDirectorySeparator(s) + "\\", StringComparison.OrdinalIgnoreCase));
}
