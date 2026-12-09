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
            (archivePath, var downloadedHash) = await FetchArchiveAsync(request, progress, ct);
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

    /// <summary>
    /// The archive as a local file in the cache dir: copied from the install cache when it has a
    /// copy, otherwise (or when that copy is unreadable or damaged) downloaded.
    /// </summary>
    /// <returns>The local archive and its hash (hex, computed while copying / downloading).</returns>
    private async Task<(string Path, string Hash)> FetchArchiveAsync(
        InstallRequest request,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_platform.CacheDir);
        // Unique name: two concurrent downloads of the same archive (the desktop app and a
        // headless setup) must not delete each other's file when done. The file name stays at the
        // end, as the extractor picks the format by extension.
        var local = PathSafety.CombineSafe(_platform.CacheDir, $"{Guid.NewGuid():N}-{request.FileName}");

        if (request.CachedArchivePath is { } cached && request.IsHashVerified)
        {
            string problem;
            try
            {
                progress?.Report(new InstallProgress(0, null, InstallPhase.Downloading, "Copying from the install cache..."));
                var hash = await FileDownloader.CopyAsync(cached, local, request.HashAlgorithm, progress, ct);
                if (FileDownloader.HashEquals(hash, request.ExpectedHash))
                {
                    return (local, hash);
                }

                problem = "its checksum does not match";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
            {
                problem = ex.Message;
            }

            TryDeleteFile(local);
            if (string.IsNullOrEmpty(request.DownloadUrl))
            {
                throw new InvalidOperationException($"The install cache copy of {request.FileName} is unusable ({problem}).");
            }

            progress?.Report(new InstallProgress(0, null, InstallPhase.Downloading,
                $"The install cache copy is unusable ({problem}); downloading instead."));
        }

        var downloaded = await FileDownloader.DownloadAsync(
            _http, request.DownloadUrl, local, request.HashAlgorithm, request.ExpectedSize, progress, ct);
        return (local, downloaded);
    }

    private static void CheckHash(string actual, string expectedHash, bool required)
    {
        if (required && !FileDownloader.HashEquals(actual, expectedHash))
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
