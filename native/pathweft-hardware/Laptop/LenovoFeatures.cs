// LN-01, LN-02, LN-05 (docs/LENOVO.md): what this laptop has, its power modes and its device switches. Ported from Lenovo Legion
// Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Features/*.cs, Features/Hybrid,
// Controllers/PowerButtonLedController.cs, Utils/Compatibility.cs.
using System.Text.RegularExpressions;

namespace Pathweft.Hardware.Laptop;

/// One device switch. Set verifies what it wrote; Restart: a change applies after Windows restarts.
internal sealed record LaptopFeature(string Id, string[] States, Func<string> Get, Action<string> Set, Func<string, string, bool> Restart = null);

/// What the firmware offers, found once (LN-01).
internal sealed class LenovoCapabilities
{
    public const int Custom = 255;
    /// id and SmartFanMode value of each power mode.
    public static readonly (string Id, int Raw)[] AllModes = [("quiet", 1), ("balance", 2), ("performance", 3), ("extreme", 224), ("custom", Custom)];

    public LenovoMachine Machine { get; private init; }
    public string[] Modes { get; private set; } = [];
    /// The rows of LENOVO_CAPABILITY_DATA_00 with a supported capability; null on older firmware, which has Flags instead.
    public HashSet<uint> Rows { get; private init; }
    public int Flags { get; private init; }
    /// The Custom preset's interface: "values" (GetFeatureValue ids), "methods" (LENOVO_CPU_METHOD and LENOVO_GPU_METHOD) or null.
    public string Preset { get; private set; }

    public static string ModeId(int raw) => AllModes.FirstOrDefault(m => m.Raw == raw).Id;
    public static int ModeRaw(string id) => AllModes.First(m => m.Id == id).Raw;

    private static T Try<T>(Func<T> read, T otherwise)
    {
        try { return read(); }
        catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not TimeoutException) { return otherwise; }
    }

    /// Null when this PC has no gaming interface. A timeout is not an answer and is thrown, so the caller asks again later.
    public static LenovoCapabilities Find(LenovoIo io)
    {
        int smartFan;
        try { smartFan = io.ZoneGet("IsSupportSmartFan"); }
        catch (WmiUnavailableException) { return null; }
        if (smartFan <= 0) return null;
        var rows = Try(() => io.Rows("LENOVO_CAPABILITY_DATA_00", "IDs").Select(r => Convert.ToUInt32(r["IDs"], System.Globalization.CultureInfo.InvariantCulture)).ToHashSet(), null);
        var found = new LenovoCapabilities
        {
            Machine = Try(() => io.Do("the model", h => h.Machine()), new("", "", "")), Rows = rows is { Count: > 0 } ? rows : null,
            Flags = rows is { Count: > 0 } ? 0 : Try(() => io.OtherGet("Get_Legion_Device_Support_Feature", "Status"), 0),
        };
        int zone = Try(() => io.Feature(0x00090000), -1);
        if (zone < 0) zone = Try(() => io.OtherGet("Get_Support_LegionZone_Version", "Version"), -1);
        int supported = Try(() => io.Feature(0x00070000), 0);
        bool listed = supported != 0; // the older question does not know Extreme
        if (!listed) supported = Try(() => io.OtherGet("GetSupportThermalMode", "mode"), 0);
        bool extreme = listed && (supported & 1 << 4) != 0 && (smartFan is 6 or 7 or 8 || zone is 3 or 4 or 5);
        bool custom = (supported & 1 << 16) != 0;
        found.Modes = [.. new[] { "quiet", "balance", "performance" }, .. extreme ? ["extreme"] : Array.Empty<string>(), .. custom ? ["custom"] : Array.Empty<string>()];
        // The first Custom interface is broken on these firmware families before these versions (Compatibility.cs).
        bool broken = new[] { ("G9CN", 24), ("GKCN", 46), ("H1CN", 39), ("HACN", 31), ("HHCN", 20) }.Any(b => found.Machine.BiosBelow(b.Item1, b.Item2));
        if (custom)
            found.Preset = !broken && (smartFan is 4 or 5 || zone is 1 or 2) ? "methods" : smartFan is >= 6 and <= 9 || zone is >= 3 and <= 6 ? "values" : null;
        return found;
    }

    public bool Has(uint id, int flag = -1) => Rows?.Contains(id) ?? (flag >= 0 && (Flags & 1 << flag) != 0);
}

internal static partial class LenovoFeatures
{
    private const uint Settings = 0x831020E8, Charge = 0x831020F8, Night = 0x83102150;
    private const uint FlipToStart = 0x00030000, FnQCustom = 0x00100000, OverDrive = 0x001A0000, PowerLed = 0x06040000, InstantAc = 0x03010001, InstantUsb = 0x03010002;
    private static readonly string[] OffOn = ["off", "on"];

    [GeneratedRegex("VEN_([0-9A-F]{4}).*?DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase)] private static partial Regex CardId();

    /// Every switch whose interface answers a read (LN-01); error names one that failed in a way worth logging.
    public static List<LaptopFeature> Find(LenovoIo io, LenovoCapabilities has, bool battery, Action<string> log, Action graphicsChanged)
    {
        var found = new List<LaptopFeature>();
        void Add(LaptopFeature feature)
        {
            try { feature.Get(); found.Add(feature); }
            catch (Exception ex) when (LenovoIo.Failed(ex))
            {
                // Missing is the normal answer of a laptop without it; a failure is logged once.
                if (ex is not WmiUnavailableException) log($"{feature.Id} is not offered: {ex.Message}");
            }
        }
        if (battery)
        {
            Add(new("charging", ["conservation", "normal", "rapid"], () => io.Energy(Charge, 0xFF) switch
            {
                var s when (s & 0x20) != 0 => "conservation",
                var s when (s & 0x04) != 0 => "rapid",
                _ => "normal",
            }, v => Driver(io, Charge, v switch { "conservation" => [8, 3], "rapid" => [5, 7], _ => [5, 8] })));
            Add(new("night_charging", OffOn, () => io.Energy(Night, 0x11) is var s && (s & 1) != 0 ? On((s & 0x10) != 0) : throw new WmiUnavailableException("no night charging"),
                v => Driver(io, Night, v == "on" ? [0x80000012] : [0x12])));
        }
        Add(new("usb_power", ["off", "sleep", "always"], () =>
        {
            uint s = LenovoIo.Swap(io.Energy(Settings, 2));
            return (s & 1u << 31) == 0 ? "off" : (s & 1u << 23) != 0 ? "always" : "sleep";
        }, v => Driver(io, Settings, v switch { "off" => [0xB, 0x12], "sleep" => [0xA, 0x12], _ => [0xA, 0x13] })));
        if (has.Rows != null ? has.Has(InstantAc) && has.Has(InstantUsb) : (has.Flags & 0x60) == 0x60)
        {
            bool byId = has.Rows != null;
            Add(new("instant_boot", ["off", "adapter", "usb_c", "both"], () =>
            {
                int flags = byId ? (io.Feature(InstantAc) != 0 ? 1 : 0) | (io.Feature(InstantUsb) != 0 ? 2 : 0) : io.OtherGet("Get_Device_Current_Support_Feature", "Flag") >> 5 & 3;
                return flags switch { 1 => "adapter", 2 => "usb_c", 3 => "both", _ => "off" };
            }, v =>
            {
                int ac = v is "adapter" or "both" ? 1 : 0, usb = v is "usb_c" or "both" ? 1 : 0;
                if (byId) { io.Feature(InstantAc, ac); io.Feature(InstantUsb, usb); }
                else { io.Flag(5, ac); io.Flag(6, usb); }
            }));
        }
        if (has.Has(FlipToStart)) Add(Value(io, "flip_to_start", FlipToStart));
        // The firmware's Fn lock bit means the opposite on Lenovo's other families (FnLockFeature.TranslateStateAsync).
        bool same = has.Machine.Has("Legion") || has.Machine.Has("LOQ") || has.Machine.Has("Lenovo Slim");
        Add(new("fn_lock", OffOn, () => On((io.Energy(Settings, 2) & 1u << 10) != 0 == same), v => Driver(io, Settings, [v == "on" == same ? 0xEu : 0xFu])));
        if (io.ZoneHas("IsSupportDisableWinKey")) Add(Zone(io, "win_key_lock", "GetWinKeyStatus", "SetWinKeyStatus"));
        if (io.ZoneHas("IsSupportDisableTP")) Add(Zone(io, "touchpad_lock", "GetTPStatus", "SetTPStatus"));
        bool drivenByPanel = has.Machine.Generation >= 10 && has.Machine.Has("Legion") && has.Machine.Model.Contains(" 7", StringComparison.Ordinal);
        if (has.Has(OverDrive) && !drivenByPanel) Add(Value(io, "overdrive", OverDrive));
        else if (io.ZoneHas("IsSupportOD")) Add(Zone(io, "overdrive", "GetODStatus", "SetODStatus"));
        if (Graphics(io, graphicsChanged) is { } graphics) Add(graphics);
        if (has.Has(FnQCustom)) Add(Value(io, "fnq_custom", FnQCustom));
        Lights(io, has, Add);
        return found;
    }

    private static string On(bool on) => on ? "on" : "off";

    private static LaptopFeature Value(LenovoIo io, string id, uint feature) =>
        new(id, OffOn, () => On(io.Feature(feature) != 0), v => io.Feature(feature, v == "on" ? 1 : 0));
    private static LaptopFeature Zone(LenovoIo io, string id, string get, string set) =>
        new(id, OffOn, () => On(io.ZoneGet(get) != 0), v => io.ZoneSet(set, v == "on" ? 1 : 0));

    private static void Driver(LenovoIo io, uint code, uint[] inputs)
    {
        foreach (uint input in inputs) io.Energy(code, input);
    }

    /// Hybrid: both cards; integrated: the discrete card switched off; auto: off on battery; discrete: the screen on the discrete
    /// card (G-Sync), which changes after a restart (HybridModeFeature.cs).
    private static LaptopFeature Graphics(LenovoIo io, Action changed)
    {
        bool sync = io.ZoneHas("IsSupportGSync"), card = io.ZoneHas("IsSupportIGPUMode");
        if (!sync && !card) return null;
        string[] states = (sync, card) switch { (true, true) => ["hybrid", "integrated", "auto", "discrete"], (false, true) => ["hybrid", "integrated", "auto"], _ => ["hybrid", "discrete"] };
        return new("graphics", states, () =>
        {
            if (sync && io.ZoneGet("GetGSyncStatus") != 0) return "discrete";
            return (card ? io.ZoneGet("GetIGPUModeStatus") : 0) switch { 1 => "integrated", 2 => "auto", _ => "hybrid" };
        }, v =>
        {
            int wantSync = v == "discrete" ? 1 : 0, wantCard = v switch { "integrated" => 1, "auto" => 2, _ => 0 };
            bool syncChanged = sync && io.ZoneGet("GetGSyncStatus") != wantSync;
            if (syncChanged) io.ZoneSet("SetGSyncStatus", wantSync);
            if (card && io.ZoneGet("GetIGPUModeStatus") != wantCard)
            {
                io.ZoneSet("SetIGPUModeStatus", wantCard, "mode");
                if (!syncChanged) changed();
            }
        }, (from, to) => from == "discrete" != (to == "discrete"));
    }

    /// The vendor and device id of the discrete card ("PCI\VEN_10DE&DEV_...").
    public static (string Vendor, string Device)? Card(LenovoIo io)
    {
        var m = CardId().Match(io.ZoneText("GetDGPUHWId") ?? "");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    private static void Lights(LenovoIo io, LenovoCapabilities has, Action<LaptopFeature> add)
    {
        if (LightsExcluded(has.Machine)) return;
        List<Dictionary<string, object>> rows;
        try { rows = io.Rows("LENOVO_LIGHTING_DATA", "Lighting_ID", "Control_Interface", "Lighting_Type"); }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return; }
        bool Row(int id, int control, int type) => LightRow(rows, id, control, type);
        if (Row(3, 1, 0) && !LogoExcluded(has.Machine)) add(new("logo_light", OffOn, () => On(io.LightGet(3).State != 0), v => io.LightSet(3, v == "on" ? 1 : 0, 0)));
        if (Row(5, 1, 0)) add(new("port_lights", OffOn, () => On(io.LightGet(5).State != 0), v => io.LightSet(5, v == "on" ? 1 : 0, 0)));
        if (has.Has(PowerLed) && Row(4, 1, 1))
            add(new("power_light", ["1", "2", "3", "4"], () => Math.Clamp(io.LightGet(4).Level, 1, 4).ToString(System.Globalization.CultureInfo.InvariantCulture),
                v => io.LightSet(4, io.LightGet(4).State, int.Parse(v, System.Globalization.CultureInfo.InvariantCulture))));
    }

    internal static bool LightRow(List<Dictionary<string, object>> rows, int id, int control, int type) =>
        rows.Any(r => Number(r["Lighting_ID"]) == id && Number(r["Control_Interface"]) == control && Number(r["Lighting_Type"]) == type);
    private static int Number(object value) => value == null ? -1 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    /// Firmware that lists these lights but ignores the commands (Compatibility.cs).
    internal static bool LightsExcluded(LenovoMachine m) => m.Generation == 6 && m.Has("Legion 7") || m.BiosBelow("GKCN", 54);
    private static bool LogoExcluded(LenovoMachine m) => new[] { "15ITH6", "17ITH6", "15ACH6", "17ACH6", "15IHU6" }.Any(m.Has)
        && m.Type.StartsWith("82", StringComparison.Ordinal);
}
