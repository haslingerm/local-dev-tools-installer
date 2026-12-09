using System.Text.Json;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.InstallCache;

/// <summary>
/// The install cache this computer uses: a directory (usually <c>_install-cache</c> on the class's
/// read-only all drive) with installer archives and packages and a <c>manifest.json</c>, filled by
/// <c>setup ... --download-only</c>. Installs copy from it instead of downloading, verified against
/// the checksums in the manifest; a missing or damaged file falls back to the download.
/// </summary>
public sealed class InstallCacheReader
{
    public const string ManifestName = "manifest.json";

    /// <summary>The install cache directory itself; <c>none</c> turns the install cache off.</summary>
    public const string CacheVariable = "DEVTOOLS_MANAGER_INSTALL_CACHE";

    private readonly IPlatformIntegration _platform;
    private readonly Func<string, string?> _getEnv;
    private readonly Lock _lock = new();
    private string? _explicitLocation;
    private (string? Dir, bool Resolved) _location;
    private (string Path, DateTime Stamp, IReadOnlyList<InstallCacheEntry> Entries)? _manifest;

    public InstallCacheReader(IPlatformIntegration platform)
        : this(platform, Environment.GetEnvironmentVariable)
    {
    }

    internal InstallCacheReader(IPlatformIntegration platform, Func<string, string?> getEnv)
    {
        _platform = platform;
        _getEnv = getEnv;
    }

    /// <summary>
    /// Uses <paramref name="directory" /> (from <c>--install-cache</c> / a setup block) instead of
    /// the automatic lookup; <c>null</c> returns to the automatic lookup.
    /// </summary>
    public void UseLocation(string? directory)
    {
        lock (_lock)
        {
            _explicitLocation = directory is null ? null : Path.GetFullPath(directory);
            _location = default;
            _manifest = null;
        }
    }

    /// <summary>
    /// The install cache directory: the one given for this run, else <see cref="CacheVariable" />,
    /// else <c>_install-cache</c> on the all drive (<see cref="AllDrive" />). <c>null</c> when there
    /// is none (also when it holds no manifest).
    /// </summary>
    public string? Location
    {
        get
        {
            lock (_lock)
            {
                if (!_location.Resolved)
                {
                    _location = (Locate(), true);
                }

                return _location.Dir;
            }
        }
    }

    /// <summary>One line for status output: where the install cache is and what it holds.</summary>
    public string Describe()
    {
        if (Location is not { } dir)
        {
            var configured = _getEnv(CacheVariable);
            return (_explicitLocation ?? configured) switch
            {
                { } off when _explicitLocation is null && off.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) =>
                    $"Install cache: off ({CacheVariable}=none)",
                { Length: > 0 } missing => $"Install cache: {missing} (not found or no {ManifestName} in it; downloading instead)",
                _ => $"Install cache: none (looked for {AllDrive.CacheDirName} on the all drive " +
                     $"'{AllDrive.ShareName(Environment.UserName)}'{(_getEnv(AllDrive.RootVariable) is { Length: > 0 } root ? $" at {root}" : "")})",
            };
        }

        return $"Install cache: {dir} ({Entries.Count} file(s))";
    }

    /// <summary>Everything in the manifest; empty without a cache or when the manifest is unreadable.</summary>
    public IReadOnlyList<InstallCacheEntry> Entries
    {
        get
        {
            if (Location is not { } dir)
            {
                return [];
            }

            var path = Path.Combine(dir, ManifestName);
            lock (_lock)
            {
                try
                {
                    var stamp = File.GetLastWriteTimeUtc(path);
                    if (_manifest is { } loaded && loaded.Path == path && loaded.Stamp == stamp)
                    {
                        return loaded.Entries;
                    }

                    var entries = Read(path).Entries.Where(e => IsUsable(dir, e)).ToList();
                    _manifest = (path, stamp, entries);
                    return entries;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    return []; // an unreadable cache is no cache: everything is downloaded
                }
            }
        }
    }

    /// <summary>The absolute path of an entry's file (validated to lie inside the cache).</summary>
    public string? PathOf(InstallCacheEntry entry) =>
        Location is { } dir ? ResolveFile(dir, entry.File) : null;

    /// <summary>The cached entry for exactly this item on this computer's platform (or for any platform).</summary>
    public InstallCacheEntry? Find(string kind, string id, string version) =>
        Candidates(kind, id).FirstOrDefault(e => string.Equals(e.Version, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>The cached entries of an item for this computer's platform (or any platform), newest first.</summary>
    public IReadOnlyList<InstallCacheEntry> Candidates(string kind, string id) =>
        Entries
            .Where(e => e.Kind == kind &&
                        string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) &&
                        (e.Rid is null || e.Rid == _platform.CurrentRid))
            .OrderByDescending(e => e.Version, VersionComparer.Instance)
            .ToList();

    /// <summary>
    /// The cached .NET SDK that satisfies a request: <c>latest</c> → the newest cached stable SDK,
    /// <c>11</c> / <c>11.0</c> → the newest of that channel, <c>11.0.100</c> → exactly that one.
    /// </summary>
    public SdkRelease? ResolveSdk(VersionRequest request)
    {
        var candidates = Candidates(InstallCacheKinds.DotnetSdk, "dotnet").Where(e => e.Sha512 is { Length: > 0 });
        var entry = request switch
        {
            LatestVersion => candidates.FirstOrDefault(e => !e.Version.Contains('-', StringComparison.Ordinal)),
            SpecificVersion { Version: var v } when v.Split('.').Length >= 3 =>
                candidates.FirstOrDefault(e => string.Equals(e.Version, v, StringComparison.OrdinalIgnoreCase)),
            SpecificVersion { Version: var v } => candidates.FirstOrDefault(e =>
                string.Equals(e.ChannelVersion, v.Contains('.') ? v : $"{v}.0", StringComparison.OrdinalIgnoreCase)),
        };

        return entry is null || PathOf(entry) is not { } path
            ? null
            : new SdkRelease(entry.Version, entry.ChannelVersion ?? "", entry.DownloadUrl ?? "", entry.Sha512!, entry.Size,
                Path.GetFileName(path)) { CachedPath = path };
    }

    /// <summary>
    /// The cached release of an IDE / VS Code / Node.js that satisfies a request: <c>latest</c> →
    /// the newest cached one (Node.js: the newest cached LTS), otherwise as <see cref="SetupRunner.MatchVersion{T}" />.
    /// </summary>
    public IdeRelease? ResolveIde(IdeProduct product, VersionRequest request)
    {
        var candidates = Candidates(InstallCacheKinds.Ide, IdeProductInfo.Slug(product))
            .Where(e => e.Sha256 is { Length: > 0 })
            .ToList();
        var entry = request switch
        {
            LatestVersion => candidates.FirstOrDefault(e => product != IdeProduct.NodeJs || !string.IsNullOrEmpty(e.Build)),
            SpecificVersion specific => SetupRunner.MatchVersion(candidates, specific.Version, e => e.Version),
        };

        return entry is null ? null : ToIdeRelease(product, entry);
    }

    /// <summary>The cached copy of exactly this IDE release (on this platform), as a release to install.</summary>
    public IdeRelease? FindIde(IdeProduct product, string version) =>
        Find(InstallCacheKinds.Ide, IdeProductInfo.Slug(product), version) is { Sha256.Length: > 0 } entry
            ? ToIdeRelease(product, entry)
            : null;

    /// <summary>
    /// The cached version of a package that satisfies <paramref name="spec" />: <c>latest</c> → the
    /// newest cached stable one; an exact version; or a version line (<c>9</c> → newest cached 9.x).
    /// Anything else (npm ranges like <c>^5</c>) is left to the registry.
    /// </summary>
    public string? ResolvePackageVersion(string kind, string id, string spec)
    {
        var versions = Candidates(kind, id).Select(e => e.Version).ToList();
        if (spec.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            return versions.FirstOrDefault(v => !v.Contains('-', StringComparison.Ordinal));
        }

        return versions.FirstOrDefault(v => string.Equals(v, spec, StringComparison.OrdinalIgnoreCase))
               ?? versions.FirstOrDefault(v => v.StartsWith(spec + ".", StringComparison.OrdinalIgnoreCase) &&
                                               !v.Contains('-', StringComparison.Ordinal));
    }

    internal static InstallCacheManifest Read(string manifestPath) =>
        JsonSerializer.Deserialize(File.ReadAllText(manifestPath), InstallCacheJsonContext.Default.InstallCacheManifest)
        ?? new InstallCacheManifest();

    /// <summary><paramref name="relative" /> below <paramref name="dir" />, or <c>null</c> if it would leave it.</summary>
    internal static string? ResolveFile(string dir, string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) ||
            relative.Split('/', '\\').Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar)));
        return PathSafety.IsInsideRoot(dir, full) ? full : null;
    }

    private IdeRelease? ToIdeRelease(IdeProduct product, InstallCacheEntry entry) =>
        PathOf(entry) is { } path && PathSafety.IsValidIdeVersion(entry.Version)
            ? new IdeRelease(product, entry.Version, entry.Build ?? "", entry.DownloadUrl ?? "", "", entry.Size, Path.GetFileName(path))
            {
                Sha256 = entry.Sha256,
                CachedPath = path,
            }
            : null;

    private static bool IsUsable(string dir, InstallCacheEntry entry) =>
        entry.Kind.Length > 0 && entry.Id.Length > 0 && entry.Version.Length > 0 && ResolveFile(dir, entry.File) is not null;

    private string? Locate()
    {
        var dir = _explicitLocation;
        if (dir is null)
        {
            var configured = _getEnv(CacheVariable);
            if (configured is { Length: > 0 } && configured.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            dir = configured is { Length: > 0 }
                ? configured
                : AllDrive.FindRoot(_getEnv) is { } root ? Path.Combine(root, AllDrive.CacheDirName) : null;
        }

        try
        {
            return dir is not null && File.Exists(Path.Combine(dir, ManifestName)) ? Path.GetFullPath(dir) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
