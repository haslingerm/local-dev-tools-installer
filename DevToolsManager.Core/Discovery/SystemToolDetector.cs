using System.Text.Json;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Core.Discovery;

/// <summary>The tools whose system-wide (not managed) installations are reported.</summary>
public enum SystemTool
{
    DotnetSdk,
    NodeJs,
    Pi,
    Rider,
    WebStorm,
    IntelliJ,
    DataGrip,
    VsCode,
}

/// <summary>
/// An installation this tool did not create (package manager, official installer, JetBrains
/// Toolbox, nvm, ...). <see cref="Version" /> is <c>null</c> when it could not be determined.
/// </summary>
public sealed record SystemInstall(string? Version, string Location)
{
    public string DisplayVersion => Version ?? "unknown version";
}

/// <summary>
/// Where to look for system-wide installations. <see cref="FromEnvironment" /> builds the real
/// locations; tests pass their own directories.
/// </summary>
public sealed record SystemSearchPaths
{
    /// <summary>Directories of the <c>PATH</c> environment variable (absolute entries only).</summary>
    public IReadOnlyList<string> PathDirectories { get; init; } = [];

    /// <summary>Extra directories that may hold <c>node</c> / <c>pi</c> launchers.</summary>
    public IReadOnlyList<string> ExtraBinDirectories { get; init; } = [];

    /// <summary>nvm-style roots holding one <c>v&lt;version&gt;</c> directory per Node.js version.</summary>
    public IReadOnlyList<string> NodeVersionManagerRoots { get; init; } = [];

    /// <summary>Directories searched (a few levels deep) for JetBrains <c>product-info.json</c> files.</summary>
    public IReadOnlyList<string> JetBrainsRoots { get; init; } = [];

    public static SystemSearchPaths FromEnvironment()
    {
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .ToList();

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            return new SystemSearchPaths
            {
                PathDirectories = pathDirs,
                ExtraBinDirectories = [Path.Combine(programFiles, "nodejs"), Path.Combine(appData, "npm")],
                NodeVersionManagerRoots = [Path.Combine(appData, "nvm"), Path.Combine(localAppData, "nvm")],
                JetBrainsRoots =
                [
                    Path.Combine(programFiles, "JetBrains"),
                    Path.Combine(localAppData, "Programs"),
                    Path.Combine(localAppData, "JetBrains", "Toolbox", "apps"),
                ],
            };
        }

        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg && Path.IsPathFullyQualified(xdg)
            ? xdg
            : Path.Combine(home, ".local", "share");

        return new SystemSearchPaths
        {
            PathDirectories = pathDirs,
            ExtraBinDirectories = ["/usr/local/bin", "/usr/bin", Path.Combine(home, ".local", "bin"), Path.Combine(home, ".npm-global", "bin")],
            NodeVersionManagerRoots =
            [
                Path.Combine(Environment.GetEnvironmentVariable("NVM_DIR") is { Length: > 0 } nvm ? nvm : Path.Combine(home, ".nvm"), "versions", "node"),
            ],
            JetBrainsRoots =
            [
                Path.Combine(dataHome, "JetBrains", "Toolbox", "apps"),
                "/opt",
                "/snap/rider/current",
                "/snap/webstorm/current",
                Path.Combine(home, "Applications"),
                Path.Combine(home, "apps"),
                Path.Combine(home, "opt"),
            ],
        };
    }
}

/// <summary>
/// Finds installations of the managed tools that this tool did <em>not</em> create, so the UI can
/// tell people what is already there before they install a second copy. Everything below the
/// data directory is ignored. Best-effort: unreadable locations are skipped, never reported as errors.
/// </summary>
public sealed class SystemToolDetector
{
    private const int JetBrainsSearchDepth = 3;
    private const int VersionTimeoutSeconds = 15;

    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly VsCodeExtensionManager _vsCode;
    private readonly SystemSearchPaths _paths;

    // Every product page, the overview and the cleanup page ask at startup, at the same time: one
    // detection per tool serves them all for a short while (the JetBrains scan, shared by four
    // products, too). Installations outside this tool's control rarely change within seconds.
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(15);
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<SystemTool, (DateTime Started, Task<IReadOnlyList<SystemInstall>> Task)> _cache = [];
    private (DateTime Started, Task<IReadOnlyList<(string ProductCode, string? Version, string Dir)>> Task)? _jetBrainsScan;
    private string? _realDataDir;

    public SystemToolDetector(
        IPlatformIntegration platform,
        IProcessRunner runner,
        SdkDiscovery sdkDiscovery,
        VsCodeExtensionManager vsCode,
        SystemSearchPaths paths)
    {
        _platform = platform;
        _runner = runner;
        _sdkDiscovery = sdkDiscovery;
        _vsCode = vsCode;
        _paths = paths;
    }

    public static SystemTool ToSystemTool(IdeProduct product) => product switch
    {
        IdeProduct.Rider => SystemTool.Rider,
        IdeProduct.WebStorm => SystemTool.WebStorm,
        IdeProduct.IntelliJ => SystemTool.IntelliJ,
        IdeProduct.DataGrip => SystemTool.DataGrip,
        IdeProduct.VsCode => SystemTool.VsCode,
        IdeProduct.NodeJs => SystemTool.NodeJs,
        _ => throw new ArgumentOutOfRangeException(nameof(product), product, null),
    };

    /// <summary>System-wide installations of <paramref name="tool" />, newest first.</summary>
    public Task<IReadOnlyList<SystemInstall>> DetectAsync(SystemTool tool, CancellationToken ct = default)
    {
        Task<IReadOnlyList<SystemInstall>> task;
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(tool, out var entry) || IsExpired(entry.Started, entry.Task))
            {
                // Not tied to one caller's token: others may be waiting for the same result. Off the
                // calling (UI) thread, as the scans are synchronous file system walks.
                entry = (DateTime.UtcNow, Task.Run(() => DetectUncachedAsync(tool, CancellationToken.None)));
                _cache[tool] = entry;
            }

            task = entry.Task;
        }

        return task.WaitAsync(ct);
    }

    private static bool IsExpired(DateTime started, Task task) =>
        task.IsFaulted || task.IsCanceled || DateTime.UtcNow - started > CacheDuration;

    private async Task<IReadOnlyList<SystemInstall>> DetectUncachedAsync(SystemTool tool, CancellationToken ct)
    {
        IReadOnlyList<SystemInstall> found = tool switch
        {
            SystemTool.DotnetSdk => DetectDotnet(),
            SystemTool.NodeJs => await DetectNodeAsync(ct),
            SystemTool.Pi => DetectPi(),
            SystemTool.Rider => await DetectJetBrainsAsync(IdeProduct.Rider),
            SystemTool.WebStorm => await DetectJetBrainsAsync(IdeProduct.WebStorm),
            SystemTool.IntelliJ => await DetectJetBrainsAsync(IdeProduct.IntelliJ),
            SystemTool.DataGrip => await DetectJetBrainsAsync(IdeProduct.DataGrip),
            SystemTool.VsCode => await DetectVsCodeAsync(ct),
            _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
        };

        return found
            .DistinctBy(i => (i.Version, i.Location))
            .OrderByDescending(i => i.Version ?? "", VersionComparer.Instance)
            .ToList();
    }

    private bool IsManaged(string path) => PathSafety.IsInsideRoot(_platform.DataDir, path) ||
                                           PathSafety.IsInsideRoot(_realDataDir ??= PathSafety.ResolveRealPath(_platform.DataDir), path);

    private IReadOnlyList<SystemInstall> DetectDotnet() =>
        _sdkDiscovery.Scan(null)
            .Where(s => s.Source == SdkSource.SystemInstalled)
            .Select(s => new SystemInstall(s.Version, Path.GetDirectoryName(Path.GetDirectoryName(s.InstallPath)) ?? s.InstallPath))
            .ToList();

    private async Task<IReadOnlyList<SystemInstall>> DetectNodeAsync(CancellationToken ct)
    {
        var result = new List<SystemInstall>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var exeName = OperatingSystem.IsWindows() ? "node.exe" : "node";

        foreach (var dir in _paths.PathDirectories.Concat(_paths.ExtraBinDirectories))
        {
            var candidate = Path.Combine(dir, exeName);
            if (!File.Exists(candidate))
            {
                continue;
            }

            var real = PathSafety.ResolveRealPath(candidate);
            if (IsManaged(real) || !seen.Add(real))
            {
                continue;
            }

            result.Add(new SystemInstall(await NodeVersionAsync(real, ct), candidate));
        }

        // nvm (and nvm-windows) keep every version in its own "v<version>" directory.
        foreach (var root in _paths.NodeVersionManagerRoots)
        {
            foreach (var dir in SafeEnumerateDirectories(root))
            {
                var name = Path.GetFileName(dir);
                var version = name.TrimStart('v');
                var nodeExe = OperatingSystem.IsWindows() ? Path.Combine(dir, "node.exe") : Path.Combine(dir, "bin", "node");
                if (name.StartsWith('v') && PathSafety.IsValidIdeVersion(version) && File.Exists(nodeExe) &&
                    seen.Add(PathSafety.ResolveRealPath(nodeExe)))
                {
                    result.Add(new SystemInstall(version, dir));
                }
            }
        }

        return result;
    }

    private async Task<string?> NodeVersionAsync(string nodeExecutable, CancellationToken ct)
    {
        try
        {
            var run = await _runner.RunAsync(nodeExecutable, ["--version"], VersionTimeoutSeconds, ct);
            var version = run.Stdout.Trim().TrimStart('v');

            return run.Success && PathSafety.IsValidIdeVersion(version) ? version : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private IReadOnlyList<SystemInstall> DetectPi()
    {
        var result = new List<SystemInstall>();
        var launcher = OperatingSystem.IsWindows() ? "pi.cmd" : "pi";
        var packageRelative = Path.Combine("node_modules", "@mariozechner", "pi-coding-agent", "package.json");
        var dirs = _paths.PathDirectories.Concat(_paths.ExtraBinDirectories).ToList();

        // Global installs of an nvm-managed Node.js live next to that Node.js.
        foreach (var root in _paths.NodeVersionManagerRoots)
        {
            dirs.AddRange(SafeEnumerateDirectories(root).Select(d => OperatingSystem.IsWindows() ? d : Path.Combine(d, "bin")));
        }

        foreach (var dir in dirs)
        {
            var candidate = Path.Combine(dir, launcher);
            if (!File.Exists(candidate) || IsManaged(PathSafety.ResolveRealPath(candidate)))
            {
                continue;
            }

            // npm layouts: <prefix>/pi + <prefix>/node_modules (Windows),
            // <prefix>/bin/pi + <prefix>/lib/node_modules (Unix), or a symlink into the package.
            string?[] packageJsonCandidates =
            [
                Path.Combine(dir, packageRelative),
                Path.Combine(Path.GetDirectoryName(dir) ?? dir, "lib", packageRelative),
                FindPackageJsonUpwards(PathSafety.ResolveRealPath(candidate)),
            ];
            var version = packageJsonCandidates
                .Where(p => p is not null && File.Exists(p))
                .Select(p => ReadPackageVersion(p!, PiAgentManager.PackageName))
                .FirstOrDefault(v => v is not null)
                ?? PiInstallerVersion(PathSafety.ResolveRealPath(candidate));

            result.Add(new SystemInstall(version, candidate));
        }

        return result;
    }

    /// <summary>
    /// pi's own installer: <c>&lt;agent&gt;/bin/pi</c> reads the active version from
    /// <c>&lt;agent&gt;/install/current-version</c>.
    /// </summary>
    private static string? PiInstallerVersion(string launcher)
    {
        var agentDir = Path.GetDirectoryName(Path.GetDirectoryName(launcher));
        if (agentDir is null)
        {
            return null;
        }

        try
        {
            var file = Path.Combine(agentDir, "install", "current-version");
            var version = File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Trim() : null;

            return PiAgentManager.IsValidVersion(version ?? "") ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindPackageJsonUpwards(string file)
    {
        var dir = Path.GetDirectoryName(file);
        for (var i = 0; i < 3 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
        {
            var packageJson = Path.Combine(dir, "package.json");
            if (File.Exists(packageJson))
            {
                return packageJson;
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<SystemInstall>> DetectJetBrainsAsync(IdeProduct product)
    {
        Task<IReadOnlyList<(string ProductCode, string? Version, string Dir)>> scan;
        lock (_cacheLock)
        {
            if (_jetBrainsScan is not { } entry || IsExpired(entry.Started, entry.Task))
            {
                entry = (DateTime.UtcNow, Task.Run(ScanJetBrains));
                _jetBrainsScan = entry;
            }

            scan = entry.Task;
        }

        var codes = IdeProductInfo.InstalledProductCodes(product);
        return (await scan)
            .Where(i => codes.Contains(i.ProductCode, StringComparer.OrdinalIgnoreCase))
            .Select(i => new SystemInstall(i.Version, i.Dir))
            .ToList();
    }

    /// <summary>All JetBrains IDEs below the search roots (one walk for all four products).</summary>
    private IReadOnlyList<(string ProductCode, string? Version, string Dir)> ScanJetBrains()
    {
        var result = new List<(string, string?, string)>();
        foreach (var root in _paths.JetBrainsRoots)
        {
            foreach (var productInfo in FindFiles(root, "product-info.json", JetBrainsSearchDepth))
            {
                if (ReadJetBrainsProductInfo(productInfo) is { } i)
                {
                    result.Add((i.ProductCode, i.Version, Path.GetDirectoryName(productInfo)!));
                }
            }
        }

        return result;
    }

    /// <summary>Reads <c>productCode</c> and <c>version</c> from a JetBrains <c>product-info.json</c>.</summary>
    public static (string ProductCode, string? Version)? ReadJetBrainsProductInfo(string productInfoPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(productInfoPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("productCode", out var code) || code.GetString() is not { } productCode)
            {
                return null;
            }

            var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;

            return (productCode, version);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<SystemInstall>> DetectVsCodeAsync(CancellationToken ct)
    {
        var result = new List<SystemInstall>();
        foreach (var installation in _vsCode.DetectInstallations().Where(i => i.Kind == VsCodeInstallationKind.System))
        {
            var version = VsCodeVersionFromLayout(PathSafety.ResolveRealPath(installation.CliPath));
            if (version is null)
            {
                try
                {
                    version = await _vsCode.GetVersionAsync(installation, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    version = null;
                }
            }

            result.Add(new SystemInstall(version, installation.CliPath));
        }

        return result;
    }

    /// <summary>
    /// The version in <c>resources/app/package.json</c> of the VS Code whose CLI launcher is
    /// <paramref name="cliPath" /> (<c>&lt;root&gt;/bin/code</c>), or <c>null</c> for other layouts
    /// (snap wrappers, versioned sub-directories).
    /// </summary>
    public static string? VsCodeVersionFromLayout(string cliPath)
    {
        var installRoot = Path.GetDirectoryName(Path.GetDirectoryName(cliPath));
        if (installRoot is null)
        {
            return null;
        }

        var direct = Path.Combine(installRoot, "resources", "app", "package.json");
        if (File.Exists(direct))
        {
            return ReadPackageVersion(direct, null);
        }

        // Newer Windows builds keep the app in a per-commit sub-directory.
        return SafeEnumerateDirectories(installRoot)
            .Select(d => Path.Combine(d, "resources", "app", "package.json"))
            .Where(File.Exists)
            .Select(p => ReadPackageVersion(p, null))
            .FirstOrDefault(v => v is not null);
    }

    private static string? ReadPackageVersion(string packageJson, string? expectedName)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
            var root = doc.RootElement;
            if (expectedName is not null &&
                (!root.TryGetProperty("name", out var name) || name.GetString() != expectedName))
            {
                return null;
            }

            return root.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Files named <paramref name="fileName" /> at most <paramref name="maxDepth" /> directories
    /// below <paramref name="root" />. Does not descend into a directory that contains a match, into
    /// hidden directories, into symlinked directories, or into the managed data directory.
    /// </summary>
    private IEnumerable<string> FindFiles(string root, string fileName, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            if (!Directory.Exists(dir) || IsManaged(dir))
            {
                continue;
            }

            var match = Path.Combine(dir, fileName);
            if (File.Exists(match))
            {
                yield return match;
                continue;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            foreach (var child in SafeEnumerateDirectories(dir))
            {
                if (Path.GetFileName(child).StartsWith('.') || IsSymlink(child))
                {
                    continue;
                }

                queue.Enqueue((child, depth + 1));
            }
        }
    }

    private static bool IsSymlink(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
