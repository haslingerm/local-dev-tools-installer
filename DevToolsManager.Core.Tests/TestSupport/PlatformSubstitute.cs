using DevToolsManager.Core.Platform;
using NSubstitute;

namespace DevToolsManager.Core.Tests.TestSupport;

/// <summary>
/// Creates an <see cref="IPlatformIntegration" /> substitute whose directory layout is rooted in
/// <paramref name="dataDir" />. Side-effecting members (links, shortcuts, environment) stay
/// unconfigured, so tests verify them with <c>Received()</c> instead of touching the real system.
/// </summary>
public static class PlatformSubstitute
{
    public static IPlatformIntegration Create(string dataDir)
    {
        var platform = Substitute.For<IPlatformIntegration>();
        platform.DataDir.Returns(dataDir);
        platform.InstallRoot.Returns(Path.Combine(dataDir, "sdks"));
        platform.ActiveLinkPath.Returns(Path.Combine(dataDir, "active"));
        platform.CacheDir.Returns(Path.Combine(dataDir, "cache"));
        platform.SideloadDir.Returns(Path.Combine(dataDir, "sideload"));
        platform.IdeInstallRoot.Returns(Path.Combine(dataDir, "ides"));
        platform.IdeSideloadDir.Returns(Path.Combine(dataDir, "sideload-ides"));
        platform.ArchiveExtension.Returns(".tar.gz");
        platform.CurrentRid.Returns("linux-x64");
        platform.SystemSdkScanPaths.Returns([]);

        return platform;
    }
}
