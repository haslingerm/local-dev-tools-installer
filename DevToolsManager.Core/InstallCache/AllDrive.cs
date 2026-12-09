using System.Text.RegularExpressions;
using DevToolsManager.Core.Platform;

namespace DevToolsManager.Core.InstallCache;

/// <summary>
/// The class's shared network drive ("all drive"), on which an install cache can be placed. Its
/// share name derives from the user name (<c>testl12</c> → <c>testlall</c>); where it is mounted
/// differs between Windows and Linux. All rules are in this class and can be overridden with
/// environment variables, the install cache location also per run (<c>--install-cache</c>).
/// </summary>
public static partial class AllDrive
{
    /// <summary>The install cache directory on the all drive.</summary>
    public const string CacheDirName = "_install-cache";

    /// <summary>Overrides the all drive's root directory (where <see cref="CacheDirName" /> is looked for).</summary>
    public const string RootVariable = "DEVTOOLS_MANAGER_ALL_DRIVE";

    /// <summary>
    /// Locations tried for the all drive, in order; the first existing one is used.
    /// Placeholders: <c>{share}</c> (<see cref="ShareName" />), <c>{user}</c>, <c>{home}</c>.
    /// Besides these, a mounted network share whose name is <c>{share}</c> is found wherever it is
    /// mounted (Windows: a mapped drive letter; Linux: a CIFS / NFS mount or a GNOME (gvfs) mount).
    /// </summary>
    // TODO(school infrastructure): replace with the real mount points once confirmed.
    public static readonly IReadOnlyList<string> LinuxLocations = ["/mnt/{share}", "/media/{share}", "{home}/{share}"];

    /// <inheritdoc cref="LinuxLocations" />
    // TODO(school infrastructure): e.g. a UNC path like \\server\{share} once confirmed.
    public static readonly IReadOnlyList<string> WindowsLocations = [];

    /// <summary>The share name for a user: the user name without its trailing digits, plus "all".</summary>
    public static string ShareName(string userName) => TrailingDigitsRegex().Replace(userName.Trim(), "") + "all";

    /// <summary>The configured locations with the placeholders filled in.</summary>
    public static IReadOnlyList<string> CandidateLocations(string userName, string home) =>
        (OperatingSystem.IsWindows() ? WindowsLocations : LinuxLocations)
        .Select(template => template
            .Replace("{share}", ShareName(userName), StringComparison.Ordinal)
            .Replace("{user}", userName, StringComparison.Ordinal)
            .Replace("{home}", home, StringComparison.Ordinal))
        .ToList();

    /// <summary>
    /// The all drive's root directory: <see cref="RootVariable" />, else the first existing
    /// configured location, else a mounted share of that name. <c>null</c> when none is found.
    /// </summary>
    public static string? FindRoot(Func<string, string?> getEnv)
    {
        if (getEnv(RootVariable) is { Length: > 0 } configured)
        {
            return configured;
        }

        var user = Environment.UserName;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var candidate in CandidateLocations(user, home))
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        var share = ShareName(user);
        if (OperatingSystem.IsWindows())
        {
            return FindMappedDrive(share);
        }

        return OperatingSystem.IsLinux() ? FindLinuxMount(share, ReadMounts(), GvfsMounts()) : null;
    }

    /// <summary>A drive letter mapped to <c>\\server\{share}</c> (any server).</summary>
    private static string? FindMappedDrive(string share)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
        {
            var letter = drive.Name.TrimEnd('\\');
            if (WindowsNative.MappedDriveRemoteName(letter) is { } unc && LastSegmentIs(unc, share))
            {
                return drive.RootDirectory.FullName;
            }
        }

        return null;
    }

    /// <summary>
    /// A mount of the share: a CIFS / NFS mount whose source ends with <c>/{share}</c> (from
    /// <c>/proc/mounts</c> lines), or a gvfs mount directory named <c>smb-share:...,share={share}</c>.
    /// </summary>
    internal static string? FindLinuxMount(string share, IEnumerable<string> mountLines, IEnumerable<string> gvfsDirs)
    {
        foreach (var line in mountLines)
        {
            var fields = line.Split(' ');
            if (fields.Length >= 3 && fields[2] is "cifs" or "smb3" or "nfs" or "nfs4" &&
                LastSegmentIs(Unescape(fields[0]), share))
            {
                return Unescape(fields[1]);
            }
        }

        return gvfsDirs.FirstOrDefault(dir => Path.GetFileName(dir).Split(',')
            .Any(part => part.Equals($"share={share}", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool LastSegmentIs(string path, string share) =>
        path.TrimEnd('/', '\\').Split('/', '\\').LastOrDefault()?.Equals(share, StringComparison.OrdinalIgnoreCase) == true;

    // /proc/mounts escapes spaces and a few other characters as octal (\040).
    private static string Unescape(string field) =>
        OctalEscapeRegex().Replace(field, m => ((char)Convert.ToInt32(m.Value[1..], 8)).ToString());

    private static IEnumerable<string> ReadMounts()
    {
        try
        {
            return File.ReadAllLines("/proc/mounts");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> GvfsMounts()
    {
        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var gvfs = runtimeDir is { Length: > 0 } ? Path.Combine(runtimeDir, "gvfs") : null;
        try
        {
            return gvfs is not null && Directory.Exists(gvfs) ? Directory.GetDirectories(gvfs) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"\d+$")]
    private static partial Regex TrailingDigitsRegex();

    [GeneratedRegex(@"\\[0-7]{3}")]
    private static partial Regex OctalEscapeRegex();
}
