using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.VsCode;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

public sealed class SystemToolDetectorTests
{
    [Fact]
    public async Task JetBrains_FindsToolboxAndOptInstallsByProductCode()
    {
        using var temp = new TempDir();
        // Toolbox 2.x layout and the older "<Product>/ch-0/<build>" layout (separate roots: the
        // directory names differ only in case, which is the same directory on Windows).
        WriteProductInfo(temp.Combine("toolbox", "apps", "rider"), "RD", "2026.1.1");
        WriteProductInfo(temp.Combine("old-toolbox", "apps", "Rider", "ch-0", "261.1234"), "RD", "2026.1");
        WriteProductInfo(temp.Combine("toolbox", "apps", "webstorm"), "WS", "2025.3");
        WriteProductInfo(temp.Combine("opt", "rider-too-deep", "a", "b", "c"), "RD", "2020.1");
        var detector = CreateDetector(temp, new SystemSearchPaths
        {
            JetBrainsRoots = [temp.Combine("toolbox", "apps"), temp.Combine("old-toolbox", "apps"), temp.Combine("opt")],
        });
        var ct = TestContext.Current.CancellationToken;

        var rider = await detector.DetectAsync(SystemTool.Rider, ct);
        var webStorm = await detector.DetectAsync(SystemTool.WebStorm, ct);

        Assert.Equal(["2026.1.1", "2026.1"], rider.Select(i => i.Version));
        Assert.Equal("2025.3", Assert.Single(webStorm).Version);
    }

    [Fact]
    public async Task JetBrains_IgnoresManagedInstalls()
    {
        using var temp = new TempDir();
        var dataDir = temp.Combine("data");
        WriteProductInfo(Path.Combine(dataDir, "ides", "rider", "2026.1.1"), "RD", "2026.1.1");
        var detector = CreateDetector(temp, new SystemSearchPaths { JetBrainsRoots = [temp.Path] }, dataDir);

        Assert.Empty(await detector.DetectAsync(SystemTool.Rider, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Node_ReportsPathInstallsViaVersionCommandAndNvmByDirectoryName()
    {
        using var temp = new TempDir();
        var bin = temp.Combine("usr", "bin");
        var node = WriteFile(Path.Combine(bin, OperatingSystem.IsWindows() ? "node.exe" : "node"));
        var nvm = temp.Combine("nvm", "versions", "node");
        WriteFile(OperatingSystem.IsWindows()
            ? Path.Combine(nvm, "v22.11.0", "node.exe")
            : Path.Combine(nvm, "v22.11.0", "bin", "node"));
        Directory.CreateDirectory(Path.Combine(nvm, "not-a-version"));

        var runner = Substitute.For<IProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<IEnumerable<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessResult(0, "v24.11.1\n", ""));
        var detector = CreateDetector(temp, new SystemSearchPaths
        {
            PathDirectories = [bin, bin],
            NodeVersionManagerRoots = [nvm],
        }, runner: runner);

        var found = await detector.DetectAsync(SystemTool.NodeJs, TestContext.Current.CancellationToken);

        Assert.Equal(["24.11.1", "22.11.0"], found.Select(i => i.Version));
        Assert.Equal(node, found[0].Location);
    }

    [Fact]
    public async Task Pi_ReadsVersionFromTheGlobalNpmPackage()
    {
        using var temp = new TempDir();
        var prefix = temp.Combine("npm");
        var bin = OperatingSystem.IsWindows() ? prefix : Path.Combine(prefix, "bin");
        WriteFile(Path.Combine(bin, OperatingSystem.IsWindows() ? "pi.cmd" : "pi"));
        var packageDir = OperatingSystem.IsWindows()
            ? Path.Combine(prefix, "node_modules", "@mariozechner", "pi-coding-agent")
            : Path.Combine(prefix, "lib", "node_modules", "@mariozechner", "pi-coding-agent");
        WriteFile(Path.Combine(packageDir, "package.json"),
            """{"name":"@mariozechner/pi-coding-agent","version":"0.73.1"}""");
        var detector = CreateDetector(temp, new SystemSearchPaths { PathDirectories = [bin] });

        var found = Assert.Single(await detector.DetectAsync(SystemTool.Pi, TestContext.Current.CancellationToken));

        Assert.Equal("0.73.1", found.Version);
    }

    [Fact]
    public async Task Pi_ReadsVersionOfPisOwnInstaller()
    {
        using var temp = new TempDir();
        var bin = temp.Combine("agent", "bin");
        WriteFile(Path.Combine(bin, OperatingSystem.IsWindows() ? "pi.cmd" : "pi"));
        WriteFile(temp.Combine("agent", "install", "current-version"), "0.74.0\n");
        var detector = CreateDetector(temp, new SystemSearchPaths { PathDirectories = [bin] });

        var found = Assert.Single(await detector.DetectAsync(SystemTool.Pi, TestContext.Current.CancellationToken));

        Assert.Equal("0.74.0", found.Version);
    }

    [Fact]
    public void VsCode_VersionIsReadFromTheInstallLayout()
    {
        using var temp = new TempDir();
        var cli = WriteFile(temp.Combine("code", "bin", "code"));
        WriteFile(temp.Combine("code", "resources", "app", "package.json"), """{"name":"code-oss-dev","version":"1.106.2"}""");

        Assert.Equal("1.106.2", SystemToolDetector.VsCodeVersionFromLayout(cli));
    }

    [Fact]
    public void VsCode_VersionIsFoundInACommitSubdirectory()
    {
        using var temp = new TempDir();
        var cli = WriteFile(temp.Combine("Microsoft VS Code", "bin", "code.cmd"));
        WriteFile(temp.Combine("Microsoft VS Code", "abc123", "resources", "app", "package.json"), """{"version":"1.107.0"}""");

        Assert.Equal("1.107.0", SystemToolDetector.VsCodeVersionFromLayout(cli));
    }

    private static SystemToolDetector CreateDetector(
        TempDir temp, SystemSearchPaths paths, string? dataDir = null, IProcessRunner? runner = null)
    {
        var platform = PlatformSubstitute.Create(dataDir ?? temp.Combine("data"));
        runner ??= Substitute.For<IProcessRunner>();

        return new SystemToolDetector(
            platform, runner, new SdkDiscovery(platform), new VsCodeExtensionManager(platform, runner), paths);
    }

    private static void WriteProductInfo(string dir, string productCode, string version) =>
        WriteFile(Path.Combine(dir, "product-info.json"),
            $$"""{"name":"x","version":"{{version}}","buildNumber":"1","productCode":"{{productCode}}"}""");

    private static string WriteFile(string path, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);

        return path;
    }
}
