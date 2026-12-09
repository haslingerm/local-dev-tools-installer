using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Packages;

/// <summary>
/// .NET tools (dotnet-ef, dotnet-outdated-tool, ...) installed with <c>dotnet tool install
/// --tool-path</c> into a directory below the data dir — not <c>dotnet tool install -g</c>, whose
/// <c>~/.dotnet/tools</c> lives in the user profile. Uses the managed .NET SDK when there is one,
/// otherwise a <c>dotnet</c> on PATH. Versions are resolved against nuget.org.
/// </summary>
public sealed partial class DotnetToolPackages : IGlobalPackageManager
{
    private const string FlatContainer = "https://api.nuget.org/v3-flatcontainer/";
    private const int DotnetTimeoutSeconds = 600;

    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;

    public DotnetToolPackages(IPlatformIntegration platform, IProcessRunner runner, HttpClient http)
    {
        _platform = platform;
        _runner = runner;
        _http = http;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^\d+(?:\.\d+){1,3}(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex ExactVersionRegex();

    public PackageKind Kind => PackageKind.DotnetTool;

    public string DisplayKind => ".NET tool";

    public string BinDir => Path.Combine(_platform.DataDir, "dotnet-tools");

    private string StoreDir => Path.Combine(BinDir, ".store");

    public string? MissingToolchain => FindDotnet() is null ? ".NET SDK is not installed (install it first: 'dotnet' / --dotnet)" : null;

    public bool IsValidId(string id) => IdRegex().IsMatch(id) && !id.Contains("..", StringComparison.Ordinal);

    public async Task<string> ResolveVersionAsync(string id, string spec, CancellationToken ct = default)
    {
        RequireValidId(id);
        var versions = await FetchVersionsAsync(id, ct);

        return PickVersion(versions, spec)
               ?? throw new InvalidOperationException($"No {id} version on nuget.org matches '{spec}'.");
    }

    /// <summary>
    /// "latest": the newest stable version. An exact version (also a prerelease) if published.
    /// Otherwise a version line: <c>9</c> → newest stable 9.x.
    /// </summary>
    public static string? PickVersion(IReadOnlyList<string> versions, string spec)
    {
        var stable = versions.Where(v => !v.Contains('-', StringComparison.Ordinal)).ToList();
        if (spec.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            return stable.Max(VersionComparer.Instance);
        }

        return versions.FirstOrDefault(v => string.Equals(v, spec, StringComparison.OrdinalIgnoreCase))
               ?? stable.Where(v => v.StartsWith(spec + ".", StringComparison.OrdinalIgnoreCase))
                   .Max(VersionComparer.Instance);
    }

    private async Task<IReadOnlyList<string>> FetchVersionsAsync(string id, CancellationToken ct)
    {
        using var response = await _http.GetAsync($"{FlatContainer}{id.ToLowerInvariant()}/index.json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"There is no package '{id}' on nuget.org.");
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        return doc.RootElement.TryGetProperty("versions", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(v => v.GetString()).OfType<string>().ToList()
            : [];
    }

    public string? InstalledVersion(string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        var dir = Path.Combine(StoreDir, id.ToLowerInvariant());

        return Directory.Exists(dir)
            ? Directory.EnumerateDirectories(dir).Select(Path.GetFileName).OfType<string>()
                .Where(v => ExactVersionRegex().IsMatch(v))
                .Max(VersionComparer.Instance)
            : null;
    }

    public IReadOnlyList<InstalledPackage> ListInstalled() =>
        !Directory.Exists(StoreDir)
            ? []
            : Directory.EnumerateDirectories(StoreDir)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(IsValidId)
                .Select(id => InstalledVersion(id) is { } version ? new InstalledPackage(id, version) : null)
                .OfType<InstalledPackage>()
                .OrderBy(p => p.Id, StringComparer.Ordinal)
                .ToList();

    public async Task InstallAsync(string id, string version, CancellationToken ct = default)
    {
        RequireValidId(id);
        if (!ExactVersionRegex().IsMatch(version))
        {
            throw new ArgumentException($"Invalid version '{version}' for {id}.", nameof(version));
        }

        var dotnet = FindDotnet() ?? throw new InvalidOperationException(
            ".NET SDK is not installed: install it first (.NET page, 'dotnet' or --dotnet).");
        Directory.CreateDirectory(BinDir);

        // 'update' also installs a different version over an existing one (and can downgrade).
        var installed = InstalledVersion(id);
        List<string> args = installed is null
            ? ["tool", "install", id, "--tool-path", BinDir, "--version", version]
            : ["tool", "update", id, "--tool-path", BinDir, "--version", version, "--allow-downgrade"];
        // Run outside any project: a global.json / NuGet.config in the current directory would
        // otherwise pick the SDK and the package sources.
        var result = await _runner.RunAsync(dotnet, args, DotnetTimeoutSeconds, ct, workingDirectory: BinDir);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"dotnet tool {args[1]} {id} failed (exit {result.ExitCode}): " +
                (string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim());
        }

        var now = InstalledVersion(id);
        if (!string.Equals(now, version, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{id} {version} was not found after installing (found '{now}').");
        }

        await EnsureOnPathAsync(ct);
    }

    public Task EnsureOnPathAsync(CancellationToken ct = default) =>
        _platform.EnsureUserPathEntryAsync("dotnet-tools", BinDir, ct);

    /// <summary>The managed SDK's dotnet (active link), otherwise the first dotnet on PATH.</summary>
    private string? FindDotnet()
    {
        var exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        // The "no SDK selected" stub is called dotnet too; a real SDK has an sdk folder.
        var managed = Path.Combine(_platform.ActiveLinkPath, exe);
        if (File.Exists(managed) && Directory.Exists(Path.Combine(_platform.ActiveLinkPath, "sdk")))
        {
            return managed;
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(dir => Path.Combine(dir, exe))
            .FirstOrDefault(File.Exists);
    }

    private void RequireValidId(string id)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException($"Invalid .NET tool id '{id}'.", nameof(id));
        }
    }
}
