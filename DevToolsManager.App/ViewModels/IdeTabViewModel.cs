using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Sideload;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.App.ViewModels;

/// <summary>
/// Common shape for the tabs of products installed below <c>ides/</c> — Rider, WebStorm, IntelliJ IDEA, DataGrip,
/// VS Code and Node.js. Concrete subclasses only supply <see cref="Product"/>.
/// </summary>
public abstract class IdeTabViewModel : ProductTabViewModel
{
    private readonly IdeCatalog _catalog;
    private readonly IdeInstaller _installer;
    private readonly IdeDiscovery _discovery;
    private readonly IPlatformIntegration _platform;
    private readonly StateManager _stateManager;
    private readonly IdeCatalogBrowserViewModel _allVersions;
    private readonly SystemToolDetector _systemTools;

    private IdeRelease? _latestRelease;

    protected IdeTabViewModel(
        IdeCatalog catalog,
        IdeInstaller installer,
        IdeDiscovery discovery,
        IdeSideloadScanner sideloadScanner,
        IPlatformIntegration platform,
        StateManager stateManager,
        SystemToolDetector systemTools)
    {
        _systemTools = systemTools;
        _catalog = catalog;
        _installer = installer;
        _discovery = discovery;
        _platform = platform;
        _stateManager = stateManager;
        _allVersions = new IdeCatalogBrowserViewModel(
            catalog, installer, discovery, sideloadScanner, Product,
            onInstalled: () => _ = RefreshAsync(CancellationToken.None));
    }

    protected abstract IdeProduct Product { get; }

    public override string DisplayName => IdeProductInfo.DisplayName(Product);
    public override string Tagline => IdeProductInfo.Comment(Product);
    public override bool SupportsOpen => IdeProductInfo.HasShortcut(Product);
    public override ViewModelBase? AllVersionsBrowser => _allVersions;

    protected override Task<IReadOnlyList<SystemInstall>> DetectSystemInstallsAsync(CancellationToken ct) =>
        _systemTools.DetectAsync(SystemToolDetector.ToSystemTool(Product), ct);

    protected override async Task LoadStateAsync(CancellationToken ct)
    {
        var releases = await _catalog.GetReleasesAsync(Product, latestOnly: true, ct);
        _latestRelease = releases.FirstOrDefault();

        if (_latestRelease is null)
        {
            Status = ProductInstallStatus.CatalogUnavailable;
            ErrorMessage = $"No {DisplayName} download available for this platform.";
            return;
        }

        LatestVersion = _latestRelease.Version;
        LatestSizeBytes = _latestRelease.Size;

        var state = _stateManager.Load();
        state.ActiveIdes.TryGetValue(IdeProductInfo.Code(Product), out var active);

        var current = _discovery.Scan(Product, active)
            .OrderByDescending(i => i.IsActive)
            .ThenByDescending(i => i.Version, VersionComparer.Instance)
            .FirstOrDefault();

        if (current is null)
        {
            InstalledVersion = null;
            InstalledLocation = "";
            Status = ProductInstallStatus.NotInstalled;
        }
        else
        {
            InstalledVersion = current.Version;
            InstalledLocation = current.InstallPath;
            Status = string.Equals(current.Version, _latestRelease.Version, StringComparison.OrdinalIgnoreCase)
                ? ProductInstallStatus.UpToDate
                : ProductInstallStatus.NeedsUpdate;
        }
    }

    protected override async Task PerformInstallAsync(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (_latestRelease is null)
        {
            throw new InvalidOperationException("Latest release not loaded.");
        }
        InstalledLocation = await _installer.InstallAsync(_latestRelease, progress, ct);
    }

    protected override Task LaunchInstalledAsync() => _installer.LaunchAsync(Product);

    protected override async Task OnAllVersionsExpandedAsync()
    {
        if (!_allVersions.HasLoaded && !_allVersions.IsLoading)
        {
            await _allVersions.LoadCommand.ExecuteAsync(null);
        }
    }
}

public sealed class RiderTabViewModel(
    IdeCatalog catalog,
    IdeInstaller installer,
    IdeDiscovery discovery,
    IdeSideloadScanner sideloadScanner,
    IPlatformIntegration platform,
    StateManager stateManager,
    SystemToolDetector systemTools)
    : IdeTabViewModel(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
{
    protected override IdeProduct Product => IdeProduct.Rider;
}

public sealed class WebStormTabViewModel(
    IdeCatalog catalog,
    IdeInstaller installer,
    IdeDiscovery discovery,
    IdeSideloadScanner sideloadScanner,
    IPlatformIntegration platform,
    StateManager stateManager,
    SystemToolDetector systemTools)
    : IdeTabViewModel(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
{
    protected override IdeProduct Product => IdeProduct.WebStorm;
}

public sealed class IntelliJTabViewModel(
    IdeCatalog catalog,
    IdeInstaller installer,
    IdeDiscovery discovery,
    IdeSideloadScanner sideloadScanner,
    IPlatformIntegration platform,
    StateManager stateManager,
    SystemToolDetector systemTools)
    : IdeTabViewModel(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
{
    protected override IdeProduct Product => IdeProduct.IntelliJ;
}

public sealed class DataGripTabViewModel(
    IdeCatalog catalog,
    IdeInstaller installer,
    IdeDiscovery discovery,
    IdeSideloadScanner sideloadScanner,
    IPlatformIntegration platform,
    StateManager stateManager,
    SystemToolDetector systemTools)
    : IdeTabViewModel(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
{
    protected override IdeProduct Product => IdeProduct.DataGrip;
}

public sealed class NodeTabViewModel(
    IdeCatalog catalog,
    IdeInstaller installer,
    IdeDiscovery discovery,
    IdeSideloadScanner sideloadScanner,
    IPlatformIntegration platform,
    StateManager stateManager,
    SystemToolDetector systemTools)
    : IdeTabViewModel(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
{
    protected override IdeProduct Product => IdeProduct.NodeJs;

    public override string Tagline =>
        "JavaScript runtime with npm, npx and corepack. \"Latest\" is the newest LTS release.";
}

public sealed class VsCodeTabViewModel : IdeTabViewModel
{
    private readonly VsCodeExtensionsViewModel _extensions;

    public VsCodeTabViewModel(
        IdeCatalog catalog,
        IdeInstaller installer,
        IdeDiscovery discovery,
        IdeSideloadScanner sideloadScanner,
        IPlatformIntegration platform,
        StateManager stateManager,
        SystemToolDetector systemTools,
        VsCodeExtensionManager extensionManager)
        : base(catalog, installer, discovery, sideloadScanner, platform, stateManager, systemTools)
    {
        _extensions = new VsCodeExtensionsViewModel(extensionManager);
    }

    protected override IdeProduct Product => IdeProduct.VsCode;

    public override ViewModelBase? ExtraPanel => _extensions;

    protected override async Task LoadStateAsync(CancellationToken ct)
    {
        // Extensions also work with a system VS Code, so refresh them even if the catalog fails.
        _ = _extensions.RefreshCommand.ExecuteAsync(null);
        await base.LoadStateAsync(ct);
    }
}
