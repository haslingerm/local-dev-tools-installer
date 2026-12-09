using System.Text.Json;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Process;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Smoke test for installs below <c>ides/</c>. GUI apps are never executed — avoids the GUI
/// side-effects of <c>--version</c> on systems without DISPLAY/XAUTHORITY.
/// <list type="bullet">
/// <item>Node.js: <c>node --version</c> reports the expected version and the bundled npm runs.</item>
/// <item>JetBrains: <c>build.txt</c> at the IDE root matches the catalog build number.</item>
/// <item>VS Code: <c>resources/app/package.json</c> declares the expected version and the
/// launcher exists.</item>
/// </list>
/// </summary>
public sealed class IdeSmokeTest
{
    private readonly IProcessRunner _runner;

    public IdeSmokeTest(IProcessRunner runner) => _runner = runner;

    public Task<SmokeTestResult> TestInstallAsync(
        IdeRelease release,
        string ideRoot,
        CancellationToken ct = default) =>
        IdeProductInfo.Family(release.Product) switch
        {
            IdeFamily.JetBrains => TestJetBrainsAsync(ideRoot, release.Build, ct),
            IdeFamily.VsCode => TestVsCodeAsync(ideRoot, release, ct),
            IdeFamily.NodeJs => TestNodeAsync(ideRoot, release.Version, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(release), release.Product, null),
        };

    private static async Task<SmokeTestResult> TestJetBrainsAsync(
        string ideRoot,
        string expectedBuild,
        CancellationToken ct)
    {
        var path = Path.Combine(ideRoot, "build.txt");
        if (!File.Exists(path))
        {
            return new SmokeTestFailed($"build.txt not found at {path}");
        }

        var actual = (await File.ReadAllTextAsync(path, ct)).Trim();
        if (string.IsNullOrEmpty(actual))
        {
            return new SmokeTestFailed($"build.txt at {path} is empty.");
        }

        // The catalog's `build` field omits the product prefix (e.g. "261.23567.144"),
        // while build.txt in the archive includes it ("RD-261.23567.144").
        // Accept exactly the build, with or without a "XX-" product prefix — a plain substring
        // match let "261.23567.14" pass for "261.23567.144".
        // Unmatched sideloads have no expected build (""), which matches any build.txt.
        if (!MatchesBuild(actual, expectedBuild))
        {
            return new SmokeTestFailed(
                $"build.txt mismatch. Expected to contain '{expectedBuild}', got '{actual}'.");
        }

        return new SmokeTestPassed(actual);
    }

    internal static bool MatchesBuild(string actual, string expectedBuild) =>
        expectedBuild.Length == 0 ||
        actual.Equals(expectedBuild, StringComparison.OrdinalIgnoreCase) ||
        actual.EndsWith("-" + expectedBuild, StringComparison.OrdinalIgnoreCase);

    private static async Task<SmokeTestResult> TestVsCodeAsync(
        string ideRoot,
        IdeRelease release,
        CancellationToken ct)
    {
        var launcher = Path.Combine(ideRoot, IdeProductInfo.LauncherForCurrentOs(IdeProduct.VsCode));
        if (!File.Exists(launcher))
        {
            return new SmokeTestFailed($"VS Code launcher not found at {launcher}");
        }

        var packageJson = Path.Combine(ideRoot, IdeProductInfo.RootMarker(IdeProduct.VsCode));
        if (!File.Exists(packageJson))
        {
            return new SmokeTestFailed($"package.json not found at {packageJson}");
        }

        string? version;
        try
        {
            await using var stream = File.OpenRead(packageJson);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (JsonException ex)
        {
            return new SmokeTestFailed($"package.json at {packageJson} is invalid: {ex.Message}");
        }

        if (!string.Equals(version, release.Version, StringComparison.OrdinalIgnoreCase))
        {
            return new SmokeTestFailed(
                $"VS Code version mismatch. Expected '{release.Version}', package.json says '{version}'.");
        }

        return new SmokeTestPassed(release.Version);
    }

    private async Task<SmokeTestResult> TestNodeAsync(string root, string expectedVersion, CancellationToken ct)
    {
        var node = Path.Combine(root, IdeProductInfo.RootMarker(IdeProduct.NodeJs));
        if (!File.Exists(node))
        {
            return new SmokeTestFailed($"node executable not found at {node}");
        }

        var version = await _runner.RunAsync(node, ["--version"], 30, ct);
        if (!version.Success || version.Stdout.Trim() != $"v{expectedVersion}")
        {
            return new SmokeTestFailed(
                $"node --version: expected v{expectedVersion}, got exit {version.ExitCode}: {version.Stdout} {version.Stderr}");
        }

        // Run npm through node directly: the npm/npx shims rely on PATH, which does not
        // contain the staging dir.
        var npmCli = OperatingSystem.IsWindows()
            ? Path.Combine(root, "node_modules", "npm", "bin", "npm-cli.js")
            : Path.Combine(root, "lib", "node_modules", "npm", "bin", "npm-cli.js");
        if (!File.Exists(npmCli))
        {
            return new SmokeTestFailed($"bundled npm not found at {npmCli}");
        }

        var npm = await _runner.RunAsync(node, [npmCli, "--version"], 60, ct);
        if (!npm.Success)
        {
            return new SmokeTestFailed($"npm --version failed (exit {npm.ExitCode}): {npm.Stderr}");
        }

        return new SmokeTestPassed($"node {version.Stdout.Trim()}, npm {npm.Stdout.Trim()}");
    }
}
