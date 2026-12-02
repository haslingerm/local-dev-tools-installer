using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Removes a managed IDE version. Mirrors <see cref="SdkUninstaller"/> minus the
/// env/stub logic — IDEs are reached via shortcuts, not PATH. On removing the
/// currently active version: switches active to the next-most-recent installed
/// version; if none remain, removes the active link and the user-facing shortcut.
/// </summary>
public sealed class IdeUninstaller
{
    private readonly IPlatformIntegration _platform;
    private readonly IdeDiscovery _discovery;
    private readonly StateManager _stateManager;

    public IdeUninstaller(
        IPlatformIntegration platform,
        IdeDiscovery discovery,
        StateManager stateManager)
    {
        _platform = platform;
        _discovery = discovery;
        _stateManager = stateManager;
    }

    public async Task<UninstallOutcome> UninstallAsync(IdeInfo ide, CancellationToken ct = default)
    {
        if (!PathSafety.IsInsideRoot(_platform.IdeInstallRoot, ide.InstallPath))
        {
            throw new InvalidOperationException(
                $"Refusing to uninstall '{ide.InstallPath}': path is outside the managed IDE install root.");
        }

        var slug = IdeProductInfo.Slug(ide.Product);
        var code = IdeProductInfo.Code(ide.Product);

        UninstallOutcome outcome = new ActiveUnchanged();
        var wasActive = _stateManager.Load().ActiveIdes.TryGetValue(code, out var activeVer)
                        && string.Equals(activeVer, ide.Version, StringComparison.OrdinalIgnoreCase);

        if (wasActive)
        {
            var fallback = _discovery.Scan(ide.Product, ide.Version)
                .Where(i => !string.Equals(i.Version, ide.Version, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.Version, VersionComparer.Instance)
                .FirstOrDefault();

            if (fallback is not null)
            {
                // Link the IDE root (the dir holding build.txt), not the version dir: Linux
                // archives wrap everything in an inner "JetBrains Rider-x.y/" directory, and the
                // shortcut resolves active/bin/... against the link.
                await _platform.CreateOrUpdateIdeLinkAsync(
                    slug, IdeInstaller.ResolveIdeRoot(fallback.InstallPath, ide.Product), ct);
                _stateManager.Update(s => s.ActiveIdes[code] = fallback.Version);
                outcome = new ActiveSwitched(fallback.Version);
            }
            else
            {
                if (IdeProductInfo.HasShortcut(ide.Product))
                {
                    await _platform.RemoveShortcutAsync(slug, IdeProductInfo.DisplayName(ide.Product), ct);
                }

                FileSystemLinks.RemoveLink(Path.Combine(_platform.IdeInstallRoot, slug, "active"));
                _stateManager.Update(s => s.ActiveIdes.Remove(code));
                outcome = new ActiveCleared();
            }
        }

        Directory.Delete(ide.InstallPath, true);

        return outcome;
    }
}
