// LN-11: every call to the laptop's firmware passes here. A call runs on a pool thread and is given up after 5 s; while a
// given-up call still hangs the next one fails at once, so a stuck provider never blocks the pipe or the cooler (as
// BoundedWmiCall does for the fan readers).
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Pathweft.Hardware.Laptop;

/// A refusal with a message for the owner.
internal sealed class LaptopException(string message) : Exception(message);

internal sealed class LenovoIo(ILenovoHost host)
{
    private const string Zone = "LENOVO_GAMEZONE_DATA", Other = "LENOVO_OTHER_METHOD", Light = "LENOVO_LIGHTING_METHOD";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private Task pending = Task.CompletedTask;

    public T Do<T>(string what, Func<ILenovoHost, T> work)
    {
        if (!pending.IsCompleted) throw new TimeoutException(what + ": an earlier firmware call has not answered yet");
        var call = Task.Run(() => work(host));
        pending = call;
        try
        {
            if (!call.Wait(Limit)) throw new TimeoutException(what + ": the firmware did not answer within 5 seconds");
            return call.Result;
        }
        catch (AggregateException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    /// The exceptions a firmware call can fail with; anything else is a defect and is not swallowed.
    public static bool Failed(Exception ex) => ex is WmiUnavailableException or TimeoutException or InvalidOperationException or IOException
        or UnauthorizedAccessException or System.Management.ManagementException or System.Runtime.InteropServices.COMException
        or FormatException or OverflowException or InvalidCastException or ArgumentException;

    private static int Int(object value) => value switch
    {
        bool b => b ? 1 : 0,
        uint u => unchecked((int)u),
        _ => Convert.ToInt32(value, CultureInfo.InvariantCulture),
    };

    public int Read(string cls, string method, string output, params (string, object)[] inputs) => Do(method, h => Int(h.Call(cls, method, output, inputs)));
    public void Write(string cls, string method, params (string, object)[] inputs) => Do(method, h => h.Call(cls, method, null, inputs));
    public List<Dictionary<string, object>> Rows(string cls, params string[] fields) => Do(cls, h => h.Rows(cls, fields));

    public int ZoneGet(string method) => Read(Zone, method, "Data");
    public void ZoneSet(string method, int value, string name = "Data") => Write(Zone, method, (name, value));
    public string ZoneText(string method) => Do(method, h => h.Call(Zone, method, "Data"))?.ToString();
    /// IsSupport...: a positive answer; a missing method means no.
    public bool ZoneHas(string method) { try { return ZoneGet(method) > 0; } catch (WmiUnavailableException) { return false; } }

    public int Feature(uint id) => Read(Other, "GetFeatureValue", "Value", ("IDs", id));
    public void Feature(uint id, int value) => Write(Other, "SetFeatureValue", ("IDs", id), ("value", value));
    public int OtherGet(string method, string output) => Read(Other, method, output);
    public int Flag(int function, int value) => Read(Other, "Set_Device_Current_Support_Feature", "ret", ("FunctionID", function), ("value", value));

    public (int State, int Level) LightGet(int id) =>
        (Read(Light, "Get_Lighting_Current_Status", "Current_State_Type", ("Lighting_ID", id)), Read(Light, "Get_Lighting_Current_Status", "Current_Brightness_Level", ("Lighting_ID", id)));
    public void LightSet(int id, int state, int level) =>
        Write(Light, "Set_Lighting_Current_Status", ("Lighting_ID", id), ("Current_State_Type", state), ("Current_Brightness_Level", level));

    public uint Energy(uint code, uint input) => Do("the energy driver", h => h.Energy(code, input));
    public byte[] EnergyBlock(uint code, uint input, int outputSize) => Do("the energy driver", h => h.EnergyBlock(code, input, outputSize));
    public static uint Swap(uint value) => BinaryPrimitives.ReverseEndianness(value);
}
