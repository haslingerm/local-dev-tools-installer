using System.Diagnostics;
using System.Security.Cryptography;
using DevToolsManager.Core.Models;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Downloads (or copies from the install cache) one file, hashing it on the way, so it is read
/// only once. Shared by installs and by filling an install cache.
/// </summary>
public static class FileDownloader
{
    private const long SizeTolerance = 64 * 1024;

    // Download progress is reported at most this often; reporting every 80 KB chunk
    // floods the UI dispatcher with thousands of callbacks per install.
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    // HttpClient.Timeout only covers getting the response headers; a connection (or a network
    // share) that stops delivering data mid-file would otherwise hang the install forever.
    internal static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(90);

    // Waits before the retries of a download that failed in a way that may pass (connection
    // dropped or stalled, server error); the download starts over.
    internal static TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)];

    /// <summary>
    /// Downloads <paramref name="url" /> to <paramref name="destination" /> (through a unique
    /// <c>.part</c> file, so a failed download never leaves a partial file under the final name).
    /// Transient failures are retried. <paramref name="expectedSize" /> (0: unknown) bounds the size.
    /// </summary>
    /// <returns>The file's hash (hex).</returns>
    public static async Task<string> DownloadAsync(
        HttpClient http,
        string url,
        string destination,
        HashAlgorithmName algorithm,
        long expectedSize = 0,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await DownloadOnceAsync(http, url, destination, algorithm, expectedSize, progress, ct);
            }
            catch (Exception ex) when (attempt < RetryDelays.Length && IsTransient(ex, ct))
            {
                await Task.Delay(RetryDelays[attempt], ct);
            }
        }
    }

    /// <summary>
    /// Copies <paramref name="source" /> (e.g. on a read-only network share) to
    /// <paramref name="destination" />, failing when the share stops delivering data.
    /// </summary>
    /// <returns>The file's hash (hex).</returns>
    public static async Task<string> CopyAsync(
        string source,
        string destination,
        HashAlgorithmName algorithm,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous);
        return await WriteAsync(src, destination, algorithm, src.Length, long.MaxValue, 0, progress, ct);
    }

    /// <summary>The hash (hex) of a file.</summary>
    public static async Task<string> HashFileAsync(string path, HashAlgorithmName algorithm, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(algorithm);
        var buf = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            hash.AppendData(buf, 0, read);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Compares hex digests, ignoring case and dashes.</summary>
    public static bool HashEquals(string actual, string expected) =>
        expected.Length > 0 && actual.Equals(expected.Replace("-", ""), StringComparison.OrdinalIgnoreCase);

    /// <summary>Failures a new attempt may get past; not ones the server answered clearly (404, size).</summary>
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

    private static async Task<string> DownloadOnceAsync(
        HttpClient http, string url, string destination, HashAlgorithmName algorithm, long expectedSize,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : null);
        var maxAllowed = expectedSize > 0 ? expectedSize + SizeTolerance : long.MaxValue;
        await using var src = await response.Content.ReadAsStreamAsync(ct);

        return await WriteAsync(src, destination, algorithm, total, maxAllowed, expectedSize, progress, ct);
    }

    private static async Task<string> WriteAsync(
        Stream src, string destination, HashAlgorithmName algorithm, long? total, long maxAllowed, long expectedSize,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var partPath = $"{destination}.{Guid.NewGuid():N}.part";
        try
        {
            using var hash = IncrementalHash.CreateHash(algorithm);
            await using (var dest = File.Create(partPath))
            {
                var buf = new byte[81920];
                long written = 0;
                int read;
                var sinceLastReport = Stopwatch.StartNew();
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);

                while ((read = await ReadWithStallTimeoutAsync(src, buf, stall, ct)) > 0)
                {
                    written += read;
                    if (written > maxAllowed)
                    {
                        throw new InvalidOperationException(
                            $"Download exceeds expected size {expectedSize} bytes (received {written}).");
                    }

                    hash.AppendData(buf, 0, read);
                    await dest.WriteAsync(buf.AsMemory(0, read), ct);

                    if (sinceLastReport.Elapsed >= ProgressInterval)
                    {
                        progress?.Report(new InstallProgress(written, total, InstallPhase.Downloading));
                        sinceLastReport.Restart();
                    }
                }

                progress?.Report(new InstallProgress(written, total, InstallPhase.Downloading));

                if (expectedSize > 0 && written < expectedSize - SizeTolerance)
                {
                    throw new InvalidOperationException(
                        $"Download truncated: expected {expectedSize} bytes, received {written}.");
                }
            }

            File.Move(partPath, destination, true);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch
        {
            TryDelete(partPath);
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

    private static void TryDelete(string path)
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
