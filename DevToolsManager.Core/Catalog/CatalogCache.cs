using System.Net;
using System.Net.Http.Headers;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Catalog;

/// <summary>
///     On-disk cache for catalog JSON shared by all catalog clients: entries are served from disk
///     for <see cref="Ttl" />, then revalidated (with ETag when <c>useEtag</c> is set). On network
///     failure — including HTTP timeouts — a stale cached copy is returned if one exists.
///     Writes are atomic, so concurrent fetches of the same key (e.g. two tabs loading the
///     .NET index at once) never collide or observe half-written files.
/// </summary>
public static class CatalogCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    public static async Task<string> FetchAsync(
        HttpClient http,
        string cacheDir,
        string cacheKey,
        string url,
        bool useEtag,
        CancellationToken ct)
    {
        Directory.CreateDirectory(cacheDir);
        var cachePath = PathSafety.CombineSafe(cacheDir, cacheKey);
        var etagPath = cachePath + ".etag";

        if (File.Exists(cachePath) && IsFresh(File.GetLastWriteTimeUtc(cachePath)))
        {
            return await File.ReadAllTextAsync(cachePath, ct);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (useEtag && File.Exists(cachePath) && File.Exists(etagPath))
            {
                var etag = (await File.ReadAllTextAsync(etagPath, ct)).Trim();
                if (EntityTagHeaderValue.TryParse(etag, out var parsed))
                {
                    request.Headers.IfNoneMatch.Add(parsed);
                }
            }

            using var response = await http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.NotModified && File.Exists(cachePath))
            {
                File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow);

                return await File.ReadAllTextAsync(cachePath, ct);
            }

            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync(ct);
            await AtomicFile.WriteAllTextAsync(cachePath, content, ct);

            var responseEtag = response.Headers.ETag?.ToString();
            if (useEtag && responseEtag is not null)
            {
                await AtomicFile.WriteAllTextAsync(etagPath, responseEtag, ct);
            }
            else if (File.Exists(etagPath))
            {
                // Never pair fresh content with a stale validator.
                File.Delete(etagPath);
            }

            return content;
        }
        catch (Exception ex) when (IsNetworkFailure(ex, ct) && File.Exists(cachePath))
        {
            return await File.ReadAllTextAsync(cachePath, ct);
        }
    }

    /// <summary>
    ///     Within <see cref="Ttl" />. A timestamp in the future (the clock was set back, or the file
    ///     came from another machine) counts as stale; it would otherwise be fresh forever. A few
    ///     minutes ahead is still fresh: on a network home the file server stamps the files with its
    ///     own clock, and a slightly fast server would otherwise defeat the cache for good.
    /// </summary>
    internal static bool IsFresh(DateTime lastWriteUtc)
    {
        var age = DateTime.UtcNow - lastWriteUtc;
        return age >= -ClockSkewTolerance && age < Ttl;
    }

    private static readonly TimeSpan ClockSkewTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Network errors and HttpClient timeouts (a <see cref="TaskCanceledException" /> that the
    ///     caller did not request) qualify for the stale-cache fallback; user cancellation does not.
    /// </summary>
    private static bool IsNetworkFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);
}
