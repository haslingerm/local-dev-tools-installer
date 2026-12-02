using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;

namespace DevToolsManager.Core.Setup;

/// <summary>One managed component: what is active, what else is installed, and where.</summary>
public sealed record ComponentStatus(
    string Name,
    string? ActiveVersion,
    IReadOnlyList<string> InstalledVersions,
    string Location,
    string Note = "");

/// <summary>
/// Snapshot of everything this tool manages — shared by the <c>status</c> command and the UI's
/// Overview tab. Cheap and synchronous (filesystem only); VS Code extensions are listed
/// separately because that needs the <c>code</c> CLI.
/// </summary>
public sealed class InventoryService
{
    private readonly IPlatformIntegration _platform;
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly IdeDiscovery _ideDiscovery;
    private readonly StateManager _state;
    private readonly PiAgentManager _pi;

    public InventoryService(
        IPlatformIntegration platform,
        SdkDiscovery sdkDiscovery,
        IdeDiscovery ideDiscovery,
        StateManager state,
        PiAgentManager pi)
    {
        _platform = platform;
        _sdkDiscovery = sdkDiscovery;
        _ideDiscovery = ideDiscovery;
        _state = state;
        _pi = pi;
    }

    public IReadOnlyList<ComponentStatus> GetComponents()
    {
        var state = _state.Load();
        var components = new List<ComponentStatus>();

        var sdks = _sdkDiscovery.Scan(state.ActiveVersion);
        var systemSdks = sdks.Count(s => s.Source == SdkSource.SystemInstalled);
        components.Add(new ComponentStatus(
            ".NET SDK",
            state.ActiveVersion,
            sdks.Where(s => s.Source == SdkSource.Managed).Select(s => s.Version).ToList(),
            _platform.InstallRoot,
            systemSdks > 0 ? $"{systemSdks} system SDK(s) also present (not managed)" : ""));

        foreach (var product in IdeProductInfo.All)
        {
            state.ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var active);
            components.Add(new ComponentStatus(
                IdeProductInfo.DisplayName(product),
                active,
                _ideDiscovery.Scan(product, active).Select(i => i.Version).ToList(),
                Path.Combine(_platform.IdeInstallRoot, IdeProductInfo.Slug(product))));
        }

        var piVersion = _pi.InstalledVersion();
        var model = PiConfigWriter.TryReadDefaultModel(PiConfigWriter.DefaultAgentDir());
        components.Add(new ComponentStatus(
            "pi (coding agent)",
            piVersion,
            piVersion is null ? [] : [piVersion],
            _pi.BinDir,
            model is null ? "" : $"model: {model}"));

        return components;
    }
}
