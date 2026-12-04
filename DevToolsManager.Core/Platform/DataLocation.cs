namespace DevToolsManager.Core.Platform;

/// <summary>
/// Where the tools, cache and state live. <see cref="Note" /> explains a location the user
/// might not expect (an override, or a fallback); it is empty for the default.
/// </summary>
public sealed record DataLocation(string Path, string Note = "")
{
    /// <summary>Environment variable that overrides the data directory (an absolute path).</summary>
    public const string OverrideVariable = "DEVTOOLS_MANAGER_HOME";

    /// <summary>The override from <see cref="OverrideVariable" />, if it is set to an absolute path.</summary>
    public static DataLocation? FromOverride()
    {
        var value = Environment.GetEnvironmentVariable(OverrideVariable);

        return !string.IsNullOrWhiteSpace(value) && System.IO.Path.IsPathFullyQualified(value)
            ? new DataLocation(
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(value)),
                $"set by the {OverrideVariable} environment variable")
            : null;
    }
}
