using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;

namespace DevToolsManager.App.ViewModels;

/// <summary>pi coding agent (pi.dev): install / update via the managed Node.js, plus its model config.</summary>
public sealed class PiTabViewModel : ProductTabViewModel
{
    private readonly PiAgentManager _pi;
    private readonly IPlatformIntegration _platform;
    private readonly PiConfigViewModel _config = new();
    private readonly SystemToolDetector _systemTools;

    public PiTabViewModel(PiAgentManager pi, IPlatformIntegration platform, SystemToolDetector systemTools)
    {
        _systemTools = systemTools;
        _pi = pi;
        _platform = platform;
    }

    public override string DisplayName => "pi (coding agent)";

    public override string Tagline =>
        "Terminal coding agent from pi.dev, installed with the managed Node.js. Configure the model it uses below.";

    public override ViewModelBase? ExtraPanel => _config;

    protected override Task<IReadOnlyList<SystemInstall>> DetectSystemInstallsAsync(CancellationToken ct) =>
        _systemTools.DetectAsync(SystemTool.Pi, ct);

    protected override async Task LoadStateAsync(CancellationToken ct)
    {
        _config.Reload();

        if (NodeToolchain.FindManaged(_platform) is null)
        {
            Status = ProductInstallStatus.CatalogUnavailable;
            ErrorMessage = "pi needs Node.js. Install it on the Node.js page first.";
            return;
        }

        InstalledVersion = _pi.InstalledVersion();
        InstalledLocation = InstalledVersion is null ? "" : _pi.BinDir;
        LatestVersion = await Task.Run(() => _pi.ResolveVersionAsync("latest", ct), ct);
        Status = InstalledVersion switch
        {
            null => ProductInstallStatus.NotInstalled,
            _ when InstalledVersion == LatestVersion => ProductInstallStatus.UpToDate,
            _ => ProductInstallStatus.NeedsUpdate,
        };
    }

    protected override async Task PerformInstallAsync(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        progress.Report(new InstallProgress(0, null, InstallPhase.Extracting, $"npm install {PiAgentManager.PackageName}…"));

        await Task.Run(() => _pi.InstallAsync(LatestVersion!, ct), ct);
        InstalledLocation = _pi.BinDir;
    }
}
