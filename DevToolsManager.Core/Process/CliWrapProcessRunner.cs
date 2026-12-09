using CliWrap;
using CliWrap.Buffered;

namespace DevToolsManager.Core.Process;

public sealed class CliWrapProcessRunner : IProcessRunner
{
    public Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> args,
        int timeoutSeconds = 30,
        CancellationToken ct = default,
        string? workingDirectory = null)
    {
        var command = Cli.Wrap(executable).WithArguments(args);
        if (workingDirectory is not null)
        {
            command = command.WithWorkingDirectory(workingDirectory);
        }

        return RunBufferedAsync(command, timeoutSeconds, ct);
    }

    public Task<ProcessResult> RunRawAsync(
        string executable,
        string arguments,
        int timeoutSeconds = 30,
        CancellationToken ct = default) =>
        // string overload: passed through without escaping
        RunBufferedAsync(Cli.Wrap(executable).WithArguments(arguments), timeoutSeconds, ct);

    private static async Task<ProcessResult> RunBufferedAsync(Command command, int timeoutSeconds, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            var result = await command
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(cts.Token);

            return new ProcessResult(result.ExitCode, result.StandardOutput.Trim(), result.StandardError.Trim());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProcessResult(-1, "", $"Process timed out after {timeoutSeconds}s");
        }
    }

    /// <summary>
    /// Starts a GUI application detached from this process: its standard streams are inherited
    /// (not pipes back to us), and it is not tied to a cancellation token. A pipe-based launch kept
    /// the application's stdout / stderr connected to this process, so once this program was closed
    /// the next write hit a closed pipe (EPIPE / SIGPIPE) — enough to take down e.g. VS Code — and
    /// cancelling the token killed the application.
    /// </summary>
    public Task LaunchAsync(
        string executable,
        IEnumerable<string> args,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var start = new System.Diagnostics.ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? "",
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = System.Diagnostics.Process.Start(start)
                            ?? throw new InvalidOperationException($"Could not start '{executable}'.");

        return Task.CompletedTask;
    }
}
