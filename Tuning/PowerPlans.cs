// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit):
// Lib/Controllers/WindowsPowerPlanController.cs and Lib/Extensions/PowerPlanExtensions.cs.
using System.Runtime.InteropServices;
using System.Text;

namespace FileExplorer.Tuning;

internal sealed record PowerPlanInfo(Guid Id, string Name, bool Active);

internal sealed record PowerSettingOption(uint Value, string Name);

internal static class ProcessorSettings
{
    internal static readonly Guid SubgroupProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    internal static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    internal static readonly Guid MaxProcessorState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    internal static readonly Guid EnergyPreference = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");

    /// Windows keeps these two apart for each kind of core (its efficiency classes 1 and 2); a change is meant for all of them.
    static readonly Guid[] MaxStates = [MaxProcessorState, new("bc5038f7-23e0-4960-96da-33abaf5935ed"), new("bc5038f7-23e0-4960-96da-33abaf5935ee")];
    static readonly Guid[] EnergyPreferences = [EnergyPreference, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"), new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865")];

    internal static Guid[] AllCores(Guid setting) => setting == MaxProcessorState ? MaxStates : setting == EnergyPreference ? EnergyPreferences : [setting];
    internal static readonly Guid[] All = [BoostMode, .. MaxStates, .. EnergyPreferences];
}

internal interface IPowerPlans
{
    IReadOnlyList<PowerPlanInfo> List();
    Guid? Active { get; }
    bool Activate(Guid planId);
    uint? ReadProcessorValue(Guid planId, Guid settingGuid, bool onBattery);
    bool WriteProcessorValue(Guid planId, Guid settingGuid, bool onBattery, uint value);
    IReadOnlyList<PowerSettingOption> PossibleValues(Guid settingGuid);
}

internal sealed class WindowsPowerPlans : IPowerPlans
{
    const uint AccessScheme = 16; // ACCESS_SCHEME
    const uint ErrorSuccess = 0;
    const uint ErrorMoreData = 234;

    public Guid? Active
    {
        get
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != ErrorSuccess || ptr == IntPtr.Zero)
                return null;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }
    }

    public IReadOnlyList<PowerPlanInfo> List()
    {
        var active = Active;
        var result = new List<PowerPlanInfo>();
        var buffer = new byte[16];
        for (uint index = 0; ; index++)
        {
            uint size = (uint)buffer.Length;
            uint err = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
            if (err != ErrorSuccess) break;
            var id = new Guid(buffer);
            result.Add(new PowerPlanInfo(id, ReadFriendlyName(id), active == id));
        }
        return result;
    }

    public bool Activate(Guid planId)
    {
        var id = planId;
        return PowerSetActiveScheme(IntPtr.Zero, ref id) == ErrorSuccess;
    }

    public uint? ReadProcessorValue(Guid planId, Guid settingGuid, bool onBattery)
    {
        var scheme = planId;
        var sub = ProcessorSettings.SubgroupProcessor;
        var setting = settingGuid;
        uint err = onBattery
            ? PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint value)
            : PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value);
        return err == ErrorSuccess ? value : null;
    }

    public bool WriteProcessorValue(Guid planId, Guid settingGuid, bool onBattery, uint value)
    {
        var scheme = planId;
        var sub = ProcessorSettings.SubgroupProcessor;
        var setting = settingGuid;
        uint err = onBattery
            ? PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value)
            : PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
        if (err != ErrorSuccess) return false;
        // Re-activate the active plan so Windows applies the updated processor setting immediately.
        if (Active == planId)
            _ = Activate(planId);
        return true;
    }

    public IReadOnlyList<PowerSettingOption> PossibleValues(Guid settingGuid)
    {
        var list = new List<PowerSettingOption>();
        var sub = ProcessorSettings.SubgroupProcessor;
        var setting = settingGuid;
        for (uint index = 0; index < 64; index++)
        {
            string name = ReadPossibleFriendlyName(ref sub, ref setting, index);
            if (name == null) break;
            uint value = ReadPossibleValue(ref sub, ref setting, index) ?? index;
            list.Add(new PowerSettingOption(value, name));
        }
        return list;
    }

    static string ReadFriendlyName(Guid planId)
    {
        var scheme = planId;
        uint size = 0;
        uint err = PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if ((err != ErrorSuccess && err != ErrorMoreData) || size == 0)
            return planId.ToString();
        var buffer = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != ErrorSuccess)
            return planId.ToString();
        string text = Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(text) ? planId.ToString() : text;
    }

    static string ReadPossibleFriendlyName(ref Guid sub, ref Guid setting, uint index)
    {
        uint size = 0;
        uint err = PowerReadPossibleFriendlyName(IntPtr.Zero, ref sub, ref setting, index, null, ref size);
        if ((err != ErrorSuccess && err != ErrorMoreData) || size == 0)
            return null;
        var buffer = new byte[size];
        if (PowerReadPossibleFriendlyName(IntPtr.Zero, ref sub, ref setting, index, buffer, ref size) != ErrorSuccess)
            return null;
        return Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
    }

    static uint? ReadPossibleValue(ref Guid sub, ref Guid setting, uint index)
    {
        uint size = 4;
        var buffer = new byte[4];
        if (PowerReadPossibleValue(IntPtr.Zero, ref sub, ref setting, out _, index, buffer, ref size) == ErrorSuccess && size >= 4)
            return BitConverter.ToUInt32(buffer, 0);
        return null;
    }

    [DllImport("powrprof.dll")]
    static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupGuid, uint accessFlags, uint index, byte[] buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid, IntPtr settingGuid, byte[] buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    static extern uint PowerReadPossibleFriendlyName(IntPtr rootPowerKey, ref Guid subGroupGuid, ref Guid settingGuid, uint possibleSettingIndex, byte[] buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    static extern uint PowerReadPossibleValue(IntPtr rootPowerKey, ref Guid subGroupGuid, ref Guid settingGuid, out uint type, uint possibleSettingIndex, byte[] buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);
}
