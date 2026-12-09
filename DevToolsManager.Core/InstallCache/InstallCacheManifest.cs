namespace DevToolsManager.Core.InstallCache;

/// <summary>
/// <c>manifest.json</c> of an install cache: what it holds and the checksums from the vendors'
/// catalogs (taken when the cache was filled), so installs can verify their copies — and pick a
/// cached version — without asking the catalogs.
/// </summary>
public sealed class InstallCacheManifest
{
    public int Format { get; set; } = 1;

    public List<InstallCacheEntry> Entries { get; set; } = [];
}

/// <summary>One cached file (or, for npm, the shared npm cache directory).</summary>
public sealed class InstallCacheEntry
{
    /// <summary>One of the <see cref="InstallCacheKinds" />.</summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// <c>dotnet</c> for SDKs, the product slug for IDEs / VS Code / Node.js (<c>rider</c>, <c>node</c>),
    /// the package id for .NET tools and npm packages, <c>publisher.name</c> for VS Code extensions.
    /// </summary>
    public string Id { get; set; } = "";

    public string Version { get; set; } = "";

    /// <summary>The platform (<c>linux-x64</c>, <c>win-x64</c>, ...), or <c>null</c> for any platform.</summary>
    public string? Rid { get; set; }

    /// <summary>Path relative to the cache directory, with <c>/</c> separators.</summary>
    public string File { get; set; } = "";

    public string? Sha256 { get; set; }

    public string? Sha512 { get; set; }

    public long Size { get; set; }

    /// <summary>Where the file came from; installs fall back to it when the cached copy is damaged.</summary>
    public string? DownloadUrl { get; set; }

    /// <summary>.NET: the channel (<c>11.0</c>).</summary>
    public string? ChannelVersion { get; set; }

    /// <summary>JetBrains: the build number; Node.js: the LTS codename; VS Code: the commit.</summary>
    public string? Build { get; set; }

    /// <summary>VS Code extensions: the extensions it depends on (also in the cache when available).</summary>
    public List<string>? Dependencies { get; set; }

    public DateTimeOffset Added { get; set; }
}

public static class InstallCacheKinds
{
    public const string DotnetSdk = "dotnet-sdk";
    public const string Ide = "ide";
    public const string DotnetTool = "dotnet-tool";
    public const string Npm = "npm";
    public const string VsCodeExtension = "vscode-extension";
}
