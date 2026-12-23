// LN-11: verification's stand-in for the laptop (console mode, --laptop-host-fake <file>). The firmware's state is a JSON file
// the test writes and reads: "wmi" maps "Class.GetMethod" (or "LENOVO_OTHER_METHOD.<id>") to a value, "rows" a class to its rows,
// "energy" the driver's state words, "power", "tools" and "fail" (method names that fail, "hang_ms"). Every write changes the
// state as the firmware would and is appended to <file>.log, one line each: a WMI call, a driver code or a keyboard report.
using System.Buffers.Binary;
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
            if (method != "NotifyDGPUStatus" && method != "SetLightControlOwner" && method != "SetFeature" && !wmi.ContainsKey(key)) throw new WmiUnavailableException($"{cls} has no {method}");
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
        return rows.OfType<JsonObject>().Select(r => fields.ToDictionary(f => f, f =>
            r[f]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? (object)(string)r[f] : (object)(int?)(long?)r[f])).ToList();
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

    public byte[] EnergyBlock(uint code, uint input, int outputSize)
    {
        var state = Ready("energy");
        if (state["energy"] is not JsonObject e) throw new WmiUnavailableException("no energy driver (fake)");
        if (code != LaptopControl.BatteryCode || outputSize != LaptopControl.BatteryBlockSize || e["battery"] is not JsonArray list || input >= list.Count || list[(int)input] is not JsonObject b) return null;
        var block = new byte[outputSize];
        ushort temp = b["temperature"] is JsonValue tv && tv.TryGetValue<int>(out int ti) ? (ushort)ti
            : b["temperature_c"] is JsonValue tc && tc.TryGetValue<double>(out double td) ? (ushort)Math.Round(td * 10.0 + 2731.6) : (ushort)0;
        static ushort EncodeDate(JsonNode node)
        {
            if (node is JsonValue v && v.TryGetValue<int>(out int n)) return (ushort)n;
            if (node is JsonValue s && s.TryGetValue<string>(out string text) && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return (ushort)(((d.Year - 1980) << 9) | (d.Month << 5) | d.Day);
            return 0;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(14), temp);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(16), EncodeDate(b["manufactured"]));
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(18), EncodeDate(b["first_used"]));
        return block;
    }

    public ILenovoLights Lights(int length, int skip)
    {
        var lights = Load()["lights"];
        if ((int?)lights?["length"] != length) return null;
        if (lights?["parents"] is JsonArray parents)
            return skip < parents.Count ? new Device(this, length, (string)parents[skip]) : null;
        return skip == 0 ? new Device(this, length, (string)lights?["parent"]) : null;
    }

    /// The per-key device answers C4, C5, CA, CC, CD, D1, A5 and a plain state read, keeps written profiles (CB), applies C8/C9.
    private sealed class Device(FakeLenovoHost owner, int length, string parentId = null) : ILenovoLights
    {
        private byte[] last;
        public int Length => length;
        public string ParentId => parentId;

        public bool Set(byte[] report)
        {
            if (report.Length != length) return false;
            var state = owner.Load();
            if ((bool?)state["lights"]?["dead"] == true) return false;
            if (length != LenovoKeyboard.KeyReport)
            {
                owner.Change("hid " + Convert.ToHexString(report.AsSpan(0, Math.Min(33, length))), _ => { });
                return true;
            }
            byte op = report[1];
            if (op is 0xD1 or 0xC4 or 0xC5 or 0xCD or 0xCA or 0xCC or 0xA5)
            {
                last = [.. report];
                return true;
            }
            last = null;
            if (op == 0xCB)
            {
                int used = Math.Clamp(4 + BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(2, 2)), 7, length);
                string hex = Convert.ToHexString(report.AsSpan(0, used));
                int profile = report[4];
                owner.Change("hid " + hex, s =>
                {
                    var lights = (JsonObject)s["lights"];
                    var profiles = lights["profiles"] as JsonObject ?? (JsonObject)(lights["profiles"] = new JsonObject());
                    byte[] kept = report;
                    if ((int?)lights["refuse_effect"] is int drop && drop >= 0)
                    {
                        var (_, effects) = SpectrumEffects.Decode(report);
                        if (drop < effects.Length)
                        {
                            var reduced = effects.Where((_, i) => i != drop).ToArray();
                            kept = SpectrumEffects.Encode(profile, reduced, isOneZone: false);
                        }
                    }
                    int keptUsed = Math.Clamp(4 + BinaryPrimitives.ReadUInt16LittleEndian(kept.AsSpan(2, 2)), 7, length);
                    profiles[profile.ToString(CultureInfo.InvariantCulture)] = Convert.ToHexString(kept.AsSpan(0, keptUsed));
                });
                return true;
            }
            if (op == 0xD0)
            {
                owner.Change("hid " + Convert.ToHexString(report.AsSpan(0, 6)), _ => { });
                return true;
            }
            if (op == 0xA1)
            {
                int pos = 4;
                while (pos + 5 <= length && BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(pos, 2)) != 0) pos += 5;
                owner.Change("hid " + Convert.ToHexString(report.AsSpan(0, pos)), _ => { });
                return true;
            }
            string name = op switch { 0xCE => "brightness", 0xC8 => "profile", 0xA6 => "logo", _ => null };
            owner.Change("hid " + Convert.ToHexString(report.AsSpan(0, Math.Min(33, length))), s =>
            {
                if (name != null) s["lights"][name] = (int)report[4];
                else if (op == 0xC9 && s["lights"]?["profiles"] is JsonObject profiles)
                    profiles.Remove(report[4].ToString(CultureInfo.InvariantCulture));
            });
            return true;
        }

        public byte[] Get()
        {
            var lights = owner.Load()["lights"];
            if ((bool?)lights?["dead"] == true) return null;
            var answer = new byte[length];
            if (last == null)
            {
                // Plain feature read: live key colours.
                (answer[0], answer[1], answer[2], answer[3]) = (7, 0, 0xC0, 3);
                if (lights?["state"] is JsonArray items)
                {
                    int pos = 4;
                    foreach (var item in items.OfType<JsonArray>())
                    {
                        if (item.Count < 2 || pos + 5 > length) break;
                        ushort code = (ushort)(int)item[0];
                        int rgb = (int)item[1];
                        BinaryPrimitives.WriteUInt16LittleEndian(answer.AsSpan(pos, 2), code);
                        answer[pos + 2] = (byte)((rgb >> 16) & 0xFF);
                        answer[pos + 3] = (byte)((rgb >> 8) & 0xFF);
                        answer[pos + 4] = (byte)(rgb & 0xFF);
                        pos += 5;
                    }
                }
                return answer;
            }
            byte[] req = last;
            last = null;
            answer[0] = 7; answer[1] = req[1];
            int rows = (int?)lights?["rows"] ?? 9, cols = (int?)lights?["columns"] ?? 22;
            switch (req[1])
            {
                case 0xC4:
                    (answer[4], answer[5], answer[6]) = (7, (byte)rows, (byte)cols);
                    break;
                case 0xC5:
                    answer[4] = req[4]; answer[5] = req[5];
                    if (req[4] == 7)
                    {
                        int y = req[5];
                        var row = lights?["grid"] is JsonArray grid && y < grid.Count ? grid[y] as JsonArray : null;
                        for (int x = 0; x < Math.Min(cols, 32); x++)
                        {
                            ushort code = row != null && x < row.Count ? (ushort)(int)row[x] : (ushort)(y * cols + x + 1);
                            answer[6 + x * 3] = (byte)x;
                            BinaryPrimitives.WriteUInt16LittleEndian(answer.AsSpan(6 + x * 3 + 1, 2), code);
                        }
                    }
                    else if (req[4] == 8 && lights?["extra"] is JsonArray extra)
                    {
                        for (int x = 0; x < Math.Min(extra.Count, 32); x++)
                        {
                            answer[6 + x * 3] = (byte)x;
                            BinaryPrimitives.WriteUInt16LittleEndian(answer.AsSpan(6 + x * 3 + 1, 2), (ushort)(int)extra[x]);
                        }
                    }
                    break;
                case 0xCC:
                    string key = req[4].ToString(CultureInfo.InvariantCulture);
                    if (lights?["profiles"]?[key] is JsonValue hv && hv.TryGetValue(out string hex))
                    {
                        byte[] raw = Convert.FromHexString(hex);
                        raw.AsSpan(0, Math.Min(raw.Length, length)).CopyTo(answer);
                        answer[1] = 0xCC;
                    }
                    else (answer[4], answer[5], answer[6]) = (req[4], 1, 1);
                    break;
                default:
                    answer[4] = (byte)((int?)lights?[req[1] switch { 0xCD => "brightness", 0xCA => "profile", 0xA5 => "logo", _ => "incompatible" }] ?? 0);
                    break;
            }
            return answer;
        }

        public void Dispose() { }
    }

    public (PowerLine Line, bool Saver, bool Battery) SystemPower()
    {
        var p = Load()["power"];
        var line = p?["line"]?.GetValue<string>() switch
        {
            "mains" => PowerLine.Mains,
            "battery" => PowerLine.Battery,
            "unknown" => PowerLine.Unknown,
            _ => (bool?)p?["ac"] is bool ac ? (ac ? PowerLine.Mains : PowerLine.Battery) : PowerLine.Mains,
        };
        return (line, (bool?)p?["saver"] ?? false, (bool?)p?["battery"] ?? true);
    }

    public void SetWindowsMode(Guid active, Guid adapter, Guid battery) =>
        Change($"windows {active} {adapter} {battery}", s => s["windows"] = active.ToString());

    public string[] Tools() => Load()["tools"] is JsonArray t ? t.Select(x => (string)x).ToArray() : [];
    public bool DiscretePresent(string vendor, string device) => (bool?)Load()["discrete"] ?? true;
    public IDisposable WatchMode(Action changed) => null; // polled
    public IDisposable WatchKeys(Action<int> pressed) => new FakeKeyWatch(this, pressed);
    public void Dispose() { }

    private sealed class FakeKeyWatch : IDisposable
    {
        private readonly FakeLenovoHost host;
        private readonly Action<int> pressed;
        private readonly CancellationTokenSource stop = new();
        private readonly Thread thread;
        private int seen;

        public FakeKeyWatch(FakeLenovoHost host, Action<int> pressed)
        {
            this.host = host;
            this.pressed = pressed;
            thread = new Thread(Run) { IsBackground = true, Name = "Fake laptop keys" };
            thread.Start();
        }

        private void Run()
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (host.Load()["keys"] is JsonArray arr)
                    {
                        if (arr.Count < seen) seen = 0;
                        while (seen < arr.Count)
                        {
                            int val = (int)(long)arr[seen++];
                            pressed(val);
                        }
                    }
                }
                catch (Exception) { }
                stop.Token.WaitHandle.WaitOne(50);
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            thread.Join(500);
            stop.Dispose();
        }
    }
}
