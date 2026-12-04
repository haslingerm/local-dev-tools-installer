namespace DevToolsManager.Core.Platform;

/// <summary>
/// A copy of this program in <c>&lt;data dir&gt;/bin</c>, which the application menu / Start Menu
/// entries run: the downloaded executable may be moved or deleted (it usually sits in Downloads).
/// Only for the published single-file build; development builds (a DevToolsManager.dll next to
/// the executable) get <c>null</c>.
/// </summary>
public static class LauncherCopy
{
    public static string FileName => OperatingSystem.IsWindows() ? "DevToolsManager.exe" : "DevToolsManager";

    public static string PathIn(string dataDir) => Path.Combine(dataDir, "bin", FileName);

    /// <summary>Whether this process is the published single-file executable.</summary>
    public static bool IsPublishedBuild(out string self)
    {
        self = Environment.ProcessPath ?? "";

        return self.Length > 0 &&
               string.Equals(Path.GetFileName(self), FileName, OperatingSystem.IsWindows()
                   ? StringComparison.OrdinalIgnoreCase
                   : StringComparison.Ordinal) &&
               !File.Exists(Path.Combine(Path.GetDirectoryName(self)!, "DevToolsManager.dll"));
    }

    /// <summary>Creates or refreshes the copy; returns its path, or <c>null</c> if there is none.</summary>
    public static string? Ensure(string dataDir)
    {
        if (!IsPublishedBuild(out var self))
        {
            return null;
        }

        var copy = PathIn(dataDir);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(copy), comparison))
        {
            return copy;
        }

        try
        {
            var source = new FileInfo(self);
            var target = new FileInfo(copy);
            if (target.Exists && target.Length == source.Length && target.LastWriteTimeUtc == source.LastWriteTimeUtc)
            {
                return copy;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            var temp = copy + ".new";
            File.Copy(self, temp, overwrite: true);
            File.SetLastWriteTimeUtc(temp, source.LastWriteTimeUtc);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            if (target.Exists && OperatingSystem.IsWindows())
            {
                // A running executable cannot be overwritten on Windows, but it can be renamed.
                var old = copy + ".old";
                File.Delete(old);
                File.Move(copy, old);
            }

            File.Move(temp, copy, overwrite: true); // Linux: replacing a running binary is fine
            TryDelete(copy + ".old");

            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return File.Exists(copy) ? copy : null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // still running; removed next time
        }
    }
}
