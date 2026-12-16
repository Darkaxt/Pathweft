// THERM-33: the cooler event timeline shown on the Thermals graph. Ported from THRM (https://github.com/TIANLI0/THRM, 655646e):
// internal/temperature/history.go (AddEvent, timelineEventDedupeWindow, pruneEventsLocked) and internal/coreapp/timeline.go.
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed class CoolerTimeline
{
    // THRM types.go TimelineEventType*.
    public const string Mode = "mode", Disconnect = "disconnect", Profile = "profile", Resume = "resume";
    // THRM types.go TimelineKey*.
    public const string DeviceConnected = "deviceConnected", DeviceDisconnected = "deviceDisconnected", SmartControlOn = "smartControlOn",
        SmartControlOff = "smartControlOff", CurveSwitched = "curveSwitched", ResumeFromSleep = "resumeFromSleep",
        SystemSuspended = "systemSuspended", CoreStarted = "coreStarted";
    private static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(3);
    // THRM discardAfterLocked: an event later than now by more than this came from a clock that has since gone back.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    public sealed record Event(long T, string Kind, string Key);

    private readonly object sync = new();
    private readonly string path;
    private readonly ServiceLog log;
    private readonly List<Event> events = new();
    private int lines;
    // Issue 103: the file holds a rejected line (malformed, torn, from the future) or an unfinished last line, or a write
    // failed: it is rewritten whole before anything is appended.
    private bool repair;
    private string lastKind, lastKey;
    private long lastAt;
    private bool loaded;

    public CoolerTimeline(string directory, ServiceLog log)
    {
        path = Path.Combine(directory, "timeline.jsonl");
        this.log = log;
        Load();
    }

    /// Reads the file whole and merges it with the events recorded while it could not be read. Until a read succeeds
    /// (a locked or unreadable file at the start) the file is never written, so its kept events are not replaced by this
    /// run's alone (issue 110); the events stay in memory and every later event tries the read again.
    private bool Load()
    {
        try
        {
            var read = new List<Event>(); int count = 0; bool damaged = false;
            // Opened directly: only a missing file is an empty timeline. Any other failure (a lock, an unreadable file or
            // folder) leaves it unread, so it is never replaced (issue 110).
            FileStream file;
            try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { file = null; }
            if (file != null)
                using (file)
                {
                    long now0 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    using (var reader = new StreamReader(file, leaveOpen: true))
                        for (string line; (line = reader.ReadLine()) != null;)
                        {
                            count++;
                            Event e;
                            try { e = JsonSerializer.Deserialize<Event>(line, Protocol.Json); }
                            catch (JsonException) { damaged = true; continue; }
                            if (e?.Kind == null || e.Key == null || e.T > now0 + (long)ClockTolerance.TotalMilliseconds) { damaged = true; continue; }
                            read.Add(e);
                        }
                    if (file.Length > 0) { file.Seek(-1, SeekOrigin.End); if (file.ReadByte() != '\n') damaged = true; }
                }
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // Events recorded while the file was unreadable are not in it yet: they force the rewrite that adds them.
            bool pending = events.Count > 0;
            events.InsertRange(0, read);
            events.Sort((a, b) => a.T.CompareTo(b.T));
            Prune(now);
            loaded = true; lines = count; repair = damaged || pending;
            if (repair || lines > 2 * events.Count) { Compact(); repair = false; }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write("Timeline: " + ex.Message); return false; }
    }

    /// Records an event now; the same kind and key as the last event within 3 s is folded into it (THRM AddEvent).
    public void Add(string kind, string key)
    {
        lock (sync)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long gap = now - lastAt;
            if (lastKind == kind && lastKey == key && lastAt > 0 && gap >= 0 && gap < (long)DedupeWindow.TotalMilliseconds) return;
            lastKind = kind; lastKey = key; lastAt = now;
            var e = new Event(now, kind, key);
            events.Add(e);
            Prune(now);
            // Not read yet: keep the event in memory and try the read again (it merges and writes the events on success).
            if (!loaded) { Load(); return; }
            try
            {
                if (repair) Compact();
                else
                {
                    File.AppendAllText(path, JsonSerializer.Serialize(e, Protocol.Json) + "\n");
                    lines++;
                    if (lines > 2 * events.Count) Compact();
                }
                repair = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { repair = true; log.Write("Timeline: " + ex.Message); }
        }
    }

    public object Query(DateTimeOffset from, DateTimeOffset to)
    {
        if (from >= to) throw new RequestException("invalid timeline range");
        long start = from.ToUnixTimeMilliseconds(), end = to.ToUnixTimeMilliseconds();
        lock (sync)
        {
            // A file that could not be read at the start is read (and merged) as soon as it can be (issue 110).
            if (!loaded && !Load()) throw new RequestException("the event file cannot be read");
            return new { ok = true, events = events.Where(e => e.T >= start && e.T <= end).OrderBy(e => e.T).Select(e => new { t = e.T, kind = e.Kind, key = e.Key }).ToArray() };
        }
    }

    /// Kept as long as the longest history tier (400 days).
    private void Prune(long now)
    {
        long cutoff = now - (long)History.LongestRetention.TotalMilliseconds;
        int old = events.FindIndex(e => e.T >= cutoff);
        events.RemoveRange(0, old < 0 ? events.Count : old);
    }

    private void Compact()
    {
        string tmp = path + ".tmp";
        File.WriteAllLines(tmp, events.Select(e => JsonSerializer.Serialize(e, Protocol.Json)));
        FileReplace.Move(tmp, path);
        lines = events.Count;
    }
}
