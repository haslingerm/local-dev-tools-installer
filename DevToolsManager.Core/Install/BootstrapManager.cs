using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Owns the one-time "set up PATH + DOTNET_ROOT" handshake that used to be a
/// dedicated bootstrap page. The UI now calls <see cref="EnsureAsync"/>
/// transparently on the first .NET install — see plan §5.3.
/// </summary>
public sealed class BootstrapManager
{
    private readonly IPlatformIntegration _platform;
    private readonly StateManager _stateManager;
    private readonly StubManager _stubManager;

    public BootstrapManager(
        IPlatformIntegration platform,
        StateManager stateManager,
        StubManager stubManager)
    {
        _platform = platform;
        _stateManager = stateManager;
        _stubManager = stubManager;
    }

    /// <summary>
    /// Idempotent: returns immediately if the live environment already has the
    /// PATH entry and the state record agrees. Otherwise writes the env vars,
    /// points the active link at the currently active managed SDK (or at the stub
    /// when there is none), and flips the state flag.
    /// </summary>
    /// <remarks>
    /// Re-running bootstrap (e.g. after the user removed the rc-file block) must not
    /// repoint the active link at the stub while state still names an active SDK —
    /// that silently broke <c>dotnet</c> until the next explicit switch.
    /// </remarks>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var state = _stateManager.Load();
        if (state.Bootstrapped && _platform.IsBootstrapped())
        {
            // Still rewrite the environment block (idempotent; only touches files whose content
            // changes) so installs bootstrapped by an older version get the current block —
            // e.g. the fixed PATH guard that previously let entries pile up.
            await _platform.WriteEnvironmentAsync(_platform.ActiveLinkPath, ct);
            return;
        }

        Directory.CreateDirectory(_platform.InstallRoot);

        var activeSdkDir = ActiveSdkDir(state.ActiveVersion);
        var linkTarget = activeSdkDir ?? await _stubManager.EnsureStubAsync(ct);

        await _platform.WriteEnvironmentAsync(_platform.ActiveLinkPath, ct);
        await _platform.CreateOrUpdateLinkAsync(linkTarget, ct);

        _stateManager.Update(s =>
        {
            s.Bootstrapped = true;
            if (activeSdkDir is null)
            {
                s.ActiveVersion = null;
            }
        });
    }

    private string? ActiveSdkDir(string? activeVersion)
    {
        if (!PathSafety.IsValidSdkVersion(activeVersion))
        {
            return null;
        }

        var dir = PathSafety.CombineSafe(_platform.InstallRoot, activeVersion);

        return Directory.Exists(dir) ? dir : null;
    }
}
