using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Sideload;
using DevToolsManager.Core.Tests.TestSupport;

namespace DevToolsManager.Core.Tests;

public sealed class CatalogAndSideloadTests
{
    [Fact]
    public void LatestStableChannel_SkipsPreviewAndGoLive()
    {
        ReleasesIndexEntry[] entries =
        [
            new() { ChannelVersion = "10.0", SupportPhase = "active" },
            new() { ChannelVersion = "12.0", SupportPhase = "preview" },
            new() { ChannelVersion = "11.0", SupportPhase = "active" },
            new() { ChannelVersion = "11.1", SupportPhase = "go-live" },
            new() { ChannelVersion = "9.0", SupportPhase = "maintenance" }
        ];

        Assert.Equal("11.0", DotnetReleaseSelector.LatestStableChannel(entries)?.ChannelVersion);
    }

    [Fact]
    public void LatestSdk_PrefersReleaseOverItsPrerelease()
    {
        SdkRelease[] releases =
        [
            new("11.0.100-rc.2.25502.107", "11.0", "", "h", 0, "a"),
            new("11.0.100", "11.0", "", "h", 0, "b"),
            new("11.0.100-preview.7.1", "11.0", "", "h", 0, "c")
        ];

        Assert.Equal("11.0.100", DotnetReleaseSelector.LatestSdk(releases)?.Version);
    }

    [Fact]
    public async Task FetchSha256Async_RejectsGarbageSidecar()
    {
        using var temp = new TempDir();
        var client = new JetBrainsCatalogClient(
            new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok("<html>error</html>"))),
            PlatformSubstitute.Create(temp.Path));

        await Assert.ThrowsAsync<InvalidDataException>(() => client.FetchSha256Async(
            "https://example.invalid/x.sha256", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FetchSha256Async_ReturnsDigestToken()
    {
        using var temp = new TempDir();
        var digest = new string('a', 64);
        var client = new JetBrainsCatalogClient(
            new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok($"{digest} *Rider-2026.1.tar.gz\n"))),
            PlatformSubstitute.Create(temp.Path));

        Assert.Equal(digest, await client.FetchSha256Async(
            "https://example.invalid/x.sha256", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SideloadScanner_DeduplicatesAndRejectsInvalidVersions()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        Directory.CreateDirectory(platform.SideloadDir);
        File.WriteAllText(Path.Combine(platform.SideloadDir, "dotnet-sdk-11.0.100-linux-x64.tar.gz"), "");
        File.WriteAllText(Path.Combine(platform.SideloadDir, "dotnet-sdk-11.0.100-linux-x64.zip"), "");
        File.WriteAllText(Path.Combine(platform.SideloadDir, "dotnet-sdk-latest-linux-x64.tar.gz"), "");

        var entries = new SideloadScanner(platform).Scan().Where(e => e.Path.StartsWith(temp.Path)).ToList();

        var entry = Assert.Single(entries);
        Assert.Equal("11.0.100", entry.Version);
    }

    [Theory]
    [InlineData("Rider-2026.1.1.win.zip", "2026.1.1", "win-x64")]
    [InlineData("Rider-2026.1.1-aarch64.win.zip", "2026.1.1", "win-arm64")]
    [InlineData("Rider-2026.1.tar.gz", "2026.1", "linux-x64")]
    [InlineData("WebStorm-2026.1-aarch64.tar.gz", "2026.1", "linux-arm64")]
    public void IdeSideload_DerivesPlatformFromFileName(string fileName, string version, string rid)
    {
        var prefix = fileName.StartsWith("Rider-") ? "Rider-" : "WebStorm-";
        var product = prefix == "Rider-" ? JetBrainsProduct.Rider : JetBrainsProduct.WebStorm;

        var entry = IdeSideloadScanner.TryParse(fileName, prefix, product);

        Assert.NotNull(entry);
        Assert.Equal(version, entry.Version);
        Assert.Equal(rid, entry.Rid);
    }

    [Fact]
    public void IdeSideload_IgnoresArchivesForOtherPlatforms()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path); // linux-x64
        Directory.CreateDirectory(platform.IdeSideloadDir);
        File.WriteAllText(Path.Combine(platform.IdeSideloadDir, "Rider-2026.1.win.zip"), "");
        File.WriteAllText(Path.Combine(platform.IdeSideloadDir, "Rider-2026.2-aarch64.tar.gz"), "");
        File.WriteAllText(Path.Combine(platform.IdeSideloadDir, "Rider-2026.3.tar.gz"), "");

        var entries = new IdeSideloadScanner(platform).Scan().Where(e => e.Path.StartsWith(temp.Path)).ToList();

        Assert.Equal("2026.3", Assert.Single(entries).Version);
    }
}
