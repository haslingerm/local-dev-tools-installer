using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class ProductInstallerTests
{
    [Fact]
    public async Task InstallAsync_RefusesCatalogInstallWithoutChecksum()
    {
        using var temp = new TempDir();
        var handler = new StubHttpHandler(_ => StubHttpHandler.Ok("never"));
        var installer = new ProductInstaller(new HttpClient(handler), PlatformSubstitute.Create(temp.Path));

        var request = Request(temp, expectedHash: "", isHashVerified: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.InstallAsync(request, null, TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task InstallAsync_RemovesPartialDownloadOnFailure()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var installer = new ProductInstaller(
            new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok(new byte[1_000_000]))), platform);

        // Expected size far below what the server sends → aborts mid-download.
        var request = Request(temp, expectedHash: "ab", isHashVerified: true) with { ExpectedSize = 1000 };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.InstallAsync(request, null, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(platform.CacheDir));
    }

    [Fact]
    public async Task InstallAsync_FailedSmokeTestLeavesNoStagingOrTarget()
    {
        using var temp = new TempDir();
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var installer = new ProductInstaller(new HttpClient(), PlatformSubstitute.Create(temp.Path));
        var request = Request(temp, Sha256Of(archive), true) with
        {
            SideloadPath = archive,
            SmokeTest = (_, _) => Task.FromResult<SmokeTestResult>(new SmokeTestFailed("nope"))
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.InstallAsync(request, null, TestContext.Current.CancellationToken));

        Assert.Contains("nope", ex.Message);
        Assert.False(Directory.Exists(request.TargetInstallDir));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(request.TargetInstallDir)!, ".staging-*"));
    }

    [Fact]
    public async Task InstallAsync_InstallsVerifiedArchive()
    {
        using var temp = new TempDir();
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var installer = new ProductInstaller(new HttpClient(), PlatformSubstitute.Create(temp.Path));
        var request = Request(temp, Sha256Of(archive), true) with { SideloadPath = archive };

        var installed = await installer.InstallAsync(request, null, TestContext.Current.CancellationToken);

        Assert.Equal("hi", await File.ReadAllTextAsync(Path.Combine(installed, "hello.txt"),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InstallAsync_RejectsHashMismatch()
    {
        using var temp = new TempDir();
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var installer = new ProductInstaller(new HttpClient(), PlatformSubstitute.Create(temp.Path));
        var request = Request(temp, new string('0', 64), true) with { SideloadPath = archive };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.InstallAsync(request, null, TestContext.Current.CancellationToken));

        Assert.Contains("Hash mismatch", ex.Message);
    }

    [Fact]
    public async Task InstallAsync_DoesNotRunPipelineOnCallersSynchronizationContext()
    {
        using var temp = new TempDir();
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var installer = new ProductInstaller(new HttpClient(), PlatformSubstitute.Create(temp.Path));
        var uiContext = new PoolBackedContext();
        SynchronizationContext? contextDuringSmokeTest = uiContext;
        var request = Request(temp, Sha256Of(archive), true) with
        {
            SideloadPath = archive,
            SmokeTest = (_, _) =>
            {
                contextDuringSmokeTest = SynchronizationContext.Current;

                return Task.FromResult<SmokeTestResult>(new SmokeTestPassed(""));
            }
        };

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(uiContext);
        try
        {
            await installer.InstallAsync(request, null, TestContext.Current.CancellationToken);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        // Extraction, hashing and the smoke test must not be marshalled onto a UI context.
        Assert.NotSame(uiContext, contextDuringSmokeTest);
    }

    /// <summary>Stands in for a UI context: runs posted work on the pool, but with itself installed.</summary>
    private sealed class PoolBackedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            ThreadPool.QueueUserWorkItem(_ =>
            {
                SetSynchronizationContext(this);
                d(state);
            });
    }

    [Fact]
    public async Task InstallAsync_UsesTheInstallCacheCopy_WithoutDownloading()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var archive = CreateTarGz(temp, ("hello.txt", "from the cache"));
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("offline"));

        var installed = await new ProductInstaller(new HttpClient(handler), platform).InstallAsync(
            Request(temp, Sha256Of(archive), true) with { CachedArchivePath = archive }, null, TestContext.Current.CancellationToken);

        Assert.Equal("from the cache",
            await File.ReadAllTextAsync(Path.Combine(installed, "hello.txt"), TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Requests);
        Assert.True(File.Exists(archive)); // the (read-only) cache is left alone
    }

    [Fact]
    public async Task InstallAsync_DamagedInstallCacheCopy_FallsBackToTheDownload()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var archive = CreateTarGz(temp, ("hello.txt", "downloaded"));
        var bytes = await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken);
        var damaged = temp.Combine("damaged.tar.gz");
        await File.WriteAllBytesAsync(damaged, bytes[..^10], TestContext.Current.CancellationToken);
        var handler = new StubHttpHandler(_ => StubHttpHandler.Ok(bytes));
        var messages = new List<string>();

        var installed = await new ProductInstaller(new HttpClient(handler), platform).InstallAsync(
            Request(temp, Sha256Of(archive), true) with { CachedArchivePath = damaged },
            new SyncProgress(p => messages.Add(p.Message)), TestContext.Current.CancellationToken);

        Assert.Equal("downloaded", await File.ReadAllTextAsync(Path.Combine(installed, "hello.txt"), TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Requests);
        Assert.Contains(messages, m => m.Contains("checksum does not match", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallAsync_MissingInstallCacheFile_FallsBackToTheDownload()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var bytes = await File.ReadAllBytesAsync(CreateTarGz(temp, ("hello.txt", "downloaded")), TestContext.Current.CancellationToken);
        var handler = new StubHttpHandler(_ => StubHttpHandler.Ok(bytes));

        await new ProductInstaller(new HttpClient(handler), platform).InstallAsync(
            Request(temp, Convert.ToHexString(SHA256.HashData(bytes)), true) with { CachedArchivePath = temp.Combine("gone.tar.gz") },
            null, TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.Requests);
    }

    /// <summary>Reports synchronously (<see cref="Progress{T}" /> posts to the thread pool).</summary>
    private sealed class SyncProgress(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }

    private static InstallRequest Request(TempDir temp, string expectedHash, bool isHashVerified) => new(
        "https://example.invalid/archive.tar.gz",
        "archive.tar.gz",
        expectedHash,
        HashAlgorithmName.SHA256,
        0,
        isHashVerified,
        null,
        temp.Combine("sdks", "1.0.0"),
        (_, _) => Task.FromResult<SmokeTestResult>(new SmokeTestPassed("ok")));

    private static string CreateTarGz(TempDir temp, params (string Name, string Content)[] files)
    {
        var source = Directory.CreateDirectory(temp.Combine("src-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (var (name, content) in files)
        {
            File.WriteAllText(Path.Combine(source, name), content);
        }

        var archive = temp.Combine("archive-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        using (var fs = File.Create(archive))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        {
            TarFile.CreateFromDirectory(source, gz, false);
        }

        Debug.Assert(File.Exists(archive));

        return archive;
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);

        return Convert.ToHexString(SHA256.HashData(stream));
    }

    [Fact]
    public async Task InstallAsync_StallingDownloadFailsAfterARetry()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream()),
        });
        var installer = new ProductInstaller(new HttpClient(handler), platform);
        var (previousStall, previousRetries) = (FileDownloader.StallTimeout, FileDownloader.RetryDelays);
        FileDownloader.StallTimeout = TimeSpan.FromMilliseconds(300);
        FileDownloader.RetryDelays = [TimeSpan.Zero];
        try
        {
            var ex = await Assert.ThrowsAsync<TimeoutException>(() => installer.InstallAsync(
                Request(temp, "ab", true), null, TestContext.Current.CancellationToken));
            Assert.Contains("stalled", ex.Message);
            Assert.Equal(2, handler.Requests); // retried once, then gave up
        }
        finally
        {
            (FileDownloader.StallTimeout, FileDownloader.RetryDelays) = (previousStall, previousRetries);
        }

        Assert.Empty(Directory.GetFiles(platform.CacheDir));
    }

    [Fact]
    public async Task InstallAsync_RetriesServerErrorsButNotNotFound()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var bytes = await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken);
        var calls = 0;
        var flaky = new StubHttpHandler(_ => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : StubHttpHandler.Ok(bytes));
        var missing = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var previous = FileDownloader.RetryDelays;
        FileDownloader.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero];
        try
        {
            await new ProductInstaller(new HttpClient(flaky), platform).InstallAsync(
                Request(temp, Convert.ToHexString(SHA256.HashData(bytes)), true), null, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<HttpRequestException>(() => new ProductInstaller(new HttpClient(missing), platform)
                .InstallAsync(Request(temp, "ab", true) with { TargetInstallDir = temp.Combine("sdks", "2.0.0") },
                    null, TestContext.Current.CancellationToken));
        }
        finally
        {
            FileDownloader.RetryDelays = previous;
        }

        Assert.Equal(2, flaky.Requests);
        Assert.Equal(1, missing.Requests);
    }

    [Fact]
    public async Task InstallAsync_DownloadWithWrongHashLeavesNothingBehind()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var installer = new ProductInstaller(
            new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok(new byte[4096]))), platform);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => installer.InstallAsync(
            Request(temp, Convert.ToHexString(SHA256.HashData([1, 2, 3])), true), null, TestContext.Current.CancellationToken));

        Assert.Contains("Hash mismatch", ex.Message);
        Assert.Empty(Directory.GetFiles(platform.CacheDir));
        Assert.False(Directory.Exists(temp.Combine("sdks", "1.0.0")));
    }

    [Fact]
    public async Task InstallAsync_VerifiesTheDownloadWhileStreaming()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        var archive = CreateTarGz(temp, ("hello.txt", "hi"));
        var bytes = await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken);
        var installer = new ProductInstaller(new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Ok(bytes))), platform);

        var installed = await installer.InstallAsync(
            Request(temp, Convert.ToHexString(SHA256.HashData(bytes)), true), null, TestContext.Current.CancellationToken);

        Assert.Equal("hi", await File.ReadAllTextAsync(Path.Combine(installed, "hello.txt"), TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(platform.CacheDir));
    }

    [Fact]
    public async Task InstallAsync_StagingDirSurvivesAConcurrentLeftoverSweep()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Path);
        // Like the .NET SDK tarballs: a "./" entry, whose (old) timestamp tar extraction restores
        // on the staging directory itself.
        var old = DateTimeOffset.UtcNow.AddDays(-30);
        var archive = temp.Combine("sdk.tar.gz");
        await using (var fs = File.Create(archive))
        await using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        await using (var writer = new TarWriter(gz, TarEntryFormat.Pax))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "./") { ModificationTime = old },
                TestContext.Current.CancellationToken);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "./dotnet")
            {
                ModificationTime = old,
                DataStream = new MemoryStream("x"u8.ToArray()),
            }, TestContext.Current.CancellationToken);
        }

        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken)));
        var request = new InstallRequest(
            "https://example.invalid/sdk.tar.gz",
            "sdk.tar.gz",
            hash,
            HashAlgorithmName.SHA256,
            0,
            true,
            archive,
            temp.Combine("sdks", "1.0.0"),
            (staging, _) =>
            {
                // Another install of the same product starts meanwhile and sweeps leftovers.
                DirectoryTree.SweepLeftovers(Path.GetDirectoryName(staging)!, TimeSpan.FromDays(1));

                return Task.FromResult<SmokeTestResult>(File.Exists(Path.Combine(staging, "dotnet"))
                    ? new SmokeTestPassed("ok")
                    : new SmokeTestFailed("the staging directory was swept away"));
            });

        var installed = await new ProductInstaller(new HttpClient(), platform)
            .InstallAsync(request, null, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(installed, "dotnet")));
    }

    /// <summary>A response body that never delivers a byte.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    }
}
