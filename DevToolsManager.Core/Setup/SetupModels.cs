using DevToolsManager.Core.JetBrains;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Core.Setup;

/// <summary>Newest release (for Node.js: newest LTS; for .NET: newest stable channel).</summary>
public sealed record LatestVersion;

/// <summary>
/// An exact version, or a version line: if no release matches exactly, the newest release
/// starting with <c>Version + "."</c> is used (<c>22</c> → newest 22.x, <c>2026.1</c> →
/// 2026.1 or newest 2026.1.x). For .NET, one or two parts select a channel (<c>11</c>, <c>11.0</c>).
/// </summary>
public sealed record SpecificVersion(string Version);

public union VersionRequest(LatestVersion, SpecificVersion);

/// <summary>A global npm package or .NET tool to install: <c>@angular/cli</c>, <c>dotnet-ef@9</c>.</summary>
public sealed record PackageRequest(PackageKind Kind, string Id, VersionRequest Version)
{
    public override string ToString() => Version switch
    {
        LatestVersion => Id,
        SpecificVersion specific => $"{Id}@{specific.Version}",
    };
}

/// <summary>A JetBrains Marketplace plugin for one IDE: <c>rider:izhangzhihao.rainbow.brackets</c>.</summary>
public sealed record JetBrainsPluginRequest(IdeProduct Product, string PluginId)
{
    public override string ToString() => $"{IdeProductInfo.Slug(Product)}:{PluginId}";
}

/// <summary>A database driver for one JetBrains IDE: <c>datagrip:postgresql</c>.</summary>
public sealed record DatabaseDriverRequest(IdeProduct Product, DatabaseDriver Driver)
{
    public override string ToString() => $"{IdeProductInfo.Slug(Product)}:{Driver.Name}";
}

/// <summary>Everything a headless <c>setup</c> run should ensure.</summary>
public sealed record SetupRequest
{
    public VersionRequest? Dotnet { get; init; }

    /// <summary>IDEs, VS Code and Node.js to install / activate.</summary>
    public IReadOnlyDictionary<IdeProduct, VersionRequest> Products { get; init; } =
        new Dictionary<IdeProduct, VersionRequest>();

    public VersionRequest? Pi { get; init; }

    public PiModelConfig? PiModel { get; init; }

    public IReadOnlyList<ExtensionSource> VsCodeExtensions { get; init; } = [];

    /// <summary>Global npm packages and .NET tools, in the order given.</summary>
    public IReadOnlyList<PackageRequest> Packages { get; init; } = [];

    /// <summary>JetBrains plugins to install, per IDE.</summary>
    public IReadOnlyList<JetBrainsPluginRequest> JetBrainsPlugins { get; init; } = [];

    /// <summary>Database drivers to download for the IDEs' database tools, per IDE (experimental).</summary>
    public IReadOnlyList<DatabaseDriverRequest> DatabaseDrivers { get; init; } = [];

    /// <summary>Explicit VS Code CLI for extension installs (otherwise: managed, then system).</summary>
    public string? VsCodeCli { get; init; }

    /// <summary>
    /// The install cache to use (<c>--install-cache</c>); <c>null</c>: the automatic one (on the all
    /// drive).
    /// </summary>
    public string? InstallCache { get; init; }

    /// <summary>
    /// Fill the install cache in this directory with everything the request needs (for
    /// <see cref="Platforms" />) instead of installing it (<c>--download-only</c>).
    /// </summary>
    public string? DownloadOnly { get; init; }

    /// <summary>Platforms (RIDs) to download for with <see cref="DownloadOnly" />; empty: the default ones.</summary>
    public IReadOnlyList<string> Platforms { get; init; } = [];

    /// <summary>Resolve and report only; change nothing.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Install even when exactly the requested version is already installed system-wide (by a
    /// package manager, JetBrains Toolbox, nvm, ...). By default such a step is skipped.
    /// </summary>
    public bool IgnoreSystemInstalls { get; init; }

    public bool IsEmpty =>
        !Dotnet.HasValue && Products.Count == 0 && !Pi.HasValue && PiModel is null && VsCodeExtensions.Count == 0 &&
        Packages.Count == 0 && JetBrainsPlugins.Count == 0 && DatabaseDrivers.Count == 0;
}

public sealed record StepSucceeded(string Step, string Detail);

/// <summary>Nothing to do — e.g. the requested version is already installed and active.</summary>
public sealed record StepSkipped(string Step, string Reason);

public sealed record StepFailed(string Step, string Error);

public union StepResult(StepSucceeded, StepSkipped, StepFailed);

/// <summary>Line-oriented output sink for headless runs.</summary>
public interface ISetupOutput
{
    public void WriteLine(string line);
}
