using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

public sealed class InstallCacheTests
{
    [Theory]
    [InlineData("test3x01", "test3xall")]
    [InlineData("testl12", "testlall")]
    [InlineData("teacher", "teacherall")]
    public void ShareName_DropsTrailingDigitsAndAppendsAll(string user, string share) =>
        Assert.Equal(share, AllDrive.ShareName(user));

    [Fact]
    public void FindLinuxMount_FindsACifsMountOfTheShare()
    {
        string[] mounts =
        [
            "/dev/nvme0n1p3 / btrfs rw 0 0",
            "//files.school.example/test3x01 /home/test3x01/H cifs rw 0 0",
            @"//files.school.example/test3xall /mnt/all\040drive cifs rw 0 0",
        ];

        Assert.Equal("/mnt/all drive", AllDrive.FindLinuxMount("test3xall", mounts, []));
    }

    [Fact]
    public void FindLinuxMount_IgnoresOtherFileSystemsAndFallsBackToGvfs()
    {
        string[] mounts = ["/dev/sdb1 /media/test3xall ext4 rw 0 0"];
        string[] gvfs = ["/run/user/1000/gvfs/smb-share:server=files,share=test3xall"];

        Assert.Equal(gvfs[0], AllDrive.FindLinuxMount("test3xall", mounts, gvfs));
        Assert.Null(AllDrive.FindLinuxMount("test3xall", mounts, []));
    }

    [Theory]
    [InlineData("dotnet/sdk.tar.gz", true)]
    [InlineData("../outside.tar.gz", false)]
    [InlineData("dotnet/../../outside.tar.gz", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("", false)]
    public void ResolveFile_StaysInsideTheCache(string relative, bool allowed)
    {
        using var temp = new TempDir();
        Assert.Equal(allowed, InstallCacheReader.ResolveFile(temp.Path, relative) is not null);
    }

    [Fact]
    public void ResolveSdk_PicksTheNewestCachedSdkForThisPlatform()
    {
        using var temp = new TempDir();
        var reader = CreateCache(temp,
            Sdk("10.0.100", "10.0", "linux-x64"),
            Sdk("11.0.100", "11.0", "linux-x64"),
            Sdk("11.0.101", "11.0", "linux-x64"),
            Sdk("11.0.200", "11.0", "win-x64"),
            Sdk("12.0.100-preview.1", "12.0", "linux-x64"));

        Assert.Equal("11.0.101", reader.ResolveSdk(new LatestVersion())?.Version);
        Assert.Equal("10.0.100", reader.ResolveSdk(new SpecificVersion("10"))?.Version);
        Assert.Equal("11.0.100", reader.ResolveSdk(new SpecificVersion("11.0.100"))?.Version);
        Assert.Null(reader.ResolveSdk(new SpecificVersion("11.0.200"))); // only for Windows
        Assert.Null(reader.ResolveSdk(new SpecificVersion("9")));

        var release = reader.ResolveSdk(new LatestVersion())!;
        Assert.Equal(temp.Combine("cache", "dotnet", "dotnet-sdk-11.0.101-linux-x64.tar.gz"), release.CachedPath);
        Assert.Equal(new string('a', 128), release.Hash);
    }

    [Fact]
    public void ResolveIde_LatestNode_IsTheNewestCachedLts()
    {
        using var temp = new TempDir();
        var reader = CreateCache(temp,
            Ide("node", "24.11.0", "Krypton"),
            Ide("node", "25.2.0", ""),
            Ide("rider", "2026.3", "263.1"));

        Assert.Equal("24.11.0", reader.ResolveIde(IdeProduct.NodeJs, new LatestVersion())?.Version);
        Assert.Equal("25.2.0", reader.ResolveIde(IdeProduct.NodeJs, new SpecificVersion("25"))?.Version);
        Assert.Equal("2026.3", reader.ResolveIde(IdeProduct.Rider, new LatestVersion())?.Version);
        Assert.Null(reader.ResolveIde(IdeProduct.WebStorm, new LatestVersion()));
    }

    [Fact]
    public void ResolvePackageVersion_LatestAndVersionLinesComeFromTheCache()
    {
        using var temp = new TempDir();
        var reader = CreateCache(temp,
            Package(InstallCacheKinds.DotnetTool, "dotnet-ef", "9.0.5"),
            Package(InstallCacheKinds.DotnetTool, "dotnet-ef", "10.0.1"),
            Package(InstallCacheKinds.DotnetTool, "dotnet-ef", "11.0.0-rc.1"));

        Assert.Equal("10.0.1", reader.ResolvePackageVersion(InstallCacheKinds.DotnetTool, "dotnet-ef", "latest"));
        Assert.Equal("9.0.5", reader.ResolvePackageVersion(InstallCacheKinds.DotnetTool, "dotnet-ef", "9"));
        Assert.Equal("11.0.0-rc.1", reader.ResolvePackageVersion(InstallCacheKinds.DotnetTool, "dotnet-ef", "11.0.0-rc.1"));
        Assert.Null(reader.ResolvePackageVersion(InstallCacheKinds.DotnetTool, "dotnet-ef", "8"));
        Assert.Null(reader.ResolvePackageVersion(InstallCacheKinds.Npm, "dotnet-ef", "latest"));
    }

    [Fact]
    public void Reader_WithoutCache_OrTurnedOff_HasNoEntries()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        CreateCache(temp, Sdk("11.0.100", "11.0", "linux-x64"));

        Assert.Null(new InstallCacheReader(platform, _ => "none").Location);
        Assert.Empty(new InstallCacheReader(platform, _ => "none").Entries);
        Assert.Null(new InstallCacheReader(platform, v => v == InstallCacheReader.CacheVariable ? temp.Combine("nothing") : null).Location);

        var fromVariable = new InstallCacheReader(platform, v => v == InstallCacheReader.CacheVariable ? temp.Combine("cache") : null);
        Assert.Single(fromVariable.Entries);

        // The all drive's _install-cache.
        Directory.Move(temp.Combine("cache"), temp.Combine(AllDrive.CacheDirName));
        var fromAllDrive = new InstallCacheReader(platform, v => v == AllDrive.RootVariable ? temp.Path : null);
        Assert.Equal(temp.Combine(AllDrive.CacheDirName), fromAllDrive.Location);
    }

    [Fact]
    public void Reader_ExplicitLocationWinsAndAnUnreadableManifestMeansNoCache()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var reader = CreateCache(temp, Sdk("11.0.100", "11.0", "linux-x64"));
        Directory.CreateDirectory(temp.Combine("broken"));
        File.WriteAllText(temp.Combine("broken", InstallCacheReader.ManifestName), "{ not json");

        reader.UseLocation(temp.Combine("broken"));
        Assert.Empty(reader.Entries);
        Assert.Null(reader.ResolveSdk(new LatestVersion()));

        reader.UseLocation(temp.Combine("cache"));
        Assert.Single(reader.Entries);
    }

    [Fact]
    public void Reader_IgnoresEntriesPointingOutsideTheCache()
    {
        using var temp = new TempDir();
        var entry = Sdk("11.0.100", "11.0", "linux-x64");
        entry.File = "../../etc/passwd";
        var reader = CreateCache(temp, entry);

        Assert.Empty(reader.Entries);
    }

    [Fact]
    public void Marketplace_PicksTheVersionForThePlatformWithHashAndDependencies()
    {
        using var doc = JsonDocument.Parse(MarketplaceResponse);

        var latest = VsCodeMarketplaceClient.Pick(doc.RootElement, "ms-dotnettools.csharp", null, "linux-x64")!;
        Assert.Equal("2.2.0", latest.Version); // 2.3.0 is a pre-release
        Assert.Equal("linux-x64", latest.TargetPlatform);
        Assert.Equal("https://cdn.example/csharp-2.2.0-linux/Microsoft.VisualStudio.Services.VSIXPackage", latest.Url);
        Assert.Equal(new string('b', 64), latest.Sha256);
        Assert.Equal(["ms-dotnettools.vscode-dotnet-runtime"], latest.Dependencies);

        Assert.Equal("2.3.0", VsCodeMarketplaceClient.Pick(doc.RootElement, "ms-dotnettools.csharp", "2.3.0", "win32-x64")?.Version);
        Assert.Null(VsCodeMarketplaceClient.Pick(doc.RootElement, "ms-dotnettools.csharp", "2.3.0", "linux-x64"));
        Assert.Null(VsCodeMarketplaceClient.Pick(doc.RootElement, "other.extension", null, "linux-x64"));
    }

    [Fact]
    public async Task Builder_DownloadsADotnetToolOnceAndRecordsItsHash()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var nupkg = Encoding.UTF8.GetBytes("pretend this is a nupkg");
        var handler = new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/v3-flatcontainer/dotnet-ef/index.json" => StubHttpHandler.Ok("""{ "versions": ["9.0.5", "10.0.1"] }"""),
            "/v3-flatcontainer/dotnet-ef/10.0.1/dotnet-ef.10.0.1.nupkg" => StubHttpHandler.Ok(nupkg),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var builder = CreateBuilder(new HttpClient(handler), platform);
        var request = new SetupRequest
        {
            Packages = [new PackageRequest(PackageKind.DotnetTool, "dotnet-ef", new LatestVersion())],
            JetBrainsPlugins = [new JetBrainsPluginRequest(IdeProduct.Rider, "some.plugin")],
            DownloadOnly = temp.Combine("cache"),
        };

        var results = new List<StepResult>();
        await builder.RunAsync(request, new NullOutput(), results, TestContext.Current.CancellationToken);

        Assert.Single(results, r => r is StepSucceeded);
        Assert.Single(results, r => r is StepSkipped); // the JetBrains plugin
        var entry = Assert.Single(InstallCacheReader.Read(temp.Combine("cache", InstallCacheReader.ManifestName)).Entries);
        Assert.Equal(("dotnet-tool", "dotnet-ef", "10.0.1", "dotnet-tools/dotnet-ef.10.0.1.nupkg"),
            (entry.Kind, entry.Id, entry.Version, entry.File));
        Assert.Equal(Convert.ToHexString(SHA512.HashData(nupkg)), entry.Sha512, ignoreCase: true);
        Assert.Equal(nupkg, await File.ReadAllBytesAsync(temp.Combine("cache", "dotnet-tools", "dotnet-ef.10.0.1.nupkg"),
            TestContext.Current.CancellationToken));

        // A second run finds it there and downloads nothing but the version list.
        var requestsBefore = handler.Requests;
        results.Clear();
        await builder.RunAsync(request, new NullOutput(), results, TestContext.Current.CancellationToken);
        Assert.Equal(2, results.Count(r => r is StepSkipped));
        Assert.Equal(requestsBefore + 1, handler.Requests);

        // And installs pick it up as "latest".
        var reader = new InstallCacheReader(platform, _ => null);
        reader.UseLocation(temp.Combine("cache"));
        Assert.Equal("10.0.1", reader.ResolvePackageVersion(InstallCacheKinds.DotnetTool, "dotnet-ef", "latest"));
    }

    [Fact]
    public async Task Builder_DryRun_DownloadsNothing()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var handler = new StubHttpHandler(_ => StubHttpHandler.Ok("""{ "versions": ["10.0.1"] }"""));
        var results = new List<StepResult>();

        await CreateBuilder(new HttpClient(handler), platform).RunAsync(new SetupRequest
        {
            Packages = [new PackageRequest(PackageKind.DotnetTool, "dotnet-ef", new LatestVersion())],
            DownloadOnly = temp.Combine("cache"),
            DryRun = true,
        }, new NullOutput(), results, TestContext.Current.CancellationToken);

        Assert.Contains("would download", Assert.Single(results) is StepSucceeded ok ? ok.Detail : "");
        Assert.False(Directory.Exists(temp.Combine("cache")));
    }

    [Theory]
    [InlineData("", true)]                       // not installed: from the install cache
    [InlineData("acme.tool@2.0.0", false)]       // installed (newer): kept, not downgraded to the cached 1.0.0
    public async Task ExtensionInstall_UsesTheCachedVsixOnlyWhenNotInstalled(string installedList, bool fromCache)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "runs code through cmd.exe there");
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var vsix = Encoding.UTF8.GetBytes("vsix");
        var entry = new InstallCacheEntry
        {
            Kind = InstallCacheKinds.VsCodeExtension,
            Id = "acme.tool",
            Version = "1.0.0",
            File = "vscode-extensions/acme.tool-1.0.0-universal.vsix",
            Sha256 = Convert.ToHexString(SHA256.HashData(vsix)),
        };
        var reader = CreateCache(temp, entry);
        await File.WriteAllBytesAsync(temp.Combine("cache", "vscode-extensions", "acme.tool-1.0.0-universal.vsix"), vsix,
            TestContext.Current.CancellationToken);
        var calls = new List<string[]>();
        var runner = Substitute.For<IProcessRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<IEnumerable<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var args = ((IEnumerable<string>)call[1]).ToArray();
                calls.Add(args);
                return Task.FromResult(new ProcessResult(0, args[0] == "--list-extensions" ? installedList : "", ""));
            });
        var manager = new VsCodeExtensionManager(platform, runner, reader);

        await manager.InstallAsync(new VsCodeInstallation(VsCodeInstallationKind.Managed, "/opt/code/bin/code"),
            new MarketplaceExtension("acme.tool", null), TestContext.Current.CancellationToken);

        var install = Assert.Single(calls, c => c[0] == "--install-extension");
        Assert.Equal(fromCache, install[1].EndsWith(".vsix", StringComparison.Ordinal));
        Assert.Equal(fromCache ? "--force" : null, install.ElementAtOrDefault(2));
    }

    private static InstallCacheBuilder CreateBuilder(HttpClient http, Platform.IPlatformIntegration platform)
    {
        var runner = Substitute.For<IProcessRunner>();
        return new InstallCacheBuilder(
            http,
            new ReleasesCatalogClient(http, platform),
            new IdeCatalog(new JetBrainsCatalogClient(http, platform), new VsCodeCatalogClient(http, platform), new NodeCatalogClient(http, platform)),
            new DotnetToolPackages(platform, runner, http),
            new NpmGlobalPackages(platform, runner),
            new VsCodeMarketplaceClient(http),
            platform);
    }

    /// <summary>A cache in <c>temp/cache</c> with the entries (and an empty file for each).</summary>
    private static InstallCacheReader CreateCache(TempDir temp, params InstallCacheEntry[] entries)
    {
        var dir = temp.Combine("cache");
        foreach (var entry in entries)
        {
            if (InstallCacheReader.ResolveFile(dir, entry.File) is { } path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "");
            }
        }

        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, InstallCacheReader.ManifestName),
            JsonSerializer.Serialize(new InstallCacheManifest { Entries = [.. entries] }, InstallCacheJsonContext.Default.InstallCacheManifest));

        var reader = new InstallCacheReader(PlatformSubstitute.Create(temp.Path), _ => null);
        reader.UseLocation(dir);
        return reader;
    }

    private static InstallCacheEntry Sdk(string version, string channel, string rid) => new()
    {
        Kind = InstallCacheKinds.DotnetSdk,
        Id = "dotnet",
        Version = version,
        Rid = rid,
        ChannelVersion = channel,
        File = $"dotnet/dotnet-sdk-{version}-{rid}.tar.gz",
        Sha512 = new string('a', 128),
    };

    private static InstallCacheEntry Ide(string slug, string version, string build) => new()
    {
        Kind = InstallCacheKinds.Ide,
        Id = slug,
        Version = version,
        Rid = "linux-x64",
        Build = build,
        File = $"{slug}/{slug}-{version}.tar.gz",
        Sha256 = new string('c', 64),
    };

    private static InstallCacheEntry Package(string kind, string id, string version) => new()
    {
        Kind = kind,
        Id = id,
        Version = version,
        File = $"packages/{id}.{version}.nupkg",
        Sha512 = new string('d', 128),
    };

    private sealed class NullOutput : ISetupOutput
    {
        public void WriteLine(string line)
        {
        }
    }

    private const string MarketplaceResponse = """
        {
          "results": [{
            "extensions": [{
              "publisher": { "publisherName": "ms-dotnettools" },
              "extensionName": "csharp",
              "versions": [
                {
                  "version": "2.3.0", "targetPlatform": "win32-x64",
                  "assetUri": "https://cdn.example/csharp-2.3.0-win",
                  "properties": [{ "key": "Microsoft.VisualStudio.Code.PreRelease", "value": "true" }]
                },
                {
                  "version": "2.2.0", "targetPlatform": "win32-x64",
                  "assetUri": "https://cdn.example/csharp-2.2.0-win",
                  "properties": []
                },
                {
                  "version": "2.2.0", "targetPlatform": "linux-x64",
                  "assetUri": "https://cdn.example/csharp-2.2.0-linux",
                  "properties": [
                    { "key": "Microsoft.VisualStudio.Code.ExtensionDependencies", "value": "ms-dotnettools.vscode-dotnet-runtime" },
                    { "key": "Microsoft.VisualStudio.Services.VsixSha256", "value": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
                  ]
                }
              ]
            }]
          }]
        }
        """;
}
