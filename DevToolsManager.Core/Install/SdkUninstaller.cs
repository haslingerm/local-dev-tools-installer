using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

public sealed class SdkUninstaller
{
    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;
    private readonly StateManager _stateManager;
    private readonly StubManager _stubManager;

    public SdkUninstaller(
        IPlatformIntegration platform,
        IProcessRunner runner,
        StateManager stateManager,
        StubManager stubManager)
    {
        _platform = platform;
        _runner = runner;
        _stateManager = stateManager;
        _stubManager = stubManager;
    }

    public async Task<UninstallOutcome> UninstallAsync(
        SdkInfo sdk,
        IReadOnlyList<SdkInfo> allSdks,
        CancellationToken ct = default)
    {
        if (sdk.Source != SdkSource.Managed)
        {
            throw new InvalidOperationException("Only managed SDKs can be uninstalled.");
        }

        if (!PathSafety.IsInsideRoot(_platform.InstallRoot, sdk.InstallPath))
        {
            throw new InvalidOperationException(
                $"Refusing to uninstall '{sdk.InstallPath}': path is outside the managed install root.");
        }

        try
        {
            var dotnetExe = Path.Combine(sdk.InstallPath, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            await _runner.RunAsync(dotnetExe, ["build-server", "shutdown"], 15, ct, workingDirectory: sdk.InstallPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // best-effort: free locked files
        }

        // Refuse before changing anything (e.g. 'dotnet run' / 'dotnet watch' still running from
        // this SDK): the delete would fail half-way, with the active version already switched.
        if (RunningProcesses.Describe(sdk.InstallPath) is { } running)
        {
            throw new InvalidOperationException($"still running: {running}. Close it first.");
        }

        UninstallOutcome outcome = new ActiveUnchanged();

        if (_stateManager.Load().ActiveVersion == sdk.Version)
        {
            var fallback = PickFallback(sdk.Version, allSdks);
            if (fallback is not null)
            {
                await SwitchDefaultAsync(fallback, ct);
                outcome = new ActiveSwitched(fallback.Version);
            }
            else
            {
                await SwitchToStubAsync(ct);
                outcome = new ActiveCleared();
            }
        }

        await Task.Delay(500, ct);
        DirectoryTree.DeleteInstall(sdk.InstallPath);

        return outcome;
    }

    public async Task SwitchDefaultAsync(SdkInfo sdk, CancellationToken ct = default)
    {
        if (sdk.Source != SdkSource.Managed)
        {
            throw new InvalidOperationException(
                "Only managed SDKs can be set as the default with the current symlink/junction design.");
        }

        await _platform.CreateOrUpdateLinkAsync(sdk.InstallPath, ct);
        _stateManager.Update(s => s.ActiveVersion = sdk.Version);
    }

    public async Task SwitchToStubAsync(CancellationToken ct = default)
    {
        var stubDir = await _stubManager.EnsureStubAsync(ct);
        await _platform.CreateOrUpdateLinkAsync(stubDir, ct);
        _stateManager.Update(s => s.ActiveVersion = null);
    }

    private static SdkInfo? PickFallback(string removedVersion, IReadOnlyList<SdkInfo> all) =>
        all.Where(s => s.Version != removedVersion && s.Source == SdkSource.Managed)
           .OrderByDescending(s => s.Version, VersionComparer.Instance)
           .FirstOrDefault();
}
