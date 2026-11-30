using System.Security.AccessControl;
using System.Security.Principal;
using Serilog;

namespace NetEngineerPro.Infrastructure;

/// <summary>
/// Restricts the shared data folder (database, protected credentials, backups) to SYSTEM, Administrators and local Users with modify
/// rights; inherited Everyone/Authenticated-Users entries from other locations are removed. Only applied on Windows by the service.
/// </summary>
public static class DataFolderSecurity
{
    public static void Apply(string folder)
    {
        if (!OperatingSystem.IsWindows() || AppPaths.IsPortable) return;
        try
        {
            var di = new DirectoryInfo(folder);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch (Exception e) { Log.Warning(e, "Could not apply ACL to {Folder}", folder); }
    }
}
