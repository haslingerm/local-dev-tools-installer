using DevToolsManager.Core.Models;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Catalog;

/// <summary>Picks channels and SDKs out of the .NET release metadata.</summary>
public static class DotnetReleaseSelector
{
    // Supported, non-preview phases. "preview" / "go-live" channels are excluded on purpose:
    // "install latest" must not silently hand out a preview SDK.
    private static readonly string[] StablePhases = ["active", "maintenance"];

    /// <summary>
    /// The newest stable channel; falls back to the newest channel of any phase only when the
    /// index contains no stable channel at all.
    /// </summary>
    public static ReleasesIndexEntry? LatestStableChannel(IEnumerable<ReleasesIndexEntry> entries)
    {
        var ordered = entries
            .OrderByDescending(e => e.ChannelVersion, VersionComparer.Instance)
            .ToList();

        return ordered.FirstOrDefault(e => StablePhases.Contains(e.SupportPhase, StringComparer.OrdinalIgnoreCase))
               ?? ordered.FirstOrDefault();
    }

    /// <summary>The highest SDK version (prereleases sort below their release).</summary>
    public static SdkRelease? LatestSdk(IEnumerable<SdkRelease> releases) =>
        releases.OrderByDescending(r => r.Version, VersionComparer.Instance).FirstOrDefault();
}
