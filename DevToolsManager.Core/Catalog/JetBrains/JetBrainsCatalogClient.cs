using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Catalog.JetBrains;

/// <summary>
/// Catalog client for the JetBrains data-services releases endpoint.
/// One client serves all products — the product code is just a query parameter.
/// Caches responses on disk for 24 hours; falls back to stale cache on network
/// failure (same model as the .NET <c>ReleasesCatalogClient</c>).
/// </summary>
public sealed partial class JetBrainsCatalogClient
{
    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    private const string EndpointFormat =
        "https://data.services.jetbrains.com/products/releases?code={0}&type=release";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly IPlatformIntegration _platform;

    public JetBrainsCatalogClient(HttpClient http, IPlatformIntegration platform)
    {
        _http = http;
        _platform = platform;
    }

    /// <summary>
    /// Returns release entries for the given product, filtered to platform-appropriate
    /// downloads (Windows zip on win-x64/arm64, Linux tar.gz on linux-x64/arm64).
    /// Releases without a download for the current RID are skipped.
    /// </summary>
    public async Task<IReadOnlyList<IdeRelease>> GetReleasesAsync(
        IdeProduct product,
        bool latestOnly = false,
        CancellationToken ct = default)
    {
        if (IdeProductInfo.Family(product) != IdeFamily.JetBrains)
        {
            throw new ArgumentException($"{product} is not a JetBrains product.", nameof(product));
        }

        var code = IdeProductInfo.Code(product);
        var url = string.Format(CultureInfo.InvariantCulture, EndpointFormat, code);
        if (latestOnly)
        {
            url += "&latest=true";
        }

        var cacheKey = $"jetbrains-{code.ToLowerInvariant()}{(latestOnly ? "-latest" : "")}.json";
        var json = await FetchAsync(cacheKey, url, ct);

        var doc = JsonSerializer.Deserialize<Dictionary<string, List<JetBrainsReleaseDto>>>(json, JsonOpts);
        if (doc is null || !doc.TryGetValue(code, out var releases))
        {
            return [];
        }

        var downloadKey = DownloadKeyForRid(_platform.CurrentRid);
        var result = new List<IdeRelease>();

        foreach (var dto in releases)
        {
            if (!PathSafety.IsValidIdeVersion(dto.Version))
            {
                continue;
            }
            if (!dto.Downloads.TryGetValue(downloadKey, out var dl) || string.IsNullOrEmpty(dl.Link))
            {
                continue;
            }

            string fileName;
            try
            {
                fileName = Path.GetFileName(new Uri(dl.Link).AbsolutePath);
                PathSafety.RequireValidFileName(fileName, nameof(fileName));
            }
            catch
            {
                continue;
            }

            result.Add(new IdeRelease(
                Product: product,
                Version: dto.Version,
                Build: dto.Build,
                DownloadUrl: dl.Link,
                ChecksumUrl: dl.ChecksumLink ?? (dl.Link + ".sha256"),
                Size: dl.Size,
                FileName: fileName));
        }

        return result;
    }

    /// <summary>
    /// Fetches the SHA-256 sidecar (<c>&lt;archive&gt;.sha256</c>) and returns the
    /// hex digest. JetBrains sidecars are <c>&lt;digest&gt;  &lt;filename&gt;</c>;
    /// only the first whitespace-delimited token is the digest.
    /// </summary>
    public async Task<string> FetchSha256Async(string checksumUrl, CancellationToken ct = default)
    {
        // Small file (~120 bytes); not worth a disk cache. One GET per install.
        using var response = await _http.GetAsync(checksumUrl, ct);
        response.EnsureSuccessStatusCode();
        var content = (await response.Content.ReadAsStringAsync(ct)).Trim();

        var firstWhitespace = content.IndexOfAny([' ', '\t', '\r', '\n']);
        var digest = firstWhitespace < 0 ? content : content[..firstWhitespace];

        // An empty or garbled sidecar must not silently disable verification downstream.
        if (!Sha256HexRegex().IsMatch(digest))
        {
            throw new InvalidDataException($"Checksum file '{checksumUrl}' does not contain a SHA-256 digest.");
        }

        return digest;
    }

    private Task<string> FetchAsync(string cacheKey, string url, CancellationToken ct) =>
        CatalogCache.FetchAsync(_http, _platform.CacheDir, cacheKey, url, useEtag: false, ct);

    private static string DownloadKeyForRid(string rid) => rid switch
    {
        "win-x64" => "windowsZip",
        "win-arm64" => "windowsZipARM64",
        "linux-x64" => "linux",
        "linux-arm64" => "linuxARM64",
        _ => throw new PlatformNotSupportedException(
            $"JetBrains catalog has no download key for RID '{rid}'."),
    };
}
