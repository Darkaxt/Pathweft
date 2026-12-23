// THERM-32: THRM's Flydigi Space Station compatibility (THRM internal/flydigicompat, internal/coreapp/flydigi_compat.go,
// https://github.com/TIANLI0/THRM at 655646e). Space Station's LocalSystem service keeps sending fan and light commands to the
// cooler; the setting gives the cooler's HID device nodes a Security value that denies LocalSystem and allows administrators, the
// interactive user and the console user, so Space Station can no longer open the cooler (its controller features keep working).
// The service opens the cooler as the console user when Windows refuses it (HidCoolerLink.OpenUnit). The value takes effect when the
// device object is created again (the cooler reconnected or Windows restarted); no device is ever disabled or restarted here.
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Cooler;

/// What the setting reads and writes: the registry, the Space Station service and the live device objects.
internal interface IFlydigiHost
{
    (bool Installed, bool Running) Service();
    /// The cooler's device nodes under Enum\HID ("<device>\<instance>"), connected now or before.
    IReadOnlyList<string> Nodes();
    byte[] GetSecurity(string node);
    void SetSecurity(string node, byte[] value);
    void DeleteSecurity(string node);
    /// The live device object's descriptor as SDDL; Present false when the device is not there, Sddl null when access is refused.
    (bool Present, string Sddl) Live(string node);
    /// The SID of the user signed in at the console; null when nobody is.
    string ConsoleUserSid();
}

internal sealed record FlydigiStatus(bool ServiceInstalled, bool ServiceRunning, int Nodes, int Applied, int Present, bool? Effective,
    bool NeedsReconnect, string Error);

internal sealed class FlydigiCompat(IFlydigiHost host, string directory)
{
    public const string BackupFile = "flydigi-compat-backup.json";
    private static readonly Regex DenySystem = new(@"\(D;[^)]*;SY\)", RegexOptions.CultureInvariant);
    private static readonly Regex AllowSystem = new(@"\(A;[^)]*;SY\)", RegexOptions.CultureInvariant);
    private readonly object sync = new();

    private sealed record Entry(string InstanceId, bool HadValue, string Value);

    /// THRM Detect: reads only.
    public FlydigiStatus Detect()
    {
        var (installed, running) = host.Service();
        IReadOnlyList<string> nodes;
        try { nodes = host.Nodes(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return new(installed, running, 0, 0, 0, null, false, "The cooler's device entries could not be read: " + ex.Message); }
        if (nodes.Count == 0) return new(installed, running, 0, 0, 0, null, false, null);
        byte[] want;
        try { want = Desired(); }
        catch (CoolerException ex) { return new(installed, running, nodes.Count, 0, 0, null, false, ex.Message); }
        int applied = 0, present = 0;
        bool known = false, all = true;
        foreach (string node in nodes)
        {
            if (Has(node, want)) applied++;
            var (isPresent, sddl) = host.Live(node);
            if (!isPresent) continue;
            present++;
            known = true;
            // THRM nodeLiveState: in force when the device object denies SY and allows it nowhere (generic rights are mapped to
            // numbers on the object, so the SDDL text is not compared). A refused read counts as not in force.
            string upper = sddl?.ToUpperInvariant();
            if (upper == null || !DenySystem.IsMatch(upper) || AllowSystem.IsMatch(upper)) all = false;
        }
        bool? effective = known ? all : null;
        return new(installed, running, nodes.Count, applied, present, effective, known && applied > 0 && !all, null);
    }

    /// THRM NeedsApply: a node without the descriptor exists (the registry only; no device is opened).
    public bool NeedsApply()
    {
        try
        {
            var nodes = host.Nodes();
            if (nodes.Count == 0) return false;
            byte[] want = Desired();
            return nodes.Any(n => !Has(n, want));
        }
        catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// Before a change is made anywhere else (audit issue 100): the console user and the backup are what Apply and Revert need.
    public void Check()
    {
        lock (sync)
        {
            Desired();
            LoadBackup();
        }
    }

    /// THRM Apply: writes the descriptor to every node that lacks it; a node's earlier value is remembered the first time. The
    /// earlier values are saved before any node is written (audit issue 90): if they cannot be saved nothing is written, and a
    /// backup that cannot be read refuses the change instead of being taken as empty. Error names the nodes left unchanged.
    public FlydigiStatus Apply(ServiceLog log)
    {
        lock (sync)
        {
            byte[] want = Desired();
            var backup = LoadBackup();
            var nodes = host.Nodes();
            var pending = new List<string>();
            var failed = new List<string>();
            bool remembered = false;
            foreach (string node in nodes)
            {
                if (Has(node, want)) continue;
                string id = InstanceId(node);
                if (!backup.ContainsKey(id))
                {
                    try
                    {
                        byte[] old = host.GetSecurity(node);
                        if (old != null && !ValidDescriptor(old))
                            throw new CoolerException("A device entry's earlier access rule is not one Pathweft can put back, so nothing was changed.");
                        bool had = old != null;
                        backup[id] = new(id, had, had ? Convert.ToBase64String(old) : "");
                        remembered = true;
                    }
                    catch (Exception ex) when (Io(ex)) { failed.Add(ex.Message); continue; }
                }
                pending.Add(node);
            }
            if (remembered)
            {
                try { SaveBackup(backup); }
                catch (Exception ex) when (Io(ex)) { throw new CoolerException("The device entries' earlier access rules could not be saved, so nothing was changed: " + ex.Message); }
            }
            foreach (string node in pending)
            {
                try { host.SetSecurity(node, want); }
                catch (Exception ex) when (Io(ex))
                {
                    failed.Add(ex.Message);
                    log.Write("Cooler: Flydigi compatibility could not be written to a device entry: " + ex.Message);
                }
            }
            var status = Detect();
            return failed.Count == 0 ? status : status with
            {
                Error = $"Set on {status.Applied} of {status.Nodes} device entries; {failed.Count} could not be changed and are tried again every 30 seconds: {failed[0]}",
            };
        }
    }

    /// THRM Revert: puts each remembered value back (removes the value when there was none); a node without a remembered value
    /// is changed only when its value is exactly the descriptor, which needs the console user (audit issue 91). An entry that
    /// could not be put back stays in the backup, and Error says so: turning the setting off again retries it.
    public FlydigiStatus Revert(ServiceLog log)
    {
        lock (sync)
        {
            byte[] want = Desired();
            var backup = LoadBackup();
            var nodes = host.Nodes();
            var failed = new List<string>();
            foreach (string node in nodes)
            {
                string id = InstanceId(node);
                if (!backup.TryGetValue(id, out var entry))
                {
                    if (!Has(node, want)) continue;
                    entry = new(id, false, "");
                }
                try
                {
                    if (entry.HadValue) host.SetSecurity(node, Convert.FromBase64String(entry.Value));
                    else host.DeleteSecurity(node);
                    backup.Remove(id);
                }
                catch (Exception ex) when (Io(ex))
                {
                    failed.Add(ex.Message);
                    log.Write("Cooler: Flydigi compatibility could not be undone on a device entry: " + ex.Message);
                }
            }
            string path = Path.Combine(directory, BackupFile);
            if (backup.Count == 0) { if (File.Exists(path)) File.Delete(path); }
            else SaveBackup(backup);
            var status = Detect();
            return failed.Count == 0 ? status : status with
            {
                Error = $"{failed.Count} device entries could not be put back; turn the setting off again to retry: {failed[0]}",
            };
        }
    }

    private static bool Io(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    /// The same test Apply uses before remembering a value and LoadBackup uses before putting one back (audit issue 90): a
    /// non-empty self-relative security descriptor.
    private static bool ValidDescriptor(byte[] value)
    {
        if (value.Length == 0) return false;
        try { _ = new System.Security.AccessControl.RawSecurityDescriptor(value, 0); return true; }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IndexOutOfRangeException or OverflowException) { return false; }
    }

    private bool Has(string node, byte[] want)
    {
        try { return host.GetSecurity(node) is byte[] got && got.AsSpan().SequenceEqual(want); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// THRM desiredSecurityBytes, with the console user in place of THRM's own (the service runs as LocalSystem).
    private byte[] Desired()
    {
        string sid = host.ConsoleUserSid() ?? throw new CoolerException("Nobody is signed in at the console, so the cooler would be locked for everyone. Sign in and try again.");
        if (sid == "S-1-5-18") throw new CoolerException("The console user is LocalSystem; the setting would lock the cooler for it as well.");
        return Descriptor($"O:BAG:BAD:P(D;;GA;;;SY)(A;;GA;;;BA)(A;;GRGWGX;;;IU)(A;;GRGWGX;;;{sid})");
    }

    /// The self-relative binary form from Windows' own conversion, as THRM builds it, so a value THRM wrote compares equal.
    internal static byte[] Descriptor(string sddl)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr sd, out uint size))
            throw new CoolerException("The compatibility descriptor could not be built: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(sd, bytes, 0, (int)size);
            return bytes;
        }
        finally { LocalFree(sd); }
    }

    private static string InstanceId(string node) => @"HID\" + node;

    /// The remembered values; none when there is no backup file. A backup that cannot be read, holds an incomplete or repeated
    /// entry, or remembers a value that is empty or not a security descriptor refuses the change (audit issue 90): taking it as
    /// empty, or writing an empty value back, would lose the earlier rules.
    private Dictionary<string, Entry> LoadBackup()
    {
        string path = Path.Combine(directory, BackupFile);
        var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return result; }
            if (JsonNode.Parse(text) is not JsonArray list) throw new InvalidDataException("it is not a list");
            foreach (var item in list)
            {
                if (item is not JsonObject o || o["instanceId"]?.GetValue<string>() is not string id || o["hadValue"]?.GetValue<bool>() is not bool had)
                    throw new InvalidDataException("an entry is incomplete");
                string value = o["value"]?.GetValue<string>() ?? "";
                if (had)
                {
                    if (value.Length == 0) throw new InvalidDataException("an entry's earlier value is missing");
                    if (!ValidDescriptor(Convert.FromBase64String(value))) throw new InvalidDataException("an entry's earlier value is not a security descriptor");
                }
                if (!result.TryAdd(id, new(id, had, value))) throw new InvalidDataException("an entry appears twice");
            }
            return result;
        }
        catch (Exception ex) when (Io(ex) || ex is JsonException or InvalidOperationException or FormatException or InvalidDataException or ArgumentException)
        {
            throw new CoolerException($"The saved earlier access rules ({BackupFile}) cannot be read, so nothing was changed: {ex.Message}");
        }
    }

    private void SaveBackup(Dictionary<string, Entry> backup)
    {
        var list = new JsonArray(backup.Values.Select(e => (JsonNode)new JsonObject
        {
            ["instanceId"] = e.InstanceId, ["hadValue"] = e.HadValue, ["value"] = e.Value,
        }).ToArray());
        string path = Path.Combine(directory, BackupFile), temporary = path + ".tmp";
        File.WriteAllText(temporary, list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        FileReplace.Move(temporary, path);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}

/// The real host: HKLM\SYSTEM\CurrentControlSet\Enum\HID, the service control manager and the device objects.
internal sealed class RegistryFlydigiHost : IFlydigiHost
{
    private const string EnumHid = @"SYSTEM\CurrentControlSet\Enum\HID";
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\Flydigi Space Station Service";
    private const string ServiceName = "Flydigi Space Station Service";
    private const string HidInterface = "{4d1e55b2-f16f-11cf-88cb-001111000030}";
    /// THRM coolerNodeRe: the BS2, BS2 Pro, BS3 and BS3 Pro product ids; the controllers use other ids.
    private static readonly Regex Cooler = new(@"VID[&_]0?1?37D7.{0,6}PID[&_]0?100[1-4]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public (bool Installed, bool Running) Service()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(ServiceKey)) if (key == null) return (false, false);
        try
        {
            using var service = new ServiceController(ServiceName);
            return (true, service.Status == ServiceControllerStatus.Running);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return (true, false); }
    }

    public IReadOnlyList<string> Nodes()
    {
        using var root = Registry.LocalMachine.OpenSubKey(EnumHid) ?? throw new IOException("Enum\\HID is missing");
        var nodes = new List<string>();
        foreach (string device in root.GetSubKeyNames().Where(d => Cooler.IsMatch(d)))
        {
            try
            {
                using var key = root.OpenSubKey(device);
                if (key != null) nodes.AddRange(key.GetSubKeyNames().Select(instance => device + "\\" + instance));
            }
            catch (System.Security.SecurityException) { }
        }
        return nodes;
    }

    public byte[] GetSecurity(string node)
    {
        using var key = Registry.LocalMachine.OpenSubKey(EnumHid + "\\" + node);
        return key?.GetValue("Security") as byte[];
    }

    public void SetSecurity(string node, byte[] value)
    {
        using var key = Registry.LocalMachine.OpenSubKey(EnumHid + "\\" + node, writable: true) ?? throw new IOException("The device entry is gone");
        key.SetValue("Security", value, RegistryValueKind.Binary);
    }

    public void DeleteSecurity(string node)
    {
        using var key = Registry.LocalMachine.OpenSubKey(EnumHid + "\\" + node, writable: true) ?? throw new IOException("The device entry is gone");
        key.DeleteValue("Security", throwOnMissingValue: false);
    }

    /// THRM nodeLiveState, as the console user (THRM runs as that user): READ_CONTROL on the HID interface.
    public (bool Present, string Sddl) Live(string node)
    {
        string path = @"\\?\HID#" + node.Replace('\\', '#') + "#" + HidInterface;
        var result = ConsoleUser.Run<(bool, string)>(() =>
        {
            using SafeFileHandle handle = CreateFileW(path, ReadControl, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) return (Marshal.GetLastWin32Error() == 5, null);
            if (GetSecurityInfo(handle, 6, 0x7, out _, out _, out _, out _, out IntPtr sd) != 0) return (true, null);
            try
            {
                return ConvertSecurityDescriptorToStringSecurityDescriptorW(sd, 1, 0x7, out IntPtr text, out _)
                    ? (true, Take(text)) : (true, null);
            }
            finally { LocalFree(sd); }
        });
        return result;
    }

    public string ConsoleUserSid() => ConsoleUser.Run(() => WindowsIdentity.GetCurrent().User?.Value);

    private static string Take(IntPtr text)
    {
        try { return Marshal.PtrToStringUni(text); }
        finally { LocalFree(text); }
    }

    private const uint ReadControl = 0x00020000;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint info, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr sd);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(IntPtr sd, uint revision, uint info, out IntPtr text, out uint length);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}

/// Verification: a JSON file stands in for the registry, the service and the device objects. Each node has "security" (base64
/// or null), "present" and "live" (base64 of the descriptor the device object was created with, or null); "console_sid" may be
/// null; a node with "fail_write" true refuses writes. Writes go back to the file.
internal sealed class FakeFlydigiHost(string file) : IFlydigiHost
{
    private readonly object sync = new();

    private JsonObject Load() => JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject();
    private void Store(JsonObject o) => File.WriteAllText(file, o.ToJsonString());
    private JsonObject NodeOf(JsonObject o, string node) => o["nodes"]?[node] as JsonObject ?? throw new IOException("The device entry is gone");

    public (bool Installed, bool Running) Service()
    {
        lock (sync) { var o = Load(); return (o["service_installed"]?.GetValue<bool>() == true, o["service_running"]?.GetValue<bool>() == true); }
    }

    public IReadOnlyList<string> Nodes()
    {
        lock (sync) return (Load()["nodes"] as JsonObject)?.Select(p => p.Key).ToList() ?? [];
    }

    public byte[] GetSecurity(string node)
    {
        lock (sync) return NodeOf(Load(), node)["security"] is JsonValue v && v.TryGetValue(out string s) ? Convert.FromBase64String(s) : null;
    }

    public void SetSecurity(string node, byte[] value)
    {
        lock (sync) { var o = Load(); Writable(NodeOf(o, node))["security"] = Convert.ToBase64String(value); Store(o); }
    }

    public void DeleteSecurity(string node)
    {
        lock (sync) { var o = Load(); Writable(NodeOf(o, node))["security"] = null; Store(o); }
    }

    private static JsonObject Writable(JsonObject n) =>
        n["fail_write"]?.GetValue<bool>() == true ? throw new UnauthorizedAccessException("Access to the device entry is denied.") : n;

    public (bool Present, string Sddl) Live(string node)
    {
        lock (sync)
        {
            var n = NodeOf(Load(), node);
            if (n["present"]?.GetValue<bool>() != true) return (false, null);
            if (n["live"] is not JsonValue v || !v.TryGetValue(out string live)) return (true, "D:(A;;GA;;;SY)(A;;GA;;;BA)");
            return (true, new RawSecurityDescriptor(Convert.FromBase64String(live), 0).GetSddlForm(AccessControlSections.All));
        }
    }

    public string ConsoleUserSid()
    {
        lock (sync) return Load()["console_sid"] is JsonValue v && v.TryGetValue(out string s) ? s : null;
    }
}
