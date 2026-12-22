// LN-16 (docs/LENOVO.md): fake HID LampArray devices for console-mode verification (--lamps-fake <file>).
// State is a JSON file: { devices: [{ path, vid, pid, name, kind, width_um, height_um, depth_um, min_interval_us, gone, fail, lamps: [{ x_um, y_um, z_um, key }] }] }.
// Autonomous mode changes and each update's colours are appended to <file>.log.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Lamps;

internal sealed class FakeLampArrayDiscovery(string file) : ILampArrayDiscovery
{
    private readonly object sync = new();

    private JsonObject Load()
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
            catch (Exception ex) when (ex is IOException or JsonException && attempt < 40) { Thread.Sleep(25); }
        }
    }

    internal void AppendLog(string line)
    {
        lock (sync) File.AppendAllText(file + ".log", line + "\n");
    }

    internal JsonObject FindDeviceNode(string path)
    {
        var state = Load();
        if (state["devices"] is not JsonArray arr) return null;
        return arr.OfType<JsonObject>().FirstOrDefault(d => (string)d["path"] == path);
    }

    public List<LampDeviceDescriptor> Discover()
    {
        var list = new List<LampDeviceDescriptor>();
        if (!File.Exists(file)) return list;
        var state = Load();
        if (state["devices"] is not JsonArray arr) return list;
        int idx = 0;
        foreach (var d in arr.OfType<JsonObject>())
        {
            idx++;
            if ((bool?)d["gone"] == true) continue;
            string path = (string)d["path"] ?? $"fake-lamp-{idx}";
            ushort vid = (ushort)((int?)d["vid"] ?? 0x1209);
            ushort pid = (ushort)((int?)d["pid"] ?? idx);
            string name = (string)d["name"] ?? $"Fake Light {idx}";
            string kind = (string)d["kind"] ?? "keyboard";
            uint widthUm = (uint)((int?)d["width_um"] ?? 450000);
            uint heightUm = (uint)((int?)d["height_um"] ?? 150000);
            uint depthUm = (uint)((int?)d["depth_um"] ?? 10000);
            uint minUs = (uint)((int?)d["min_interval_us"] ?? 10000);

            var lamps = new List<LampInfo>();
            if (d["lamps"] is JsonArray la)
            {
                int li = 0;
                foreach (var l in la.OfType<JsonObject>())
                {
                    double x = ((double?)l["x_um"] ?? (li * 20000)) / 1_000_000.0;
                    double y = ((double?)l["y_um"] ?? 0) / 1_000_000.0;
                    double z = ((double?)l["z_um"] ?? 0) / 1_000_000.0;
                    ushort key = (ushort)((int?)l["key"] ?? 0);
                    lamps.Add(new(li, x, y, z, 1, 0, 256, 256, 256, 256, true, key));
                    li++;
                }
            }
            if (lamps.Count == 0) continue;
            var attrs = new LampArrayAttributes(lamps.Count, widthUm, heightUm, depthUm, kind, minUs);
            list.Add(new(path, vid, pid, name, attrs, lamps.ToArray()));
        }
        return list;
    }

    public ILampArrayDevice Open(LampDeviceDescriptor descriptor)
    {
        var node = FindDeviceNode(descriptor.Path);
        if (node == null || (bool?)node["gone"] == true || (bool?)node["fail"] == true)
            throw new IOException("Fake light device is unavailable.");
        var dev = new FakeLampArrayDevice(this, descriptor);
        if (!dev.SetAutonomousMode(false))
        {
            dev.Dispose();
            throw new IOException("Fake light device refused host control.");
        }
        return dev;
    }

    private sealed class FakeLampArrayDevice(FakeLampArrayDiscovery owner, LampDeviceDescriptor descriptor) : ILampArrayDevice
    {
        private bool disposed;
        public LampArrayAttributes Attributes => descriptor.Attributes;
        public LampInfo[] Lamps => descriptor.Lamps;

        private bool IsAvailable()
        {
            var node = owner.FindDeviceNode(descriptor.Path);
            return node != null && (bool?)node["gone"] != true && (bool?)node["fail"] != true;
        }

        public bool SetAutonomousMode(bool autonomous)
        {
            if (disposed) return false;
            if (!IsAvailable()) return false;
            owner.AppendLog($"autonomous {descriptor.Path} {(autonomous ? 1 : 0)}");
            return true;
        }

        public bool SetColours(LampRgb[] colours)
        {
            if (disposed || !IsAvailable()) return false;
            string hexes = string.Join(",", colours.Select(LampEffects.ToHex));
            owner.AppendLog($"update {descriptor.Path} {hexes}");
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            try { SetAutonomousMode(true); } catch (IOException) { }
            disposed = true;
        }
    }
}
