// AMB-32 (docs/AMBILIGHT.md): which scheduled task starts the OpenRGB light program at sign-in. Only a task that does exactly that, for
// this user, is ever switched: one that merely names the program's folder is somebody else's.
using System.IO;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FileExplorer.Ambient;

/// Definition: what it does, when and as whom, as it was when it was found. Whether it is enabled is not a part of it.
internal sealed record AmbientTask(string Path, string Definition);

internal static partial class AmbientStartTask
{
    /// Without a window or a banner, "the script", and nothing after it.
    [GeneratedRegex("""^\s*(?://(?:B|Nologo)\s+)*(?:"(?<script>[^"]+)"|(?<script>\S+))\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptLine();

    internal static string Definition(string xml)
    {
        try { return string.Concat(XDocument.Parse(xml).Root.Elements().Where(e => e.Name.LocalName is "Triggers" or "Principals" or "Actions").OrderBy(e => e.Name.LocalName).Select(e => e.ToString(SaveOptions.DisableFormatting))); }
        catch (System.Xml.XmlException) { return ""; }
    }

    /// What only shows or hides the program's window, or keeps it from looking for another one.
    static readonly string[] Startup = ["--startminimized", "--gui", "--noautoconnect"];

    /// program: the folder of OpenRGB.exe. me: the names of the user, his SID among them.
    internal static bool Starts(string xml, string program, IReadOnlyCollection<string> me)
    {
        XElement root;
        try { root = XDocument.Parse(xml).Root; }
        catch (System.Xml.XmlException) { return false; }
        XElement Only(XElement of, string name) => of?.Elements().Where(e => e.Name.LocalName == name).ToArray() is [var one] ? one : null;
        string Text(XElement of, string name) => Only(of, name)?.Value.Trim() ?? "";
        bool Mine(string user) => me.Contains(user, StringComparer.OrdinalIgnoreCase);

        if (Only(root, "Principals")?.Elements().ToArray() is not [var principal] || !Mine(Text(principal, "UserId"))) return false;
        // switched off, a task with another trigger beside it would no longer do that either
        if (Only(root, "Triggers")?.Elements().ToArray() is not [{ Name.LocalName: "LogonTrigger" } logon]
            || logon.Elements().Any(e => e.Name.LocalName is not ("Enabled" or "UserId" or "Delay" or "StartBoundary" or "ExecutionTimeLimit"))
            || Text(logon, "Enabled") is "false" or "0" || !Mine(Text(logon, "UserId"))) return false; // without an account it starts at anybody's sign-in
        if (Only(root, "Actions")?.Elements().ToArray() is not [{ Name.LocalName: "Exec" } exec]) return false;
        string command = Full(Text(exec, "Command"));
        if (Same(command, Path.Combine(program, "OpenRGB.exe"))) return Text(exec, "Arguments").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(a => Startup.Contains(a));
        if (!Same(command, "wscript.exe") && !Same(command, Path.Combine(Environment.SystemDirectory, "wscript.exe"))) return false;
        return Path.GetDirectoryName(program) is { } around && ScriptLine().Match(Text(exec, "Arguments")) is { Success: true } line
            && Same(Full(line.Groups["script"].Value), Path.Combine(around, "automation", "Start-AtLogon.vbs"));
    }

    static string Full(string path) => Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace('/', '\\');
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static string[] Me()
    {
        using var user = WindowsIdentity.GetCurrent();
        return [user.User.Value, user.Name, user.Name[(user.Name.IndexOf('\\') + 1)..]];
    }
}
