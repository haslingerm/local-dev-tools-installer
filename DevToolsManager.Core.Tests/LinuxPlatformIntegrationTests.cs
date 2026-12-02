using System.Runtime.Versioning;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Tests.TestSupport;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

[CollectionDefinition(nameof(ProcessEnvironmentCollection), DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

/// <summary>
/// Runs <see cref="LinuxPlatformIntegration" /> against a sandboxed HOME / XDG_DATA_HOME.
/// The process environment is global, hence the non-parallel collection.
/// </summary>
[Collection(nameof(ProcessEnvironmentCollection))]
[SupportedOSPlatform("linux")]
public sealed class LinuxPlatformIntegrationTests : IDisposable
{
    private static readonly string[] Variables = ["HOME", "XDG_DATA_HOME", "PATH", "DOTNET_ROOT"];

    private readonly Dictionary<string, string?> _saved = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
    private readonly TempDir _home = new();

    public LinuxPlatformIntegrationTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux integration");
        Environment.SetEnvironmentVariable("HOME", _home.Path);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        _home.Dispose();
    }

    [Fact]
    public void EmptyXdgDataHome_FallsBackToAbsoluteDefault()
    {
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", "");

        var platform = new LinuxPlatformIntegration(Substitute.For<IProcessRunner>());

        Assert.Equal(_home.Combine(".local", "share", "dev-tools-manager"), platform.DataDir);
    }

    [Fact]
    public async Task WriteEnvironment_WritesThroughSymlinkedRcFiles()
    {
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
        var dotfiles = Directory.CreateDirectory(_home.Combine("dotfiles")).FullName;
        var realBashrc = Path.Combine(dotfiles, "bashrc");
        await File.WriteAllTextAsync(realBashrc, "alias ll='ls -l'\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(realBashrc, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(_home.Combine(".bashrc"), realBashrc);
        var platform = new LinuxPlatformIntegration(Substitute.For<IProcessRunner>());

        await platform.WriteEnvironmentAsync(platform.ActiveLinkPath, TestContext.Current.CancellationToken);
        await platform.WriteEnvironmentAsync(platform.ActiveLinkPath, TestContext.Current.CancellationToken);

        Assert.NotNull(new FileInfo(_home.Combine(".bashrc")).LinkTarget);
        var content = await File.ReadAllTextAsync(realBashrc, TestContext.Current.CancellationToken);
        Assert.Contains("alias ll='ls -l'", content);
        Assert.Single(content.Split("# >>> dev-tools-manager >>>").Skip(1));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(realBashrc));
        Assert.True(platform.IsBootstrapped());
    }

    [Fact]
    public async Task Shortcut_IsWrittenBelowXdgDataHome()
    {
        var xdg = Directory.CreateDirectory(_home.Combine("xdg")).FullName;
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", xdg);
        var platform = new LinuxPlatformIntegration(Substitute.For<IProcessRunner>());

        await platform.CreateOrUpdateShortcutAsync(
            new IdeShortcutSpec("rider", "JetBrains Rider", "/opt/r/bin/rider.sh", "/opt/r/bin/rider.png",
                "jetbrains-rider", "IDE"),
            TestContext.Current.CancellationToken);

        var desktop = await File.ReadAllTextAsync(
            Path.Combine(xdg, "applications", "dev-tools-rider.desktop"), TestContext.Current.CancellationToken);
        Assert.Contains($"Exec=\"{Path.Combine(xdg, "dev-tools-manager", "shortcuts", "rider-launcher.sh")}\" %f",
            desktop);
    }

    [Fact]
    public async Task ActiveLink_CanBeReplacedRepeatedly()
    {
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
        var platform = new LinuxPlatformIntegration(Substitute.For<IProcessRunner>());
        var first = Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "10.0.100")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(platform.InstallRoot, "11.0.100")).FullName;

        await platform.CreateOrUpdateLinkAsync(first, TestContext.Current.CancellationToken);
        Directory.Delete(first); // leaves the link dangling
        await platform.CreateOrUpdateLinkAsync(second, TestContext.Current.CancellationToken);

        Assert.Equal(second, new FileInfo(platform.ActiveLinkPath).LinkTarget);
    }
}
