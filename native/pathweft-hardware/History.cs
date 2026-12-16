namespace Pathweft.Hardware;

/// Tiered history of a fixed set of metrics, kept in <prefix>-<step>s.bin files. The sensor metrics use the prefix "history";
/// THERM-33's fan speeds use "fans", so adding them left the existing files' row format unchanged.
internal sealed class History
{
    public static readonly string[] SensorMetrics = ["cpu_temp", "cpu_load", "cpu_power", "gpu_temp", "gpu_load", "gpu_power", "gpu_mem_temp"];
    /// THERM-33 (THRM TemperatureHistoryPoint FanRPM, CPUFanRPM, GPUFanRPM).
    public static readonly string[] FanMetrics = ["cooler_rpm", "cpu_fan_rpm", "gpu_fan_rpm"];
    /// The longest tier's retention; THERM-33's timeline keeps its events as long.
    public static readonly TimeSpan LongestRetention = TimeSpan.FromDays(400);
    private readonly string[] metrics;
    private sealed record Row(long Time, float[] Average, float[] Maximum);
    private readonly Queue<Row> recent = new();
    private readonly Tier[] tiers;

    public History(string directory, string prefix, string[] metrics)
    {
        this.metrics = metrics;
        tiers = [new(directory, prefix, metrics.Length, 10, 2 * 86400), new(directory, prefix, metrics.Length, 60, 31 * 86400),
            new(directory, prefix, metrics.Length, 3600, (int)LongestRetention.TotalSeconds)];
    }

    public bool Has(string metric) => Array.IndexOf(metrics, metric) >= 0;

    /// The last failure to read or write a tier's file (null while they are fine); the readings stay in memory meanwhile,
    /// so a full disk or a locked file never stops the samples (issue 101).
    public string Error => tiers.Select(t => t.Error).FirstOrDefault(e => e != null);

    public static float[] SensorValues(Reading reading) =>
        [V(reading.CpuTemp), V(reading.CpuLoad), V(reading.CpuPower), V(reading.GpuTemp), V(reading.GpuLoad), V(reading.GpuPower), V(reading.GpuMemTemp)];

    public void Add(long time, float[] values)
    {
        recent.Enqueue(new(time, values, values));
        while (recent.Count > 1200 || recent.Peek().Time < time - 1_200_000) recent.Dequeue();
        foreach (var tier in tiers) tier.Add(time, values);
    }

    public object Query(string metric, DateTimeOffset from, DateTimeOffset to)
    {
        int index = Array.IndexOf(metrics, metric);
        if (index < 0 || from >= to) throw new RequestException("invalid history metric or range");
        long start = from.ToUnixTimeMilliseconds(), end = to.ToUnixTimeMilliseconds();
        var span = to - from;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // The tier by the span, but never one whose retention ends after the range starts: ten minutes of yesterday come from
        // the 10 s tier (issue 102).
        int level = span <= TimeSpan.FromMinutes(20) ? -1 : span <= TimeSpan.FromDays(2) ? 0 : span <= TimeSpan.FromDays(31) ? 1 : 2;
        // A range that ends before the oldest 1 s row this run holds is all in the 10 s tier, with its spacing.
        if (level < 0 && (start < now - tiers[0].RetentionMs || recent.Count == 0 || recent.Peek().Time > end)) level = 0;
        while (level is >= 0 and < 2 && start < now - tiers[level].RetentionMs) level++;
        Tier tier = level < 0 ? null : tiers[level];
        IEnumerable<Row> rows;
        if (tier != null) rows = tier.Rows();
        else
        {
            // The 1 s rows this run holds, after the 10 s rows for any part of the range before the oldest of them (after a
            // restart, or at the 20-minute edge), so no kept reading of the range is missed (issue 102).
            long oldest = recent.Count == 0 ? long.MaxValue : recent.Peek().Time;
            rows = oldest > start ? tiers[0].Rows().Where(r => r.Time < oldest).Concat(recent) : recent;
        }
        // Clip the data to retention even if the persisted file has not yet been compacted.
        start = Math.Max(start, now - (tier ?? tiers[0]).RetentionMs);
        return new
        {
            ok = true, step_s = tier?.Step ?? 1,
            points = rows.Where(r => r.Time >= start && r.Time <= end).OrderBy(r => r.Time)
                .Select(r => new object[] { r.Time, JsonValue(r.Average[index]), JsonValue(r.Maximum[index]) }).ToArray()
        };
    }

    public static float V(float? value) => value ?? float.NaN;
    private static float? JsonValue(float value) => float.IsFinite(value) ? value : null;

    private sealed class Tier
    {
        private readonly string path;
        private readonly Queue<Row> rows = new();
        private readonly int metricCount, rowBytes;
        private readonly double[] sum;
        private readonly int[] count;
        private readonly float[] maximum;
        private long bytes, bucket = long.MinValue, persisted = long.MinValue;
        // A file that could not be read is never written over: its tier keeps the readings in memory only.
        private bool memoryOnly;
        public string Error { get; private set; }
        public int Step { get; }
        public long RetentionMs { get; }

        public Tier(string directory, string prefix, int metricCount, int step, int retention)
        {
            this.metricCount = metricCount;
            rowBytes = sizeof(long) + metricCount * 2 * sizeof(float);
            sum = new double[metricCount]; count = new int[metricCount]; maximum = new float[metricCount];
            path = Path.Combine(directory, $"{prefix}-{step}s.bin");
            Step = step;
            RetentionMs = retention * 1000L;
            if (!File.Exists(path)) return;
            long cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - RetentionMs;
            try
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                bytes = reader.BaseStream.Length / rowBytes * rowBytes;
                // Old timestamps are still read for the high-water mark, but not retained in memory.
                while (reader.BaseStream.Position < bytes)
                {
                    long time = reader.ReadInt64();
                    var avg = new float[metricCount]; var max = new float[metricCount];
                    for (int i = 0; i < metricCount; i++) { avg[i] = reader.ReadSingle(); max[i] = reader.ReadSingle(); }
                    persisted = Math.Max(persisted, time);
                    if (time >= cutoff) rows.Enqueue(new(time, avg, max));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                memoryOnly = true;
                Error = Path.GetFileName(path) + ": " + ex.Message;
            }
        }

        public void Add(long time, float[] values)
        {
            long stepMs = Step * 1000L;
            long next = time / stepMs * stepMs;
            if (next <= persisted || next < bucket) return;
            if (next != bucket)
            {
                // The finished bucket is closed before it is written, so a failed write never holds the tier on it (issue 101).
                var done = bucket != long.MinValue ? Aggregate() : null;
                bucket = next;
                Array.Clear(sum); Array.Clear(count); Array.Fill(maximum, float.NaN);
                if (done != null) Append(done);
            }
            for (int i = 0; i < metricCount; i++)
            {
                if (!float.IsFinite(values[i])) continue;
                sum[i] += values[i];
                maximum[i] = count[i]++ == 0 ? values[i] : Math.Max(maximum[i], values[i]);
            }
            long cutoff = time - RetentionMs;
            while (rows.TryPeek(out var oldest) && oldest.Time < cutoff) rows.Dequeue();
            if (!memoryOnly && bytes > RetentionMs / stepMs * rowBytes * 5 / 4)
            {
                try { Compact(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error = Path.GetFileName(path) + ": " + ex.Message; }
            }
        }

        public IEnumerable<Row> Rows() => bucket == long.MinValue ? rows : rows.Append(Aggregate());

        private Row Aggregate() => new(bucket, sum.Select((s, i) => count[i] == 0 ? float.NaN : (float)(s / count[i])).ToArray(), (float[])maximum.Clone());

        private void Append(Row row)
        {
            persisted = row.Time;
            rows.Enqueue(row);
            if (memoryOnly) return;
            try
            {
                using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                using (var writer = new BinaryWriter(stream))
                {
                    // Truncate any partially written record before the next append.
                    stream.SetLength(bytes);
                    stream.Position = bytes;
                    Write(writer, row);
                }
                bytes += rowBytes;
                Error = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error = Path.GetFileName(path) + ": " + ex.Message; }
        }

        private void Compact()
        {
            string tmp = path + ".tmp";
            using (var writer = new BinaryWriter(File.Create(tmp)))
                foreach (var row in rows) Write(writer, row);
            FileReplace.Move(tmp, path);
            bytes = rows.Count * (long)rowBytes;
        }

        private void Write(BinaryWriter writer, Row row)
        {
            writer.Write(row.Time);
            for (int i = 0; i < metricCount; i++) { writer.Write(row.Average[i]); writer.Write(row.Maximum[i]); }
        }
    }
}
