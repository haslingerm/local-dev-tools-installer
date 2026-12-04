namespace DevToolsManager.Core.Util;

/// <summary>Processes whose executable lies below a directory (an install location).</summary>
public static class RunningProcesses
{
    /// <summary>The processes started from below <paramref name="dir" /> (not this one); the caller disposes them.</summary>
    public static List<System.Diagnostics.Process> Inside(string dir)
    {
        var result = new List<System.Diagnostics.Process>();
        var self = Environment.ProcessId;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            string? path = null;
            try
            {
                path = process.Id == self ? null : process.MainModule?.FileName;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                           or NotSupportedException or UnauthorizedAccessException)
            {
                // other users' / protected processes
            }

            if (path is not null && PathSafety.IsInsideRoot(dir, path))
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
