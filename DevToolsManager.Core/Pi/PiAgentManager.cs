using System.Text.Json;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;

namespace DevToolsManager.Core.Pi;

/// <summary>
/// Installs the pi coding agent (<see href="https://pi.dev" />, npm package
/// <c>@mariozechner/pi-coding-agent</c>) with the managed Node.js. Global npm packages go to a
/// version-independent prefix below the data dir (its bin dir is put on PATH), so pi survives
/// Node.js version switches.
/// </summary>
public sealed partial class PiAgentManager
{
    public const string PackageName = "@mariozechner/pi-coding-agent";

    private const int NpmTimeoutSeconds = 900;

    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;

    public PiAgentManager(IPlatformIntegration platform, IProcessRunner runner)
    {
        _platform = platform;
        _runner = runner;
    }

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex NpmVersionRegex();

    /// <summary>npm's global prefix used for pi (and any other global packages it installs).</summary>
    public string NpmPrefix => Path.Combine(_platform.DataDir, "npm-global");

    /// <summary>Directory holding the <c>pi</c> launcher; put on the user's PATH.</summary>
    public string BinDir => OperatingSystem.IsWindows() ? NpmPrefix : Path.Combine(NpmPrefix, "bin");

    private string PackageDir => OperatingSystem.IsWindows()
        ? Path.Combine(NpmPrefix, "node_modules", "@mariozechner", "pi-coding-agent")
        : Path.Combine(NpmPrefix, "lib", "node_modules", "@mariozechner", "pi-coding-agent");

    public static bool IsValidVersion(string version) => NpmVersionRegex().IsMatch(version);

    /// <summary>Whether the managed Node.js (needed for npm) is installed.</summary>
    public bool HasNode => NodeToolchain.FindManaged(_platform) is not null;

    /// <summary>Version from the installed package's package.json, or <c>null</c>.</summary>
    public string? InstalledVersion()
    {
        var packageJson = Path.Combine(PackageDir, "package.json");
        if (!File.Exists(packageJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));

            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Asks the registry (via npm) for the version a spec resolves to: "latest", "0.73" or "0.73.1".</summary>
    public async Task<string> ResolveVersionAsync(string spec, CancellationToken ct = default)
    {
        var node = RequireNode();
        var result = await _runner.RunAsync(
            node.NodeExecutable,
            [node.NpmCli, "view", $"{PackageName}@{spec}", "version", "--json"],
            120, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException($"npm view failed (exit {result.ExitCode}): {result.Stderr}");
        }

        // A range can match several versions: npm then prints a JSON array (ascending).
        using var doc = JsonDocument.Parse(result.Stdout);
        var version = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().LastOrDefault().GetString()
            : doc.RootElement.GetString();

        return version is not null && IsValidVersion(version)
            ? version
            : throw new InvalidOperationException($"No {PackageName} version matches '{spec}'.");
    }

    /// <summary>Installs the exact <paramref name="version" /> and puts the launcher dir on PATH.</summary>
    public async Task InstallAsync(string version, CancellationToken ct = default)
    {
        if (!IsValidVersion(version))
        {
            throw new ArgumentException($"Invalid pi version '{version}'.", nameof(version));
        }

        var node = RequireNode();
        Directory.CreateDirectory(NpmPrefix);
        EnsureNodeOnProcessPath(node);

        var result = await _runner.RunAsync(
            node.NodeExecutable,
            [node.NpmCli, "install", "--global", "--prefix", NpmPrefix, "--no-fund", "--no-audit",
             $"{PackageName}@{version}"],
            NpmTimeoutSeconds, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"npm install failed (exit {result.ExitCode}): {(string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr)}");
        }

        var installed = InstalledVersion();
        if (installed != version)
        {
            throw new InvalidOperationException($"pi {version} was not found after npm install (found '{installed}').");
        }

        // Smoke test: the CLI starts and reports its version (pi prints it to stderr).
        var cli = Path.Combine(PackageDir, "dist", "cli.js");
        var check = await _runner.RunAsync(node.NodeExecutable, [cli, "--version"], 60, ct);
        if (!check.Success || !$"{check.Stdout}\n{check.Stderr}".Contains(version, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"pi --version failed (exit {check.ExitCode}): {check.Stdout} {check.Stderr}");
        }

        await EnsureOnPathAsync(ct);
    }

    /// <summary>Idempotently puts the npm prefix's bin dir (holding <c>pi</c>) on the user's PATH.</summary>
    public ValueTask EnsureOnPathAsync(CancellationToken ct = default) =>
        _platform.EnsureUserPathEntryAsync("npm-global", BinDir, ct);

    /// <summary>
    /// npm lifecycle scripts and the pi shim run "node" from PATH. A desktop session may not have
    /// the rc-file PATH, so put the managed Node.js first in this process (children inherit it).
    /// </summary>
    private static void EnsureNodeOnProcessPath(NodeToolchain node)
    {
        var nodeDir = Path.GetDirectoryName(node.NodeExecutable)!;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!Util.PathSafety.PathListContains(path, nodeDir, Path.PathSeparator))
        {
            Environment.SetEnvironmentVariable("PATH", path.Length == 0 ? nodeDir : $"{nodeDir}{Path.PathSeparator}{path}");
        }
    }

    private NodeToolchain RequireNode() =>
        NodeToolchain.FindManaged(_platform)
        ?? throw new InvalidOperationException(
            "pi needs Node.js: install it first (Node.js tab, or 'setup --node').");
}
