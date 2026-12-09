using System.Text.Json;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.State;

namespace DevToolsManager.Core.JetBrains;

/// <summary>An installed JetBrains IDE: its launcher (for headless commands) and its config directory.</summary>
public sealed record JetBrainsIde(IdeProduct Product, string Version, string InstallDir, string Launcher, string ConfigDir, bool IsManaged)
{
    /// <summary>Reads <c>product-info.json</c> of an installation; <c>null</c> if it is not a usable IDE.</summary>
    public static JetBrainsIde? FromInstallDir(IdeProduct product, string installDir, bool isManaged)
    {
        var productInfo = Path.Combine(installDir, "product-info.json");
        var launcher = Path.Combine(installDir, IdeProductInfo.LauncherForCurrentOs(product));
        if (!File.Exists(productInfo) || !File.Exists(launcher))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(productInfo));
            var root = doc.RootElement;
            var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;
            var dataDirName = root.TryGetProperty("dataDirectoryName", out var d) ? d.GetString() : null;
            if (version is null || dataDirName is null || dataDirName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                dataDirName is "." or "..")
            {
                return null;
            }

            return new JetBrainsIde(product, version, installDir, launcher, Path.Combine(ConfigRoot(), dataDirName), isManaged);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where JetBrains IDEs keep per-version settings (also plugins on Windows and the downloaded
    /// database drivers): <c>%APPDATA%\JetBrains</c> / <c>~/.config/JetBrains</c>.
    /// </summary>
    public static string ConfigRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JetBrains");
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var configHome = xdg is { Length: > 0 } && Path.IsPathRooted(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

        return Path.Combine(configHome, "JetBrains");
    }
}

/// <summary>
/// Finds the IDE that plugins and drivers go to: the active version installed by this tool,
/// otherwise the newest system-wide installation (JetBrains Toolbox, a package, ...) — like VS Code
/// extensions, which also go to a system VS Code when there is no managed one.
/// </summary>
public sealed class JetBrainsIdeLocator
{
    private readonly IdeDiscovery _ideDiscovery;
    private readonly SystemToolDetector _systemTools;
    private readonly StateManager _state;

    public JetBrainsIdeLocator(IdeDiscovery ideDiscovery, SystemToolDetector systemTools, StateManager state)
    {
        _ideDiscovery = ideDiscovery;
        _systemTools = systemTools;
        _state = state;
    }

    public async Task<JetBrainsIde?> FindAsync(IdeProduct product, CancellationToken ct = default)
    {
        _state.Load().ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var active);
        var managed = _ideDiscovery.Scan(product, active).FirstOrDefault(i => i.IsActive);
        // The Linux archives wrap the IDE in an inner directory ("JetBrains Rider-2026.1/"), so
        // product-info.json and the launcher are not directly in the version directory.
        if (managed is not null &&
            JetBrainsIde.FromInstallDir(product, IdeInstaller.ResolveIdeRoot(managed.InstallPath, product), true) is { } ide)
        {
            return ide;
        }

        foreach (var system in await _systemTools.DetectAsync(SystemToolDetector.ToSystemTool(product), ct))
        {
            if (JetBrainsIde.FromInstallDir(product, system.Location, false) is { } systemIde)
            {
                return systemIde;
            }
        }

        return null;
    }
}
