using System.IO;
using System.Text.Json;

namespace FileExplorer;

internal interface IJsonFlushable
{
    bool HasUnsavedChanges { get; }
    string TryFlush();
}

// PC-04: one shared timer across all JSON stores retries held changes every 5 seconds on the UI dispatcher,
// and App.Exit calls FlushAll() once more on the UI thread before Pathweft closes.
internal static class JsonStoreRegistry
{
    static readonly object gate = new();
    static readonly HashSet<IJsonFlushable> pending = new();
    static Timer timer;

    internal static void Track(IJsonFlushable store)
    {
        lock (gate)
        {
            pending.Add(store);
            timer ??= new Timer(_ => DispatchFlush(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }
    }

    internal static void Untrack(IJsonFlushable store)
    {
        lock (gate)
        {
            pending.Remove(store);
            if (pending.Count == 0) { timer?.Dispose(); timer = null; }
        }
    }

    static void DispatchFlush()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(FlushAll);
    }

    internal static void FlushAll()
    {
        IJsonFlushable[] snapshot;
        lock (gate) snapshot = pending.ToArray();
        foreach (var store in snapshot)
        {
            store.TryFlush();
            if (!store.HasUnsavedChanges) Untrack(store);
        }
    }

    internal static int PendingStoreCount { get { lock (gate) return pending.Count; } }
}

/// PC-04: shared reading, holding, merging, backup (.bad..bad5) and atomic writing for JSON stores.
internal sealed class JsonDocumentStore<TDoc> : IJsonFlushable where TDoc : class
{
    static readonly JsonSerializerOptions defaultJson = new() { WriteIndented = true };
    readonly Func<string> path;
    readonly Func<TDoc> createEmpty;
    readonly Func<TDoc, TDoc> clean;
    readonly Func<TDoc, TDoc> clone;
    readonly JsonSerializerOptions options;
    readonly bool watchExternal;
    readonly List<Action<TDoc>> pending = new();
    TDoc doc;
    bool baselineKnown;
    DateTime loadedStamp;

    internal event Action Changed;
    internal string LoadError { get; private set; }
    public bool HasUnsavedChanges => pending.Count > 0;
    internal bool IsBaselineKnown => baselineKnown;
    /// A held change is being applied over what the file holds: it adds to it, and must not clear it.
    internal bool Merging { get; private set; } = true;

    internal JsonDocumentStore(
        Func<string> path,
        Func<TDoc> createEmpty,
        Func<TDoc, TDoc> clean,
        Func<TDoc, TDoc> clone,
        JsonSerializerOptions options = null,
        bool watchExternal = false)
    {
        this.path = path;
        this.createEmpty = createEmpty;
        this.clean = clean;
        this.clone = clone;
        this.options = options ?? defaultJson;
        this.watchExternal = watchExternal;
    }

    internal string FilePath => path();

    internal TDoc Current
    {
        get
        {
            if (baselineKnown && doc != null)
            {
                if (watchExternal)
                {
                    var stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
                    if (stamp != loadedStamp) TryLoadBaseline();
                }
                return doc;
            }
            TryLoadBaseline();
            return doc ??= createEmpty();
        }
    }

    bool TryLoadBaseline()
    {
        var file = FilePath;
        LoadError = null;
        try
        {
            if (!File.Exists(file)) return FinishMissing(file);
            var parsed = JsonSerializer.Deserialize<TDoc>(File.ReadAllText(file), options) ?? createEmpty();
            baselineKnown = true;
            loadedStamp = File.GetLastWriteTimeUtc(file);
            var merged = clean(parsed);
            if (pending.Count > 0)
            {
                Reapply(merged);
                doc = clean(merged);
                FlushLoaded();
            }
            else { doc = merged; Merging = false; }
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return FinishMissing(file); }
        catch (JsonException ex)
        {
            if (TryBackupDamaged(file) is { } backupName)
            {
                FinishEmpty();
                if (loadedStamp == default) loadedStamp = File.GetLastWriteTimeUtc(file); // looked at: not damaged anew at every access
                LoadError = $"{Path.GetFileName(file)} was damaged and kept aside as {backupName}: {ex.Message}";
                return true;
            }
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} is damaged and could not be backed up: {ex.Message}";
            doc ??= createEmpty();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            baselineKnown = false;
            LoadError = $"{Path.GetFileName(file)} could not be read: {ex.Message}";
            doc ??= createEmpty();
            return false;
        }
    }

    // No file is an empty list only where a file could be: a drive or share that has not answered yet says "not found" as well.
    bool FinishMissing(string file)
    {
        if (Directory.Exists(Path.GetDirectoryName(file)) || Directory.Exists(Path.GetPathRoot(Path.GetFullPath(file)))) return FinishEmpty();
        baselineKnown = false;
        LoadError = $"{Path.GetFileName(file)} cannot be reached";
        doc ??= createEmpty();
        return false;
    }

    void Reapply(TDoc target)
    {
        Merging = true;
        foreach (var op in pending) op(target);
        Merging = false;
    }

    bool FinishEmpty()
    {
        baselineKnown = true;
        loadedStamp = default;
        var empty = createEmpty();
        Reapply(empty);
        doc = clean(empty);
        if (pending.Count > 0) FlushLoaded();
        return true;
    }

    string FlushLoaded()
    {
        string error = WriteFile(doc);
        if (error == null) { pending.Clear(); JsonStoreRegistry.Untrack(this); }
        return error;
    }

    internal string Mutate(Action<TDoc> op, bool notify = true)
    {
        if (!baselineKnown) TryLoadBaseline();
        if (!baselineKnown)
        {
            doc = clone(doc ?? createEmpty()); // a list handed out before stays as it was
            Merging = true;
            op(doc);
            doc = clean(doc);
            pending.Add(op);
            JsonStoreRegistry.Track(this);
            if (notify) Changed?.Invoke();
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        }
        var next = clone(doc ?? createEmpty());
        op(next);
        doc = clean(next);
        string error = WriteFile(doc);
        if (error == null) { pending.Clear(); JsonStoreRegistry.Untrack(this); }
        else { pending.Add(op); JsonStoreRegistry.Track(this); } // written by the timer, or at exit
        if (notify) Changed?.Invoke();
        return error;
    }

    string WriteFile(TDoc value)
    {
        try
        {
            var file = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, options));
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

    public string TryFlush()
    {
        if (!baselineKnown && !TryLoadBaseline())
            return $"Not saved yet: {LoadError ?? Path.GetFileName(FilePath) + " could not be read"}.";
        if (pending.Count == 0) { JsonStoreRegistry.Untrack(this); return null; }
        // changed by another window meanwhile: the held changes go over its version
        if (watchExternal && File.Exists(FilePath) && File.GetLastWriteTimeUtc(FilePath) != loadedStamp && !TryLoadBaseline()) return LoadError;
        if (pending.Count == 0) { Changed?.Invoke(); return null; }
        string error = FlushLoaded();
        Changed?.Invoke();
        return error;
    }

    internal void Reload()
    {
        doc = null; baselineKnown = false; Merging = true; pending.Clear(); LoadError = null; loadedStamp = default;
        JsonStoreRegistry.Untrack(this);
        Changed?.Invoke();
    }

    // PC-04: use .bad, .bad2 .. .bad5; once 5 exist, overwrite .bad5 so the oldest (.bad) is kept.
    internal static string TryBackupDamaged(string file)
    {
        try
        {
            string target = file + ".bad";
            if (File.Exists(target))
            {
                target = null;
                for (int i = 2; i <= 5; i++)
                {
                    string candidate = file + ".bad" + i;
                    if (!File.Exists(candidate)) { target = candidate; break; }
                }
                target ??= file + ".bad5";
            }
            File.Copy(file, target, overwrite: true);
            return Path.GetFileName(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// S22 / PC-04: list-backed JSON store (workspaces, collections, aliases, history, saved searches, custom actions).
internal sealed class JsonStore<T> where T : class
{
    readonly JsonDocumentStore<List<T>> core;
    internal event Action Changed { add => core.Changed += value; remove => core.Changed -= value; }
    internal string FilePath => core.FilePath;
    internal string LoadError => core.LoadError;
    internal bool HasUnsavedChanges => core.HasUnsavedChanges;
    internal bool IsBaselineKnown => core.IsBaselineKnown;
    internal IReadOnlyList<T> All => core.Current;

    internal JsonStore(Func<string> path, Func<List<T>, List<T>> clean = null, JsonSerializerOptions options = null, bool watchExternal = false)
    {
        var cleaner = clean ?? (list => list);
        core = new(path, () => new List<T>(), list => cleaner(list.Where(x => x != null).ToList()), list => list.ToList(), options, watchExternal);
    }

    internal string Put(T item, T replacing = null) => core.Mutate(list =>
    {
        int at = replacing != null ? list.IndexOf(replacing) : -1;
        if (at >= 0) list[at] = item; else list.Add(item);
    });
    internal string Remove(T item) => core.Mutate(list => list.Remove(item));
    internal string Replace(List<T> list)
    {
        var copy = list.ToList();
        return core.Mutate(target =>
        {
            if (!core.Merging) { target.Clear(); target.AddRange(copy); }
            else { foreach (var item in copy) if (!target.Contains(item)) target.Add(item); }
        });
    }
    internal string Write(List<T> list) => Replace(list);
    internal string TryFlush() => core.TryFlush();
    internal void Reload() => core.Reload();
}

/// PC-04: dictionary-backed JSON store (folder-profiles.json).
internal sealed class JsonMapStore<T> where T : class
{
    readonly JsonDocumentStore<Dictionary<string, T>> core;
    internal event Action Changed { add => core.Changed += value; remove => core.Changed -= value; }
    internal string FilePath => core.FilePath;
    internal string LoadError => core.LoadError;
    internal bool HasUnsavedChanges => core.HasUnsavedChanges;
    internal Dictionary<string, T> All => core.Current;

    internal JsonMapStore(Func<string> path)
    {
        core = new(
            path,
            () => new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase),
            map => new Dictionary<string, T>(map, StringComparer.OrdinalIgnoreCase),
            map => new Dictionary<string, T>(map, StringComparer.OrdinalIgnoreCase));
    }

    internal string Set(string key, T value, bool notify = true) => core.Mutate(map => map[key] = value, notify);
    internal (bool Removed, string Error) Remove(string key, bool notify = true)
    {
        if (!All.ContainsKey(key)) return (false, null);
        return (true, core.Mutate(map => map.Remove(key), notify));
    }
    /// The profiles as they are now, after changes made in place.
    internal string Save(bool notify = true)
    {
        var mine = new Dictionary<string, T>(All, StringComparer.OrdinalIgnoreCase);
        return core.Mutate(map => { if (!core.Merging) map.Clear(); foreach (var (key, value) in mine) map[key] = value; }, notify);
    }
    internal string TryFlush() => core.TryFlush();
    internal void Reload() => core.Reload();
}
