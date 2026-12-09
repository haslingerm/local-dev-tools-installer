namespace DevToolsManager.Core.Util;

/// <summary>Processes whose executable lies below a directory (an install location).</summary>
public static class RunningProcesses
{
    /// <summary>The processes started from below <paramref name="dir" /> (not this one); the caller disposes them.</summary>
    public static List<System.Diagnostics.Process> Inside(string dir)
    {
        var result = new List<System.Diagnostics.Process>();
        var self = Environment.ProcessId;
        // Executable paths are reported with links resolved: also match the resolved directory
        // (e.g. when ~/.local/share is a symlink).
        var realDir = PathSafety.ResolveRealPath(dir);
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            var path = process.Id == self ? null : ExecutablePath(process);
            if (path is not null && (PathSafety.IsInsideRoot(dir, path) || PathSafety.IsInsideRoot(realDir, path)))
            {
                result.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static string? ExecutablePath(System.Diagnostics.Process process)
    {
        try
        {
            // Linux: one readlink instead of MainModule, which parses the whole module map of every
            // process on the system.
            return OperatingSystem.IsLinux()
                ? new FileInfo($"/proc/{process.Id}/exe").LinkTarget
                : process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                       or NotSupportedException or UnauthorizedAccessException or IOException)
        {
            return null; // other users' / protected / exited processes
        }
    }

    /// <summary>"name (pid), ..." of the processes running from below <paramref name="dir" />, or <c>null</c>.</summary>
    public static string? Describe(string dir)
    {
        var running = Inside(dir);
        try
        {
            return running.Count == 0
                ? null
                : string.Join(", ", running.Select(p => $"{p.ProcessName} ({p.Id})").Distinct());
        }
        finally
        {
            foreach (var process in running)
            {
                process.Dispose();
            }
        }
    }
}
