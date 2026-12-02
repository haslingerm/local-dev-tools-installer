using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Sideload;

public record IdeSideloadEntry(JetBrainsProduct Product, string Version, string Rid, string Path);

/// <summary>
/// Scans for IDE archives placed next to the app executable or in the
/// <c>sideload-ides/</c> sub-folder of the data dir. Filenames must match
/// JetBrains' default download naming, e.g. <c>Rider-2026.1.1.win.zip</c> or
/// <c>WebStorm-2026.1.0-aarch64.tar.gz</c>. Only archives for the current platform
/// (OS from the extension, architecture from the <c>-aarch64</c> suffix) are returned.
/// </summary>
public sealed class IdeSideloadScanner
{
    private const string Arm64Suffix = "-aarch64";

    private static readonly (string Prefix, JetBrainsProduct Product)[] Prefixes =
    [
        ("Rider-",     JetBrainsProduct.Rider),
        ("WebStorm-",  JetBrainsProduct.WebStorm),
    ];

    private readonly IPlatformIntegration _platform;

    public IdeSideloadScanner(IPlatformIntegration platform) => _platform = platform;

    public IReadOnlyList<IdeSideloadEntry> Scan()
    {
        var results = new List<IdeSideloadEntry>();
        ScanDirectory(AppContext.BaseDirectory, results);
        if (Directory.Exists(_platform.IdeSideloadDir))
        {
            ScanDirectory(_platform.IdeSideloadDir, results);
        }

        // A Windows .win.zip next to the exe on Linux (or an x64 archive on arm64) contains a
        // valid build.txt too, so it would pass the smoke test and install a foreign build.
        // First occurrence wins (exe dir before sideload dir) so consumers can key by version.
        return results
            .Where(e => e.Rid == _platform.CurrentRid)
            .DistinctBy(e => (e.Product, e.Version.ToLowerInvariant()))
            .ToList();
    }

    private static void ScanDirectory(string dir, List<IdeSideloadEntry> results)
    {
        foreach (var (prefix, product) in Prefixes)
        {
            foreach (var file in Directory.EnumerateFiles(dir, $"{prefix}*"))
            {
                var entry = TryParse(file, prefix, product);
                if (entry is not null)
                {
                    results.Add(entry);
                }
            }
        }
    }

    internal static IdeSideloadEntry? TryParse(string filePath, string prefix, JetBrainsProduct product)
    {
        var name = System.IO.Path.GetFileName(filePath);
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string stripped;
        string os;
        if (name.EndsWith(".win.zip", StringComparison.OrdinalIgnoreCase))
        {
            stripped = name[..^".win.zip".Length];
            os = "win";
        }
        else if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            stripped = name[..^".tar.gz".Length];
            os = "linux";
        }
        else
        {
            return null;
        }

        var versionPart = stripped[prefix.Length..];
        var arch = "x64";
        if (versionPart.EndsWith(Arm64Suffix, StringComparison.OrdinalIgnoreCase))
        {
            versionPart = versionPart[..^Arm64Suffix.Length];
            arch = "arm64";
        }

        return PathSafety.IsValidIdeVersion(versionPart)
            ? new IdeSideloadEntry(product, versionPart, $"{os}-{arch}", filePath)
            : null;
    }
}
