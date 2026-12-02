using System.Text.RegularExpressions;

namespace DevToolsManager.Core.VsCode;

/// <summary>A Marketplace extension, optionally pinned to a version (<c>publisher.name@1.2.3</c>).</summary>
public sealed record MarketplaceExtension(string Id, string? Version)
{
    public override string ToString() => Version is null ? Id : $"{Id}@{Version}";
}

/// <summary>A local <c>.vsix</c> package (offline installs).</summary>
public sealed record VsixFile(string Path)
{
    public override string ToString() => Path;
}

/// <summary>What to install into VS Code.</summary>
public union ExtensionSource(MarketplaceExtension, VsixFile)
{
    // A union does not forward ToString() to its case value; without this, string
    // interpolation prints the union's type name.
    public override string ToString() => this switch
    {
        MarketplaceExtension extension => extension.ToString(),
        VsixFile vsix => vsix.ToString(),
    };
}

public static partial class ExtensionSources
{
    // publisher.name — the Marketplace identifier grammar (letters, digits, '-'; case-insensitive).
    [GeneratedRegex(@"^(?<id>[A-Za-z0-9][A-Za-z0-9-]*\.[A-Za-z0-9][A-Za-z0-9-]*)(?:@(?<ver>\d+\.\d+\.\d+(?:-[A-Za-z0-9.]+)?))?$")]
    private static partial Regex ExtensionIdRegex();

    /// <summary>
    /// Characters that cmd.exe would interpret even inside quotes (<c>%</c> expands variables)
    /// or that break its quoting. Rejected in everything passed to <c>code.cmd</c> on Windows.
    /// </summary>
    internal static readonly char[] CmdMetaChars = ['"', '&', '|', '<', '>', '^', '%', '!', '\n', '\r'];

    /// <summary>
    /// Parses <c>publisher.name</c>, <c>publisher.name@1.2.3</c> or a path to an existing
    /// <c>.vsix</c> file.
    /// </summary>
    public static bool TryParse(string text, out ExtensionSource source, out string error)
    {
        source = default;
        error = "";
        var trimmed = text.Trim();

        if (trimmed.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase))
        {
            var fullPath = System.IO.Path.GetFullPath(trimmed);
            if (fullPath.IndexOfAny(CmdMetaChars) >= 0)
            {
                error = $"VSIX path contains unsupported characters: '{trimmed}'.";
                return false;
            }

            if (!File.Exists(fullPath))
            {
                error = $"VSIX file not found: '{trimmed}'.";
                return false;
            }

            source = new VsixFile(fullPath);
            return true;
        }

        var match = ExtensionIdRegex().Match(trimmed);
        if (!match.Success)
        {
            error = $"'{trimmed}' is neither an extension id (publisher.name[@version]) nor a .vsix file.";
            return false;
        }

        source = new MarketplaceExtension(
            match.Groups["id"].Value,
            match.Groups["ver"].Success ? match.Groups["ver"].Value : null);
        return true;
    }
}
