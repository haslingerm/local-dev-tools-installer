namespace DevToolsManager.Core.Process;

public interface IProcessRunner
{
    /// <param name="workingDirectory">
    /// Directory the process starts in; <c>null</c> inherits this process's. Matters for tools that
    /// read configuration from the current directory: <c>dotnet</c> honours a <c>global.json</c> /
    /// <c>NuGet.config</c> there, <c>npm</c> a project <c>.npmrc</c>.
    /// </param>
    public Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> args,
        int timeoutSeconds = 30,
        CancellationToken ct = default,
        string? workingDirectory = null);

    /// <summary>
    /// Runs <paramref name="executable"/> with an already-formatted command line that is passed
    /// through verbatim. Needed for <c>cmd.exe</c>, whose quoting rules differ from the C runtime
    /// escaping applied to argument lists. Callers are responsible for safe quoting.
    /// </summary>
    public Task<ProcessResult> RunRawAsync(
        string executable,
        string arguments,
        int timeoutSeconds = 30,
        CancellationToken ct = default);

    /// <summary>
    /// Starts <paramref name="executable"/> without waiting for it to exit.
    /// Suitable for launching GUI applications that should remain running after this call returns.
    /// </summary>
    public Task LaunchAsync(
        string executable,
        IEnumerable<string> args,
        CancellationToken ct = default);
}
