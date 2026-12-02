using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Tests.TestSupport;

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
            SmokeTest = (_, _) => ValueTask.FromResult<SmokeTestResult>(new SmokeTestFailed("nope"))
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

                return ValueTask.FromResult<SmokeTestResult>(new SmokeTestPassed(""));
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

    private static InstallRequest Request(TempDir temp, string expectedHash, bool isHashVerified) => new(
        "https://example.invalid/archive.tar.gz",
        "archive.tar.gz",
        expectedHash,
        HashAlgorithmName.SHA256,
        0,
        isHashVerified,
        null,
        temp.Combine("sdks", "1.0.0"),
        (_, _) => ValueTask.FromResult<SmokeTestResult>(new SmokeTestPassed("ok")));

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
}
