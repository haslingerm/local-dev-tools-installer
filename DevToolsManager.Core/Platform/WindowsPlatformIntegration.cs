using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DevToolsManager.Core.Platform;

[SupportedOSPlatform("windows")]
public sealed class WindowsPlatformIntegration : IPlatformIntegration
{
    private readonly IProcessRunner _runner;
    private readonly DataLocation _location;
    private IReadOnlyList<string> _environmentNotes = [];

    public WindowsPlatformIntegration(IProcessRunner runner)
        : this(runner, WindowsDataLocation.Resolve())
    {
    }

    public WindowsPlatformIntegration(IProcessRunner runner, DataLocation location)
    {
        _runner = runner;
        _location = location;
    }

    public string DataDir => _location.Path;
    public string DataDirNote => _location.Note;
    public IReadOnlyList<string> EnvironmentNotes => _environmentNotes;
    public string InstallRoot => Path.Combine(DataDir, "sdks");
    public string ActiveLinkPath => Path.Combine(DataDir, "active");
    public string CacheDir => Path.Combine(DataDir, "cache");
    public string SideloadDir => Path.Combine(DataDir, "sideload");
    public string ArchiveExtension => ".zip";

    public string IdeInstallRoot => Path.Combine(DataDir, "ides");
    public string IdeSideloadDir => Path.Combine(DataDir, "sideload-ides");

    public string CurrentRid =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    public IEnumerable<string> SystemSdkScanPaths
    {
        get
        {
            yield return @"C:\Program Files\dotnet\sdk";
            yield return @"C:\Program Files (x86)\dotnet\sdk";
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet", "sdk");
        }
    }

    public Task WriteEnvironmentAsync(string activeLinkPath, CancellationToken ct = default)
    {
        using (var key = Registry.CurrentUser.CreateSubKey("Environment", writable: true))
        {
            var changed = UpdateUserPath(key, activeLinkPath);

            var currentRoot = (string?)key.GetValue("DOTNET_ROOT", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (!string.Equals(currentRoot, activeLinkPath, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue("DOTNET_ROOT", activeLinkPath, RegistryValueKind.ExpandString);
                changed = true;
            }

            // The broadcast can block for seconds on hung top-level windows; only send it when needed.
            if (changed)
            {
                WindowsNative.BroadcastSettingChange();
            }
        }

        // Subprocesses (the post-switch smoke test cmd) inherit our PATH, not the registry's.
        // Without this, `cmd /c dotnet --version` can't find dotnet immediately after bootstrap.
        PrependToProcessPath(activeLinkPath);
        Environment.SetEnvironmentVariable("DOTNET_ROOT", activeLinkPath);

        RefreshShellHooks();

        return Task.CompletedTask;
    }

    public Task EnsureUserPathEntryAsync(string key, string directory, CancellationToken ct = default)
    {
        using (var envKey = Registry.CurrentUser.CreateSubKey("Environment", writable: true))
        {
            if (UpdateUserPath(envKey, directory))
            {
                WindowsNative.BroadcastSettingChange();
            }
        }

        PrependToProcessPath(directory);
        RefreshShellHooks();

        return Task.CompletedTask;
    }

    /// <summary>Values this tool wrote to HKCU\Environment (other than PATH / DOTNET_ROOT), so cleanup removes only those.</summary>
    private const string OwnedVariablesKey = @"Software\DevToolsManager\OwnedVariables";

    public Task SetUserVariableAsync(string name, string? value, CancellationToken ct = default)
    {
        using (var env = Registry.CurrentUser.CreateSubKey("Environment", writable: true))
        using (var owned = Registry.CurrentUser.CreateSubKey(OwnedVariablesKey, writable: true))
        {
            var current = env.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (value is null)
            {
                // Only a value this tool wrote (and nobody changed since).
                if (current is not null && current == owned.GetValue(name) as string)
                {
                    env.DeleteValue(name, throwOnMissingValue: false);
                    WindowsNative.BroadcastSettingChange();
                }

                owned.DeleteValue(name, throwOnMissingValue: false);
            }
            else
            {
                if (current != value)
                {
                    env.SetValue(name, value, RegistryValueKind.String);
                    WindowsNative.BroadcastSettingChange();
                }

                owned.SetValue(name, value, RegistryValueKind.String);
            }
        }

        Environment.SetEnvironmentVariable(name, value);

        return Task.CompletedTask;
    }

    public async Task RemoveEnvironmentAsync(CancellationToken ct = default)
    {
        string[] ownedNames;
        using (var owned = Registry.CurrentUser.OpenSubKey(OwnedVariablesKey))
        {
            ownedNames = owned?.GetValueNames() ?? [];
        }

        foreach (var name in ownedNames)
        {
            await SetUserVariableAsync(name, null, ct);
        }

        using (var key = Registry.CurrentUser.CreateSubKey("Environment", writable: true))
        {
            var changed = false;
            var currentPath = (string?)key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
            var entries = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (entries.RemoveAll(e => IsUnder(DataDir, Environment.ExpandEnvironmentVariables(e.Trim()))) > 0)
            {
                key.SetValue("Path", string.Join(';', entries), RegistryValueKind.ExpandString);
                changed = true;
            }

            var root = (string?)key.GetValue("DOTNET_ROOT", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (root is not null && IsUnder(DataDir, Environment.ExpandEnvironmentVariables(root)))
            {
                key.DeleteValue("DOTNET_ROOT", throwOnMissingValue: false);
                changed = true;
            }

            if (changed)
            {
                WindowsNative.BroadcastSettingChange();
            }
        }

        // No entries: removes the cmd AutoRun segment and the PowerShell profile blocks.
        _environmentNotes = WindowsShellHooks.Apply(DataDir, [], null);
    }

    /// <summary>
    /// Puts <paramref name="directory" /> on the user PATH (registry) if missing, and drops entries
    /// that point into the profile data directory of earlier versions when the data now lives
    /// elsewhere. Returns whether the value changed.
    /// </summary>
    private bool UpdateUserPath(RegistryKey envKey, string directory)
    {
        var currentPath = (string?)envKey.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
        var entries = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();

        var profileDataDir = WindowsDataLocation.ProfileDataDir;
        if (!string.Equals(Path.GetFullPath(DataDir), Path.GetFullPath(profileDataDir), StringComparison.OrdinalIgnoreCase))
        {
            entries.RemoveAll(e => IsUnder(profileDataDir, Environment.ExpandEnvironmentVariables(e.Trim())));
        }

        if (!PathSafety.PathListContains(string.Join(';', entries), directory, ';'))
        {
            entries.Insert(0, directory);
        }

        var newPath = string.Join(';', entries);
        if (newPath == currentPath)
        {
            return false;
        }

        envKey.SetValue("Path", newPath, RegistryValueKind.ExpandString);
        return true;
    }

    private static bool IsUnder(string root, string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && PathSafety.IsInsideRoot(root, path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void PrependToProcessPath(string directory)
    {
        var procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!PathSafety.PathListContains(procPath, directory, ';'))
        {
            Environment.SetEnvironmentVariable(
                "PATH",
                string.IsNullOrEmpty(procPath) ? directory : $"{directory};{procPath}");
        }
    }

    /// <summary>
    /// Rewrites the cmd / PowerShell hooks from the managed entries of the user PATH, so new
    /// terminals find the managed tools before system-wide installations (machine PATH entries
    /// such as C:\Program Files\dotnet otherwise always come first). The .NET active link only
    /// counts while it points at a real SDK: the "no SDK selected" stub must never hide a
    /// system-wide dotnet. Problems become <see cref="EnvironmentNotes" />; they never fail an install.
    /// </summary>
    private void RefreshShellHooks()
    {
        try
        {
            var (entries, dotnetRoot) = ManagedEnvironment();
            _environmentNotes = WindowsShellHooks.Apply(DataDir, entries, dotnetRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _environmentNotes = [$"Could not set up cmd / PowerShell to prefer the managed tools: {ex.Message}"];
        }
    }

    /// <summary>
    /// The managed directories of the user PATH (in order) and the DOTNET_ROOT to use — what the
    /// terminal hooks and the IDE launcher put in front of the inherited environment.
    /// </summary>
    private (List<string> Entries, string? DotnetRoot) ManagedEnvironment()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        var userPath = (string?)key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
        var dotnetActive = File.Exists(Path.Combine(ActiveLinkPath, "dotnet.exe"));

        var entries = userPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(e)))
            .Where(e => IsUnder(DataDir, e) && Directory.Exists(e))
            .Where(e => dotnetActive || !string.Equals(e, ActiveLinkPath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (entries, dotnetActive ? ActiveLinkPath : null);
    }

    /// <summary>
    /// The copy of this executable that Start Menu shortcuts run (<c>launch &lt;product&gt;</c>), so
    /// IDEs started there see the managed tools first — a .lnk cannot set environment variables.
    /// A copy in the install location, because the downloaded executable may be moved or deleted.
    /// <c>null</c> for development builds (not a single file), which keep direct shortcuts.
    /// </summary>
    private string? EnsureLauncherCopy() => LauncherCopy.Ensure(DataDir);

    public async Task CreateOrUpdateLinkAsync(string targetPath, CancellationToken ct = default)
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
        // Junctions are reparse points; removing one never touches its target.
        FileSystemLinks.RemoveLink(ActiveLinkPath);

        if (!CreateJunction(ActiveLinkPath, fullTarget, out var error))
        {
            // Fall back to mklink only after path validation has passed.
            var result = await _runner.RunAsync(
                "cmd",
                ["/c", "mklink", "/J", ActiveLinkPath, fullTarget],
                10,
                ct);

            if (!result.Success)
            {
                throw new InvalidOperationException(
                    $"Failed to create junction '{ActiveLinkPath}' -> '{fullTarget}': {error}; mklink fallback: {result.Stderr}");
            }
        }

        // Switching between the stub and a real SDK changes whether the hooks include .NET.
        if (IsBootstrapped())
        {
            RefreshShellHooks();
        }
    }

    public async Task CreateOrUpdateIdeLinkAsync(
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
        FileSystemLinks.RemoveLink(linkPath);

        if (!CreateJunction(linkPath, fullTarget, out var error))
        {
            var result = await _runner.RunAsync(
                "cmd",
                ["/c", "mklink", "/J", linkPath, fullTarget],
                10,
                ct);

            if (!result.Success)
            {
                throw new InvalidOperationException(
                    $"Failed to create junction '{linkPath}' -> '{fullTarget}': {error}; mklink fallback: {result.Stderr}");
            }
        }
    }

    public Task CreateOrUpdateShortcutAsync(
        IdeShortcutSpec spec,
        CancellationToken ct = default)
    {
        var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        Directory.CreateDirectory(startMenu);
        var lnkPath = Path.Combine(startMenu, spec.DisplayName + ".lnk");

        var workingDir = Path.GetDirectoryName(spec.ExecutablePath) ?? "";

        // Through the launcher copy (which sets PATH / DOTNET_ROOT), with the IDE's own icon.
        if (EnsureLauncherCopy() is { } launcher)
        {
            WindowsNative.CreateShortcut(
                lnkPath, launcher, workingDir, spec.Comment, spec.IconPath, $"launch {spec.ProductSlug}");
        }
        else
        {
            WindowsNative.CreateShortcut(lnkPath, spec.ExecutablePath, workingDir, spec.Comment, spec.IconPath);
        }

        return Task.CompletedTask;
    }

    private const string SelfShortcutName = "Dev Tools Manager.lnk";

    public Task RegisterSelfAsync(Stream? iconPng, CancellationToken ct = default)
    {
        // The .exe carries its own icon; iconPng is for the Linux menu entry.
        if (EnsureLauncherCopy() is { } launcher)
        {
            var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            Directory.CreateDirectory(startMenu);
            WindowsNative.CreateShortcut(
                Path.Combine(startMenu, SelfShortcutName), launcher, Path.GetDirectoryName(launcher)!,
                "Install .NET, Node.js, IDEs and tools for the current user", launcher);
        }

        return Task.CompletedTask;
    }

    public Task UnregisterSelfAsync(CancellationToken ct = default)
    {
        try
        {
            File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), SelfShortcutName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort
        }

        return Task.CompletedTask;
    }

    public Task RemoveShortcutAsync(
        string productSlug,
        string displayName,
        CancellationToken ct = default)
    {
        var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var lnkPath = Path.Combine(startMenu, displayName + ".lnk");
        try
        {
            File.Delete(lnkPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort
        }
        return Task.CompletedTask;
    }

    public Task LaunchIdeAsync(
        string productSlug,
        string executablePath,
        CancellationToken ct = default)
    {
        // Like a new terminal: the managed tools come before system-wide installations (the
        // machine PATH otherwise wins, e.g. C:\Program Files\dotnet over the managed SDK).
        var start = new System.Diagnostics.ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? "",
        };
        try
        {
            var (entries, dotnetRoot) = ManagedEnvironment();
            var inherited = (start.Environment.TryGetValue("PATH", out var p) ? p : "") ?? "";
            var rest = inherited.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Where(e => !entries.Contains(Path.TrimEndingDirectorySeparator(e.Trim()), StringComparer.OrdinalIgnoreCase));
            start.Environment["PATH"] = string.Join(';', entries.Concat(rest));
            if (dotnetRoot is not null)
            {
                start.Environment["DOTNET_ROOT"] = dotnetRoot;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // start with the inherited environment rather than not at all
        }

        using var process = System.Diagnostics.Process.Start(start);

        return Task.CompletedTask;
    }

    public async Task<string> RunInShellAsync(string command, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        var result = await _runner.RunAsync("cmd", ["/c", command], timeoutSeconds, ct);
        return result.Stdout;
    }

    public bool IsBootstrapped()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        if (key is null)
        {
            return false;
        }

        var path = (string?)key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
        return PathSafety.PathListContains(path, ActiveLinkPath, ';');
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

    // ----- Junction reparse point creation -----

    private static bool CreateJunction(string junctionPath, string targetDir, out string? error)
    {
        var created = TryCreateJunction(junctionPath, targetDir, out error);
        if (!created)
        {
            // TryCreateJunction creates an empty placeholder directory first; leaving it behind
            // made the mklink fallback fail with "file already exists".
            try
            {
                Directory.Delete(junctionPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best-effort
            }
        }

        return created;
    }

    private static bool TryCreateJunction(string junctionPath, string targetDir, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(junctionPath);

            using var handle = WindowsNative.CreateFileW(
                junctionPath,
                WindowsNative.GENERIC_WRITE,
                0,
                IntPtr.Zero,
                WindowsNative.OPEN_EXISTING,
                WindowsNative.FILE_FLAG_OPEN_REPARSE_POINT | WindowsNative.FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                error = $"CreateFile failed (Win32 error {Marshal.GetLastWin32Error()}).";
                return false;
            }

            var substituteName = @"\??\" + targetDir.TrimEnd(Path.DirectorySeparatorChar);
            var printName = targetDir.TrimEnd(Path.DirectorySeparatorChar);

            var substituteBytes = System.Text.Encoding.Unicode.GetBytes(substituteName);
            var printBytes = System.Text.Encoding.Unicode.GetBytes(printName);
            var pathBufferSize = substituteBytes.Length + 2 + printBytes.Length + 2;
            var totalSize = 8 + 8 + pathBufferSize;

            var buffer = Marshal.AllocHGlobal(totalSize);
            try
            {
                Marshal.WriteInt32(buffer, 0, unchecked((int)WindowsNative.IO_REPARSE_TAG_MOUNT_POINT));
                Marshal.WriteInt16(buffer, 4, (short)(8 + pathBufferSize));
                Marshal.WriteInt16(buffer, 6, 0);

                Marshal.WriteInt16(buffer, 8, 0);
                Marshal.WriteInt16(buffer, 10, (short)substituteBytes.Length);
                Marshal.WriteInt16(buffer, 12, (short)(substituteBytes.Length + 2));
                Marshal.WriteInt16(buffer, 14, (short)printBytes.Length);

                Marshal.Copy(substituteBytes, 0, buffer + 16, substituteBytes.Length);
                Marshal.WriteInt16(buffer, 16 + substituteBytes.Length, 0);
                Marshal.Copy(printBytes, 0, buffer + 16 + substituteBytes.Length + 2, printBytes.Length);
                Marshal.WriteInt16(buffer, 16 + substituteBytes.Length + 2 + printBytes.Length, 0);

                if (!WindowsNative.DeviceIoControl(
                    handle, WindowsNative.FSCTL_SET_REPARSE_POINT, buffer, (uint)totalSize,
                    IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    error = $"DeviceIoControl failed (Win32 error {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
