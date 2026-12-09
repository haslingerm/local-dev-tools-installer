using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsManager.Core.VsCode;

/// <summary>A downloadable <c>.vsix</c> of one extension version for one platform.</summary>
/// <param name="TargetPlatform">The Marketplace platform (<c>linux-x64</c>, <c>win32-x64</c>), or <c>null</c> for a universal package.</param>
/// <param name="Sha256">The SHA-256 the Marketplace publishes for the package, when it does.</param>
/// <param name="Dependencies">Extensions it depends on or bundles (extension pack).</param>
public sealed record MarketplaceVsix(
    string Id, string Version, string? TargetPlatform, string Url, string? Sha256, IReadOnlyList<string> Dependencies);

/// <summary>
/// Looks extensions up on the Visual Studio Marketplace (the gallery API VS Code itself uses), to
/// download their <c>.vsix</c> packages into an install cache.
/// </summary>
public sealed class VsCodeMarketplaceClient
{
    private const string QueryUrl = "https://marketplace.visualstudio.com/_apis/public/gallery/extensionquery";
    private const string VsixAsset = "Microsoft.VisualStudio.Services.VSIXPackage";

    // IncludeVersions | IncludeFiles | IncludeVersionProperties | IncludeAssetUri
    private const int QueryFlags = 0x1 | 0x2 | 0x10 | 0x80;
    private const int FilterByName = 7;

    private readonly HttpClient _http;

    public VsCodeMarketplaceClient(HttpClient http) => _http = http;

    /// <summary>The Marketplace platform of a RID.</summary>
    public static string TargetPlatform(string rid) => rid switch
    {
        "linux-x64" => "linux-x64",
        "linux-arm64" => "linux-arm64",
        "win-x64" => "win32-x64",
        "win-arm64" => "win32-arm64",
        _ => throw new PlatformNotSupportedException($"No VS Code extension platform for RID '{rid}'."),
    };

    /// <summary>
    /// The package of <paramref name="id" /> for <paramref name="rid" />: exactly
    /// <paramref name="version" />, or without one the newest release (not pre-release). <c>null</c>
    /// when there is no such extension or version.
    /// </summary>
    public async Task<MarketplaceVsix?> FindAsync(string id, string? version, string rid, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["filters"] = new JsonArray(new JsonObject
            {
                ["criteria"] = new JsonArray(new JsonObject { ["filterType"] = FilterByName, ["value"] = id }),
                ["pageSize"] = 1,
            }),
            ["flags"] = QueryFlags,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, QueryUrl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json;api-version=7.2-preview.1");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        return Pick(doc.RootElement, id, version, TargetPlatform(rid));
    }

    /// <summary>Picks the package from an <c>extensionquery</c> response (versions are listed newest first).</summary>
    internal static MarketplaceVsix? Pick(JsonElement response, string id, string? version, string targetPlatform)
    {
        if (!response.TryGetProperty("results", out var results) || results.GetArrayLength() == 0 ||
            !results[0].TryGetProperty("extensions", out var extensions) || extensions.GetArrayLength() == 0)
        {
            return null;
        }

        var extension = extensions[0];
        var name = $"{Text(extension.GetProperty("publisher"), "publisherName")}.{Text(extension, "extensionName")}";
        if (!name.Equals(id, StringComparison.OrdinalIgnoreCase) || !extension.TryGetProperty("versions", out var versions))
        {
            return null;
        }

        foreach (var candidate in versions.EnumerateArray())
        {
            var candidateVersion = Text(candidate, "version");
            var platform = candidate.TryGetProperty("targetPlatform", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString()
                : null;
            var properties = Properties(candidate);
            if ((platform is not null && platform != targetPlatform) ||
                (version is not null && candidateVersion != version) ||
                (version is null && properties.GetValueOrDefault("Microsoft.VisualStudio.Code.PreRelease") == "true"))
            {
                continue;
            }

            var url = candidate.TryGetProperty("files", out var files)
                ? files.EnumerateArray().Where(f => Text(f, "assetType") == VsixAsset).Select(f => Text(f, "source")).FirstOrDefault()
                : null;
            url ??= Text(candidate, "assetUri") is { Length: > 0 } assetUri ? $"{assetUri}/{VsixAsset}" : null;
            if (url is null)
            {
                continue;
            }

            var dependencies = new[] { "Microsoft.VisualStudio.Code.ExtensionDependencies", "Microsoft.VisualStudio.Code.ExtensionPack" }
                .SelectMany(key => (properties.GetValueOrDefault(key) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(d => ExtensionSources.TryParse(d, out var parsed, out _) && parsed is MarketplaceExtension)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var sha256 = properties.GetValueOrDefault("Microsoft.VisualStudio.Services.VsixSha256");

            return new MarketplaceVsix(name, candidateVersion, platform, url,
                sha256 is { Length: 64 } ? sha256 : null, dependencies);
        }

        return null;
    }

    private static Dictionary<string, string?> Properties(JsonElement version)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (version.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateArray())
            {
                result[Text(property, "key")] = property.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()
                    : null;
            }
        }

        return result;
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
