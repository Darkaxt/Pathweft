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
        Tier tier = span <= TimeSpan.FromMinutes(20) ? null : tiers[span <= TimeSpan.FromDays(2) ? 0 : span <= TimeSpan.FromDays(31) ? 1 : 2];
        var rows = tier == null ? recent.AsEnumerable() : tier.Rows();
        // Clip the data to retention even if the persisted file has not yet been compacted.
        start = Math.Max(start, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (tier?.RetentionMs ?? 1_200_000));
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

        public void Add(long time, float[] values)
        {
            long stepMs = Step * 1000L;
            long next = time / stepMs * stepMs;
            if (next <= persisted || next < bucket) return;
            if (next != bucket)
            {
                if (bucket != long.MinValue) Append(Aggregate());
                bucket = next;
                Array.Clear(sum); Array.Clear(count); Array.Fill(maximum, float.NaN);
            }
            for (int i = 0; i < metricCount; i++)
            {
                if (!float.IsFinite(values[i])) continue;
                sum[i] += values[i];
                maximum[i] = count[i]++ == 0 ? values[i] : Math.Max(maximum[i], values[i]);
            }
            long cutoff = time - RetentionMs;
            while (rows.TryPeek(out var oldest) && oldest.Time < cutoff) rows.Dequeue();
            if (bytes > RetentionMs / stepMs * rowBytes * 5 / 4) Compact();
        }

        public IEnumerable<Row> Rows() => bucket == long.MinValue ? rows : rows.Append(Aggregate());

        private Row Aggregate() => new(bucket, sum.Select((s, i) => count[i] == 0 ? float.NaN : (float)(s / count[i])).ToArray(), (float[])maximum.Clone());

        private void Append(Row row)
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
            persisted = row.Time;
            rows.Enqueue(row);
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
