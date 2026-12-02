using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Catalog.Node;

/// <summary>
/// Catalog client for the official Node.js binary distributions
/// (<c>https://nodejs.org/dist/index.json</c>). The archives are self-contained and include
/// npm, npx and corepack, so no admin rights are needed. Checksums come from the per-release
/// <c>SHASUMS256.txt</c>.
/// </summary>
public sealed partial class NodeCatalogClient
{
    private const string DistUrl = "https://nodejs.org/dist";

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly IPlatformIntegration _platform;

    public NodeCatalogClient(HttpClient http, IPlatformIntegration platform)
    {
        _http = http;
        _platform = platform;
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    /// <summary>
    /// Stable releases with a build for the current platform, newest first. With
    /// <paramref name="latestOnly" /> only the newest LTS release is returned — the sensible
    /// default for "install Node.js". The LTS codename (e.g. "Jod") is reported as
    /// <see cref="IdeRelease.Build" />; it is empty for non-LTS ("Current") releases.
    /// </summary>
    public async Task<IReadOnlyList<IdeRelease>> GetReleasesAsync(bool latestOnly = false, CancellationToken ct = default)
    {
        var json = await CatalogCache.FetchAsync(
            _http, _platform.CacheDir, "node-index.json", $"{DistUrl}/index.json", false, ct);
        var entries = JsonSerializer.Deserialize<List<NodeIndexEntryDto>>(json, JsonOpts) ?? [];
        var (fileKey, archiveSuffix) = DistFile(_platform.CurrentRid);

        var releases = entries
            .Where(e => e.Files.Contains(fileKey))
            .Select(e => (Entry: e, Version: e.Version.TrimStart('v')))
            .Where(x => PathSafety.IsValidSdkVersion(x.Version) && !x.Version.Contains('-'))
            .Select(x => new IdeRelease(
                IdeProduct.NodeJs,
                x.Version,
                x.Entry.LtsName,
                $"{DistUrl}/v{x.Version}/node-v{x.Version}-{archiveSuffix}",
                $"{DistUrl}/v{x.Version}/SHASUMS256.txt",
                0,
                $"node-v{x.Version}-{archiveSuffix}"))
            .OrderByDescending(r => r.Version, VersionComparer.Instance)
            .ToList();

        return latestOnly
            ? releases.Where(r => r.Build.Length > 0).Take(1).ToList()
            : releases;
    }

    /// <summary>Looks the archive up in the release's <c>SHASUMS256.txt</c>.</summary>
    public async Task<string> FetchSha256Async(IdeRelease release, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(release.ChecksumUrl, ct);
        response.EnsureSuccessStatusCode();
        var content = await response.Content.ReadAsStringAsync(ct);

        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == release.FileName && Sha256HexRegex().IsMatch(parts[0]))
            {
                return parts[0];
            }
        }

        throw new InvalidDataException($"{release.ChecksumUrl} has no SHA-256 for {release.FileName}.");
    }

    /// <summary>
    /// The index's file key and the archive suffix for a RID. Linux uses .tar.gz (not .tar.xz,
    /// which .NET cannot decompress), Windows the .zip build.
    /// </summary>
    public static (string FileKey, string ArchiveSuffix) DistFile(string rid) => rid switch
    {
        "linux-x64" => ("linux-x64", "linux-x64.tar.gz"),
        "linux-arm64" => ("linux-arm64", "linux-arm64.tar.gz"),
        "win-x64" => ("win-x64-zip", "win-x64.zip"),
        "win-arm64" => ("win-arm64-zip", "win-arm64.zip"),
        _ => throw new PlatformNotSupportedException($"Node.js has no binary build for RID '{rid}'."),
    };

    private sealed class NodeIndexEntryDto
    {
        [JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonPropertyName("files")]
        public List<string> Files { get; set; } = [];

        /// <summary><c>false</c> for Current releases, the codename (e.g. "Jod") for LTS ones.</summary>
        [JsonPropertyName("lts")]
        public JsonElement Lts { get; set; }

        public string LtsName => Lts.ValueKind == JsonValueKind.String ? Lts.GetString() ?? "" : "";
    }
}
