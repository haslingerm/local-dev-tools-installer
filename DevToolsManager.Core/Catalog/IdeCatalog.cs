using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.Models;

namespace DevToolsManager.Core.Catalog;

/// <summary>Dispatches IDE catalog queries to the right vendor client.</summary>
public sealed class IdeCatalog
{
    private readonly JetBrainsCatalogClient _jetBrains;
    private readonly VsCodeCatalogClient _vsCode;
    private readonly NodeCatalogClient _node;

    public IdeCatalog(JetBrainsCatalogClient jetBrains, VsCodeCatalogClient vsCode, NodeCatalogClient node)
    {
        _jetBrains = jetBrains;
        _vsCode = vsCode;
        _node = node;
    }

    public Task<IReadOnlyList<IdeRelease>> GetReleasesAsync(
        IdeProduct product, bool latestOnly = false, CancellationToken ct = default, string? rid = null) =>
        IdeProductInfo.Family(product) switch
        {
            IdeFamily.JetBrains => _jetBrains.GetReleasesAsync(product, latestOnly, ct, rid),
            IdeFamily.VsCode => _vsCode.GetReleasesAsync(latestOnly, ct, rid),
            IdeFamily.NodeJs => _node.GetReleasesAsync(latestOnly, ct, rid),
            _ => throw new ArgumentOutOfRangeException(nameof(product), product, null),
        };

    public Task<string> FetchSha256Async(IdeRelease release, CancellationToken ct = default) =>
        IdeProductInfo.Family(release.Product) switch
        {
            IdeFamily.JetBrains => _jetBrains.FetchSha256Async(release.ChecksumUrl, ct),
            IdeFamily.VsCode => _vsCode.FetchSha256Async(release, ct),
            IdeFamily.NodeJs => _node.FetchSha256Async(release, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(release), release.Product, null),
        };
}
