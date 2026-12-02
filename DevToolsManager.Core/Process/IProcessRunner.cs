namespace DevToolsManager.Core.Process;

public interface IProcessRunner
{
    public ValueTask<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> args,
        int timeoutSeconds = 30,
        CancellationToken ct = default);

    /// <summary>
    /// Runs <paramref name="executable"/> with an already-formatted command line that is passed
    /// through verbatim. Needed for <c>cmd.exe</c>, whose quoting rules differ from the C runtime
    /// escaping applied to argument lists. Callers are responsible for safe quoting.
    /// </summary>
    public ValueTask<ProcessResult> RunRawAsync(
        string executable,
        string arguments,
        int timeoutSeconds = 30,
        CancellationToken ct = default);

    /// <summary>
    /// Starts <paramref name="executable"/> without waiting for it to exit.
    /// Suitable for launching GUI applications that should remain running after this call returns.
    /// </summary>
    public ValueTask LaunchAsync(
        string executable,
        IEnumerable<string> args,
        CancellationToken ct = default);
}
