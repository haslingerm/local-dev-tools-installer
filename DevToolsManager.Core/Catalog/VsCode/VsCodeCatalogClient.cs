using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Catalog.VsCode;

/// <summary>
/// Catalog client for the VS Code update service (stable channel, archive builds — the
/// user-local, no-admin variant: <c>.zip</c> on Windows, <c>.tar.gz</c> on Linux).
/// <list type="bullet">
/// <item><c>api/update/{platform}/stable/latest</c> — latest build incl. SHA-256</item>
/// <item><c>api/releases/stable</c> — list of released versions</item>
/// <item><c>api/versions/{version}/{platform}/stable</c> — metadata incl. SHA-256 for one version</item>
/// </list>
/// </summary>
public sealed partial class VsCodeCatalogClient
{
    private const string BaseUrl = "https://update.code.visualstudio.com";

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly IPlatformIntegration _platform;

    public VsCodeCatalogClient(HttpClient http, IPlatformIntegration platform)
    {
        _http = http;
        _platform = platform;
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    public async Task<IReadOnlyList<IdeRelease>> GetReleasesAsync(bool latestOnly = false, CancellationToken ct = default)
    {
        var platform = PlatformId(_platform.CurrentRid);

        if (latestOnly)
        {
            var json = await CatalogCache.FetchAsync(
                _http, _platform.CacheDir, $"vscode-latest-{platform}.json",
                $"{BaseUrl}/api/update/{platform}/stable/latest", false, ct);
            var latest = JsonSerializer.Deserialize<VsCodeBuildDto>(json, JsonOpts);

            return latest is not null && PathSafety.IsValidIdeVersion(latest.ProductVersion)
                ? [ToRelease(latest.ProductVersion, latest.Version, platform) with { Sha256 = ValidSha256(latest.Sha256Hash) }]
                : [];
        }

        var listJson = await CatalogCache.FetchAsync(
            _http, _platform.CacheDir, "vscode-releases-stable.json",
            $"{BaseUrl}/api/releases/stable", false, ct);
        var versions = JsonSerializer.Deserialize<List<string>>(listJson, JsonOpts) ?? [];

        return versions
            .Where(PathSafety.IsValidIdeVersion)
            .Select(v => ToRelease(v, "", platform))
            .ToList();
    }

    /// <summary>The SHA-256 of the archive: inline when known, otherwise from the per-version metadata.</summary>
    public async Task<string> FetchSha256Async(IdeRelease release, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(release.Sha256))
        {
            return release.Sha256;
        }

        using var response = await _http.GetAsync(release.ChecksumUrl, ct);
        response.EnsureSuccessStatusCode();
        var dto = JsonSerializer.Deserialize<VsCodeBuildDto>(await response.Content.ReadAsStringAsync(ct), JsonOpts);

        return ValidSha256(dto?.Sha256Hash)
               ?? throw new InvalidDataException($"No SHA-256 published for VS Code {release.Version}.");
    }

    /// <summary>Update-service platform id for the archive build of the given RID.</summary>
    public static string PlatformId(string rid) => rid switch
    {
        "win-x64" => "win32-x64-archive",
        "win-arm64" => "win32-arm64-archive",
        "linux-x64" => "linux-x64",
        "linux-arm64" => "linux-arm64",
        _ => throw new PlatformNotSupportedException($"VS Code has no archive build for RID '{rid}'."),
    };

    /// <summary>Archive file name for a version — also the sideload naming convention.</summary>
    public static string ArchiveFileName(string rid, string version) =>
        string.Create(CultureInfo.InvariantCulture,
            $"VSCode-{PlatformId(rid)}-{version}{(rid.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.gz")}");

    private IdeRelease ToRelease(string version, string commit, string platform) => new(
        IdeProduct.VsCode,
        version,
        commit,
        $"{BaseUrl}/{version}/{platform}/stable",
        $"{BaseUrl}/api/versions/{version}/{platform}/stable",
        0,
        ArchiveFileName(_platform.CurrentRid, version));

    private static string? ValidSha256(string? value) =>
        value is not null && Sha256HexRegex().IsMatch(value) ? value : null;

    private sealed class VsCodeBuildDto
    {
        [JsonPropertyName("productVersion")]
        public string ProductVersion { get; set; } = "";

        /// <summary>The commit hash.</summary>
        [JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonPropertyName("sha256hash")]
        public string? Sha256Hash { get; set; }
    }
}
