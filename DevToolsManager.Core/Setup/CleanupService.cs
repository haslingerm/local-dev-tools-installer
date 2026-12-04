using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Setup;

/// <summary>
/// Headless cleanup. <see cref="RemoveOldVersionsAsync" /> does what the Cleanup page does for
/// every product (inactive versions go, active ones stay). <see cref="RemoveAllAsync" /> removes
/// everything this tool installed and changed — e.g. at the end of an exam: all versions, global
/// packages, shortcuts, PATH / DOTNET_ROOT / terminal hooks and the npm prefix. Sideload archives
/// (put there by a teacher) and the settings of the tools themselves (IDE settings, pi's model
/// configuration) are kept.
/// </summary>
public sealed class CleanupService
{
    /// <summary>What this tool creates below the data dir; nothing else there is touched.</summary>
    private static readonly string[] OwnedDirectories = ["sdks", "ides", "npm-global", "dotnet-tools", "stub", "cache", "shortcuts", "bin"];

    private static readonly string[] OwnedFiles =
        ["state.json", "state.json.lock", "setup-history.json", "setup-history.json.lock"];

    private readonly IPlatformIntegration _platform;
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly IdeDiscovery _ideDiscovery;
    private readonly SdkUninstaller _sdkUninstaller;
    private readonly IdeUninstaller _ideUninstaller;
    private readonly StateManager _state;
    private readonly NpmGlobalPackages _npm;

    public CleanupService(
        IPlatformIntegration platform,
        SdkDiscovery sdkDiscovery,
        IdeDiscovery ideDiscovery,
        SdkUninstaller sdkUninstaller,
        IdeUninstaller ideUninstaller,
        StateManager state,
        NpmGlobalPackages npm)
    {
        _platform = platform;
        _sdkDiscovery = sdkDiscovery;
        _ideDiscovery = ideDiscovery;
        _sdkUninstaller = sdkUninstaller;
        _ideUninstaller = ideUninstaller;
        _state = state;
        _npm = npm;
    }

    /// <summary>Removes every inactive .NET SDK and inactive IDE / Node.js version.</summary>
    public async Task<IReadOnlyList<StepResult>> RemoveOldVersionsAsync(bool dryRun, ISetupOutput output, CancellationToken ct = default)
    {
        var results = new List<StepResult>();
        var state = _state.Load();

        var sdks = _sdkDiscovery.Scan(state.ActiveVersion);
        foreach (var sdk in sdks.Where(s => s.Source == SdkSource.Managed && !s.IsActive))
        {
            results.Add(await StepAsync(output, $".NET SDK {sdk.Version}", dryRun, sdk.InstallPath, async () =>
                await _sdkUninstaller.UninstallAsync(sdk, sdks, ct)));
        }

        foreach (var product in IdeProductInfo.All)
        {
            state.ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var active);
            foreach (var ide in _ideDiscovery.Scan(product, active).Where(i => !i.IsActive))
            {
                results.Add(await StepAsync(output, $"{IdeProductInfo.DisplayName(product)} {ide.Version}", dryRun,
                    ide.InstallPath, async () => await _ideUninstaller.UninstallAsync(ide, ct)));
            }
        }

        if (results.Count == 0)
        {
            output.WriteLine("    Nothing to remove: only active versions are installed.");
        }

        return results;
    }

    /// <summary>
    /// Removes everything this tool installed and every change it made to the environment.
    /// Programs started from the install location keep files locked (on Windows), so they are
    /// reported first; with <paramref name="force" /> they are ended.
    /// </summary>
    public async Task<IReadOnlyList<StepResult>> RemoveAllAsync(
        bool dryRun, bool force, ISetupOutput output, CancellationToken ct = default)
    {
        var results = new List<StepResult>();
        var dataDir = _platform.DataDir;
        output.WriteLine($"Removing everything below {dataDir} that this tool installed.");

        var running = RunningFrom(dataDir);
        if (running.Count > 0)
        {
            var names = string.Join(", ", running.Select(p => $"{p.ProcessName} ({p.Id})").Distinct());
            if (!force || dryRun)
            {
                results.Add(Report(output, dryRun
                    ? new StepSucceeded("running programs", $"would have to end: {names}")
                    : new StepFailed("running programs", $"still running: {names}. Close them, or pass --force to end them.")));
                if (!dryRun)
                {
                    DisposeAll(running);
                    return results;
                }
            }
            else
            {
                results.Add(await StepAsync(output, "running programs", dryRun: false, names, () =>
                {
                    foreach (var process in running)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(10_000);
                    }

                    return Task.CompletedTask;
                }));
            }
        }

        DisposeAll(running);

        foreach (var product in IdeProductInfo.All.Where(IdeProductInfo.HasShortcut))
        {
            var name = IdeProductInfo.DisplayName(product);
            if (_ideDiscovery.Scan(product, null).Count > 0)
            {
                results.Add(await StepAsync(output, $"{name} shortcut", dryRun, "Start Menu / application menu", () =>
                    _platform.RemoveShortcutAsync(IdeProductInfo.Slug(product), name, ct)));
            }
        }

        results.Add(await StepAsync(output, "environment", dryRun, "PATH entries, DOTNET_ROOT and terminal setup",
            () => _platform.RemoveEnvironmentAsync(ct)));

        if (_npm.UsesThisPrefix())
        {
            results.Add(await StepAsync(output, "npm prefix", dryRun, "prefix line in ~/.npmrc", () => _npm.RemoveUserPrefixAsync(ct)));
        }

        foreach (var dir in OwnedDirectories.Select(d => Path.Combine(dataDir, d)).Where(Directory.Exists))
        {
            results.Add(await StepAsync(output, Path.GetFileName(dir), dryRun, dir, () =>
            {
                DeleteTree(dir);
                return Task.CompletedTask;
            }));
        }

        if (!dryRun)
        {
            FileSystemLinks.RemoveLink(_platform.ActiveLinkPath);
            foreach (var file in OwnedFiles.Select(f => Path.Combine(dataDir, f)).Where(File.Exists))
            {
                File.Delete(file);
            }

            // The data dir itself only if nothing else (e.g. sideload archives) is left in it.
            try
            {
                if (Directory.Exists(dataDir) && !Directory.EnumerateFileSystemEntries(dataDir).Any())
                {
                    Directory.Delete(dataDir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best-effort
            }
        }

        return results;
    }

    /// <summary>Deletes a tree without following links (junctions to system SDKs stay untouched).</summary>
    private static void DeleteTree(string dir)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.TopDirectoryOnly))
        {
            if (FileSystemLinks.IsLink(entry))
            {
                FileSystemLinks.RemoveLink(entry);
            }
            else if (Directory.Exists(entry))
            {
                DeleteTree(entry);
            }
            else
            {
                File.SetAttributes(entry, FileAttributes.Normal); // read-only files (git objects, npm)
                File.Delete(entry);
            }
        }

        Directory.Delete(dir);
    }

    private static List<System.Diagnostics.Process> RunningFrom(string dataDir)
    {
        var result = new List<System.Diagnostics.Process>();
        var self = Environment.ProcessId;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            string? path = null;
            try
            {
                path = process.Id == self ? null : process.MainModule?.FileName;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                           or NotSupportedException or UnauthorizedAccessException)
            {
                // other users' / protected processes
            }

            if (path is not null && PathSafety.IsInsideRoot(dataDir, path))
            {
                result.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static void DisposeAll(List<System.Diagnostics.Process> processes)
    {
        foreach (var process in processes)
        {
            process.Dispose();
        }
    }

    private static async Task<StepResult> StepAsync(
        ISetupOutput output, string step, bool dryRun, string detail, Func<Task> run)
    {
        if (dryRun)
        {
            return Report(output, new StepSucceeded(step, $"would remove ({detail})"));
        }

        try
        {
            await run();
            return Report(output, new StepSucceeded(step, $"removed ({detail})"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            return Report(output, new StepFailed(step, ex.Message));
        }
    }

    private static StepResult Report(ISetupOutput output, StepResult result)
    {
        output.WriteLine(SetupRunner.Describe(result));
        return result;
    }
}
