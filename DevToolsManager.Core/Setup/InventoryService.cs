using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;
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

    public InventoryService(
        IPlatformIntegration platform,
        SdkDiscovery sdkDiscovery,
        IdeDiscovery ideDiscovery,
        StateManager state,
        PiAgentManager pi,
        SystemToolDetector systemTools)
    {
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
        var components = new List<(ComponentStatus Status, SystemTool Tool)>();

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
                Path.Combine(_platform.IdeInstallRoot, IdeProductInfo.Slug(product))),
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

        var systemInstalls = await Task.WhenAll(components.Select(c => DetectSafeAsync(c.Tool, ct)));

        return components.Select((c, i) => c.Status with { SystemInstalls = systemInstalls[i] }).ToList();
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
