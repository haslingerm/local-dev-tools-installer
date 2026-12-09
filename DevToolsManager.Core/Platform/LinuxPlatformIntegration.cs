using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Runtime.Versioning;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Platform;

[SupportedOSPlatform("linux")]
public sealed class LinuxPlatformIntegration : IPlatformIntegration
{
    private readonly IProcessRunner _runner;
    private readonly string _home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly string _dataHome;
    private readonly DataLocation _location;

    private const string MarkerStart = "# >>> dev-tools-manager >>>";
    private const string MarkerEnd = "# <<< dev-tools-manager <<<";

    public LinuxPlatformIntegration(IProcessRunner runner)
    {
        _runner = runner;
        // Per the XDG base directory spec, an unset, empty or relative XDG_DATA_HOME is ignored
        // (an empty value used to yield a *relative* data dir under the current directory).
        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        _dataHome = !string.IsNullOrEmpty(xdgDataHome) && Path.IsPathFullyQualified(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(_home, ".local", "share");
        _location = DataLocation.FromOverride() ?? new DataLocation(Path.Combine(_dataHome, "dev-tools-manager"));
    }

    public string DataDir => _location.Path;

    public string DataDirNote => _location.Note.Length > 0
        ? _location.Note
        : NetworkFileSystem(DataDir) is { } fs
            ? $"in your home directory, which is on a network file system ({fs}): installs are slower and count " +
              $"against your quota. Set {DataLocation.OverrideVariable} to a folder on a local disk to avoid that."
            : "";

    private static readonly string[] NetworkFileSystems =
        ["nfs", "nfs4", "cifs", "smb3", "smbfs", "fuse.sshfs", "ceph", "glusterfs", "afs", "lustre", "9p"];

    /// <summary>The network file system type <paramref name="path" /> lives on (from /proc/mounts), or <c>null</c>.</summary>
    private static string? NetworkFileSystem(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var best = File.ReadLines("/proc/mounts")
                .Select(line => line.Split(' '))
                .Where(f => f.Length >= 3)
                .Select(f => (MountPoint: f[1].Replace("\\040", " ", StringComparison.Ordinal), Type: f[2]))
                .Where(m => PathSafety.IsInsideRoot(m.MountPoint, full))
                .MaxBy(m => m.MountPoint.Length);

            return NetworkFileSystems.Contains(best.Type) ? best.Type : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
    public string InstallRoot => Path.Combine(DataDir, "sdks");
    public string ActiveLinkPath => Path.Combine(DataDir, "active");
    public string CacheDir => Path.Combine(DataDir, "cache");
    public string SideloadDir => Path.Combine(DataDir, "sideload");
    public string ArchiveExtension => ".tar.gz";

    public string IdeInstallRoot => Path.Combine(DataDir, "ides");
    public string IdeSideloadDir => Path.Combine(DataDir, "sideload-ides");

    private string ShortcutDir => Path.Combine(DataDir, "shortcuts");
    private string DesktopAppsDir => Path.Combine(_dataHome, "applications");

    public string CurrentRid =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";

    public IEnumerable<string> SystemSdkScanPaths
    {
        get
        {
            yield return "/usr/share/dotnet/sdk";
            yield return "/usr/lib/dotnet/sdk";
            yield return "/snap/dotnet-sdk/current/sdk";
            yield return Path.Combine(_home, ".dotnet", "sdk");
        }
    }

    public async Task WriteEnvironmentAsync(string activeLinkPath, CancellationToken ct = default)
    {
        var quoted = ShellQuote(activeLinkPath);
        // Guarded: with a roaming (network) home, the rc file also runs on computers where the
        // install location does not exist.
        var posixBlock = $"""
            {MarkerStart}
            if [ -d {quoted} ]; then
                export DOTNET_ROOT={quoted}
                case ":$PATH:" in *:{quoted}:*) ;; *) export PATH={quoted}:$PATH ;; esac
            fi
            {MarkerEnd}
            """;

        foreach (var rcFile in RcFiles())
        {
            await PatchRcFileAsync(rcFile, posixBlock, MarkerStart, MarkerEnd, ct);
        }

        await WriteFishConfigAsync(activeLinkPath, ct);

        PrependToProcessPath(activeLinkPath);
        Environment.SetEnvironmentVariable("DOTNET_ROOT", activeLinkPath);
    }

    public async Task EnsureUserPathEntryAsync(string key, string directory, CancellationToken ct = default)
    {
        PathSafety.RequireValidFileName(key, nameof(key));
        var start = $"# >>> dev-tools-manager:{key} >>>";
        var end = $"# <<< dev-tools-manager:{key} <<<";
        var quoted = ShellQuote(directory);
        var posixBlock = $"""
            {start}
            if [ -d {quoted} ]; then
                case ":$PATH:" in *:{quoted}:*) ;; *) export PATH={quoted}:$PATH ;; esac
            fi
            {end}
            """;

        foreach (var rcFile in RcFiles())
        {
            await PatchRcFileAsync(rcFile, posixBlock, start, end, ct);
        }

        if (Directory.Exists(Path.Combine(_home, ".config", "fish")))
        {
            var fishConfDir = Path.Combine(_home, ".config", "fish", "conf.d");
            Directory.CreateDirectory(fishConfDir);
            var fishQuoted = FishQuote(directory);
            await AtomicFile.WriteAllTextAsync(
                Path.Combine(fishConfDir, $"dev-tools-manager-{key}.fish"),
                $"""
                 # dev-tools-manager ({key})
                 if not contains -- {fishQuoted} $PATH
                     set -gx PATH {fishQuoted} $PATH
                 end
                 """ + "\n",
                ct);
        }

        PrependToProcessPath(directory);
    }

    /// <summary>
    /// <c>~/.config/environment.d/60-dev-tools-manager.conf</c>: read by systemd user sessions
    /// (GNOME, KDE, ...) at login, so programs started from the desktop get the variables too.
    /// </summary>
    private string EnvironmentFile => Path.Combine(ConfigHome, "environment.d", "60-dev-tools-manager.conf");

    private string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x && Path.IsPathRooted(x)
        ? x
        : Path.Combine(_home, ".config");

    public async Task SetUserVariableAsync(string name, string? value, CancellationToken ct = default)
    {
        var lines = File.Exists(EnvironmentFile)
            ? (await File.ReadAllLinesAsync(EnvironmentFile, ct))
                .Where(l => !l.StartsWith(name + "=", StringComparison.Ordinal) && !l.StartsWith('#') && l.Length > 0)
                .ToList()
            : [];
        if (value is not null)
        {
            lines.Add($"{name}={value}");
        }

        if (lines.Count == 0)
        {
            TryDeleteFile(EnvironmentFile);
        }
        else
        {
            var content = "# dev-tools-manager — auto-generated, removed by 'cleanup --all'\n" + string.Join('\n', lines) + "\n";
            if (!File.Exists(EnvironmentFile) || await File.ReadAllTextAsync(EnvironmentFile, ct) != content)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(EnvironmentFile)!);
                await AtomicFile.WriteAllTextAsync(EnvironmentFile, content, ct);
            }
        }

        Environment.SetEnvironmentVariable(name, value);
    }

    public async Task RemoveEnvironmentAsync(CancellationToken ct = default)
    {
        TryDeleteFile(EnvironmentFile);

        foreach (var rcFile in RcFiles())
        {
            var path = FileSystemLinks.IsLink(rcFile)
                ? new FileInfo(rcFile).ResolveLinkTarget(true)?.FullName ?? rcFile
                : rcFile;
            if (!File.Exists(path))
            {
                continue;
            }

            var existing = await File.ReadAllTextAsync(path, ct);
            var updated = RcFileBlocks.Remove(existing);
            if (updated != existing)
            {
                await AtomicFile.WriteAllTextAsync(path, updated, ct);
            }
        }

        var fishConfDir = Path.Combine(_home, ".config", "fish", "conf.d");
        if (Directory.Exists(fishConfDir))
        {
            foreach (var file in Directory.EnumerateFiles(fishConfDir, "dev-tools-manager*.fish"))
            {
                File.Delete(file);
            }
        }
    }

    private List<string> RcFiles()
    {
        var rcFiles = new List<string>
        {
            Path.Combine(_home, ".profile"),
            Path.Combine(_home, ".bashrc"),
        };

        var zshrc = Path.Combine(_home, ".zshrc");
        if (File.Exists(zshrc))
        {
            rcFiles.Add(zshrc);
        }

        return rcFiles;
    }

    private static void PrependToProcessPath(string directory)
    {
        var procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!PathSafety.PathListContains(procPath, directory, ':'))
        {
            Environment.SetEnvironmentVariable(
                "PATH",
                string.IsNullOrEmpty(procPath) ? directory : $"{directory}:{procPath}");
        }
    }

    private static async Task PatchRcFileAsync(
        string rcPath, string block, string markerStart, string markerEnd, CancellationToken ct)
    {
        // Dotfile managers (stow, chezmoi, home-manager, ...) symlink rc files into $HOME.
        // Write through to the real file; replacing the link with a regular file would
        // silently detach it from the user's dotfiles repository.
        // (ResolveLinkTarget throws for a missing file, so only ask when it is a link.)
        var path = FileSystemLinks.IsLink(rcPath)
            ? new FileInfo(rcPath).ResolveLinkTarget(true)?.FullName ?? rcPath
            : rcPath;
        var existing = File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : "";

        string updated;
        var startIdx = existing.IndexOf(markerStart, StringComparison.Ordinal);
        var endIdx = existing.IndexOf(markerEnd, StringComparison.Ordinal);

        if (startIdx >= 0 && endIdx >= 0 && endIdx > startIdx)
        {
            updated = existing[..startIdx] + block + existing[(endIdx + markerEnd.Length)..];
        }
        else
        {
            updated = existing.TrimEnd() + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
        }

        if (updated != existing)
        {
            await AtomicFile.WriteAllTextAsync(path, updated, ct);
        }
    }

    private async Task WriteFishConfigAsync(string activeLinkPath, CancellationToken ct)
    {
        var fishConfDir = Path.Combine(_home, ".config", "fish", "conf.d");
        if (!Directory.Exists(Path.Combine(_home, ".config", "fish")))
        {
            return;
        }

        Directory.CreateDirectory(fishConfDir);
        var quoted = FishQuote(activeLinkPath);
        var content =
            $"""
             # dev-tools-manager
             set -gx DOTNET_ROOT {quoted}
             if not contains -- {quoted} $PATH
                 set -gx PATH {quoted} $PATH
             end
             """ + "\n";

        var fishConfFile = Path.Combine(fishConfDir, "dev-tools-manager.fish");
        await AtomicFile.WriteAllTextAsync(fishConfFile, content, ct);
    }

    public Task CreateOrUpdateLinkAsync(string targetPath, CancellationToken ct = default)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        if (!Directory.Exists(fullTarget))
        {
            throw new DirectoryNotFoundException($"Link target does not exist: '{fullTarget}'.");
        }

        if (!PathSafety.IsInsideRoot(DataDir, fullTarget) &&
            !IsInsideKnownSystemSdkRoot(fullTarget))
        {
            throw new InvalidOperationException(
                $"Refusing to create active link to '{fullTarget}': not under managed or system SDK root.");
        }

        Directory.CreateDirectory(DataDir);
        FileSystemLinks.ReplaceSymbolicLink(ActiveLinkPath, fullTarget);
        return Task.CompletedTask;
    }

    public Task CreateOrUpdateIdeLinkAsync(
        string productSlug,
        string targetPath,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidFileName(productSlug, nameof(productSlug));

        var fullTarget = Path.GetFullPath(targetPath);
        if (!Directory.Exists(fullTarget))
        {
            throw new DirectoryNotFoundException($"Link target does not exist: '{fullTarget}'.");
        }

        if (!PathSafety.IsInsideRoot(IdeInstallRoot, fullTarget))
        {
            throw new InvalidOperationException(
                $"Refusing to create active IDE link to '{fullTarget}': not under managed IDE root.");
        }

        var productRoot = PathSafety.CombineSafe(IdeInstallRoot, productSlug);
        Directory.CreateDirectory(productRoot);
        var linkPath = Path.Combine(productRoot, "active");
        FileSystemLinks.ReplaceSymbolicLink(linkPath, fullTarget);
        return Task.CompletedTask;
    }

    public async Task CreateOrUpdateShortcutAsync(
        IdeShortcutSpec spec,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidFileName(spec.ProductSlug, nameof(spec.ProductSlug));
        var slug = spec.ProductSlug.ToLowerInvariant();

        Directory.CreateDirectory(ShortcutDir);
        Directory.CreateDirectory(DesktopAppsDir);

        // 1. The wrapper script: exports DOTNET_ROOT and prepends the active SDK to PATH
        //    *before* exec-ing the IDE launcher, so JetBrains GUI processes (which don't
        //    inherit env from .profile / .bashrc on most desktop environments) still see
        //    the .NET SDK we manage.
        var wrapperPath = Path.Combine(ShortcutDir, $"{slug}-launcher.sh");
        var quotedActive = ShellQuote(ActiveLinkPath);
        var quotedNodeBin = ShellQuote(Path.Combine(
            IdeInstallRoot, IdeProductInfo.Slug(IdeProduct.NodeJs), "active", "bin"));
        var quotedExec = ShellQuote(spec.ExecutablePath);
        var quotedEnvFile = ShellQuote(EnvironmentFile);
        var wrapperContent = $"""
            #!/bin/sh
            # dev-tools-manager IDE launcher — auto-generated, do not edit.
            active={quotedActive}
            if [ -d "$active" ]; then
                export DOTNET_ROOT="$active"
                case ":$PATH:" in *":$active:"*) ;; *) export PATH="$active:$PATH" ;; esac
            fi
            node_bin={quotedNodeBin}
            if [ -d "$node_bin" ]; then
                case ":$PATH:" in *":$node_bin:"*) ;; *) export PATH="$node_bin:$PATH" ;; esac
            fi
            envfile={quotedEnvFile}
            if [ -f "$envfile" ]; then
                set -a; . "$envfile"; set +a
            fi
            exec {quotedExec} "$@"
            """ + "\n";

        await AtomicFile.WriteAllTextAsync(wrapperPath, wrapperContent, ct);
        File.SetUnixFileMode(wrapperPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        // 2. The .desktop entry — references the wrapper, never the launcher directly.
        var desktopPath = Path.Combine(DesktopAppsDir, $"dev-tools-{slug}.desktop");
        var desktopContent = $"""
            [Desktop Entry]
            Version=1.0
            Type=Application
            Name={DesktopEscape(spec.DisplayName)}
            Comment={DesktopEscape(spec.Comment)}
            Exec={DesktopExecQuote(wrapperPath)} %f
            Icon={DesktopEscape(spec.IconPath)}
            Terminal=false
            Categories=Development;IDE;
            StartupWMClass={spec.StartupWmClass}
            StartupNotify=true
            """ + "\n";

        await AtomicFile.WriteAllTextAsync(desktopPath, desktopContent, ct);

        // 3. Best-effort: refresh the desktop database so the menu picks up the new entry
        //    immediately. Non-fatal if update-desktop-database isn't installed.
        try
        {
            await _runner.RunAsync("update-desktop-database", [DesktopAppsDir], 10, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // ignore: tool not present, menu refreshes on next session anyway
        }
    }

    private string SelfDesktopPath => Path.Combine(DesktopAppsDir, "dev-tools-manager.desktop");

    public async Task RegisterSelfAsync(Stream? iconPng, CancellationToken ct = default)
    {
        if (LauncherCopy.Ensure(DataDir) is not { } launcher)
        {
            return;
        }

        var icon = Path.Combine(Path.GetDirectoryName(launcher)!, "dev-tools-manager.png");
        // Written on every start otherwise; a second instance starting at the same time would see a
        // truncated file. Rewritten only when missing or changed (a new version's icon).
        if (iconPng is not null &&
            (!File.Exists(icon) || !iconPng.CanSeek || new FileInfo(icon).Length != iconPng.Length))
        {
            using var buffer = new MemoryStream();
            await iconPng.CopyToAsync(buffer, ct);
            await AtomicFile.WriteAllBytesAsync(icon, buffer.ToArray(), ct);
        }

        Directory.CreateDirectory(DesktopAppsDir);
        var content = $"""
            [Desktop Entry]
            Version=1.0
            Type=Application
            Name=Dev Tools Manager
            Comment=Install .NET, Node.js, IDEs and tools for the current user
            Exec={DesktopExecQuote(launcher)}
            Icon={DesktopEscape(File.Exists(icon) ? icon : "applications-development")}
            Terminal=false
            Categories=Development;
            StartupNotify=true
            """ + "\n";
        if (!File.Exists(SelfDesktopPath) || await File.ReadAllTextAsync(SelfDesktopPath, ct) != content)
        {
            await AtomicFile.WriteAllTextAsync(SelfDesktopPath, content, ct);
            try
            {
                await _runner.RunAsync("update-desktop-database", [DesktopAppsDir], 10, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // optional tool
            }
        }
    }

    public Task UnregisterSelfAsync(CancellationToken ct = default)
    {
        TryDeleteFile(SelfDesktopPath);

        return Task.CompletedTask;
    }

    public Task RemoveShortcutAsync(
        string productSlug,
        string displayName,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidFileName(productSlug, nameof(productSlug));
        var slug = productSlug.ToLowerInvariant();
        var wrapperPath = Path.Combine(ShortcutDir, $"{slug}-launcher.sh");
        var desktopPath = Path.Combine(DesktopAppsDir, $"dev-tools-{slug}.desktop");

        TryDeleteFile(wrapperPath);
        TryDeleteFile(desktopPath);

        return Task.CompletedTask;
    }

    public Task LaunchIdeAsync(
        string productSlug,
        string executablePath,
        CancellationToken ct = default)
    {
        PathSafety.RequireValidFileName(productSlug, nameof(productSlug));
        var slug = productSlug.ToLowerInvariant();
        var wrapperPath = Path.Combine(ShortcutDir, $"{slug}-launcher.sh");

        // Prefer the generated wrapper script so that DOTNET_ROOT / PATH are set
        // even when the app was launched from a desktop environment that did not
        // source the user's shell RC files.
        var launcher = File.Exists(wrapperPath) ? wrapperPath : executablePath;
        return _runner.LaunchAsync(launcher, [], ct);
    }

    public async Task<string> RunInShellAsync(string command, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        var result = await _runner.RunAsync("bash", ["-lc", command], timeoutSeconds, ct);
        return result.Stdout;
    }

    public bool IsBootstrapped()
    {
        var profile = Path.Combine(_home, ".profile");
        if (!File.Exists(profile))
        {
            return false;
        }

        var content = File.ReadAllText(profile);
        return content.Contains(MarkerStart, StringComparison.Ordinal);
    }

    private bool IsInsideKnownSystemSdkRoot(string path)
    {
        foreach (var root in SystemSdkScanPaths)
        {
            if (PathSafety.IsInsideRoot(root, path))
            {
                return true;
            }
        }
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort
        }
    }

    /// <summary>
    /// Quotes one argument of a .desktop <c>Exec=</c> key: inside double quotes, <c>"</c>, <c>`</c>,
    /// <c>$</c> and <c>\</c> must be backslash-escaped, then the whole value gets the regular
    /// string-value escaping (which doubles those backslashes).
    /// </summary>
    private static string DesktopExecQuote(string arg)
    {
        var quoted = arg
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$");
        return DesktopEscape($"\"{quoted}\"");
    }

    private static string ShellQuote(string value) =>
        "'" + value.Replace("'", "'\\''") + "'";

    private static string FishQuote(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    /// <summary>
    /// Escape a string for use as a value in a .desktop entry, per the
    /// freedesktop.org Desktop Entry Specification (string type).
    /// </summary>
    private static string DesktopEscape(string value) => value
        .Replace("\\", "\\\\")
        .Replace("\n", "\\n")
        .Replace("\r", "\\r")
        .Replace("\t", "\\t");
}

/// <summary>The marked blocks this tool writes into shell rc files (pure text, testable on every OS).</summary>
internal static partial class RcFileBlocks
{
    /// <summary>Removes every marked block (main and keyed) and the blank line written before it.</summary>
    public static string Remove(string text) => BlockRegex().Replace(text, "");

    [GeneratedRegex(
        @"(?:\r?\n)?(?:\r?\n)?^# >>> dev-tools-manager(?::[\w.-]+)? >>>\r?$.*?^# <<< dev-tools-manager(?::[\w.-]+)? <<<(?=\r?$)",
        RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex BlockRegex();
}
