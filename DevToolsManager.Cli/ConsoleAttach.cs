using System.Runtime.InteropServices;

namespace DevToolsManager.Cli;

/// <summary>
/// The Windows build is a GUI-subsystem executable (no console window when double-clicked).
/// For headless commands started from a terminal, attach to the parent console so output is
/// visible. When stdout is redirected (pipes, files, CI), the inherited handles already work.
/// </summary>
public static partial class ConsoleAttach
{
    private const int AttachParentProcess = -1;
    private const int StdOutputHandle = -11;

    public static void EnsureConsole()
    {
        if (!OperatingSystem.IsWindows() || GetStdHandle(StdOutputHandle) != IntPtr.Zero)
        {
            return;
        }

        if (AttachConsole(AttachParentProcess))
        {
            // Re-open the standard streams on the newly attached console.
            var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            var stderr = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Console.WriteLine();
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GetStdHandle(int handle);
}
