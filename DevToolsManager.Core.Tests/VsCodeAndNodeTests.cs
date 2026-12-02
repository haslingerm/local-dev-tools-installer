using System.Text;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Sideload;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.VsCode;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

public sealed class VsCodeAndNodeTests
{
    private static readonly string Sha = new('a', 64);

    [Fact]
    public async Task VsCodeLatest_UsesInlineSha256()
    {
        using var temp = new TempDir();
        var handler = new StubHttpHandler(_ => StubHttpHandler.Ok(
            $$"""{"url":"https://dl.example/x.tar.gz","name":"1.148.0","version":"abc123","productVersion":"1.148.0","sha256hash":"{{Sha}}"}"""));
        var client = new VsCodeCatalogClient(new HttpClient(handler), PlatformSubstitute.Create(temp.Path));
        var ct = TestContext.Current.CancellationToken;

        var release = Assert.Single(await client.GetReleasesAsync(true, ct));

        Assert.Equal("1.148.0", release.Version);
        Assert.Equal("VSCode-linux-x64-1.148.0.tar.gz", release.FileName);
        Assert.Equal("https://update.code.visualstudio.com/1.148.0/linux-x64/stable", release.DownloadUrl);
        Assert.Equal(Sha, await client.FetchSha256Async(release, ct));
        Assert.Equal(1, handler.Requests); // no second request for the hash
    }

    [Fact]
    public async Task VsCodeVersionList_FetchesShaFromVersionMetadata()
    {
        using var temp = new TempDir();
        var handler = new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/releases/stable" => StubHttpHandler.Ok("""["1.148.0","1.147.1","not-a-version"]"""),
            "/api/versions/1.147.1/linux-x64/stable" => StubHttpHandler.Ok($$"""{"productVersion":"1.147.1","sha256hash":"{{Sha}}"}"""),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
        });
        var client = new VsCodeCatalogClient(new HttpClient(handler), PlatformSubstitute.Create(temp.Path));
        var ct = TestContext.Current.CancellationToken;

        var releases = await client.GetReleasesAsync(false, ct);

        Assert.Equal(["1.148.0", "1.147.1"], releases.Select(r => r.Version));
        Assert.Equal(Sha, await client.FetchSha256Async(releases[1], ct));
    }

    [Theory]
    [InlineData("win-x64", "VSCode-win32-x64-archive-1.2.3.zip")]
    [InlineData("linux-arm64", "VSCode-linux-arm64-1.2.3.tar.gz")]
    public void VsCodeArchiveFileName_MatchesPlatform(string rid, string expected) =>
        Assert.Equal(expected, VsCodeCatalogClient.ArchiveFileName(rid, "1.2.3"));

    [Fact]
    public async Task NodeLatest_IsNewestLtsWithBuildForPlatform()
    {
        using var temp = new TempDir();
        var handler = new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/dist/index.json" => StubHttpHandler.Ok("""
                [
                  {"version":"v27.0.0-nightly","files":["linux-x64"],"lts":false},
                  {"version":"v27.1.0","files":["linux-x64"],"lts":false},
                  {"version":"v26.14.0","files":["win-x64-zip"],"lts":"Lithium"},
                  {"version":"v26.13.1","files":["linux-x64","win-x64-zip"],"lts":"Lithium"},
                  {"version":"v24.9.0","files":["linux-x64"],"lts":"Krypton"}
                ]
                """),
            "/dist/v26.13.1/SHASUMS256.txt" => StubHttpHandler.Ok(
                $"{new string('b', 64)}  node-v26.13.1-linux-x64.tar.xz\n{Sha}  node-v26.13.1-linux-x64.tar.gz\n"),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
        });
        var client = new NodeCatalogClient(new HttpClient(handler), PlatformSubstitute.Create(temp.Path));
        var ct = TestContext.Current.CancellationToken;

        var latest = Assert.Single(await client.GetReleasesAsync(true, ct));
        var all = await client.GetReleasesAsync(false, ct);

        Assert.Equal("26.13.1", latest.Version);
        Assert.Equal("node-v26.13.1-linux-x64.tar.gz", latest.FileName);
        Assert.Equal(Sha, await client.FetchSha256Async(latest, ct));
        Assert.Equal(["27.1.0", "26.13.1", "24.9.0"], all.Select(r => r.Version));
    }

    [Fact]
    public void MatchVersion_PrefersExactThenNewestOnLine()
    {
        string[] versions = ["26.13.1", "26.2.0", "24.9.0", "2026.1", "2026.1.2"];

        Assert.Equal("26.13.1", SetupRunner.MatchVersion(versions, "26", v => v));
        Assert.Equal("2026.1", SetupRunner.MatchVersion(versions, "2026.1", v => v));
        Assert.Equal("26.2.0", SetupRunner.MatchVersion(versions, "26.2", v => v));
        Assert.Null(SetupRunner.MatchVersion(versions, "25", v => v));
    }

    [Theory]
    [InlineData("ms-dotnettools.csharp", true)]
    [InlineData("ms-dotnettools.csharp@2.1.0", true)]
    [InlineData("ms-dotnettools", false)]
    [InlineData("a.b; rm -rf /", false)]
    [InlineData("a.b@latest", false)]
    public void ExtensionIds_AreValidatedStrictly(string text, bool valid) =>
        Assert.Equal(valid, ExtensionSources.TryParse(text, out _, out _));

    [Fact]
    public async Task VsCodeSmokeTest_ChecksPackageJsonVersion()
    {
        using var temp = new TempDir();
        var root = Directory.CreateDirectory(temp.Combine("VSCode-linux-x64", "resources", "app")).Parent!.Parent!.FullName;
        File.WriteAllText(Path.Combine(root, IdeProductInfo.LauncherForCurrentOs(IdeProduct.VsCode)), "");
        File.WriteAllText(Path.Combine(root, "resources", "app", "package.json"), """{ "version": "1.148.0" }""");
        var smokeTest = new IdeSmokeTest(Substitute.For<IProcessRunner>());
        var release = new IdeRelease(IdeProduct.VsCode, "1.148.0", "", "", "", 0, "x.tar.gz");
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(root, IdeInstaller.ResolveIdeRoot(temp.Path, IdeProduct.VsCode));
        Assert.True(Passed(await smokeTest.TestInstallAsync(release, root, ct)));
        Assert.False(Passed(await smokeTest.TestInstallAsync(release with { Version = "1.147.0" }, root, ct)));
    }

    [Fact]
    public async Task NodeSmokeTest_RunsNodeAndBundledNpm()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Linux layout");
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.Combine("bin"));
        Directory.CreateDirectory(temp.Combine("lib", "node_modules", "npm", "bin"));
        File.WriteAllText(temp.Combine("bin", "node"), "");
        File.WriteAllText(temp.Combine("lib", "node_modules", "npm", "bin", "npm-cli.js"), "");
        var runner = Substitute.For<IProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<IEnumerable<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(((IEnumerable<string>)call[1]).Count() == 1
                ? new ProcessResult(0, "v26.13.1", "")
                : new ProcessResult(0, "11.6.2", "")));
        var release = new IdeRelease(IdeProduct.NodeJs, "26.13.1", "Lithium", "", "", 0, "x.tar.gz");

        var result = await new IdeSmokeTest(runner).TestInstallAsync(release, temp.Path, TestContext.Current.CancellationToken);

        Assert.True(Passed(result));
        await runner.Received(2).RunAsync(temp.Combine("bin", "node"), Arg.Any<IEnumerable<string>>(),
            Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("VSCode-win32-x64-1.148.0.zip", "1.148.0", "win-x64")]
    [InlineData("VSCode-win32-x64-archive-1.148.0.zip", "1.148.0", "win-x64")]
    [InlineData("VSCode-linux-x64-1.148.0.tar.gz", "1.148.0", "linux-x64")]
    public void VsCodeSideload_ParsesPlatformAndVersion(string fileName, string version, string rid)
    {
        var entry = IdeSideloadScanner.TryParseVsCode(fileName);

        Assert.NotNull(entry);
        Assert.Equal(version, entry.Version);
        Assert.Equal(rid, entry.Rid);
    }

    [Fact]
    public void VsCodeSideload_RejectsArchiveTypeForWrongOs() =>
        Assert.Null(IdeSideloadScanner.TryParseVsCode("VSCode-linux-x64-1.148.0.zip"));

    private static bool Passed(SmokeTestResult result) => result switch
    {
        SmokeTestPassed => true,
        SmokeTestFailed => false,
    };
}
