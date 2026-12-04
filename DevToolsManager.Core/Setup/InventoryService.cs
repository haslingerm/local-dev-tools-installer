using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;

namespace DevToolsManager.Core.Setup;

/// <summary>
/// One component: what this tool manages (active version, other installed versions, where) and
/// what is installed system-wide by other means.
/// </summary>
public sealed record ComponentStatus(
    string Name,
    string? ActiveVersion,
    IReadOnlyList<string> InstalledVersions,
    string Location,
    string Note = "")
{
    public IReadOnlyList<SystemInstall> SystemInstalls { get; init; } = [];

    /// <summary>The IDE / editor / runtime this row is about, if it is one of the <c>ides/</c> products.</summary>
    public IdeProduct? Product { get; init; }
}

/// <summary>
/// Snapshot of everything this tool manages plus system-wide installations — shared by the
/// <c>status</c> command and the UI's Overview page. VS Code extensions are listed separately.
/// </summary>
public sealed class InventoryService
{
    private readonly IPlatformIntegration _platform;
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly IdeDiscovery _ideDiscovery;
    private readonly StateManager _state;
    private readonly PiAgentManager _pi;
    private readonly SystemToolDetector _systemTools;
    private readonly NpmGlobalPackages _npmPackages;
    private readonly DotnetToolPackages _dotnetTools;

    public InventoryService(
        IPlatformIntegration platform,
        SdkDiscovery sdkDiscovery,
        IdeDiscovery ideDiscovery,
        StateManager state,
        PiAgentManager pi,
        SystemToolDetector systemTools,
        NpmGlobalPackages npmPackages,
        DotnetToolPackages dotnetTools)
    {
        _npmPackages = npmPackages;
        _dotnetTools = dotnetTools;
        _platform = platform;
        _sdkDiscovery = sdkDiscovery;
        _ideDiscovery = ideDiscovery;
        _state = state;
        _pi = pi;
        _systemTools = systemTools;
    }

    public async Task<IReadOnlyList<ComponentStatus>> GetComponentsAsync(CancellationToken ct = default)
    {
        var state = _state.Load();
        var components = new List<(ComponentStatus Status, SystemTool? Tool)>();

        var sdks = _sdkDiscovery.Scan(state.ActiveVersion);
        components.Add((new ComponentStatus(
            ".NET SDK",
            state.ActiveVersion,
            sdks.Where(s => s.Source == SdkSource.Managed).Select(s => s.Version).ToList(),
            _platform.InstallRoot), SystemTool.DotnetSdk));

        foreach (var product in IdeProductInfo.All)
        {
            state.ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var active);
            components.Add((new ComponentStatus(
                IdeProductInfo.DisplayName(product),
                active,
                _ideDiscovery.Scan(product, active).Select(i => i.Version).ToList(),
                Path.Combine(_platform.IdeInstallRoot, IdeProductInfo.Slug(product))) { Product = product },
                SystemToolDetector.ToSystemTool(product)));
        }

        var piVersion = _pi.InstalledVersion();
        var model = PiConfigWriter.TryReadDefaultModel(PiConfigWriter.DefaultAgentDir());
        components.Add((new ComponentStatus(
            "pi (coding agent)",
            piVersion,
            piVersion is null ? [] : [piVersion],
            _pi.BinDir,
            model is null ? "" : $"model: {model}"), SystemTool.Pi));

        components.Add((PackagesStatus(".NET tools", _dotnetTools, []), null));
        components.Add((PackagesStatus("npm packages", _npmPackages, [PiAgentManager.PackageName]), null));

        var systemInstalls = await Task.WhenAll(components.Select(c => c.Tool is { } tool
            ? DetectSafeAsync(tool, ct)
            : Task.FromResult<IReadOnlyList<SystemInstall>>([])));

        return components.Select((c, i) => c.Status with { SystemInstalls = systemInstalls[i] }).ToList();
    }

    /// <summary>Global packages: "2 installed", with the packages and versions as the note.</summary>
    private static ComponentStatus PackagesStatus(string name, IGlobalPackageManager manager, string[] exclude)
    {
        var packages = manager.ListInstalled().Where(p => !exclude.Contains(p.Id)).ToList();

        return new ComponentStatus(
            name,
            packages.Count == 0 ? null : $"{packages.Count} installed",
            [],
            manager.BinDir,
            string.Join(", ", packages.Select(p => $"{p.Id} {p.Version}")));
    }

    private async Task<IReadOnlyList<SystemInstall>> DetectSafeAsync(SystemTool tool, CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => _systemTools.DetectAsync(tool, ct), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }
}
