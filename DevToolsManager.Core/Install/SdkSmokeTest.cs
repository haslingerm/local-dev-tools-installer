using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

public sealed class SdkSmokeTest
{
    private readonly IProcessRunner _runner;

    public SdkSmokeTest(IProcessRunner runner) => _runner = runner;

    public async ValueTask<SmokeTestResult> TestInstallAsync(
        string installDir,
        string expectedVersion,
        CancellationToken ct = default)
    {
        var dotnetExe = Path.Combine(installDir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (!File.Exists(dotnetExe))
        {
            return new SmokeTestFailed($"dotnet executable not found at {dotnetExe}");
        }

        var result = await _runner.RunAsync(dotnetExe, ["--info"], 30, ct);
        if (!result.Success)
        {
            return new SmokeTestFailed(
                $"dotnet --info failed (exit {result.ExitCode}):\n{result.Stdout}\n{result.Stderr}");
        }

        var output = result.Stdout;
        if (!output.Contains(expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            return new SmokeTestFailed($"Version mismatch. Expected {expectedVersion} in output:\n{output}");
        }

        // dotnet reports its real (symlink-resolved) base path, so also accept the resolved
        // form when e.g. ~/.local/share is a symlink.
        if (!output.Contains(installDir, PathSafety.PathComparison) &&
            !output.Contains(PathSafety.ResolveRealPath(installDir), PathSafety.PathComparison))
        {
            return new SmokeTestFailed($"Base Path not inside expected dir {installDir}:\n{output}");
        }

        return new SmokeTestPassed(output);
    }
}
