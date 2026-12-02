using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Tests.TestSupport;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

public sealed class UninstallAndBootstrapTests
{
    [Fact]
    public async Task IdeUninstall_OfActiveVersion_RelinksToInnerIdeRootOfFallback()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var oldRoot = CreateIde(platform.IdeInstallRoot, "2026.1", "JetBrains Rider-2026.1");
        var activeRoot = CreateIde(platform.IdeInstallRoot, "2026.2", "JetBrains Rider-2026.2");
        var state = new StateManager(platform);
        state.Update(s => s.ActiveIdes["RD"] = "2026.2");
        var uninstaller = new IdeUninstaller(platform, new IdeDiscovery(platform), state);

        var outcome = await uninstaller.UninstallAsync(
            new IdeInfo(IdeProduct.Rider, "2026.2", Path.GetDirectoryName(activeRoot)!, true),
            TestContext.Current.CancellationToken);

        var newActive = outcome switch
        {
            ActiveSwitched switched => switched.Version,
            ActiveUnchanged or ActiveCleared => null,
        };
        Assert.Equal("2026.1", newActive);
        Assert.Equal("2026.1", state.Load().ActiveIdes["RD"]);
        // The link must target the dir holding build.txt, not the version dir.
        await platform.Received(1).CreateOrUpdateIdeLinkAsync("rider", oldRoot, Arg.Any<CancellationToken>());
        Assert.False(Directory.Exists(Path.GetDirectoryName(activeRoot)));
    }

    [Fact]
    public async Task IdeUninstall_OfLastVersion_ClearsActiveAndShortcut()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var root = CreateIde(platform.IdeInstallRoot, "2026.2", "JetBrains Rider-2026.2");
        var state = new StateManager(platform);
        state.Update(s => s.ActiveIdes["RD"] = "2026.2");
        var uninstaller = new IdeUninstaller(platform, new IdeDiscovery(platform), state);

        var outcome = await uninstaller.UninstallAsync(
            new IdeInfo(IdeProduct.Rider, "2026.2", Path.GetDirectoryName(root)!, true),
            TestContext.Current.CancellationToken);

        var cleared = outcome switch
        {
            ActiveCleared => true,
            ActiveUnchanged or ActiveSwitched => false,
        };
        Assert.True(cleared);
        Assert.False(state.Load().ActiveIdes.ContainsKey("RD"));
        await platform.Received(1).RemoveShortcutAsync("rider", Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Bootstrap_RerunKeepsActiveSdkInsteadOfRelinkingToStub()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var sdkDir = Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "11.0.100")).FullName;
        var state = new StateManager(platform);
        state.Update(s =>
        {
            s.Bootstrapped = false;
            s.ActiveVersion = "11.0.100";
        });
        var bootstrap = new BootstrapManager(platform, state, new StubManager(platform));

        await bootstrap.EnsureAsync(TestContext.Current.CancellationToken);

        await platform.Received(1).CreateOrUpdateLinkAsync(sdkDir, Arg.Any<CancellationToken>());
        Assert.Equal("11.0.100", state.Load().ActiveVersion);
        Assert.True(state.Load().Bootstrapped);
    }

    [Fact]
    public async Task Bootstrap_WhenAlreadyDone_RefreshesEnvironmentBlockOnly()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        platform.IsBootstrapped().Returns(true);
        var state = new StateManager(platform);
        state.Update(s => s.Bootstrapped = true);
        var activeLinkPath = platform.ActiveLinkPath;

        await new BootstrapManager(platform, state, new StubManager(platform))
            .EnsureAsync(TestContext.Current.CancellationToken);

        await platform.Received(1).WriteEnvironmentAsync(activeLinkPath, Arg.Any<CancellationToken>());
        await platform.DidNotReceive().CreateOrUpdateLinkAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Bootstrap_WithoutActiveSdkLinksStub()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var state = new StateManager(platform);
        var stub = new StubManager(platform);
        var bootstrap = new BootstrapManager(platform, state, stub);

        // Read substitute-backed values before Received(): evaluating them inside the
        // verification call would register as calls on the substitute.
        var stubDir = stub.StubDir;
        var activeLinkPath = platform.ActiveLinkPath;

        await bootstrap.EnsureAsync(TestContext.Current.CancellationToken);

        await platform.Received(1).CreateOrUpdateLinkAsync(stubDir, Arg.Any<CancellationToken>());
        await platform.Received(1).WriteEnvironmentAsync(activeLinkPath, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void SdkDiscovery_IgnoresLeftoverBackupAndStagingDirs()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "11.0.100"));
        Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "11.0.100.backup-0123abcd"));
        Directory.CreateDirectory(Path.Combine(platform.InstallRoot, ".staging-11.0.101-ff"));
        Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "11.0.100-rc.2.1"));

        var versions = new SdkDiscovery(platform).Scan("11.0.100").Select(s => s.Version).ToList();

        Assert.Equal(["11.0.100", "11.0.100-rc.2.1"], versions);
    }

    private static string CreateIde(string ideInstallRoot, string version, string innerDir)
    {
        var root = Directory.CreateDirectory(Path.Combine(ideInstallRoot, "rider", version, innerDir)).FullName;
        File.WriteAllText(Path.Combine(root, "build.txt"), "RD-261.1.1");

        return root;
    }
}
