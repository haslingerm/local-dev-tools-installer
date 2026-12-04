using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DevToolsManager.Core.Platform;

/// <summary>
/// Picks the Windows data directory. User profiles are often small (quotas, roaming profiles),
/// so the default is <c>%SystemDrive%\DevTools\&lt;user name&gt;</c>, which a standard user can
/// create. Several users may share a computer, and every user's PATH points into their own
/// folder, so nobody else may be able to change it:
/// <list type="bullet">
/// <item><c>DevTools</c> is created with an ACL that lets users only add folders: no non-admin —
/// not even its creator — can rename, delete or re-permission it.</item>
/// <item>each user's folder is created with an ACL for that user, SYSTEM and Administrators only.</item>
/// </list>
/// When an existing folder does not meet that (made by someone else, or writable by other users),
/// the user profile (<c>%LOCALAPPDATA%\DevToolsManager</c>) is used instead, with a note.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsDataLocation
{
    public const string SharedFolderName = "DevTools";

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier AuthenticatedUsers = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary>Rights that let someone replace a folder or its contents.</summary>
    private const FileSystemRights TakeoverRights =
        FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private const int GenericAll = 0x10000000;
    private const int GenericWrite = 0x40000000;

    /// <summary>The data directory used by versions up to 0.11 (inside the user profile).</summary>
    public static string ProfileDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevToolsManager");

    public static string SharedRoot => Path.Combine(
        (Environment.GetEnvironmentVariable("SystemDrive") is { Length: > 0 } drive ? drive : "C:") + "\\",
        SharedFolderName);

    public static DataLocation Resolve()
    {
        if (DataLocation.FromOverride() is { } custom)
        {
            return custom;
        }

        // Keep an existing installation working: its PATH entries, junctions and shortcuts
        // all point into the profile.
        if (File.Exists(Path.Combine(ProfileDataDir, "state.json")))
        {
            return new DataLocation(ProfileDataDir,
                "in your user profile, because earlier versions installed there. To move out of the profile, " +
                $"remove this folder (close all tools first) and install again: new installations go to {SharedRoot}\\<user>.");
        }

        try
        {
            return new DataLocation(PrepareUserDirectory());
        }
        catch (SystemException ex) // I/O, access, identity and ACL errors alike: fall back to the profile
        {
            return new DataLocation(ProfileDataDir,
                $"in your user profile, because {SharedRoot} cannot be used: {ex.Message}");
        }
    }

    private static string PrepareUserDirectory()
    {
        var user = WindowsIdentity.GetCurrent().User
                   ?? throw new InvalidOperationException("the current user has no security identifier");

        var shared = new DirectoryInfo(SharedRoot);
        if (!shared.Exists)
        {
            shared.Create(SharedFolderSecurity());
            shared.Refresh();
        }

        if (!IsSafeSharedFolder(shared, user, out var sharedProblem))
        {
            throw new InvalidOperationException(sharedProblem);
        }

        var mine = new DirectoryInfo(Path.Combine(shared.FullName, UserFolderName()));
        if (!mine.Exists)
        {
            mine.Create(UserFolderSecurity(user));
            mine.Refresh();
        }

        if (!IsSafeUserFolder(mine, user, out var problem))
        {
            throw new InvalidOperationException(problem);
        }

        return mine.FullName;
    }

    private static string UserFolderName()
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(Environment.UserName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');

        return name.Length == 0 ? "user" : name;
    }

    /// <summary>Admins: everything. Users: list it and add their own folder, nothing more.</summary>
    private static DirectorySecurity SharedFolderSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(FullControl(LocalSystem));
        security.AddAccessRule(FullControl(Administrators));
        security.AddAccessRule(new FileSystemAccessRule(
            AuthenticatedUsers, FileSystemRights.ReadAndExecute | FileSystemRights.CreateDirectories,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        // Without this ACE the creator, as owner, could still change the permissions.
        security.AddAccessRule(new FileSystemAccessRule(
            OwnerRights, FileSystemRights.ReadAndExecute,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));

        return security;
    }

    private static DirectorySecurity UserFolderSecurity(SecurityIdentifier user)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(FullControl(LocalSystem));
        security.AddAccessRule(FullControl(Administrators));
        security.AddAccessRule(FullControl(user));

        return security;
    }

    private static FileSystemAccessRule FullControl(SecurityIdentifier sid) => new(
        sid, FileSystemRights.FullControl,
        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
        PropagationFlags.None, AccessControlType.Allow);

    /// <summary>No one but admins (and the current user) may rename, delete or re-permission it.</summary>
    private static bool IsSafeSharedFolder(DirectoryInfo dir, SecurityIdentifier user, out string problem)
    {
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            problem = $"{dir.FullName} is a link";
            return false;
        }

        var security = dir.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var rules = AllowRules(security);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        // An OWNER RIGHTS entry replaces the owner's implicit right to change the permissions.
        var ownerRestricted = rules.Any(r => r.IdentityReference.Equals(OwnerRights));
        if (owner is null || (!IsTrusted(owner, user) && !ownerRestricted))
        {
            problem = $"{dir.FullName} belongs to another user ({Describe(owner)})";
            return false;
        }

        foreach (var rule in rules)
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (!IsTrusted(sid, user) && GrantsAny(rule, TakeoverRights))
            {
                problem = $"{dir.FullName} can be changed by {Describe(sid)}";
                return false;
            }
        }

        problem = "";
        return true;
    }

    /// <summary>
    /// Owned by the current user (or an admin) and writable by no one else. A folder the user owns
    /// gets its ACL reset — e.g. one created by hand, which inherited write access for all users.
    /// </summary>
    private static bool IsSafeUserFolder(DirectoryInfo dir, SecurityIdentifier user, out string problem)
    {
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            problem = $"{dir.FullName} is a link";
            return false;
        }

        var security = dir.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || !IsTrusted(owner, user))
        {
            problem = $"{dir.FullName} belongs to another user ({Describe(owner)})";
            return false;
        }

        const FileSystemRights ReadOnly = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        var foreignWriter = AllowRules(security)
            .FirstOrDefault(r => !IsTrusted((SecurityIdentifier)r.IdentityReference, user) &&
                                 (((int)r.FileSystemRights & ~(int)ReadOnly) != 0));
        if (foreignWriter is null)
        {
            problem = "";
            return true;
        }

        if (!owner.Equals(user))
        {
            problem = $"{dir.FullName} can be changed by {Describe(foreignWriter.IdentityReference as SecurityIdentifier)}";
            return false;
        }

        dir.SetAccessControl(UserFolderSecurity(user));
        problem = "";
        return true;
    }

    /// <summary>Allow entries that apply to the folder itself (inherit-only ones do not).</summary>
    private static List<FileSystemAccessRule> AllowRules(DirectorySecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow &&
                        !r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) &&
                        !r.IdentityReference.Equals(CreatorOwner))
            .ToList();

    private static bool GrantsAny(FileSystemAccessRule rule, FileSystemRights rights)
    {
        var mask = (int)rule.FileSystemRights;

        return (mask & (int)rights) != 0 || (mask & (GenericAll | GenericWrite)) != 0;
    }

    private static bool IsTrusted(SecurityIdentifier sid, SecurityIdentifier user) =>
        sid.Equals(user) || sid.Equals(LocalSystem) || sid.Equals(Administrators) || sid.Equals(TrustedInstaller);

    private static string Describe(SecurityIdentifier? sid)
    {
        if (sid is null)
        {
            return "unknown";
        }

        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return sid.Value;
        }
    }
}
