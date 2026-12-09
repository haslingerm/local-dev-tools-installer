using System.Text.RegularExpressions;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

public sealed class SdkSmokeTest
{
    private readonly IProcessRunner _runner;

    public SdkSmokeTest(IProcessRunner runner) => _runner = runner;

    public async Task<SmokeTestResult> TestInstallAsync(
        string installDir,
        string expectedVersion,
        CancellationToken ct = default)
    {
        var dotnetExe = Path.Combine(installDir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (!File.Exists(dotnetExe))
        {
            return new SmokeTestFailed($"dotnet executable not found at {dotnetExe}");
        }

        // Run inside the install: a global.json in the current directory would make dotnet look
        // for (or roll forward to) another SDK and fail or report the wrong one.
        var result = await _runner.RunAsync(dotnetExe, ["--info"], 30, ct, workingDirectory: installDir);
        if (!result.Success)
        {
            return new SmokeTestFailed(
                $"dotnet --info failed (exit {result.ExitCode}):\n{result.Stdout}\n{result.Stderr}");
        }

        var output = result.Stdout;
        if (!ContainsVersion(output, expectedVersion))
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

    /// <summary>
    /// Whether <paramref name="version"/> occurs as a whole token: a plain substring match let
    /// "11.0.10" pass for "11.0.100".
    /// </summary>
    internal static bool ContainsVersion(string output, string version) =>
        version.Length > 0 &&
        Regex.IsMatch(output, $@"(?<![\w.+-]){Regex.Escape(version)}(?![\w.+-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
