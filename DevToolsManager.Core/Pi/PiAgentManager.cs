using System.Text.RegularExpressions;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Process;

namespace DevToolsManager.Core.Pi;

/// <summary>
/// Installs the pi coding agent (<see href="https://pi.dev" />, npm package
/// <c>@mariozechner/pi-coding-agent</c>) as a global npm package (see <see cref="NpmGlobalPackages" />)
/// and smoke-tests it.
/// </summary>
public sealed partial class PiAgentManager
{
    public const string PackageName = "@mariozechner/pi-coding-agent";

    private readonly NpmGlobalPackages _npm;
    private readonly IProcessRunner _runner;

    public PiAgentManager(NpmGlobalPackages npm, IProcessRunner runner)
    {
        _npm = npm;
        _runner = runner;
    }

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex NpmVersionRegex();

    /// <summary>npm's global prefix used for pi (and other global packages).</summary>
    public string NpmPrefix => _npm.Prefix;

    /// <summary>Directory holding the <c>pi</c> launcher; put on the user's PATH.</summary>
    public string BinDir => _npm.BinDir;

    public static bool IsValidVersion(string version) => NpmVersionRegex().IsMatch(version);

    /// <summary>Whether the managed Node.js (needed for npm) is installed.</summary>
    public bool HasNode => _npm.MissingToolchain is null;

    /// <summary>Version from the installed package's package.json, or <c>null</c>.</summary>
    public string? InstalledVersion() => _npm.InstalledVersion(PackageName);

    /// <summary>Asks the registry (via npm) for the version a spec resolves to: "latest", "0.73" or "0.73.1".</summary>
    public Task<string> ResolveVersionAsync(string spec, CancellationToken ct = default) =>
        _npm.ResolveVersionAsync(PackageName, spec, ct);

    /// <summary>Installs the exact <paramref name="version" /> and puts the launcher dir on PATH.</summary>
    public async Task InstallAsync(string version, CancellationToken ct = default)
    {
        if (!IsValidVersion(version))
        {
            throw new ArgumentException($"Invalid pi version '{version}'.", nameof(version));
        }

        await _npm.InstallAsync(PackageName, version, ct);

        // Smoke test: the CLI starts and reports its version (pi prints it to stderr).
        var node = _npm.RequireNode();
        var cli = Path.Combine(_npm.PackageDir(PackageName), "dist", "cli.js");
        var check = await _runner.RunAsync(node.NodeExecutable, [cli, "--version"], 60, ct);
        if (!check.Success || !$"{check.Stdout}\n{check.Stderr}".Contains(version, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"pi --version failed (exit {check.ExitCode}): {check.Stdout} {check.Stderr}");
        }
    }

    /// <summary>Idempotently puts the npm prefix's bin dir (holding <c>pi</c>) on the user's PATH.</summary>
    public Task EnsureOnPathAsync(CancellationToken ct = default) => _npm.EnsureOnPathAsync(ct);
}
