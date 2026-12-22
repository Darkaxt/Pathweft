// LN-11: verification's stand-in for the laptop (console mode, --laptop-host-fake <file>). The firmware's state is a JSON file
// the test writes and reads: "wmi" maps "Class.GetMethod" (or "LENOVO_OTHER_METHOD.<id>") to a value, "rows" a class to its rows,
// "energy" the driver's state words, "power", "tools" and "fail" (method names that fail, "hang_ms"). Every write changes the
// state as the firmware would and is appended to <file>.log, one line each: a WMI call, a driver code or a keyboard report.
using System.Globalization;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Laptop;

internal sealed class FakeLenovoHost(string file) : ILenovoHost
{
    private const uint Settings = 0x831020E8, Charge = 0x831020F8, Night = 0x83102150, White = 0x83102144;
    private readonly object sync = new();

    private JsonObject Load()
    {
        for (int attempt = 0; ; attempt++)
            try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidOperationException("fake laptop state is not an object"); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException && attempt < 40) { Thread.Sleep(25); } // the test is writing it
    }

    private void Change(string log, Action<JsonObject> change)
    {
        lock (sync)
        {
            var state = Load();
            change(state);
            File.WriteAllText(file + ".tmp", state.ToJsonString());
            FileReplace.Move(file + ".tmp", file);
            File.AppendAllText(file + ".log", log + "\n");
        }
    }

    private JsonObject Ready(string what)
    {
        var state = Load();
        if ((int?)state["hang_ms"] is int ms and > 0) Thread.Sleep(ms);
        if (state["fail"] is JsonArray fail && fail.Any(f => (string)f == what)) throw new InvalidOperationException(what + " failed (fake)");
        return state;
    }

    public LenovoMachine Machine()
    {
        var m = Load()["machine"];
        return new((string)m?["type"] ?? "TEST", (string)m?["model"] ?? "Legion Test 16ABC8", (string)m?["bios"] ?? "ZZCN10WW");
    }

    /// Where a written value shows up when read back.
    private static string Key(string cls, string method, (string Name, object Value)[] inputs)
    {
        if (cls == "LENOVO_OTHER_METHOD" && method is "GetFeatureValue" or "SetFeatureValue")
            return "feature." + Convert.ToUInt32(inputs.First(i => i.Name == "IDs").Value, CultureInfo.InvariantCulture).ToString("X8", CultureInfo.InvariantCulture);
        if (cls == "LENOVO_LIGHTING_METHOD") return "light." + inputs.First(i => i.Name == "Lighting_ID").Value;
        string name = method.Replace("_Set_", "_Get_");
        return name.StartsWith("Set", StringComparison.Ordinal) ? "Get" + name[3..] : name;
    }

    public object Call(string cls, string method, string output, params (string Name, object Value)[] inputs)
    {
        var state = Ready(method);
        var wmi = state["wmi"] as JsonObject ?? new JsonObject();
        string key = Key(cls, method, inputs);
        bool write = method.StartsWith("Set", StringComparison.Ordinal) || method.Contains("_Set_") || method == "NotifyDGPUStatus";
        if (write)
        {
            if (state["fail"] is JsonArray refused && refused.Any(f => (string)f == key)) throw new InvalidOperationException(key + " was refused (fake)");
            if (method != "NotifyDGPUStatus" && method != "SetLightControlOwner" && !wmi.ContainsKey(key)) throw new WmiUnavailableException($"{cls} has no {method}");
            if (state["ignore"] is JsonArray ignored && (ignored.Any(f => (string)f == method) || ignored.Any(f => (string)f == key)))
            {
                lock (sync) File.AppendAllText(file + ".log", $"{cls}.{method} " + string.Join(" ", inputs.Select(i => i.Name + "=" + i.Value)) + "\n");
                return output == null ? null : 1;
            }
            Change($"{cls}.{method} " + string.Join(" ", inputs.Select(i => i.Name + "=" + i.Value)), s =>
            {
                var target = (JsonObject)s["wmi"];
                if (cls == "LENOVO_LIGHTING_METHOD")
                    target[key] = new JsonArray(Convert.ToInt32(inputs[1].Value, CultureInfo.InvariantCulture), Convert.ToInt32(inputs[2].Value, CultureInfo.InvariantCulture));
                else if (method == "Set_Device_Current_Support_Feature")
                {
                    int bit = 1 << Convert.ToInt32(inputs[0].Value, CultureInfo.InvariantCulture), flags = (int)target[key];
                    target[key] = Convert.ToInt32(inputs[1].Value, CultureInfo.InvariantCulture) != 0 ? flags | bit : flags & ~bit;
                }
                else if (inputs.Length > 0)
                {
                    long written = Convert.ToInt64(inputs[^1].Value, CultureInfo.InvariantCulture);
                    if (target[key] is JsonObject limit) limit[limit.First(f => f.Key.StartsWith("Curren", StringComparison.Ordinal)).Key] = written;
                    else target[key] = written;
                }
            });
            return output == null ? null : 1;
        }
        if (!wmi.TryGetPropertyValue(key, out var value) || value == null) throw new WmiUnavailableException($"{cls} has no {method}");
        if (value is JsonArray pair) return (int)pair[output == "Current_State_Type" ? 0 : 1];
        if (value is JsonObject many) return (int?)many[output] ?? throw new InvalidOperationException(output + " is empty");
        return value.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)value : (int)(long)value;
    }

    public List<Dictionary<string, object>> Rows(string cls, params string[] fields)
    {
        if (Ready(cls)["rows"]?[cls] is not JsonArray rows) throw new WmiUnavailableException(cls + " is not available");
        return rows.OfType<JsonObject>().Select(r => fields.ToDictionary(f => f, f => (object)(int?)(long?)r[f])).ToList();
    }

    /// The energy driver's codes, as the real one answers them (Features/*.cs of the toolkit).
    public uint Energy(uint code, uint input)
    {
        var state = Ready("energy");
        if (state["energy"] is not JsonObject e) throw new WmiUnavailableException("no energy driver (fake)");
        uint Word(string name) => (uint?)(long?)e[name] ?? throw new InvalidOperationException(name + " is not supported (fake)");
        void Put(string name, uint value) => Change($"energy {code:X8} {input:X}", s => s["energy"][name] = (long)value);
        switch (code)
        {
            case Settings when input == 2: return Word("settings");
            case Settings:
                uint word = Word("settings"), swapped = LenovoIo.Swap(word);
                Put("settings", input switch
                {
                    0xE => word | 1u << 10, 0xF => word & ~(1u << 10),
                    0xA => LenovoIo.Swap(swapped | 1u << 31), 0xB => LenovoIo.Swap(swapped & ~(1u << 31)),
                    0x13 => LenovoIo.Swap(swapped | 1u << 23), 0x12 => LenovoIo.Swap(swapped & ~(1u << 23)),
                    0x8 => word | 32, 0x9 => word & ~32u,
                    _ => throw new InvalidOperationException("unknown settings code (fake)"),
                });
                return 0;
            case Charge when input == 0xFF: return Word("charge");
            case Charge:
                uint now = Word("charge");
                Put("charge", input switch { 3 => now | 0x20, 5 => now & ~0x20u, 7 => now | 4, 8 => now & ~4u, _ => throw new InvalidOperationException("unknown charge code (fake)") });
                return 0;
            case Night when input == 0x11: return Word("night");
            case Night: Put("night", input == 0x80000012 ? 0x11u : 0x01u); return 0;
            case White when input == 1: return Word("white_caps");
            case White when (input & 0xF) == 2: return Word("white");
            case White: Put("white", ((input >> 16) & 0xF) << 1 | 1); return 0;
            default: throw new InvalidOperationException("unknown driver code (fake)");
        }
    }

    public ILenovoLights Lights(int length, int skip) => skip == 0 && (int?)Load()["lights"]?["length"] == length ? new Device(this, length) : null;

    /// The per-key device answers each request about brightness, profile and logo from "lights" and keeps what is set.
    private sealed class Device(FakeLenovoHost owner, int length) : ILenovoLights
    {
        private byte[] last;
        public int Length => length;
        public bool Set(byte[] report)
        {
            if (report.Length != length) return false;
            last = report;
            string name = report[1] switch { 0xCE => "brightness", 0xC8 => "profile", 0xA6 => "logo", _ => null };
            bool ask = length == LenovoKeyboard.KeyReport && report[1] is 0xD1 or 0xC4 or 0xCD or 0xCA or 0xA5;
            if (!ask)
                owner.Change("hid " + Convert.ToHexString(report.AsSpan(0, Math.Min(33, length))), s => { if (length == LenovoKeyboard.KeyReport && name != null) s["lights"][name] = (int)report[4]; });
            return true;
        }
        public byte[] Get()
        {
            if (last == null) return null;
            var lights = owner.Load()["lights"];
            var answer = new byte[length];
            answer[0] = 7; answer[1] = last[1];
            if (last[1] == 0xC4) (answer[4], answer[5], answer[6]) = (7, (byte)((int?)lights["rows"] ?? 9), (byte)((int?)lights["columns"] ?? 22));
            else
            answer[4] = (byte)((int?)lights[last[1] switch { 0xCD => "brightness", 0xCA => "profile", 0xA5 => "logo", _ => "incompatible" }] ?? 0);
            return answer;
        }
        public void Dispose() { }
    }

    public (bool Ac, bool Saver, bool Battery) SystemPower()
    {
        var p = Load()["power"];
        return ((bool?)p?["ac"] ?? true, (bool?)p?["saver"] ?? false, (bool?)p?["battery"] ?? true);
    }

    public void SetWindowsMode(Guid active, Guid adapter, Guid battery) =>
        Change($"windows {active} {adapter} {battery}", s => s["windows"] = active.ToString());

    public string[] Tools() => Load()["tools"] is JsonArray t ? t.Select(x => (string)x).ToArray() : [];
    public bool DiscretePresent(string vendor, string device) => (bool?)Load()["discrete"] ?? true;
    public IDisposable WatchMode(Action changed) => null; // polled
    public void Dispose() { }
}
