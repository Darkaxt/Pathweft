using System.IO;
using System.Text.Json;

namespace FileExplorer;

/// S22 / PC-04: the side files the workflow features keep (workspaces.json, collections.json, aliases.json,
/// history.json, saved-searches.json, actions.json), read once and written whole to a temporary file that
/// then replaces the old one. Distinguishes missing from unreadable: while a file cannot be read, nothing
/// is written over it; changes are held in memory and merged once the file can be read. A damaged file is
/// copied aside as .bad before a new one is written.
internal sealed class JsonStore<T> where T : class
{
    static readonly JsonSerializerOptions defaultJson = new() { WriteIndented = true };
    readonly Func<string> path;
    readonly Func<List<T>, List<T>> clean;
    readonly JsonSerializerOptions options;
    readonly bool watchExternal;
    readonly List<Action<List<T>>> pending = new();
    List<T> all;
    bool baselineKnown;
    DateTime loadedStamp;

    internal event Action Changed;
    internal string LoadError { get; private set; }
    internal bool HasUnsavedChanges => pending.Count > 0;
    internal bool IsBaselineKnown => baselineKnown;

    internal JsonStore(Func<string> path, Func<List<T>, List<T>> clean = null, JsonSerializerOptions options = null, bool watchExternal = false)
    {
        this.path = path;
        this.clean = clean ?? (list => list);
        this.options = options ?? defaultJson;
        this.watchExternal = watchExternal;
    }

    internal string FilePath => path();

    internal IReadOnlyList<T> All
    {
        get
        {
            if (baselineKnown && all != null)
            {
                if (watchExternal)
                {
                    var stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
                    if (stamp != loadedStamp) TryLoadBaseline();
                }
                return all;
            }
            TryLoadBaseline();
            return all ??= new();
        }
    }

    bool TryLoadBaseline()
    {
        var file = FilePath;
        LoadError = null;
        try
        {
            if (!File.Exists(file))
            {
                baselineKnown = true;
                loadedStamp = default;
                var list = new List<T>();
                ApplyPending(list);
                all = clean(list.Where(x => x != null).ToList());
                if (pending.Count > 0) FlushLoaded();
                return true;
            }

            string text = File.ReadAllText(file);
            var parsed = JsonSerializer.Deserialize<List<T>>(text, options) ?? new();
            baselineKnown = true;
            loadedStamp = File.GetLastWriteTimeUtc(file);
            var merged = clean(parsed.Where(x => x != null).ToList());
            if (pending.Count > 0)
            {
                ApplyPending(merged);
                all = clean(merged.Where(x => x != null).ToList());
                FlushLoaded();
            }
            else
            {
                all = merged;
            }
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            baselineKnown = true;
            loadedStamp = default;
            var list = new List<T>();
            ApplyPending(list);
            all = clean(list.Where(x => x != null).ToList());
            if (pending.Count > 0) FlushLoaded();
            return true;
        }
        catch (JsonException ex)
        {
            // PC-04: keep a damaged file aside under another name before allowing a new one to be written.
            if (TryBackupDamaged(file))
            {
                baselineKnown = true;
                loadedStamp = default;
                var list = new List<T>();
                ApplyPending(list);
                all = clean(list.Where(x => x != null).ToList());
                if (pending.Count > 0) FlushLoaded();
                LoadError = $"{Path.GetFileName(file)} was damaged and kept aside as {Path.GetFileName(file)}.bad: {ex.Message}";
                return true;
            }
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} is damaged and could not be backed up: {ex.Message}";
            all ??= new();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} could not be read: {ex.Message}";
            all ??= new();
            return false;
        }
    }

    void ApplyPending(List<T> list)
    {
        foreach (var op in pending) op(list);
    }

    string FlushLoaded()
    {
        string error = WriteFile(all);
        if (error == null) pending.Clear();
        return error;
    }

    internal string Put(T item, T replacing = null)
    {
        return Mutate(list =>
        {
            int at = replacing != null ? list.IndexOf(replacing) : -1;
            if (at >= 0) list[at] = item; else list.Add(item);
        });
    }

    internal string Remove(T item) => Mutate(list => list.Remove(item));

    internal string Replace(List<T> list)
    {
        var copy = list.ToList();
        return Mutate(target =>
        {
            if (baselineKnown && pending.Count == 0)
            {
                target.Clear();
                target.AddRange(copy);
            }
            else
            {
                // Held while unreadable: preserve earlier entries and append new ones.
                foreach (var item in copy)
                    if (!target.Contains(item)) target.Add(item);
            }
        });
    }

    string Mutate(Action<List<T>> op)
    {
        if (!baselineKnown) TryLoadBaseline();
        if (!baselineKnown)
        {
            all ??= new();
            op(all);
            all = clean(all.Where(x => x != null).ToList());
            pending.Add(op);
            Changed?.Invoke();
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        }
        var next = (all ?? new()).ToList();
        op(next);
        next = clean(next.Where(x => x != null).ToList());
        return Write(next);
    }

    /// Returns the error, or null once the file is in place. Listeners hear of it either way: the list
    /// they show is the one in memory.
    internal string Write(List<T> list)
    {
        if (!baselineKnown && !TryLoadBaseline())
        {
            all = list;
            pending.Add(target => { foreach (var item in list) if (!target.Contains(item)) target.Add(item); });
            Changed?.Invoke();
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        }
        string error = WriteFile(list);
        if (error == null) pending.Clear();
        all = list;
        Changed?.Invoke();
        return error;
    }

    string WriteFile(List<T> list)
    {
        try
        {
            var file = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, options));
            File.Move(temp, file, true);
            loadedStamp = File.GetLastWriteTimeUtc(file);
            LoadError = null;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadError = ex.Message;
            return $"Not saved yet: {ex.Message}";
        }
    }

    internal string TryFlush()
    {
        if (!baselineKnown && !TryLoadBaseline())
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        if (pending.Count == 0) return null;
        string error = FlushLoaded();
        Changed?.Invoke();
        return error;
    }

    /// Forgets the copy in memory (a test profile switched, or the file was cleared from Settings).
    internal void Reload() { all = null; baselineKnown = false; pending.Clear(); LoadError = null; loadedStamp = default; Changed?.Invoke(); }

    internal static bool TryBackupDamaged(string file)
    {
        try
        {
            File.Copy(file, file + ".bad", overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// PC-04: dictionary-backed JSON store (folder-profiles.json) with the same read/backup/hold/merge rule.
internal sealed class JsonMapStore<T> where T : class
{
    static readonly JsonSerializerOptions defaultJson = new() { WriteIndented = true };
    readonly Func<string> path;
    readonly List<Action<Dictionary<string, T>>> pending = new();
    Dictionary<string, T> all;
    bool baselineKnown;

    internal event Action Changed;
    internal string LoadError { get; private set; }
    internal bool HasUnsavedChanges => pending.Count > 0;
    internal bool IsBaselineKnown => baselineKnown;

    internal JsonMapStore(Func<string> path) { this.path = path; }
    internal string FilePath => path();

    internal Dictionary<string, T> All
    {
        get
        {
            if (baselineKnown && all != null) return all;
            TryLoadBaseline();
            return all ??= new(StringComparer.OrdinalIgnoreCase);
        }
    }

    bool TryLoadBaseline()
    {
        var file = FilePath;
        LoadError = null;
        try
        {
            if (!File.Exists(file))
            {
                baselineKnown = true;
                all = new(StringComparer.OrdinalIgnoreCase);
                ApplyPending(all);
                if (pending.Count > 0) FlushLoaded();
                return true;
            }
            var parsed = JsonSerializer.Deserialize<Dictionary<string, T>>(File.ReadAllText(file), defaultJson);
            baselineKnown = true;
            all = new Dictionary<string, T>(parsed ?? new(), StringComparer.OrdinalIgnoreCase);
            if (pending.Count > 0)
            {
                ApplyPending(all);
                FlushLoaded();
            }
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            baselineKnown = true;
            all = new(StringComparer.OrdinalIgnoreCase);
            ApplyPending(all);
            if (pending.Count > 0) FlushLoaded();
            return true;
        }
        catch (JsonException ex)
        {
            if (JsonStore<T>.TryBackupDamaged(file))
            {
                baselineKnown = true;
                all = new(StringComparer.OrdinalIgnoreCase);
                ApplyPending(all);
                if (pending.Count > 0) FlushLoaded();
                LoadError = $"{Path.GetFileName(file)} was damaged and kept aside as {Path.GetFileName(file)}.bad: {ex.Message}";
                return true;
            }
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} is damaged and could not be backed up: {ex.Message}";
            all ??= new(StringComparer.OrdinalIgnoreCase);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} could not be read: {ex.Message}";
            all ??= new(StringComparer.OrdinalIgnoreCase);
            return false;
        }
    }

    void ApplyPending(Dictionary<string, T> map) { foreach (var op in pending) op(map); }

    string FlushLoaded()
    {
        string error = WriteFile(all);
        if (error == null) pending.Clear();
        return error;
    }

    internal string Set(string key, T value, bool notify = true)
        => Mutate(map => map[key] = value, notify);

    internal (bool Removed, string Error) Remove(string key, bool notify = true)
    {
        bool existed = All.ContainsKey(key);
        if (!existed) return (false, null);
        string error = Mutate(map => map.Remove(key), notify);
        return (true, error);
    }

    internal string Save(bool notify = true)
    {
        if (!baselineKnown && !TryLoadBaseline())
        {
            if (notify) Changed?.Invoke();
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        }
        string error = WriteFile(all ?? new(StringComparer.OrdinalIgnoreCase));
        if (error == null) pending.Clear();
        if (notify) Changed?.Invoke();
        return error;
    }

    string Mutate(Action<Dictionary<string, T>> op, bool notify)
    {
        if (!baselineKnown) TryLoadBaseline();
        if (!baselineKnown)
        {
            all ??= new(StringComparer.OrdinalIgnoreCase);
            op(all);
            pending.Add(op);
            if (notify) Changed?.Invoke();
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        }
        op(all);
        string error = WriteFile(all);
        if (error == null) pending.Clear();
        if (notify) Changed?.Invoke();
        return error;
    }

    string WriteFile(Dictionary<string, T> map)
    {
        try
        {
            var file = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(map, defaultJson));
            File.Move(temp, file, true);
            LoadError = null;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadError = ex.Message;
            return $"Not saved yet: {ex.Message}";
        }
    }

    internal void Reload() { all = null; baselineKnown = false; pending.Clear(); LoadError = null; Changed?.Invoke(); }
}
