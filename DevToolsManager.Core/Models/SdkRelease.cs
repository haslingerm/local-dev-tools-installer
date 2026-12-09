namespace DevToolsManager.Core.Models;

public record SdkRelease(
    string Version,
    string ChannelVersion,
    string DownloadUrl,
    string Hash,
    long Size,
    string FileName
)
{
    public bool IsInstalled { get; init; }
    public string? SideloadPath { get; init; }
    public bool HasSideload => SideloadPath is not null;

    /// <summary>A copy in the install cache: installs copy it instead of downloading (when its checksum matches).</summary>
    public string? CachedPath { get; init; }
    public bool IsHashVerified { get; init; } = true;
}
