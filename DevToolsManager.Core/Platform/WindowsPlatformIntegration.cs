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
    private readonly string _localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public WindowsPlatformIntegration(IProcessRunner runner) => _runner = runner;

    public string DataDir => Path.Combine(_localAppData, "DevToolsManager");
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
            yield return Path.Combine(_localAppData, "Microsoft", "dotnet", "sdk");
        }
    }

    public Task WriteEnvironmentAsync(string activeLinkPath, CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
            ?? Registry.CurrentUser.CreateSubKey("Environment", writable: true);

        var currentPath = (string?)key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
        var changed = false;

        if (!PathSafety.PathListContains(currentPath, activeLinkPath, ';'))
        {
            var newPath = string.IsNullOrEmpty(currentPath)
                ? activeLinkPath
                : $"{activeLinkPath};{currentPath}";
            key.SetValue("Path", newPath, RegistryValueKind.ExpandString);
            changed = true;
        }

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

        // Subprocesses (the post-switch smoke test cmd) inherit our PATH, not the registry's.
        // Without this, `cmd /c dotnet --version` can't find dotnet immediately after bootstrap.
        var procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!PathSafety.PathListContains(procPath, activeLinkPath, ';'))
        {
            Environment.SetEnvironmentVariable(
                "PATH",
                string.IsNullOrEmpty(procPath) ? activeLinkPath : $"{activeLinkPath};{procPath}");
        }
        Environment.SetEnvironmentVariable("DOTNET_ROOT", activeLinkPath);

        return Task.CompletedTask;
    }

    public Task EnsureUserPathEntryAsync(string key, string directory, CancellationToken ct = default)
    {
        using var envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
            ?? Registry.CurrentUser.CreateSubKey("Environment", writable: true);

        var currentPath = (string?)envKey.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
        if (!PathSafety.PathListContains(currentPath, directory, ';'))
        {
            envKey.SetValue(
                "Path",
                string.IsNullOrEmpty(currentPath) ? directory : $"{directory};{currentPath}",
                RegistryValueKind.ExpandString);
            WindowsNative.BroadcastSettingChange();
        }

        var procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!PathSafety.PathListContains(procPath, directory, ';'))
        {
            Environment.SetEnvironmentVariable(
                "PATH",
                string.IsNullOrEmpty(procPath) ? directory : $"{directory};{procPath}");
        }

        return Task.CompletedTask;
    }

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

        WindowsNative.CreateShortcut(lnkPath, spec.ExecutablePath, workingDir, spec.Comment, spec.IconPath);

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
        // On Windows the environment is set via registry (WriteEnvironmentAsync) and is
        // inherited by child processes, so launching the executable directly is correct.
        return _runner.LaunchAsync(executablePath, [], ct);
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
