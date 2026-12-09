using System.Net;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Tests.TestSupport;

namespace DevToolsManager.Core.Tests;

public sealed class CatalogCacheTests
{
    [Fact]
    public async Task FetchAsync_FallsBackToStaleCacheOnHttpTimeout()
    {
        using var temp = new TempDir();
        var cachePath = temp.Combine("index.json");
        await File.WriteAllTextAsync(cachePath, "stale", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow - TimeSpan.FromDays(2));

        // HttpClient reports its own timeout as a TaskCanceledException.
        using var http = new HttpClient(new StubHttpHandler(_ => throw new TaskCanceledException("timeout")));

        var content = await CatalogCache.FetchAsync(
            http, temp.Path, "index.json", "https://example.invalid/index.json", true,
            TestContext.Current.CancellationToken);

        Assert.Equal("stale", content);
    }

    [Fact]
    public async Task FetchAsync_DropsStaleEtagWhenResponseHasNone()
    {
        using var temp = new TempDir();
        var cachePath = temp.Combine("index.json");
        await File.WriteAllTextAsync(cachePath, "old", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(cachePath + ".etag", "\"v1\"", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow - TimeSpan.FromDays(2));
        using var http = new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok("new")));

        var content = await CatalogCache.FetchAsync(
            http, temp.Path, "index.json", "https://example.invalid/index.json", true,
            TestContext.Current.CancellationToken);

        Assert.Equal("new", content);
        Assert.False(File.Exists(cachePath + ".etag"));
    }

    [Fact]
    public async Task FetchAsync_ConcurrentFetchesOfSameKeyDoNotCollide()
    {
        using var temp = new TempDir();
        var payload = new string('x', 200_000);
        using var http = new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok(payload)));

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => CatalogCache.FetchAsync(
            http, temp.Path, "same.json", "https://example.invalid/same.json", false,
            TestContext.Current.CancellationToken))));

        Assert.All(results, r => Assert.Equal(payload, r));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task FetchAsync_SendsStrongEtagUnchanged()
    {
        using var temp = new TempDir();
        var cachePath = temp.Combine("index.json");
        await File.WriteAllTextAsync(cachePath, "cached", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(cachePath + ".etag", "\"abc\"", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow - TimeSpan.FromDays(2));
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var http = new HttpClient(handler);

        var content = await CatalogCache.FetchAsync(
            http, temp.Path, "index.json", "https://example.invalid/index.json", true,
            TestContext.Current.CancellationToken);

        Assert.Equal("cached", content);
        Assert.Equal("\"abc\"", handler.Received.Single().Headers.IfNoneMatch.Single().ToString());
    }

    [Fact]
    public void IsFresh_TimestampFarInTheFutureIsStale()
    {
        Assert.True(CatalogCache.IsFresh(DateTime.UtcNow.AddMinutes(-5)));
        Assert.False(CatalogCache.IsFresh(DateTime.UtcNow.AddDays(30)));
        Assert.False(CatalogCache.IsFresh(DateTime.UtcNow - CatalogCache.Ttl - TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void IsFresh_SlightlyFutureTimestampOfAFileServerIsStillFresh()
    {
        Assert.True(CatalogCache.IsFresh(DateTime.UtcNow.AddSeconds(30)));
        Assert.False(CatalogCache.IsFresh(DateTime.UtcNow.AddHours(2)));
    }
}
