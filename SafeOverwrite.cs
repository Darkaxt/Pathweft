using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FileExplorer;

/// TRANSFER-20 (docs/TRANSFERS.md): the new file is made beside the old one and takes its place in one step.
internal static class SafeOverwrite
{
    internal static string Beside(string target)
    {
        string dir = Path.GetDirectoryName(target);
        while (true)
        {
            string name = Path.Combine(dir, $"~{Guid.NewGuid().ToString("N")[..12]}.pathweft-part");
            if (!File.Exists(name) && !Directory.Exists(name)) return name;
        }
    }

    internal static void Replace(string made, string target)
    {
        KeepPermissions(target, made);
        if (!MoveFileEx(TransferFile.Long(made), TransferFile.Long(target), 1 /* REPLACE_EXISTING */)) throw TransferFile.Error(target, Marshal.GetLastWin32Error());
    }

    /// Permissions somebody set on the old file itself; inherited ones the new file has from its folder.
    static void KeepPermissions(string from, string to)
    {
        FileSecurity own, given;
        try
        {
            own = new FileInfo(from).GetAccessControl(AccessControlSections.Access);
            if (!own.AreAccessRulesProtected && own.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count == 0) return;
            given = new FileInfo(to).GetAccessControl(AccessControlSections.Access);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException) { return; } // a file system without permissions
        // Samba gives every file explicit entries of its own, the same for both; setting them may be refused there
        if (own.GetSecurityDescriptorSddlForm(AccessControlSections.Access) == given.GetSecurityDescriptorSddlForm(AccessControlSections.Access)) return;
        var copy = new FileSecurity();
        copy.SetSecurityDescriptorBinaryForm(own.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
        try { new FileInfo(to).SetAccessControl(copy); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException) { throw new IOException("The existing file's own permissions can't be given to the new one; the existing file was kept: " + from, ex); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string source, string destination, uint flags);
}
