using System.Text.Json;
using System.Text.RegularExpressions;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Packages;

/// <summary>
/// Global npm packages (Angular CLI, TypeScript, pi, ...) installed with the managed Node.js into
/// a version-independent prefix below the data dir, so they survive Node.js version switches.
/// </summary>
public sealed partial class NpmGlobalPackages : IGlobalPackageManager
{
    private const int NpmTimeoutSeconds = 900;

    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;
    private readonly InstallCacheReader? _installCache;

    public NpmGlobalPackages(IPlatformIntegration platform, IProcessRunner runner, InstallCacheReader? installCache = null)
    {
        _installCache = installCache;
        _platform = platform;
        _runner = runner;
    }

    // npm's rules: lowercase, optional @scope/, no leading dot or underscore, URL-safe characters.
    [GeneratedRegex(@"^(?:@[a-z0-9][a-z0-9._~-]*/)?[a-z0-9][a-z0-9._~-]*$")]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex ExactVersionRegex();

    public PackageKind Kind => PackageKind.Npm;

    public string DisplayKind => "npm package";

    /// <summary>npm's global prefix.</summary>
    public string Prefix => Path.Combine(_platform.DataDir, "npm-global");

    public string BinDir => OperatingSystem.IsWindows() ? Prefix : Path.Combine(Prefix, "bin");

    private string ModulesDir => OperatingSystem.IsWindows()
        ? Path.Combine(Prefix, "node_modules")
        : Path.Combine(Prefix, "lib", "node_modules");

    public string? MissingToolchain =>
        NodeToolchain.FindManaged(_platform) is null ? "Node.js is not installed (install it first: 'node' / --node)" : null;

    public bool IsValidId(string id) => id.Length <= 214 && NameRegex().IsMatch(id);

    public static bool IsExactVersion(string version) => ExactVersionRegex().IsMatch(version);

    /// <summary>Directory of an installed package.</summary>
    public string PackageDir(string id) => Path.Combine([ModulesDir, .. id.Split('/')]);

    public Task<string> ResolveVersionAsync(string id, string spec, CancellationToken ct = default)
    {
        RequireValidId(id);
        return ResolveVersionAsync(RequireNode(), id, spec, ct);
    }

    /// <summary>The exact version <paramref name="spec" /> resolves to, asked with the given Node.js.</summary>
    internal async Task<string> ResolveVersionAsync(NodeToolchain node, string id, string spec, CancellationToken ct)
    {
        RequireValidId(id);
        var result = await _runner.RunAsync(
            node.NodeExecutable, [node.NpmCli, "view", $"{id}@{spec}", "version", "--json"], 120, ct, NeutralDirectory());
        if (!result.Success)
        {
            throw new InvalidOperationException($"npm view {id}@{spec} failed (exit {result.ExitCode}): {result.Stderr.Trim()}");
        }

        // A range can match several versions: npm then prints a JSON array (ascending).
        string? version = null;
        if (!string.IsNullOrWhiteSpace(result.Stdout))
        {
            try
            {
                using var doc = JsonDocument.Parse(result.Stdout);
                version = doc.RootElement.ValueKind switch
                {
                    JsonValueKind.Array => doc.RootElement.EnumerateArray().LastOrDefault() is { ValueKind: JsonValueKind.String } last
                        ? last.GetString()
                        : null,
                    JsonValueKind.String => doc.RootElement.GetString(),
                    _ => null,
                };
            }
            catch (JsonException ex)
            {
                // e.g. an npm notice printed to stdout
                throw new InvalidOperationException($"npm view {id}@{spec} printed no version: {ex.Message}", ex);
            }
        }

        return version is not null && IsExactVersion(version)
            ? version
            : throw new InvalidOperationException($"No {id} version matches '{spec}'.");
    }

    public string? InstalledVersion(string id) =>
        IsValidId(id) ? ReadVersion(Path.Combine(PackageDir(id), "package.json")) : null;

    public IReadOnlyList<InstalledPackage> ListInstalled()
    {
        if (!Directory.Exists(ModulesDir))
        {
            return [];
        }

        var result = new List<InstalledPackage>();
        foreach (var dir in Directory.EnumerateDirectories(ModulesDir))
        {
            var name = Path.GetFileName(dir);
            var packageDirs = name.StartsWith('@')
                ? Directory.EnumerateDirectories(dir).Select(d => (Id: $"{name}/{Path.GetFileName(d)}", Dir: d))
                : [(Id: name, Dir: dir)];
            foreach (var (id, packageDir) in packageDirs)
            {
                if (ReadVersion(Path.Combine(packageDir, "package.json")) is { } version)
                {
                    result.Add(new InstalledPackage(id, version));
                }
            }
        }

        return result.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
    }

    public async Task InstallAsync(string id, string version, CancellationToken ct = default)
    {
        RequireValidId(id);
        if (!IsExactVersion(version))
        {
            throw new ArgumentException($"Invalid version '{version}' for {id}.", nameof(version));
        }

        var node = RequireNode();
        Directory.CreateDirectory(Prefix);
        EnsureNodeOnProcessPath(node);

        List<string> args = [node.NpmCli, "install", "--global", "--prefix", Prefix, "--no-fund", "--no-audit", $"{id}@{version}"];
        ProcessResult? result = null;
        // Copying from the share can take a while: not on the caller's (UI) thread.
        if (await Task.Run(() => MirrorInstallCache(id, version), ct) is { } npmCache)
        {
            // The packages from the install cache; npm still fetches what it lacks.
            result = await _runner.RunAsync(
                node.NodeExecutable, [.. args, "--cache", npmCache, "--prefer-offline"], NpmTimeoutSeconds, ct, Prefix);
        }

        if (result is not { Success: true })
        {
            // Without an install cache, or when installing from it failed (e.g. a damaged package).
            result = await _runner.RunAsync(node.NodeExecutable, args, NpmTimeoutSeconds, ct, Prefix);
        }

        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"npm install {id}@{version} failed (exit {result.ExitCode}): " +
                (string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim());
        }

        var installed = InstalledVersion(id);
        if (installed != version)
        {
            throw new InvalidOperationException($"{id} {version} was not found after npm install (found '{installed}').");
        }

        await EnsureOnPathAsync(ct);
    }

    /// <summary>
    /// Downloads <paramref name="id" />@<paramref name="version" /> with all its dependencies into
    /// <paramref name="npmCache" /> (an npm cache directory), as npm would install them on
    /// <paramref name="rid" />'s platform — install scripts are not run, and the throwaway install
    /// is removed again. Used to fill an install cache.
    /// </summary>
    internal async Task FillNpmCacheAsync(
        NodeToolchain node, string id, string version, string npmCache, string rid, CancellationToken ct)
    {
        RequireValidId(id);
        var (os, cpu) = NpmPlatform(rid);
        var prefix = Path.Combine(_platform.CacheDir, $"npm-fill-{Guid.NewGuid():N}");
        Directory.CreateDirectory(prefix);
        EnsureNodeOnProcessPath(node);
        try
        {
            var result = await _runner.RunAsync(
                node.NodeExecutable,
                [
                    node.NpmCli, "install", "--global", "--prefix", prefix, "--cache", npmCache,
                    $"--os={os}", $"--cpu={cpu}", "--ignore-scripts", "--no-fund", "--no-audit", $"{id}@{version}",
                ],
                NpmTimeoutSeconds, ct, prefix);
            if (!result.Success)
            {
                throw new InvalidOperationException(
                    $"npm install {id}@{version} for {rid} failed (exit {result.ExitCode}): " +
                    (string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim());
            }
        }
        finally
        {
            DirectoryTree.TryDelete(prefix);
        }
    }

    /// <summary>npm's <c>--os</c> / <c>--cpu</c> for a RID.</summary>
    internal static (string Os, string Cpu) NpmPlatform(string rid) =>
        (rid.StartsWith("win", StringComparison.Ordinal) ? "win32" : rid.StartsWith("osx", StringComparison.Ordinal) ? "darwin" : "linux",
            rid.EndsWith("arm64", StringComparison.Ordinal) ? "arm64" : "x64");

    /// <summary>The local npm cache that mirrors the install cache's one (below the data dir's cache).</summary>
    private string LocalNpmCache => Path.Combine(_platform.CacheDir, "npm");

    /// <summary>
    /// When the install cache has <paramref name="id" />@<paramref name="version" />: copies its npm
    /// cache (packages and their dependencies) into <see cref="LocalNpmCache" /> — the share is read
    /// only, and npm writes to its cache — and returns that directory. Files already copied are
    /// skipped (npm's cache is content-addressed). <c>null</c> without a usable install cache.
    /// </summary>
    private string? MirrorInstallCache(string id, string version)
    {
        if (_installCache?.Find(InstallCacheKinds.Npm, id, version) is not { } entry ||
            _installCache.PathOf(entry) is not { } source || !Directory.Exists(source))
        {
            return null;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(LocalNpmCache, Path.GetRelativePath(source, file));
                var info = new FileInfo(target);
                if (info.Exists && info.Length == new FileInfo(file).Length)
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var tmp = $"{target}.{Guid.NewGuid():N}.tmp";
                File.Copy(file, tmp);
                File.Move(tmp, target, true);
            }

            return LocalNpmCache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Partly copied is still fine: npm verifies every package and fetches what is missing.
            return Directory.Exists(LocalNpmCache) ? LocalNpmCache : null;
        }
    }

    public async Task EnsureOnPathAsync(CancellationToken ct = default)
    {
        await _platform.EnsureUserPathEntryAsync("npm-global", BinDir, ct);
        await EnsureUserPrefixAsync(ct);
    }

    /// <summary>
    /// Makes a plain <c>npm install -g</c> (typed by the user) use this prefix too — otherwise
    /// npm installs into the active Node.js directory, which is not on PATH on Linux and is gone
    /// after a Node.js version switch. Only when the user config (<c>~/.npmrc</c>) sets no prefix.
    /// </summary>
    private async Task EnsureUserPrefixAsync(CancellationToken ct)
    {
        var npmrc = UserConfigPath();
        var existing = File.Exists(npmrc) ? await File.ReadAllTextAsync(npmrc, ct) : "";
        if (UserPrefixRegex().IsMatch(existing))
        {
            return;
        }

        var separator = existing.Length == 0 || existing.EndsWith('\n') ? "" : Environment.NewLine;
        await AtomicFile.WriteAllTextAsync(npmrc, existing + separator + PrefixLine + Environment.NewLine, ct);
    }

    /// <summary>Whether the user config sets exactly the prefix line this tool writes.</summary>
    public bool UsesThisPrefix()
    {
        var npmrc = UserConfigPath();
        return File.Exists(npmrc) && File.ReadAllLines(npmrc).Any(l => l.Trim() == PrefixLine);
    }

    /// <summary>Removes the prefix line this tool wrote (any other prefix is the user's).</summary>
    public async Task RemoveUserPrefixAsync(CancellationToken ct = default)
    {
        var npmrc = UserConfigPath();
        if (!File.Exists(npmrc))
        {
            return;
        }

        var lines = (await File.ReadAllLinesAsync(npmrc, ct)).Where(l => l.Trim() != PrefixLine).ToList();
        // A file reached through a dotfile manager's symlink is emptied, not deleted: deleting it
        // would leave the link dangling.
        if (lines.All(string.IsNullOrWhiteSpace) && !FileSystemLinks.IsLink(UserConfigLinkPath()))
        {
            File.Delete(npmrc);
            return;
        }

        if (lines.All(string.IsNullOrWhiteSpace))
        {
            await AtomicFile.WriteAllTextAsync(npmrc, "", ct);
            return;
        }

        await AtomicFile.WriteAllTextAsync(npmrc, string.Join(Environment.NewLine, lines) + Environment.NewLine, ct);
    }

    // Forward slashes: npm's ini parser treats backslashes as escapes in some positions.
    private string PrefixLine => $"prefix={Prefix.Replace('\\', '/')}";

    /// <summary>npm's user config file; a dotfile manager's symlink is written through, not replaced.</summary>
    private static string UserConfigPath()
    {
        var npmrc = UserConfigLinkPath();

        return FileSystemLinks.IsLink(npmrc)
            ? new FileInfo(npmrc).ResolveLinkTarget(true)?.FullName ?? npmrc
            : npmrc;
    }

    /// <summary>Where npm looks for the user config (possibly a link).</summary>
    private static string UserConfigLinkPath() =>
        Environment.GetEnvironmentVariable("NPM_CONFIG_USERCONFIG") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".npmrc");

    [GeneratedRegex(@"^\s*prefix\s*=", RegexOptions.Multiline)]
    private static partial Regex UserPrefixRegex();

    /// <summary>
    /// npm reads a project <c>.npmrc</c> from the current directory (e.g. another registry); run it
    /// from the prefix (or the data dir) instead of wherever this program was started.
    /// </summary>
    private string NeutralDirectory() =>
        Directory.Exists(Prefix) ? Prefix : Directory.Exists(_platform.DataDir) ? _platform.DataDir : Path.GetTempPath();

    /// <summary>The managed Node.js, or an exception naming what to install first.</summary>
    public NodeToolchain RequireNode() =>
        NodeToolchain.FindManaged(_platform)
        ?? throw new InvalidOperationException("Node.js is not installed: install it first (Node.js page, 'node' or --node).");

    private void RequireValidId(string id)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException($"Invalid npm package name '{id}'.", nameof(id));
        }
    }

    /// <summary>
    /// npm lifecycle scripts and package launchers run "node" from PATH. A desktop session may not
    /// have the rc-file PATH, so put the managed Node.js first in this process (children inherit it).
    /// </summary>
    private static void EnsureNodeOnProcessPath(NodeToolchain node)
    {
        var nodeDir = Path.GetDirectoryName(node.NodeExecutable)!;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!PathSafety.PathListContains(path, nodeDir, Path.PathSeparator))
        {
            Environment.SetEnvironmentVariable("PATH", path.Length == 0 ? nodeDir : $"{nodeDir}{Path.PathSeparator}{path}");
        }
    }

    private static string? ReadVersion(string packageJson)
    {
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
}
