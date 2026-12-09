using System.Security.Cryptography;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Adapts a .NET SDK release to the shared <see cref="ProductInstaller"/> pipeline.
/// All download / verify / extract / swap mechanics live in the shared installer;
/// this class only carries SDK-specific validation, smoke testing, and labeling.
/// </summary>
public sealed class SdkInstaller
{
    private readonly IPlatformIntegration _platform;
    private readonly ProductInstaller _productInstaller;
    private readonly SdkSmokeTest _smokeTest;
    private readonly InstallCacheReader _installCache;

    public SdkInstaller(
        IPlatformIntegration platform,
        ProductInstaller productInstaller,
        IProcessRunner runner,
        InstallCacheReader installCache)
    {
        _installCache = installCache;
        _platform = platform;
        _productInstaller = productInstaller;
        _smokeTest = new SdkSmokeTest(runner);
    }

    public Task<string> InstallAsync(
        SdkRelease release,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidSdkVersion(release.Version, nameof(release.Version));
        if (!string.IsNullOrEmpty(release.ChannelVersion))
        {
            PathSafety.RequireValidChannelVersion(release.ChannelVersion, nameof(release.ChannelVersion));
        }

        Directory.CreateDirectory(_platform.InstallRoot);
        var targetInstallDir = PathSafety.CombineSafe(_platform.InstallRoot, release.Version);

        var request = new InstallRequest(
            DownloadUrl: release.DownloadUrl,
            FileName: release.FileName,
            ExpectedHash: release.Hash,
            HashAlgorithm: HashAlgorithmName.SHA512,
            ExpectedSize: release.Size,
            IsHashVerified: release.IsHashVerified,
            SideloadPath: release.SideloadPath,
            TargetInstallDir: targetInstallDir,
            SmokeTest: (dir, c) => _smokeTest.TestInstallAsync(dir, release.Version, c),
            ExtractLimits: release.IsHashVerified ? null : new ArchiveExtractionLimits(),
            CompletionMessage: $"SDK {release.Version} installed successfully.",
            CachedArchivePath: release.CachedPath ?? CachedCopy(release));

        return _productInstaller.InstallAsync(request, progress, ct);
    }

    /// <summary>The install cache's copy of this SDK (verified against the release's checksum when used).</summary>
    private string? CachedCopy(SdkRelease release) =>
        release.SideloadPath is null && _installCache.Find(InstallCacheKinds.DotnetSdk, "dotnet", release.Version) is { } entry
            ? _installCache.PathOf(entry)
            : null;
}
