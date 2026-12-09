using System.Security.Cryptography;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.VsCode;

/// <summary>
/// Installs / lists / removes VS Code extensions through the <c>code</c> CLI of either the
/// managed VS Code or one already installed on the system. Extensions land in the user's
/// regular extensions directory (<c>~/.vscode/extensions</c>), so they survive managed
/// VS Code updates and are shared with a system VS Code.
/// </summary>
public sealed class VsCodeExtensionManager
{
    private const int ExtensionTimeoutSeconds = 600;
    private const int ListTimeoutSeconds = 120;

    private readonly IPlatformIntegration _platform;
    private readonly IProcessRunner _runner;
    private readonly InstallCacheReader? _installCache;

    public VsCodeExtensionManager(IPlatformIntegration platform, IProcessRunner runner, InstallCacheReader? installCache = null)
    {
        _installCache = installCache;
        _platform = platform;
        _runner = runner;
    }

    /// <summary>
    /// All VS Code installations found, managed one first. System installs are looked up on
    /// PATH and in the vendor's default locations.
    /// </summary>
    public IReadOnlyList<VsCodeInstallation> DetectInstallations()
    {
        var result = new List<VsCodeInstallation>();

        var managedCli = Path.Combine(
            _platform.IdeInstallRoot, IdeProductInfo.Slug(IdeProduct.VsCode), "active", CliRelativePath);
        if (File.Exists(managedCli))
        {
            result.Add(new VsCodeInstallation(VsCodeInstallationKind.Managed, managedCli));
        }

        foreach (var candidate in SystemCliCandidates())
        {
            if (File.Exists(candidate) &&
                result.All(r => !string.Equals(
                    PathSafety.ResolveRealPath(r.CliPath), PathSafety.ResolveRealPath(candidate),
                    PathSafety.PathComparison)))
            {
                result.Add(new VsCodeInstallation(VsCodeInstallationKind.System, candidate));
            }
        }

        return result;
    }

    /// <summary>Preferred target: the managed VS Code if present, otherwise the first system one.</summary>
    public VsCodeInstallation? DefaultInstallation() => DetectInstallations().FirstOrDefault();

    public async Task<IReadOnlyList<InstalledExtension>> ListInstalledAsync(
        VsCodeInstallation installation, CancellationToken ct = default)
    {
        var result = await RunCliAsync(installation, ["--list-extensions", "--show-versions"], ListTimeoutSeconds, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Listing extensions failed: {Describe(result)}");
        }

        return result.Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('@', 2))
            .Where(parts => parts.Length == 2 && parts[0].Contains('.'))
            .Select(parts => new InstalledExtension(parts[0], parts[1]))
            .ToList();
    }

    /// <summary>The version reported by <c>code --version</c> (its first line), or <c>null</c>.</summary>
    public async Task<string?> GetVersionAsync(VsCodeInstallation installation, CancellationToken ct = default)
    {
        var result = await RunCliAsync(installation, ["--version"], ListTimeoutSeconds, ct);
        var firstLine = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        return result.Success && PathSafety.IsValidIdeVersion(firstLine) ? firstLine : null;
    }

    /// <summary>
    /// Installs one extension. A pinned version is enforced with <c>--force</c>. A Marketplace
    /// extension the install cache has (for this platform) is installed from there, its cached
    /// dependencies first; otherwise, or when that fails, from the Marketplace.
    /// </summary>
    public async Task InstallAsync(
        VsCodeInstallation installation, ExtensionSource source, CancellationToken ct = default)
    {
        if (source is MarketplaceExtension extension &&
            await TryInstallFromCacheAsync(installation, extension, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, ct))
        {
            return;
        }

        string[] args = source switch
        {
            MarketplaceExtension { Version: null } ext => ["--install-extension", ext.Id],
            MarketplaceExtension ext => ["--install-extension", ext.ToString(), "--force"],
            VsixFile vsix => ["--install-extension", vsix.Path, "--force"],
        };

        var result = await RunCliAsync(installation, args, ExtensionTimeoutSeconds, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Installing {source} failed: {Describe(result)}");
        }
    }

    /// <returns>Whether it was installed from the install cache.</returns>
    private async Task<bool> TryInstallFromCacheAsync(
        VsCodeInstallation installation, MarketplaceExtension extension, HashSet<string> visited,
        IReadOnlyList<InstalledExtension>? installed, CancellationToken ct)
    {
        if (_installCache is null || !visited.Add(extension.Id))
        {
            return false;
        }

        var entry = extension.Version is null
            ? _installCache.Candidates(InstallCacheKinds.VsCodeExtension, extension.Id).FirstOrDefault()
            : _installCache.Find(InstallCacheKinds.VsCodeExtension, extension.Id, extension.Version);
        if (entry is not { Sha256.Length: > 0 } || _installCache.PathOf(entry) is not { } cached)
        {
            return false;
        }

        if (extension.Version is null)
        {
            // Unpinned and already installed: leave it to VS Code ('--install-extension <id>' keeps
            // it) instead of forcing the cached, possibly older, version over it.
            try
            {
                installed ??= await ListInstalledAsync(installation, ct);
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            if (installed.Any(i => string.Equals(i.Id, extension.Id, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        // Dependencies first, so VS Code does not fetch them from the Marketplace. Best-effort:
        // whatever is missing, VS Code still downloads.
        foreach (var dependency in entry.Dependencies ?? [])
        {
            try
            {
                installed ??= await ListInstalledAsync(installation, ct);
                if (!installed.Any(i => string.Equals(i.Id, dependency, StringComparison.OrdinalIgnoreCase)) &&
                    await TryInstallFromCacheAsync(installation, new MarketplaceExtension(dependency, null), visited, installed, ct))
                {
                    installed = null; // changed
                }
            }
            catch (InvalidOperationException)
            {
                // listing failed: let VS Code resolve the dependencies
            }
        }

        Directory.CreateDirectory(_platform.CacheDir);
        var local = Path.Combine(_platform.CacheDir, $"{Guid.NewGuid():N}-{Path.GetFileName(cached)}");
        try
        {
            var hash = await FileDownloader.CopyAsync(cached, local, HashAlgorithmName.SHA256, null, ct);
            if (!FileDownloader.HashEquals(hash, entry.Sha256))
            {
                return false; // damaged copy: from the Marketplace
            }

            // Fails e.g. when the cached version needs a newer VS Code: the Marketplace then picks
            // a compatible one.
            var result = await RunCliAsync(installation, ["--install-extension", local, "--force"], ExtensionTimeoutSeconds, ct);
            return result.Success;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or ArgumentException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(local);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best-effort
            }
        }
    }

    public async Task UninstallAsync(VsCodeInstallation installation, string extensionId, CancellationToken ct = default)
    {
        if (!ExtensionSources.TryParse(extensionId, out _, out var error))
        {
            throw new ArgumentException(error, nameof(extensionId));
        }

        var result = await RunCliAsync(installation, ["--uninstall-extension", extensionId], ExtensionTimeoutSeconds, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Removing {extensionId} failed: {Describe(result)}");
        }
    }

    private static string CliRelativePath =>
        OperatingSystem.IsWindows() ? Path.Combine("bin", "code.cmd") : Path.Combine("bin", "code");

    private static IEnumerable<string> SystemCliCandidates()
    {
        var exeName = OperatingSystem.IsWindows() ? "code.cmd" : "code";
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // Relative entries (e.g. ".") would pick up a "code" from the current directory.
            if (Path.IsPathFullyQualified(dir.Trim()))
            {
                yield return Path.Combine(dir.Trim(), exeName);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Path.Combine(localAppData, "Programs", "Microsoft VS Code", "bin", "code.cmd");
            yield return Path.Combine(programFiles, "Microsoft VS Code", "bin", "code.cmd");
        }
        else
        {
            yield return "/usr/bin/code";
            yield return "/usr/share/code/bin/code";
            yield return "/snap/bin/code";
        }
    }

    private Task<ProcessResult> RunCliAsync(
        VsCodeInstallation installation, string[] args, int timeoutSeconds, CancellationToken ct)
    {
        return OperatingSystem.IsWindows()
            ? _runner.RunRawAsync("cmd.exe", BuildCmdArguments(installation.CliPath, args), timeoutSeconds, ct)
            : _runner.RunAsync(installation.CliPath, args, timeoutSeconds, ct);
    }

    /// <summary>
    /// Command line for running the batch file <c>code.cmd</c> through cmd.exe:
    /// <c>/d /s /c ""C:\...\code.cmd" "arg" ...""</c>. With <c>/s</c>, cmd strips exactly the outer
    /// pair of quotes and runs the rest verbatim. Every part is checked for characters cmd would
    /// still interpret inside quotes (e.g. <c>%VAR%</c>), so nothing can be injected.
    /// </summary>
    internal static string BuildCmdArguments(string cliPath, IEnumerable<string> args)
    {
        var parts = new[] { cliPath }.Concat(args).ToList();
        foreach (var part in parts)
        {
            if (part.IndexOfAny(ExtensionSources.CmdMetaChars) >= 0)
            {
                throw new ArgumentException($"Unsupported character in VS Code command argument: '{part}'.");
            }
        }

        return $"/d /s /c \"{string.Join(' ', parts.Select(p => $"\"{p}\""))}\"";
    }

    private static string Describe(ProcessResult result)
    {
        var output = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;

        return $"exit {result.ExitCode}: {output.Trim()}";
    }
}
