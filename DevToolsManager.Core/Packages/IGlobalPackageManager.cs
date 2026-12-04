namespace DevToolsManager.Core.Packages;

/// <summary>Package ecosystems whose command-line tools can be installed for the user.</summary>
public enum PackageKind
{
    /// <summary>Global npm package (e.g. <c>@angular/cli</c>), installed with the managed Node.js.</summary>
    Npm,

    /// <summary>.NET tool from NuGet (e.g. <c>dotnet-ef</c>).</summary>
    DotnetTool,
}

/// <summary>An installed package: id and version.</summary>
public sealed record InstalledPackage(string Id, string Version);

/// <summary>
/// Installs command-line tools of one ecosystem into a directory below the data dir whose
/// launcher directory (<see cref="BinDir" />) is on the user's PATH — the "global" packages of
/// that ecosystem, kept out of the user profile and independent of the toolchain version.
/// </summary>
public interface IGlobalPackageManager
{
    public PackageKind Kind { get; }

    /// <summary>"npm package" / ".NET tool" — used in step names.</summary>
    public string DisplayKind { get; }

    /// <summary>Directory holding the launchers; put on the user's PATH.</summary>
    public string BinDir { get; }

    /// <summary>Why packages cannot be installed right now (missing toolchain), or <c>null</c>.</summary>
    public string? MissingToolchain { get; }

    /// <summary>Whether <paramref name="id" /> is a valid package id for this ecosystem.</summary>
    public bool IsValidId(string id);

    /// <summary>The exact version <paramref name="spec" /> ("latest", "9", "9.0.1", ...) resolves to.</summary>
    public Task<string> ResolveVersionAsync(string id, string spec, CancellationToken ct = default);

    /// <summary>The installed version of <paramref name="id" />, or <c>null</c>.</summary>
    public string? InstalledVersion(string id);

    public IReadOnlyList<InstalledPackage> ListInstalled();

    /// <summary>Installs (or updates / downgrades to) exactly <paramref name="version" /> and puts <see cref="BinDir" /> on PATH.</summary>
    public Task InstallAsync(string id, string version, CancellationToken ct = default);

    /// <summary>Idempotently puts <see cref="BinDir" /> on the user's PATH.</summary>
    public Task EnsureOnPathAsync(CancellationToken ct = default);
}
