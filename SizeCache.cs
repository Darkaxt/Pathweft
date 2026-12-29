using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// Fallback measurements only. The index service owns its index; Pathweft retains at
// most HotLimit recent records, never a second disk-wide in-memory dictionary.
public static class SizeCache
{
    record Entry(string Key,long Size,long Stamp);
    static readonly object state=new(),gate=new(),opening=new();
    static readonly Dictionary<string,LinkedListNode<Entry>> hot=new(StringComparer.Ordinal);
    static readonly LinkedList<Entry> recent=new();
    static readonly HashSet<Measurement> measuring=new();
    static readonly HashSet<string> cleared=new(StringComparer.Ordinal); // changed paths with no ancestor record since the last store
    internal const int HotLimit=2048;
    internal static int HotCount{get{lock(state)return hot.Count;}}
    internal static event Action<string> Invalidated;
    internal static string FilePath=>Path.Combine(DataFolder.Cache,"folder-sizes.sqlite");
    internal static string LegacyPath=>Path.Combine(DataFolder.Cache,"folder-sizes.txt");
    internal static bool OwnPersistence(string path)=>path.Equals(FilePath,StringComparison.OrdinalIgnoreCase)||path.Equals(FilePath+"-wal",StringComparison.OrdinalIgnoreCase)||path.Equals(FilePath+"-shm",StringComparison.OrdinalIgnoreCase);
    static SqliteConnection database;
    static Task loading;
    // CORE-46 (#40): a cache that cannot be opened or used degrades to the hot records in memory; folder sizes
    // are measured as before, the reason is kept in startup.log and nothing reaches a watcher thread.
    static string unavailable;
    internal static string Unavailable=>unavailable;
    // Verification only: makes an open attempt fail as the mapped profile folder did (null in normal use).
    internal static Func<bool,Exception> OpenFailure;
    internal static void ResetForVerification(){lock(opening)lock(state){writeFlushTimer?.Change(Timeout.Infinite,Timeout.Infinite);FlushWritesLocked();try{database?.Dispose();}catch(Exception){}database=null;unavailable=null;hot.Clear();recent.Clear();cleared.Clear();pendingWrites.Clear();lock(gate)loading=null;}}
    static void Degrade(string what,Exception ex)
    {
        lock(state){if(unavailable!=null)return;unavailable=$"{what}: {ex.GetType().Name}: {ex.Message}";writeFlushTimer?.Change(Timeout.Infinite,Timeout.Infinite);pendingWrites.Clear();try{database?.Dispose();}catch(Exception){}database=null;}
        StartupClock.Note("folder size cache kept in memory only ("+unavailable+")");
    }
    // Failures of the cache itself (SQLite, the disk, the profile folder); anything else is a defect and still surfaces.
    static bool Usable(Exception ex)=>ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or DllNotFoundException or TypeInitializationException;
    public static void StartLoading(){lock(gate)loading??=Task.Run(Load);}
    static void Ready(){StartLoading();loading.GetAwaiter().GetResult();}
    // CORE-43: a full path is used as it is. GetFullPath expands every '~' segment through the file system
    // (C:\$WINDOWS.~BT): once per listed folder row, it kept 374 threads busy in a 40,814-entry folder.
    static string Key(string path)=>Path.TrimEndingDirectorySeparator(Plain(path)?path:Path.GetFullPath(path)).ToUpperInvariant();
    static bool Plain(string path)=>Path.IsPathFullyQualified(path)&&!path.Contains('/')&&!path.Contains(@"\.\")&&!path.Contains(@"\..\")&&!path.EndsWith(@"\.")&&!path.EndsWith(@"\..");

    // Listing reads only the hot cache: no WPF wait for import or database I/O.
    public static long Peek(string path,DateTime lastWriteUtc)
    {
        string key=Key(path);if(!Monitor.TryEnter(state))return -1;
        try{return hot.TryGetValue(key,out var node)&&node.Value.Stamp==lastWriteUtc.Ticks?node.Value.Size:-1;}
        finally{Monitor.Exit(state);}
    }
    public static long Get(string path,DateTime lastWriteUtc)
    {
        Ready();string key=Key(path);bool stale=false;
        lock(state)
        {
            if(hot.TryGetValue(key,out var node))
            {
                if(node.Value.Stamp==lastWriteUtc.Ticks){recent.Remove(node);recent.AddFirst(node);return node.Value.Size;}
                stale=true;
            }
            else if(pendingWrites.TryGetValue(key,out var pending))
            {
                if(pending.Stamp==lastWriteUtc.Ticks){Remember(new(key,pending.Bytes,pending.Stamp));return pending.Bytes;}
                stale=true;
            }
            else if(database!=null)
            {
                try
                {
                    using var command=database.CreateCommand();command.CommandText="SELECT bytes,stamp FROM sizes WHERE path=$path";
                    command.Parameters.AddWithValue("$path",key);using var row=command.ExecuteReader();
                    if(row.Read())
                    {
                        if(row.GetInt64(1)==lastWriteUtc.Ticks){long size=row.GetInt64(0);Remember(new(key,size,lastWriteUtc.Ticks));return size;}
                        stale=true;
                    }
                }
                catch(Exception ex)when(Usable(ex)){Degrade("read",ex);}
            }
        }
        if(stale)Invalidate(path);return -1;
    }
    static void Remember(Entry entry)
    {
        if(hot.Remove(entry.Key,out var previous))recent.Remove(previous);
        hot[entry.Key]=recent.AddFirst(entry);
        if(hot.Count>HotLimit){hot.Remove(recent.Last.Value.Key);recent.RemoveLast();}
    }
    internal static bool Within(string path,string folder)
    {
        if(path.Equals(folder,StringComparison.OrdinalIgnoreCase))return true;
        var prefix=Path.TrimEndingDirectorySeparator(folder);
        // A drive root keeps its separator (C:\): everything on the drive is within it.
        if(prefix.EndsWith(Path.DirectorySeparatorChar))return path.Length>prefix.Length&&path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
        return path.Length>prefix.Length&&path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&path[prefix.Length]==Path.DirectorySeparatorChar;
    }
    internal static void Invalidate(string path,bool subtree=false)
    {
        Ready();string key=Key(path),prefix=key.TrimEnd('\\')+"\\";
        lock(state)
        {
            // A file written again and again (a log, a browser cache) changes nothing more once its
            // ancestors' records are gone; they stay gone until the next record is stored.
            if(subtree||cleared.Add(key))
            {
                if(cleared.Count>4096){cleared.Clear();cleared.Add(key);}
                if(subtree)foreach(var entry in recent.Where(e=>Within(e.Key,key)).ToArray())RemoveHot(entry.Key);
                for(string p=key;p!=null;p=Path.GetDirectoryName(p))RemoveHot(Key(p));
                FlushWritesLocked();
                if(database!=null)try
                {
                    using var transaction=database.BeginTransaction();using var command=database.CreateCommand();command.Transaction=transaction;
                    // The separator range uses the BINARY primary-key index. No map.Keys
                    // snapshot or prefix reconstruction per record during watcher events.
                    if(subtree)
                    {
                        command.CommandText="DELETE FROM sizes WHERE path >= $lo AND path < $hi";
                        command.Parameters.AddWithValue("$lo",prefix);command.Parameters.AddWithValue("$hi",prefix[..^1]+"]");
                        command.ExecuteNonQuery();command.Parameters.Clear();
                    }
                    command.CommandText="DELETE FROM sizes WHERE path=$path";var parameter=command.Parameters.Add("$path",SqliteType.Text);
                    for(string p=key;p!=null;p=Path.GetDirectoryName(p)){parameter.Value=Key(p);command.ExecuteNonQuery();}
                    transaction.Commit();
                }
                catch(Exception ex)when(Usable(ex)){Degrade("invalidate",ex);}
            }
            foreach(var scan in measuring)if(Within(path,scan.Path)||subtree&&Within(scan.Path,path))scan.Invalid=true;
        }
        Invalidated?.Invoke(path);
    }
    static readonly Dictionary<string,(long Bytes,long Stamp)> pendingWrites=new(StringComparer.Ordinal);
    static Timer writeFlushTimer;
    const int WriteBatchSize=64;

    static void FlushWritesLocked()
    {
        if(pendingWrites.Count==0)return;
        if(database!=null)try
        {
            using var transaction=database.BeginTransaction();
            using var command=database.CreateCommand();
            command.Transaction=transaction;
            command.CommandText="INSERT OR REPLACE INTO sizes(path,bytes,stamp) VALUES($path,$bytes,$stamp)";
            var pPath=command.Parameters.Add("$path",SqliteType.Text);
            var pBytes=command.Parameters.Add("$bytes",SqliteType.Integer);
            var pStamp=command.Parameters.Add("$stamp",SqliteType.Integer);
            foreach(var (k,(b,s)) in pendingWrites){pPath.Value=k;pBytes.Value=b;pStamp.Value=s;command.ExecuteNonQuery();}
            transaction.Commit();
        }
        catch(Exception ex)when(Usable(ex)){Degrade("store",ex);}
        pendingWrites.Clear();
    }

    static void FlushWrites(){lock(state)FlushWritesLocked();}

    static void RemoveHot(string key){if(hot.Remove(key,out var node))recent.Remove(node);}
    static void Put(string key,DateTime stamp,long bytes)
    {
        cleared.Clear();
        Remember(new(key,bytes,stamp.Ticks));
        if(database==null)return;
        pendingWrites[key]=(bytes,stamp.Ticks);
        if(pendingWrites.Count>=WriteBatchSize){FlushWritesLocked();return;}
        writeFlushTimer??=new Timer(_=>FlushWrites());
        writeFlushTimer.Change(150,Timeout.Infinite);
    }
    public static void Set(string path,DateTime lastWriteUtc,long size){Ready();lock(state)Put(Key(path),lastWriteUtc,size);}
    public static void Clear()
    {
        Ready();lock(state)
        {
            pendingWrites.Clear();
            if(database!=null)try{using var command=database.CreateCommand();command.CommandText="DELETE FROM sizes";command.ExecuteNonQuery();}
            catch(Exception ex)when(Usable(ex)){Degrade("clear",ex);}
            hot.Clear();recent.Clear();foreach(var scan in measuring)scan.Invalid=true;
        }
        Invalidated?.Invoke(null);
    }
    internal sealed class Measurement:IDisposable
    {
        internal string Path{get;}
        internal bool Invalid;
        internal Measurement(string path){Ready();Path=path;lock(state)measuring.Add(this);}
        internal bool Complete(DateTime stamp,long bytes){lock(state){if(Invalid)return false;Put(Key(Path),stamp,bytes);return true;}}
        internal void Discard()
        {
            // Measurement failure is not another filesystem change. Remove its
            // old validity without starting an endless denied-folder rescan.
            lock(state)
            {
                Invalid=true;string key=Key(Path);RemoveHot(key);pendingWrites.Remove(key);
                if(database!=null)try{using var command=database.CreateCommand();command.CommandText="DELETE FROM sizes WHERE path=$path";command.Parameters.AddWithValue("$path",key);command.ExecuteNonQuery();}
                catch(Exception ex)when(Usable(ex)){Degrade("discard",ex);}
            }
        }
        public void Dispose(){lock(state)measuring.Remove(this);}
    }
    public static void Load()
    {
        lock(opening)
        {
            if(database!=null||unavailable!=null)return;
            // SQLite's WAL needs shared memory, which a network or mapped folder may not give; the cache then
            // uses a rollback journal, and if that fails as well it stays in memory.
            Exception first=null;
            foreach(bool wal in new[]{true,false})
            {
                try{Open(wal);return;}
                catch(Exception ex)when(Usable(ex)){first??=ex;if(!wal)Degrade("open",first);}
            }
        }
    }
    static void Open(bool wal)
    {
        {
            if(OpenFailure?.Invoke(wal) is {} failure)throw failure;
            SqliteRuntime.Ensure();Directory.CreateDirectory(DataFolder.Cache);
            var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=FilePath,Pooling=false}.ToString());
            try
            {
                connection.Open();
                using var command=connection.CreateCommand();
                command.CommandText=(wal?"PRAGMA journal_mode=WAL;":"PRAGMA journal_mode=DELETE;")+" PRAGMA synchronous=NORMAL; PRAGMA cache_size=-4096; CREATE TABLE IF NOT EXISTS sizes(path TEXT PRIMARY KEY COLLATE BINARY,bytes INTEGER NOT NULL,stamp INTEGER NOT NULL) WITHOUT ROWID; CREATE TABLE IF NOT EXISTS metadata(name TEXT PRIMARY KEY,value TEXT NOT NULL) WITHOUT ROWID;";command.ExecuteNonQuery();
                command.CommandText="SELECT value FROM metadata WHERE name='legacy-import'";bool imported=command.ExecuteScalar()!=null;
                string source=File.Exists(LegacyPath)?LegacyPath:Path.Combine(Settings.Dir,"folder-sizes.txt");
                if(!imported)
                {
                    // Interrupted imports roll back; original remains until the
                    // migration marker commits with all streamed records.
                    using var transaction=connection.BeginTransaction();command.Transaction=transaction;
                    command.CommandText="INSERT OR REPLACE INTO sizes(path,bytes,stamp) VALUES($path,$bytes,$stamp)";
                    var path=command.Parameters.Add("$path",SqliteType.Text);var bytes=command.Parameters.Add("$bytes",SqliteType.Integer);var stamp=command.Parameters.Add("$stamp",SqliteType.Integer);
                    if(File.Exists(source))foreach(string line in File.ReadLines(source))
                    {
                        var parts=line.Split('|',4);
                        if(parts.Length!=4||!long.TryParse(parts[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out long size)||size<0||!long.TryParse(parts[1],out long ticks)||Loops(parts[3])||!Path.IsPathFullyQualified(parts[3]))continue;
                        path.Value=Key(parts[3]);bytes.Value=size;stamp.Value=ticks;command.ExecuteNonQuery();
                    }
                    command.Parameters.Clear();command.CommandText="INSERT INTO metadata VALUES('legacy-import','1')";command.ExecuteNonQuery();transaction.Commit();command.Transaction=null;
                }
                database=connection;
                // Old application cache, removed only after the import commit.
                try{if(File.Exists(source))File.Delete(source);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            catch{connection.Dispose();throw;}
        }
    }
    internal static bool Loops(string path)
    {
        if(path.Length<=200)return false;var parts=path.Split('\\');var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i+3<=parts.Length;i++)if(!seen.Add(string.Join('\\',parts,i,3)))return true;return false;
    }
    // Measurements are individually committed. Only checkpoint the WAL: no
    // dictionary snapshot, sort, or complete-file rewrite on timer/shutdown.
    public static void SaveIfChanged()=>Save();
    public static void Save()
    {
        if(loading==null)return;Ready();lock(state)
        {
            FlushWritesLocked();
            if(database==null)return;
            try{using var command=database.CreateCommand();command.CommandText="PRAGMA wal_checkpoint(PASSIVE)";command.ExecuteNonQuery();}
            catch(Exception ex)when(Usable(ex)){Degrade("save",ex);}
        }
    }
}
