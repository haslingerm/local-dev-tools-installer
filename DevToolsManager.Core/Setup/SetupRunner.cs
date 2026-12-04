using System.Diagnostics;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Core.Setup;

/// <summary>
/// Executes a <see cref="SetupRequest" /> without UI: every step is idempotent (already
/// installed and active → skipped; installed but inactive → activated), failures are reported
/// per step and do not stop independent steps. A step whose exact version is already installed
/// system-wide (not by this tool) is skipped unless <see cref="SetupRequest.IgnoreSystemInstalls" />
/// is set. Order: .NET, .NET tools, Node.js, pi, pi model, npm packages, IDEs,
/// VS Code, VS Code extensions.
/// </summary>
public sealed class SetupRunner
{
    private const string SystemWide = "already installed system-wide";

    private static readonly IdeProduct[] ProductOrder =
        [IdeProduct.NodeJs, IdeProduct.Rider, IdeProduct.WebStorm, IdeProduct.IntelliJ, IdeProduct.DataGrip, IdeProduct.VsCode];

    private readonly ReleasesCatalogClient _dotnetCatalog;
    private readonly SdkInstaller _sdkInstaller;
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly SdkUninstaller _sdkSwitcher;
    private readonly BootstrapManager _bootstrap;
    private readonly IdeCatalog _ideCatalog;
    private readonly IdeInstaller _ideInstaller;
    private readonly IdeDiscovery _ideDiscovery;
    private readonly StateManager _state;
    private readonly VsCodeExtensionManager _extensions;
    private readonly PiAgentManager _pi;
    private readonly SystemToolDetector _systemTools;
    private readonly NpmGlobalPackages _npmPackages;
    private readonly DotnetToolPackages _dotnetTools;

    public SetupRunner(
        ReleasesCatalogClient dotnetCatalog,
        SdkInstaller sdkInstaller,
        SdkDiscovery sdkDiscovery,
        SdkUninstaller sdkSwitcher,
        BootstrapManager bootstrap,
        IdeCatalog ideCatalog,
        IdeInstaller ideInstaller,
        IdeDiscovery ideDiscovery,
        StateManager state,
        VsCodeExtensionManager extensions,
        PiAgentManager pi,
        SystemToolDetector systemTools,
        NpmGlobalPackages npmPackages,
        DotnetToolPackages dotnetTools)
    {
        _npmPackages = npmPackages;
        _dotnetTools = dotnetTools;
        _systemTools = systemTools;
        _dotnetCatalog = dotnetCatalog;
        _sdkInstaller = sdkInstaller;
        _sdkDiscovery = sdkDiscovery;
        _sdkSwitcher = sdkSwitcher;
        _bootstrap = bootstrap;
        _ideCatalog = ideCatalog;
        _ideInstaller = ideInstaller;
        _ideDiscovery = ideDiscovery;
        _state = state;
        _extensions = extensions;
        _pi = pi;
    }

    public async Task<IReadOnlyList<StepResult>> RunAsync(
        SetupRequest request, ISetupOutput output, CancellationToken ct = default)
    {
        var results = new List<StepResult>();
        await RunAsync(request, output, results, ct);

        return results;
    }

    /// <summary>
    /// Runs the request, appending each step's result to <paramref name="results" /> as soon as it
    /// finishes — so a cancelled run still reports what it already did.
    /// </summary>
    public async Task RunAsync(
        SetupRequest request, ISetupOutput output, ICollection<StepResult> results, CancellationToken ct = default)
    {

        if (request.Dotnet.HasValue)
        {
            results.Add(await RunStepAsync(".NET SDK", output,
                () => DotnetAsync(request.Dotnet.Value, request.DryRun, request.IgnoreSystemInstalls, output, ct), ct));
        }

        // .NET tools need the SDK, so they run right after it.
        await RunPackagesAsync(PackageKind.DotnetTool, request, output, results, ct);

        var vsCodeFromSystem = false;
        foreach (var product in ProductOrder)
        {
            if (request.Products.TryGetValue(product, out var version))
            {
                var result = await RunStepAsync(IdeProductInfo.DisplayName(product), output,
                    () => ProductAsync(product, version, request.DryRun, request.IgnoreSystemInstalls, output, ct), ct);
                results.Add(result);
                vsCodeFromSystem |= product == IdeProduct.VsCode &&
                                    result is StepSkipped skipped && skipped.Reason.Contains(SystemWide, StringComparison.Ordinal);
            }

            // pi depends on Node.js, so it runs right after it.
            if (product == IdeProduct.NodeJs)
            {
                if (request.Pi.HasValue)
                {
                    results.Add(await RunStepAsync("pi", output,
                        () => PiAsync(request.Pi.Value, request.DryRun, request.IgnoreSystemInstalls, ct), ct));
                }

                if (request.PiModel is not null)
                {
                    results.Add(await RunStepAsync("pi model", output,
                        () => PiModelAsync(request.PiModel, request.DryRun, ct), ct));
                }

                await RunPackagesAsync(PackageKind.Npm, request, output, results, ct);
            }
        }

        if (request.VsCodeExtensions.Count > 0)
        {
            foreach (var result in await ExtensionsAsync(request, vsCodeFromSystem, output, ct))
            {
                results.Add(result);
            }
        }
    }

    private async Task RunPackagesAsync(
        PackageKind kind, SetupRequest request, ISetupOutput output, ICollection<StepResult> results, CancellationToken ct)
    {
        IGlobalPackageManager manager = kind == PackageKind.Npm ? _npmPackages : _dotnetTools;
        // In a dry run, the toolchain may come from an earlier step of the same run.
        var toolchainInThisRun = kind == PackageKind.Npm
            ? request.Products.ContainsKey(IdeProduct.NodeJs)
            : request.Dotnet.HasValue;
        foreach (var package in request.Packages.Where(p => p.Kind == kind))
        {
            results.Add(await RunStepAsync($"{manager.DisplayKind} {package.Id}", output,
                () => PackageAsync(manager, package, request.DryRun, toolchainInThisRun, ct), ct));
        }
    }

    /// <summary>
    /// One global package (npm package or .NET tool): install, update or downgrade to the resolved
    /// version; skipped when exactly that version is installed.
    /// </summary>
    private static async Task<StepResult> PackageAsync(
        IGlobalPackageManager manager, PackageRequest package, bool dryRun, bool toolchainInThisRun, CancellationToken ct)
    {
        var step = $"{manager.DisplayKind} {package.Id}";
        var spec = package.Version switch
        {
            LatestVersion => "latest",
            SpecificVersion specific => specific.Version,
        };

        if (manager.MissingToolchain is { } missing)
        {
            return dryRun && toolchainInThisRun
                ? new StepSucceeded(step, $"would install {spec} once the toolchain of this run is installed")
                : new StepFailed(step, missing);
        }

        var target = await manager.ResolveVersionAsync(package.Id, spec, ct);
        var installed = manager.InstalledVersion(package.Id);
        var same = string.Equals(installed, target, StringComparison.OrdinalIgnoreCase);

        if (dryRun)
        {
            return new StepSucceeded(step, same
                ? $"{target} already installed"
                : installed is null ? $"would install {target}" : $"would change {installed} → {target}");
        }

        if (same)
        {
            await manager.EnsureOnPathAsync(ct);

            return new StepSkipped(step, $"{target} already installed ({manager.BinDir})");
        }

        await manager.InstallAsync(package.Id, target, ct);

        return new StepSucceeded(step, installed is null
            ? $"installed {target} in {manager.BinDir}"
            : $"changed {installed} → {target} ({manager.BinDir})");
    }

    private static async Task<StepResult> RunStepAsync(
        string step, ISetupOutput output, Func<Task<StepResult>> run, CancellationToken ct)
    {
        output.WriteLine($"==> {step}");
        StepResult result;
        try
        {
            result = await run();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new StepFailed(step, ex.Message);
        }

        output.WriteLine(Describe(result));

        return result;
    }

    public static string Describe(StepResult result) => result switch
    {
        StepSucceeded ok => $"    OK      {ok.Step}: {ok.Detail}",
        StepSkipped skipped => $"    SKIPPED {skipped.Step}: {skipped.Reason}",
        StepFailed failed => $"    FAILED  {failed.Step}: {failed.Error}",
    };

    private async Task<StepResult> DotnetAsync(
        VersionRequest version, bool dryRun, bool ignoreSystem, ISetupOutput output, CancellationToken ct)
    {
        const string Step = ".NET SDK";
        var index = await _dotnetCatalog.GetIndexAsync(ct);

        string? exactSdk = null;
        var channel = version switch
        {
            LatestVersion => DotnetReleaseSelector.LatestStableChannel(index),
            SpecificVersion specific => FindChannel(index, specific.Version, out exactSdk),
        };
        if (channel is null)
        {
            return new StepFailed(Step, $"No .NET channel matches '{Describe(version)}'.");
        }

        var releases = await _dotnetCatalog.GetReleasesForChannelAsync(channel, ct);
        var release = exactSdk is null
            ? DotnetReleaseSelector.LatestSdk(releases)
            : releases.FirstOrDefault(r => string.Equals(r.Version, exactSdk, StringComparison.OrdinalIgnoreCase));
        if (release is null)
        {
            return new StepFailed(Step, $"No SDK '{exactSdk ?? channel.ChannelVersion}' for this platform.");
        }

        var installed = _sdkDiscovery.Scan(_state.Load().ActiveVersion).FirstOrDefault(s =>
            s.Source == SdkSource.Managed &&
            string.Equals(s.Version, release.Version, StringComparison.OrdinalIgnoreCase));

        if (installed is null && !ignoreSystem &&
            await FindSystemInstallAsync(SystemTool.DotnetSdk, release.Version, ct) is { } system)
        {
            return SkippedForSystem(Step, release.Version, system);
        }

        if (dryRun)
        {
            return new StepSucceeded(Step, installed is null
                ? $"would install {release.Version} and make it the default"
                : installed.IsActive ? $"{release.Version} already installed and active" : $"would activate {release.Version}");
        }

        await _bootstrap.EnsureAsync(ct);

        if (installed is not null)
        {
            if (installed.IsActive)
            {
                return new StepSkipped(Step, $"{release.Version} already installed and active ({installed.InstallPath})");
            }

            await _sdkSwitcher.SwitchDefaultAsync(installed, ct);

            return new StepSucceeded(Step, $"{release.Version} already installed; made it the default ({installed.InstallPath})");
        }

        await _sdkInstaller.InstallAsync(release, new ConsoleProgress(output), ct);
        var fresh = _sdkDiscovery.Scan(null).First(s =>
            s.Source == SdkSource.Managed &&
            string.Equals(s.Version, release.Version, StringComparison.OrdinalIgnoreCase));
        await _sdkSwitcher.SwitchDefaultAsync(fresh, ct);

        return new StepSucceeded(Step, $"installed {release.Version} in {fresh.InstallPath} and made it the default");
    }

    /// <summary><c>11</c> / <c>11.0</c> select a channel; <c>11.0.100</c> an exact SDK in channel 11.0.</summary>
    private static ReleasesIndexEntry? FindChannel(
        IReadOnlyList<ReleasesIndexEntry> index, string version, out string? exactSdk)
    {
        var parts = version.Split('.');
        exactSdk = parts.Length >= 3 ? version : null;
        var channelKey = parts.Length == 1 ? $"{parts[0]}.0" : $"{parts[0]}.{parts[1]}";

        return index.FirstOrDefault(e => string.Equals(e.ChannelVersion, channelKey, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<StepResult> ProductAsync(
        IdeProduct product, VersionRequest version, bool dryRun, bool ignoreSystem, ISetupOutput output, CancellationToken ct)
    {
        var step = IdeProductInfo.DisplayName(product);
        var releases = await _ideCatalog.GetReleasesAsync(product, version switch
        {
            LatestVersion => true,
            SpecificVersion => false,
        }, ct);

        var release = version switch
        {
            LatestVersion => releases.FirstOrDefault(),
            SpecificVersion specific => MatchVersion(releases, specific.Version, r => r.Version),
        };
        if (release is null)
        {
            return new StepFailed(step, $"No release matches '{Describe(version)}' for this platform.");
        }

        _state.Load().ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var active);
        var installed = _ideDiscovery.Scan(product, active)
            .FirstOrDefault(i => string.Equals(i.Version, release.Version, StringComparison.OrdinalIgnoreCase));

        if (installed is null && !ignoreSystem &&
            await FindSystemInstallAsync(SystemToolDetector.ToSystemTool(product), release.Version, ct) is { } system)
        {
            return SkippedForSystem(step, release.Version, system);
        }

        if (dryRun)
        {
            return new StepSucceeded(step, installed is null
                ? $"would install {release.Version}"
                : installed.IsActive ? $"{release.Version} already installed and active" : $"would activate {release.Version}");
        }

        if (installed is not null)
        {
            if (installed.IsActive)
            {
                // Also repairs a removed PATH entry (Node.js) on re-runs.
                await _ideInstaller.EnsurePathEntryAsync(product, ct);

                return new StepSkipped(step, $"{release.Version} already installed and active ({installed.InstallPath})");
            }

            await _ideInstaller.ActivateAsync(installed, ct);

            return new StepSucceeded(step, $"{release.Version} already installed; made it active ({installed.InstallPath})");
        }

        var installedDir = await _ideInstaller.InstallAsync(release, new ConsoleProgress(output), ct);

        return new StepSucceeded(step, $"installed {release.Version} in {installedDir}");
    }

    private async Task<StepResult> PiAsync(VersionRequest version, bool dryRun, bool ignoreSystem, CancellationToken ct)
    {
        const string Step = "pi";
        if (dryRun && !_pi.HasNode)
        {
            return new StepSucceeded(Step, $"would install {Describe(version)} once Node.js is installed");
        }

        var target = await _pi.ResolveVersionAsync(version switch
        {
            LatestVersion => "latest",
            SpecificVersion specific => specific.Version,
        }, ct);
        var installed = _pi.InstalledVersion();

        if (installed is null && !ignoreSystem && await FindSystemInstallAsync(SystemTool.Pi, target, ct) is { } system)
        {
            return SkippedForSystem(Step, target, system);
        }

        if (dryRun)
        {
            return new StepSucceeded(Step, installed == target ? $"{target} already installed" : $"would install {target}");
        }

        if (installed == target)
        {
            // Also repairs the PATH entry, e.g. after an earlier run was interrupted.
            await _pi.EnsureOnPathAsync(ct);

            return new StepSkipped(Step, $"{target} already installed ({_pi.BinDir})");
        }

        await _pi.InstallAsync(target, ct);

        return new StepSucceeded(Step, installed is null
            ? $"installed {target} ({_pi.BinDir} is on PATH)"
            : $"updated {installed} → {target} ({_pi.BinDir})");
    }

    private static async Task<StepResult> PiModelAsync(PiModelConfig config, bool dryRun, CancellationToken ct)
    {
        const string Step = "pi model";
        var agentDir = PiConfigWriter.DefaultAgentDir();
        var summary = $"{config.ProviderId}/{config.ModelId} at {config.BaseUrl}";
        if (dryRun)
        {
            return new StepSucceeded(Step, $"would configure {summary} as default in {agentDir}");
        }

        await PiConfigWriter.WriteAsync(config, agentDir, true, ct);

        return new StepSucceeded(Step, PiConfigWriter.ReadCurrent(agentDir).HasApiKey
            ? $"configured {summary} as default model"
            : $"configured {summary} as default model — API key not set yet: enter it in the UI (pi page)");
    }

    private async Task<IReadOnlyList<StepResult>> ExtensionsAsync(
        SetupRequest request, bool vsCodeFromSystem, ISetupOutput output, CancellationToken ct)
    {
        output.WriteLine("==> VS Code extensions");

        VsCodeInstallation? target;
        if (request.VsCodeCli is not null)
        {
            target = File.Exists(request.VsCodeCli)
                ? new VsCodeInstallation(VsCodeInstallationKind.Custom, Path.GetFullPath(request.VsCodeCli))
                : null;
        }
        else
        {
            target = _extensions.DefaultInstallation();
            if (request.DryRun && request.Products.ContainsKey(IdeProduct.VsCode) && !vsCodeFromSystem &&
                target?.Kind != VsCodeInstallationKind.Managed)
            {
                // A real run installs the managed VS Code first and targets it.
                output.WriteLine("    target: managed VS Code (installed by this run)");
                return request.VsCodeExtensions
                    .Select(source => Report(output, new StepSucceeded($"extension {source}", "would install")))
                    .ToList();
            }
        }

        var results = new List<StepResult>();
        if (target is null)
        {
            foreach (var source in request.VsCodeExtensions)
            {
                results.Add(Report(output, new StepFailed(
                    $"extension {source}",
                    request.VsCodeCli is null
                        ? "no VS Code installation found (install one with --vscode or pass --vscode-cli)"
                        : $"VS Code CLI not found: {request.VsCodeCli}")));
            }

            return results;
        }

        output.WriteLine($"    target: {target.Label}");
        IReadOnlyList<InstalledExtension> installed;
        try
        {
            installed = await _extensions.ListInstalledAsync(target, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            installed = [];
            output.WriteLine($"    (could not list installed extensions: {ex.Message})");
        }

        foreach (var source in request.VsCodeExtensions)
        {
            var step = $"extension {source}";
            var already = source switch
            {
                MarketplaceExtension ext => installed.FirstOrDefault(i =>
                    string.Equals(i.Id, ext.Id, StringComparison.OrdinalIgnoreCase) &&
                    (ext.Version is null || i.Version == ext.Version)),
                VsixFile => null,
            };

            if (already is not null)
            {
                results.Add(Report(output, new StepSkipped(step, $"{already.Id}@{already.Version} already installed")));
                continue;
            }

            if (request.DryRun)
            {
                results.Add(Report(output, new StepSucceeded(step, "would install")));
                continue;
            }

            try
            {
                await _extensions.InstallAsync(target, source, ct);
                results.Add(Report(output, new StepSucceeded(step, "installed")));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                results.Add(Report(output, new StepFailed(step, ex.Message)));
            }
        }

        return results;
    }

    /// <summary>A system-wide installation of exactly <paramref name="version" />, if any.</summary>
    private async Task<SystemInstall?> FindSystemInstallAsync(SystemTool tool, string version, CancellationToken ct)
    {
        try
        {
            return (await _systemTools.DetectAsync(tool, ct))
                .FirstOrDefault(i => string.Equals(i.Version, version, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // detection is best-effort; never fail a step because of it
        }
    }

    private static StepSkipped SkippedForSystem(string step, string version, SystemInstall system) =>
        new(step, $"{version} {SystemWide} ({system.Location}); not installing a second copy");

    private static StepResult Report(ISetupOutput output, StepResult result)
    {
        output.WriteLine(Describe(result));

        return result;
    }

    /// <summary>Exact match first, otherwise the newest version on that line (<c>22</c> → 22.x.y).</summary>
    public static T? MatchVersion<T>(IEnumerable<T> items, string requested, Func<T, string> version)
        where T : class
    {
        var list = items.ToList();

        return list.FirstOrDefault(i => string.Equals(version(i), requested, StringComparison.OrdinalIgnoreCase))
               ?? list.Where(i => version(i).StartsWith(requested + ".", StringComparison.OrdinalIgnoreCase))
                   .OrderByDescending(version, VersionComparer.Instance)
                   .FirstOrDefault();
    }

    private static string Describe(VersionRequest version) => version switch
    {
        LatestVersion => "latest",
        SpecificVersion specific => specific.Version,
    };

    /// <summary>
    /// Synchronous, throttled progress for line-based output: reports phase changes and every
    /// 10% of a download (no carriage-return tricks, so logs and CI output stay readable).
    /// </summary>
    private sealed class ConsoleProgress(ISetupOutput output) : IProgress<InstallProgress>
    {
        private InstallPhase? _lastPhase;
        private int _lastDecile = -1;
        private readonly Stopwatch _sinceLastBytes = Stopwatch.StartNew();

        public void Report(InstallProgress value)
        {
            lock (this)
            {
                if (value.Phase == InstallPhase.Downloading)
                {
                    if (value.Percent is { } percent)
                    {
                        var decile = (int)(percent / 10);
                        if (decile != _lastDecile)
                        {
                            _lastDecile = decile;
                            output.WriteLine($"    downloading… {decile * 10}%");
                        }
                    }
                    else if (_sinceLastBytes.Elapsed > TimeSpan.FromSeconds(5))
                    {
                        _sinceLastBytes.Restart();
                        output.WriteLine($"    downloading… {value.Bytes / 1_048_576} MB");
                    }

                    _lastPhase = value.Phase;

                    return;
                }

                if (value.Phase != _lastPhase)
                {
                    _lastPhase = value.Phase;
                    var text = string.IsNullOrEmpty(value.Message) ? value.Phase.ToString() : value.Message;
                    output.WriteLine($"    {text.ToLowerInvariant().TrimEnd('.')}");
                }
            }
        }
    }
}
