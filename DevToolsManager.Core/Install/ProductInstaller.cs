using System.Diagnostics;
using System.Security.Cryptography;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Product-agnostic install pipeline shared by SDK and IDE installers.
/// Handles download → hash verify → bounded extract → smoke test → atomic swap.
/// Knows nothing about .NET versions, JetBrains products, or post-install glue.
/// Callers wrap it with product-specific logic.
/// </summary>
public sealed class ProductInstaller
{
    private const long DownloadSizeTolerance = 64 * 1024;

    // Download progress is reported at most this often; reporting every 80 KB chunk
    // floods the UI dispatcher with thousands of callbacks per install.
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    // HttpClient.Timeout only covers getting the response headers; a connection that stops
    // delivering data mid-body would otherwise hang the install forever.
    internal static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(90);

    // Waits before the retries of a download that failed in a way that may pass (connection
    // dropped or stalled, server error); the download starts over.
    internal static TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)];

    // Leftover staging / backup directories of crashed installs are removed after this long.
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private readonly HttpClient _http;
    private readonly IPlatformIntegration _platform;

    public ProductInstaller(HttpClient http, IPlatformIntegration platform)
    {
        _http = http;
        _platform = platform;
    }

    /// <summary>
    /// Runs the pipeline on the thread pool: hashing and decompressing hundreds of MB must not
    /// run on the caller's (UI) synchronization context. <see cref="Progress{T}"/> instances
    /// created on the UI thread still marshal their callbacks back to it.
    /// </summary>
    public Task<string> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default) =>
        Task.Run(() => InstallCoreAsync(request, progress, ct), ct);

    private async Task<string> InstallCoreAsync(
        InstallRequest request,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        if (request.IsHashVerified && string.IsNullOrWhiteSpace(request.ExpectedHash))
        {
            // A catalog entry without a checksum would otherwise silently skip verification.
            throw new InvalidOperationException(
                $"The catalog entry for '{request.FileName}' has no checksum; refusing to install unverified.");
        }

        var targetInstallDir = Path.GetFullPath(request.TargetInstallDir);
        var parent = Path.GetDirectoryName(targetInstallDir)
            ?? throw new ArgumentException(
                $"TargetInstallDir '{request.TargetInstallDir}' has no parent directory.",
                nameof(request));

        Directory.CreateDirectory(parent);
        DirectoryTree.SweepLeftovers(parent, LeftoverAge);
        var versionLeaf = Path.GetFileName(targetInstallDir);
        var stagingDir = Path.Combine(parent, $".staging-{versionLeaf}-{Guid.NewGuid():N}");
        var backupDir = targetInstallDir + ".backup-" + Guid.NewGuid().ToString("N");

        string archivePath;
        string? downloadedPath = null;
        if (request.SideloadPath is not null)
        {
            archivePath = request.SideloadPath;
        }
        else
        {
            PathSafety.RequireValidFileName(request.FileName, nameof(request.FileName));
            (archivePath, var downloadedHash) = await DownloadAsync(request, progress, ct);
            downloadedPath = archivePath;
            try
            {
                // Hashed while downloading: no second pass over hundreds of MB.
                CheckHash(downloadedHash, request.ExpectedHash, request.IsHashVerified);
            }
            catch
            {
                TryDeleteFile(downloadedPath);
                throw;
            }
        }

        try
        {
            if (downloadedPath is null)
            {
                await VerifyHashAsync(
                    archivePath,
                    request.ExpectedHash,
                    request.HashAlgorithm,
                    request.IsHashVerified,
                    progress,
                    ct);
            }

            progress?.Report(new InstallProgress(0, null, InstallPhase.Extracting, "Extracting..."));
            await ArchiveExtractor.ExtractAsync(archivePath, stagingDir, request.ExtractLimits, ct);
            // Tar extraction gives directories the archive's timestamps, the staging dir itself
            // too when the archive has a "./" entry (the .NET SDK tarballs do): it would then look
            // like a crashed install's leftover, and a concurrent install's sweep would delete it
            // while it is being smoke tested and swapped in.
            TryTouch(stagingDir);

            progress?.Report(new InstallProgress(0, null, InstallPhase.SmokeTesting, "Running smoke test..."));
            var smokeTest = await request.SmokeTest(stagingDir, ct);
            switch (smokeTest)
            {
                case SmokeTestPassed:
                {
                    break;
                }
                case SmokeTestFailed failed:
                {
                    throw new InvalidOperationException($"Smoke test failed:\n{failed.Reason}");
                }
                default:
                {
                    throw new UnreachableException();
                }
            }

            // The swap runs under a lock per target, so that two installs of the same version (the
            // desktop app and a headless setup) cannot interleave their moves — the rollback below
            // would otherwise delete the other one's freshly swapped-in install.
            var hadExisting = false;
            using (CrossProcessLock.Acquire(Path.Combine(parent, $".{versionLeaf}.swap.lock")))
            {
                hadExisting = Directory.Exists(targetInstallDir);
                if (hadExisting)
                {
                    Directory.Move(targetInstallDir, backupDir);
                    // A moved directory keeps its old timestamp: mark the backup as fresh, so a
                    // concurrent leftover sweep does not take it for a crashed install's.
                    TryTouch(backupDir);
                }

                try
                {
                    Directory.Move(stagingDir, targetInstallDir);
                }
                catch
                {
                    if (hadExisting && Directory.Exists(backupDir))
                    {
                        DirectoryTree.TryDelete(targetInstallDir);
                        Directory.Move(backupDir, targetInstallDir);
                    }
                    throw;
                }
            }

            if (hadExisting)
            {
                DirectoryTree.TryDelete(backupDir);
            }
        }
        catch
        {
            DirectoryTree.TryDelete(stagingDir);
            throw;
        }
        finally
        {
            if (downloadedPath is not null)
            {
                TryDeleteFile(downloadedPath);
            }
        }

        progress?.Report(new InstallProgress(0, null, InstallPhase.Done, request.CompletionMessage));
        return targetInstallDir;
    }

    /// <returns>The downloaded archive and its hash (hex, computed while downloading).</returns>
    private async Task<(string Path, string Hash)> DownloadAsync(
        InstallRequest request,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await DownloadOnceAsync(request, progress, ct);
            }
            catch (Exception ex) when (attempt < RetryDelays.Length && IsTransient(ex, ct))
            {
                await Task.Delay(RetryDelays[attempt], ct);
            }
        }
    }

    /// <summary>Failures a new attempt may get past; not ones the server or the catalog answered clearly (404, size).</summary>
    private static bool IsTransient(Exception ex, CancellationToken ct) => ex switch
    {
        OperationCanceledException when ct.IsCancellationRequested => false,
        HttpRequestException { StatusCode: { } status } => (int)status >= 500 || status == System.Net.HttpStatusCode.RequestTimeout ||
                                                          status == System.Net.HttpStatusCode.TooManyRequests,
        HttpRequestException => true,  // no response: connection refused / reset, DNS
        TimeoutException => true,      // stalled
        TaskCanceledException => true, // HttpClient.Timeout while waiting for the headers
        IOException => true,           // connection dropped mid-body
        _ => false,
    };

    private async Task<(string Path, string Hash)> DownloadOnceAsync(
        InstallRequest request,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_platform.CacheDir);
        // Unique names: two concurrent downloads of the same archive (the desktop app and a
        // headless setup) must neither share a handle nor delete each other's file when done. The
        // final name keeps the file name at the end, as the extractor picks the format by extension.
        var unique = Guid.NewGuid().ToString("N");
        var partPath = PathSafety.CombineSafe(_platform.CacheDir, $"{request.FileName}.{unique}.part");
        var finalPath = PathSafety.CombineSafe(_platform.CacheDir, $"{unique}-{request.FileName}");

        try
        {
            using var response = await _http.GetAsync(
                request.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength
                ?? (request.ExpectedSize > 0 ? request.ExpectedSize : null);
            var maxAllowed = request.ExpectedSize > 0
                ? request.ExpectedSize + DownloadSizeTolerance
                : long.MaxValue;

            using var hash = IncrementalHash.CreateHash(request.HashAlgorithm);
            await using (var src = await response.Content.ReadAsStreamAsync(ct))
            await using (var dest = File.Create(partPath))
            {
                var buf = new byte[81920];
                long downloaded = 0;
                int read;
                var sinceLastReport = Stopwatch.StartNew();
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);

                while ((read = await ReadWithStallTimeoutAsync(src, buf, stall, ct)) > 0)
                {
                    downloaded += read;
                    if (downloaded > maxAllowed)
                    {
                        throw new InvalidOperationException(
                            $"Download exceeds expected size {request.ExpectedSize} bytes (received {downloaded}).");
                    }
                    hash.AppendData(buf, 0, read);
                    await dest.WriteAsync(buf.AsMemory(0, read), ct);

                    if (sinceLastReport.Elapsed >= ProgressInterval)
                    {
                        progress?.Report(new InstallProgress(downloaded, total, InstallPhase.Downloading));
                        sinceLastReport.Restart();
                    }
                }

                progress?.Report(new InstallProgress(downloaded, total, InstallPhase.Downloading));

                if (request.ExpectedSize > 0 && downloaded < request.ExpectedSize - DownloadSizeTolerance)
                {
                    throw new InvalidOperationException(
                        $"Download truncated: expected {request.ExpectedSize} bytes, received {downloaded}.");
                }
            }

            File.Move(partPath, finalPath, true);
            return (finalPath, Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    /// <summary>One read that fails when no data arrives within <see cref="StallTimeout" />.</summary>
    private static async ValueTask<int> ReadWithStallTimeoutAsync(
        Stream src, byte[] buf, CancellationTokenSource stall, CancellationToken ct)
    {
        stall.CancelAfter(StallTimeout);
        try
        {
            return await src.ReadAsync(buf, stall.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The download stalled: no data received for {StallTimeout.TotalSeconds:0} seconds. Check the network connection and try again.");
        }
    }

    private static void CheckHash(string actual, string expectedHash, bool required)
    {
        if (required && !actual.Equals(expectedHash.Replace("-", ""), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Hash mismatch.\nExpected: {expectedHash}\nActual:   {actual}");
        }
    }

    private static async Task VerifyHashAsync(
        string path,
        string expectedHash,
        HashAlgorithmName algorithm,
        bool required,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(expectedHash))
        {
            // Only reachable for unverified (sideloaded) archives — see the guard in InstallCoreAsync.
            return;
        }

        progress?.Report(new InstallProgress(
            0, null, InstallPhase.Verifying, $"Verifying {algorithm.Name}..."));

        await using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(algorithm);
        var buf = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            hash.AppendData(buf, 0, read);
        }

        CheckHash(Convert.ToHexString(hash.GetHashAndReset()), expectedHash, required);
    }

    private static void TryTouch(string dir)
    {
        try
        {
            Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only protects against the leftover sweep
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }
}
