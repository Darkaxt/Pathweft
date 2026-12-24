using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

/// A program the owner lets add downloads without a review, into these folders only (docs/DOWNLOADS-PROGRAMS.md, PROG-09).
internal sealed record AllowedProgram(string Id, string Name, string Exe, string KeyHash, string[] Folders, DateTime Allowed)
{
    internal bool Covers(string folder) => (Folders ?? []).Any(f => DownloadsAgent.IsInsideAgentFolder(folder, f, out _));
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

    internal AllowedProgram ByKey(string key) => string.IsNullOrEmpty(key) ? null : List().FirstOrDefault(p => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(p.KeyHash), Encoding.ASCII.GetBytes(Hash(key))));

    static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// Lets a program use a folder. One that came without its key gets a new one, returned this once; the same program
    /// under the same name takes its earlier place, so its submissions stay its own and the old key ends.
    internal (AllowedProgram Program, string NewKey) Allow(AllowedProgram known, string name, string exe, string folder)
    {
        string key = null;
        AllowedProgram allowed = null;
        Change(list =>
        {
            int at = known != null ? list.FindIndex(p => p.Id == known.Id) : exe == null ? -1 : list.FindIndex(p => p.Name == name && string.Equals(p.Exe, exe, StringComparison.OrdinalIgnoreCase));
            if (known != null && at < 0) throw new IOException("The program was removed from the list meanwhile.");
            var was = at < 0 ? new AllowedProgram("prog-" + Random(12), name, exe, "", [], DateTime.UtcNow) : list[at];
            if (known == null) { key = "pwp_" + Random(32); was = was with { KeyHash = Hash(key) }; }
            allowed = was.Covers(folder) ? was : was with { Folders = [.. was.Folders ?? [], folder] };
            if (at < 0) list.Add(allowed); else list[at] = allowed;
        });
        return (allowed, key);
    }

    internal void SetFolders(string id, Func<string[], string[]> change) => Change(list =>
    {
        int at = list.FindIndex(p => p.Id == id);
        if (at >= 0) list[at] = list[at] with { Folders = change(list[at].Folders ?? []) };
    });

    internal void Remove(string id) => Change(list => list.RemoveAll(p => p.Id == id));

    /// Settings and a program's review can write at the same time.
    void Change(Action<List<AllowedProgram>> change)
    {
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToLowerInvariant())))[..16];
        using var one = new Mutex(false, @"Local\Pathweft.AllowedPrograms." + name);
        bool mine;
        try { mine = one.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { mine = true; }
        if (!mine) throw new IOException("The list of allowed programs is in use.");
        try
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
        }
        finally { one.ReleaseMutex(); }
    }

    static string Random(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
}
