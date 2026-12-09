namespace DevToolsManager.Core.Models;

/// <summary>
/// A single IDE release surfaced by <c>JetBrainsCatalogClient</c> (or constructed
/// in-place for sideload scenarios). Mirror of <see cref="SdkRelease"/> for IDEs.
/// For JetBrains the hash is fetched lazily at install time from the sidecar
/// .sha256 URL; for VS Code it is either known up front (<see cref="Sha256"/>,
/// from the "latest" endpoint) or fetched from the per-version metadata URL.
/// </summary>
public record IdeRelease(
    IdeProduct Product,
    string Version,
    string Build,
    string DownloadUrl,
    string ChecksumUrl,
    long Size,
    string FileName)
{
    public bool IsInstalled { get; init; }
    public string? Sha256 { get; init; }
    public string? SideloadPath { get; init; }
    public bool HasSideload => SideloadPath is not null;

    /// <summary>A copy in the install cache: installs copy it instead of downloading (when its checksum matches).</summary>
    public string? CachedPath { get; init; }
}
