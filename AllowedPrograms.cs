using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

/// What an allowed program may do beside adding downloads into its folders (PROG-23). None includes another.
internal readonly record struct ProgramRights(bool TorBox, bool Upload, bool All)
{
    internal static readonly string[] Texts = ["Use the TorBox account", "Upload: a torrent sends to others while it runs", "Reach all downloads and settings"];
}

/// A program the owner lets add downloads without a review, into these folders only (docs/DOWNLOADS-PROGRAMS.md, PROG-09).
internal sealed record AllowedProgram(string Id, string Name, string Exe, string KeyHash, string[] Folders, DateTime Allowed, ProgramRights Rights = default)
{
    internal bool Covers(string folder) => (Folders ?? []).Any(f => f?.Contains('*') == true ? FolderPattern.Covers(f, folder) : AllowedPrograms.RealScope(f) is { } scope
        && DownloadsAgent.RealCandidate(folder, out _) is { } real && real.StartsWith(scope, StringComparison.OrdinalIgnoreCase));
}

/// The list, read at every request, so a change in Settings holds at once. A file that cannot be read allows nobody.
internal sealed class AllowedPrograms(string file)
{
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    internal AllowedPrograms(DownloadsClient client) : this(Path.Combine(client.DownloadsDir, "allowed-programs.json")) { }

    internal AllowedProgram[] List()
    {
        try { return Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    AllowedProgram[] Read()
    {
        if (!File.Exists(file)) return [];
        return [.. (JsonSerializer.Deserialize<AllowedProgram[]>(File.ReadAllText(file)) ?? []).Where(p => p is { Id.Length: > 0, KeyHash.Length: 64 })];
    }

    /// The folders the owner can choose from when he allows a program that asked for this one: the folder and those around
    /// it, narrowest first, without a drive's root, Windows, the programs, the user's own folder and the like.
    internal static string[] Around(string folder)
    {
        var all = new List<string>();
        for (string up = folder; up != null && RealScope(up) != null; up = Path.GetDirectoryName(up)) all.Add(up);
        return [.. all];
    }

    /// The one to offer: programs give each job a folder of its own ("0123456789abcdef", ".work\a1b2…"), and those of the next job are
    /// new, so the folder above the first such name.
    internal static string Lasting(string folder) => Lasting(Around(folder));

    internal static string Lasting(string[] around)
    {
        for (int i = around.Length - 1; i > 0; i--)
            if (ForOneJob(Path.GetFileName(around[i - 1]))) return around[i];
        return around.FirstOrDefault();
    }

    internal static string RealScope(string folder) => !string.IsNullOrWhiteSpace(folder) && DownloadsAgent.RealCandidate(folder, out _) is { } real && IsNarrowScope(real) ? real : null;

    internal static string PlainScope(string real) => real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + real[8..]
        : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;

    internal static bool IsNarrowScope(string real)
    {
        string plain = Path.TrimEndingDirectorySeparator(PlainScope(real));
        return Path.GetDirectoryName(plain) != null && !Broad(plain) && !FolderPattern.InsideSystem(plain);
    }

    static bool ForOneJob(string name) => name.StartsWith('.') || Guid.TryParse(name, out _) || name.Length >= 12 && name.All(char.IsAsciiHexDigit) && name.Any(char.IsAsciiDigit);

    internal static bool Broad(string folder)
    {
        var special = new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.Startup, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments }.Select(Environment.GetFolderPath).Append(Path.GetTempPath());
        string inside = Path.TrimEndingDirectorySeparator(folder) + "\\";
        return special.Any(s => s.Length > 0 && (Path.TrimEndingDirectorySeparator(s) + "\\").StartsWith(inside, StringComparison.OrdinalIgnoreCase));
    }

    internal AllowedProgram ByKey(string key) => string.IsNullOrEmpty(key) ? null : List().FirstOrDefault(p => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(p.KeyHash), Encoding.ASCII.GetBytes(Hash(key))));

    static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// Lets a program use a folder. One that came without its key gets a new one, returned this once; the same program
    /// under the same name takes its earlier place, so its submissions stay its own and the old key ends.
    internal (AllowedProgram Program, string NewKey) Allow(AllowedProgram known, string name, string exe, string folder, ProgramRights? rights = null)
    {
        if (RealScope(folder) == null) throw new IOException("This folder cannot be allowed without review.");
        string key = null;
        AllowedProgram allowed = null;
        Change(list =>
        {
            int at = known != null ? list.FindIndex(p => p.Id == known.Id) : exe == null ? -1 : list.FindIndex(p => p.Name == name && string.Equals(p.Exe, exe, StringComparison.OrdinalIgnoreCase));
            if (known != null && at < 0) throw new IOException("The program was removed from the list meanwhile.");
            var was = at < 0 ? new AllowedProgram("prog-" + Random(12), name, exe, "", [], DateTime.UtcNow) : list[at];
            if (known == null) { key = "pwp_" + Random(32); was = was with { KeyHash = Hash(key) }; }
            allowed = was.Covers(folder) ? was : was with { Folders = [.. (was.Folders ?? []).Where(f => !DownloadsAgent.IsInsideAgentFolder(f, folder, out _)), folder] };
            if (rights is { } given) allowed = allowed with { Rights = given };
            if (at < 0) list.Add(allowed); else list[at] = allowed;
        });
        return (allowed, key);
    }

    internal void SetFolders(string id, Func<string[], string[]> change) => Change(list =>
    {
        int at = list.FindIndex(p => p.Id == id);
        if (at < 0) return;
        var before = list[at].Folders ?? [];
        var after = change(before);
        foreach (var scope in after.Except(before, StringComparer.OrdinalIgnoreCase))
            if (scope?.Contains('*') == true ? FolderPattern.Read(scope).Pattern == null : RealScope(scope) == null)
                throw new IOException("This folder scope cannot be allowed without review.");
        list[at] = list[at] with { Folders = after };
    });

    internal void SetRights(string id, Func<ProgramRights, ProgramRights> change) => Change(list =>
    {
        int at = list.FindIndex(p => p.Id == id);
        if (at >= 0) list[at] = list[at] with { Rights = change(list[at].Rights) };
    });

    internal void Remove(string id) => Change(list => list.RemoveAll(p => p.Id == id));

    /// Cross-process mutex keyed by the canonical file path; re-entrant on the same thread, abandoned counts as taken.
    internal static T WithFileLock<T>(string prefix, string path, string busyMessage, Func<T> body)
    {
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16];
        using var one = new Mutex(false, prefix + name);
        bool mine;
        try { mine = one.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { mine = true; }
        if (!mine) throw new IOException(busyMessage);
        try { return body(); }
        finally { one.ReleaseMutex(); }
    }

    /// Settings and a program's review can write at the same time.
    void Change(Action<List<AllowedProgram>> change) => WithFileLock(@"Local\Pathweft.AllowedPrograms.", file, "The list of allowed programs is in use.", () =>
    {
        List<AllowedProgram> list;
        try { list = [.. Read()]; }
        catch (JsonException)
        {
            File.Move(file, Path.ChangeExtension(file, ".damaged.json"), overwrite: true);
            list = [];
        }
        change(list);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(list, Format), new UTF8Encoding(false));
        File.Move(file + ".tmp", file, overwrite: true);
        return true;
    });

    static string Random(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
}
