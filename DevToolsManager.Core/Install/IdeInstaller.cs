using System.Security.Cryptography;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Adapts an <see cref="IdeRelease"/> (JetBrains IDE or VS Code) to the shared
/// <see cref="ProductInstaller"/> pipeline, plus the post-install glue
/// (active link + Start Menu / .desktop shortcut). The SHA-256 is resolved
/// at install time, not stored on catalog list entries.
/// </summary>
public sealed class IdeInstaller
{
    private readonly IPlatformIntegration _platform;
    private readonly ProductInstaller _productInstaller;
    private readonly IdeCatalog _catalog;
    private readonly StateManager _stateManager;
    private readonly IdeSmokeTest _smokeTest;
    private readonly InstallCacheReader _installCache;

    public IdeInstaller(
        IPlatformIntegration platform,
        ProductInstaller productInstaller,
        IdeCatalog catalog,
        StateManager stateManager,
        IProcessRunner runner,
        InstallCacheReader installCache)
    {
        _installCache = installCache;
        _platform = platform;
        _productInstaller = productInstaller;
        _catalog = catalog;
        _stateManager = stateManager;
        _smokeTest = new IdeSmokeTest(runner);
    }

    public async Task<string> InstallAsync(
        IdeRelease release,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidIdeVersion(release.Version, nameof(release.Version));

        var slug = IdeProductInfo.Slug(release.Product);
        var productRoot = PathSafety.CombineSafe(_platform.IdeInstallRoot, slug);
        Directory.CreateDirectory(productRoot);
        var targetInstallDir = PathSafety.CombineSafe(productRoot, release.Version);

        // Only a reinstall replaces files a running instance may hold open; a new version goes
        // into a new directory and never touches what is running.
        if (Directory.Exists(targetInstallDir))
        {
            EnsureNotRunning(release.Product, targetInstallDir);
        }

        // Resolve the SHA-256 before kicking off the (much larger) archive download — fail fast
        // if the catalog is broken.
        var cached = release.SideloadPath is null ? _installCache.FindIde(release.Product, release.Version) : null;
        var (expectedHash, isVerified) = await ResolveExpectedHashAsync(release, cached, ct);

        var displayName = IdeProductInfo.DisplayName(release.Product);
        var request = new InstallRequest(
            DownloadUrl: release.DownloadUrl,
            FileName: release.FileName,
            ExpectedHash: expectedHash,
            HashAlgorithm: HashAlgorithmName.SHA256,
            ExpectedSize: release.Size,
            IsHashVerified: isVerified,
            SideloadPath: release.SideloadPath,
            TargetInstallDir: targetInstallDir,
            SmokeTest: (stagingDir, c) => _smokeTest.TestInstallAsync(
                release, ResolveIdeRoot(stagingDir, release.Product), c),
            ExtractLimits: isVerified ? null : new ArchiveExtractionLimits(),
            CompletionMessage: $"{displayName} {release.Version} installed.",
            CachedArchivePath: release.CachedPath ?? cached?.CachedPath);

        var installedDir = await _productInstaller.InstallAsync(request, progress, ct);
        await ActivateInstalledDirAsync(release.Product, release.Version, installedDir, ct);

        return installedDir;
    }

    /// <summary>
    /// Downloads always need the catalog checksum. A sideloaded archive that matches a catalog
    /// release is verified against that release's checksum too; only when the catalog has no
    /// checksum for it or cannot be reached (offline use) is it installed unverified.
    /// </summary>
    private async Task<(string Hash, bool IsVerified)> ResolveExpectedHashAsync(
        IdeRelease release, IdeRelease? cached, CancellationToken ct)
    {
        if (release.SideloadPath is null)
        {
            // Inline: from the VS Code catalog, or from the install cache's manifest (taken from
            // the vendor's catalog when the cache was filled).
            if (release.Sha256 is { Length: 64 } inline)
            {
                return (inline, true);
            }

            try
            {
                return (await _catalog.FetchSha256Async(release, ct), true);
            }
            catch (Exception ex) when (cached?.Sha256 is { Length: 64 } &&
                                       (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested)))
            {
                // Offline, but the install cache has this release with its checksum.
                return (cached.Sha256, true);
            }
        }

        if (string.IsNullOrEmpty(release.Sha256) && string.IsNullOrEmpty(release.ChecksumUrl))
        {
            return ("", false);
        }

        try
        {
            return (await _catalog.FetchSha256Async(release, ct), true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return ("", false);
        }
    }

    /// <summary>
    /// Idempotently repairs the integration of the active version: the PATH entry of a PATH tool
    /// (Node.js) or the shortcut of an IDE — e.g. after the user removed it, or to move shortcuts
    /// made by an older version to the current launcher.
    /// </summary>
    public async Task EnsurePathEntryAsync(IdeProduct product, CancellationToken ct = default)
    {
        var slug = IdeProductInfo.Slug(product);
        var activeRoot = Path.Combine(_platform.IdeInstallRoot, slug, "active");
        if (IdeProductInfo.PathEntryForCurrentOs(product) is { } pathEntry)
        {
            await _platform.EnsureUserPathEntryAsync(
                slug, Path.TrimEndingDirectorySeparator(Path.Combine(activeRoot, pathEntry)), ct);
        }

        if (IdeProductInfo.HasShortcut(product) &&
            File.Exists(Path.Combine(activeRoot, IdeProductInfo.LauncherForCurrentOs(product))))
        {
            await _platform.CreateOrUpdateShortcutAsync(BuildShortcutSpec(product, activeRoot), ct);
        }
    }

    /// <summary>Starts the active version of an IDE / editor (through the platform's launcher, which sets the environment).</summary>
    public async Task LaunchAsync(IdeProduct product, CancellationToken ct = default)
    {
        if (!IdeProductInfo.HasShortcut(product))
        {
            throw new InvalidOperationException($"{IdeProductInfo.DisplayName(product)} cannot be opened.");
        }

        var slug = IdeProductInfo.Slug(product);
        var launcher = Path.Combine(_platform.IdeInstallRoot, slug, "active", IdeProductInfo.LauncherForCurrentOs(product));
        if (!File.Exists(launcher))
        {
            throw new FileNotFoundException($"Launcher not found: {launcher}");
        }

        await _platform.LaunchIdeAsync(slug, launcher, ct);
    }

    /// <summary>
    /// Makes an already-installed version the active one: repoints the per-product active
    /// link, refreshes the shortcut and records the version in state.
    /// </summary>
    public Task ActivateAsync(IdeInfo installed, CancellationToken ct = default)
    {
        if (!PathSafety.IsInsideRoot(_platform.IdeInstallRoot, installed.InstallPath))
        {
            throw new InvalidOperationException(
                $"Refusing to activate '{installed.InstallPath}': path is outside the managed IDE install root.");
        }

        return ActivateInstalledDirAsync(installed.Product, installed.Version, installed.InstallPath, ct);
    }

    private async Task ActivateInstalledDirAsync(IdeProduct product, string version, string installedDir, CancellationToken ct)
    {
        var slug = IdeProductInfo.Slug(product);

        // The Linux .tar.gz archives usually wrap everything in a single inner
        // directory ("JetBrains Rider-2026.1.1/", "VSCode-linux-x64/"); the Windows
        // .zip archives typically do not. Resolve the actual IDE root either way.
        var ideRoot = ResolveIdeRoot(installedDir, product);

        // Atomic version switch via the per-product active link, then the
        // user-facing shortcut points at active/...
        await _platform.CreateOrUpdateIdeLinkAsync(slug, ideRoot, ct);

        // Shortcut (IDEs) or version-stable PATH entry below the active link (Node.js), so
        // switching versions never touches the environment again.
        await EnsurePathEntryAsync(product, ct);

        _stateManager.Update(s => s.ActiveIdes[IdeProductInfo.Code(product)] = version);
    }

    /// <summary>
    /// Returns the directory that contains the product's root marker (<c>build.txt</c> for
    /// JetBrains, <c>resources/app/package.json</c> for VS Code) — the actual IDE root,
    /// regardless of whether the archive extracted directly or via a single inner directory.
    /// </summary>
    public static string ResolveIdeRoot(string extractedDir, IdeProduct product)
    {
        var marker = IdeProductInfo.RootMarker(product);
        if (File.Exists(Path.Combine(extractedDir, marker)))
        {
            return extractedDir;
        }

        // Pull at most two children — if there's exactly one and it has the marker,
        // that's the inner dir we want.
        var subs = Directory.EnumerateDirectories(extractedDir).Take(2).ToList();
        if (subs.Count == 1 && File.Exists(Path.Combine(subs[0], marker)))
        {
            return subs[0];
        }

        // Fall back: the smoke test will surface a clear error pointing at this dir.
        return extractedDir;
    }

    /// <summary>
    /// Plan §8.8 — refuse to reinstall while one of *our* managed instances is running and
    /// holding files open. Processes whose executable lives elsewhere (system install, Toolbox)
    /// do not block, and neither do processes whose executable cannot be read: those belong to
    /// other users or run elevated, and cannot have been started from this user's install.
    /// </summary>
    /// <summary>
    /// Refuses to replace a version that something is running from. Only that version's directory
    /// counts: another version of the product (e.g. a node of the previous release) may run on.
    /// </summary>
    private static void EnsureNotRunning(IdeProduct product, string installDir)
    {
        if (RunningProcesses.Describe(installDir) is { } running)
        {
            throw new InvalidOperationException(
                $"{IdeProductInfo.DisplayName(product)} {Path.GetFileName(installDir)} is running ({running}). " +
                "Close it before installing it again.");
        }
    }

    private static IdeShortcutSpec BuildShortcutSpec(IdeProduct product, string activeRoot)
    {
        var launcher = Path.Combine(activeRoot, IdeProductInfo.LauncherForCurrentOs(product));
        var icon = Path.Combine(activeRoot, IdeProductInfo.IconForCurrentOs(product));
        return new IdeShortcutSpec(
            ProductSlug: IdeProductInfo.Slug(product),
            DisplayName: IdeProductInfo.DisplayName(product),
            ExecutablePath: launcher,
            IconPath: icon,
            StartupWmClass: IdeProductInfo.StartupWmClass(product),
            Comment: IdeProductInfo.Comment(product));
    }
}
