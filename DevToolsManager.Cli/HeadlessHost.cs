using System.Diagnostics;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.VsCode;
using Microsoft.Extensions.DependencyInjection;

namespace DevToolsManager.Cli;

/// <summary>Runs the non-GUI commands and maps outcomes to process exit codes.</summary>
public static class HeadlessHost
{
    public const int ExitSuccess = 0;
    public const int ExitStepFailed = 1;
    public const int ExitUsage = 2;
    public const int ExitCancelled = 130;

    public static async Task<int> RunAsync(CliCommand command, TextWriter stdout, TextWriter stderr)
    {
        switch (command)
        {
            case RunGui:
            {
                throw new InvalidOperationException("The GUI is started by the desktop host.");
            }
            case ShowHelp:
            {
                await stdout.WriteLineAsync(HelpText.Usage);
                return ExitSuccess;
            }
            case ShowVersion:
            {
                await stdout.WriteLineAsync($"DevToolsManager {ServiceRegistration.AppVersion}");
                return ExitSuccess;
            }
            case CliError error:
            {
                await stderr.WriteLineAsync($"error: {error.Message}");
                return ExitUsage;
            }
            case ShowStatus:
            {
                await using var services = new ServiceCollection().AddDevToolsManagerCore().BuildServiceProvider();
                await PrintStatusAsync(services, stdout);
                return ExitSuccess;
            }
            case RunSetup setup:
            {
                await using var services = new ServiceCollection().AddDevToolsManagerCore().BuildServiceProvider();
                return await RunSetupAsync(services, setup, stdout);
            }
            case RunLaunch launch:
            {
                await using var services = new ServiceCollection().AddDevToolsManagerCore().BuildServiceProvider();
                try
                {
                    await services.GetRequiredService<IdeInstaller>().LaunchAsync(launch.Product);
                    return ExitSuccess;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    await stderr.WriteLineAsync($"error: {ex.Message}");
                    return ExitStepFailed;
                }
            }
            case RunCleanup cleanup:
            {
                await using var services = new ServiceCollection().AddDevToolsManagerCore().BuildServiceProvider();
                return await RunCleanupAsync(services, cleanup, stdout);
            }
            default:
            {
                throw new UnreachableException();
            }
        }
    }

    private static async Task<int> RunSetupAsync(IServiceProvider services, RunSetup setup, TextWriter stdout)
    {
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            if (cts.IsCancellationRequested)
            {
                return; // second Ctrl+C: terminate immediately
            }

            // First Ctrl+C: let the run unwind and record what happened.
            e.Cancel = true;
            cts.Cancel();
            stdout.WriteLine("Cancelling… (press Ctrl+C again to quit immediately)");
        };
        Console.CancelKeyPress += onCancel;

        var output = new TextWriterOutput(stdout);
        var started = DateTimeOffset.Now;
        var results = new List<StepResult>();
        var exitCode = ExitSuccess;
        try
        {
            if (setup.Request.DryRun)
            {
                output.WriteLine("Dry run — nothing will be changed.");
            }

            if (setup.Request.DownloadOnly is null)
            {
                output.WriteLine(DescribeDataDir(services.GetRequiredService<IPlatformIntegration>()));
                await services.GetRequiredService<SetupRunner>().RunAsync(setup.Request, output, results, cts.Token);
            }
            else
            {
                await services.GetRequiredService<InstallCacheBuilder>().RunAsync(setup.Request, output, results, cts.Token);
            }

            exitCode = results.Any(r => r switch
            {
                StepFailed => true,
                StepSucceeded or StepSkipped => false,
            })
                ? ExitStepFailed
                : ExitSuccess;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            output.WriteLine("Cancelled.");
            exitCode = ExitCancelled;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        var steps = results.Select(SetupRunRecord.ToRecord).ToList();
        if (exitCode == ExitCancelled)
        {
            steps.Add(new SetupStepRecord("run", SetupHistory.Failed, "cancelled"));
        }

        services.GetRequiredService<SetupHistory>().Append(new SetupRunRecord(
            started, DateTimeOffset.Now, setup.RedactedCommandLine, setup.Request.DryRun, steps));

        output.WriteLine("");
        output.WriteLine(exitCode switch
        {
            ExitSuccess when setup.Request.DryRun =>
                $"Dry run: {steps.Count(s => s.Status == SetupHistory.Succeeded)} step(s) would change something, " +
                $"{steps.Count(s => s.Status == SetupHistory.Skipped)} already up to date.",
            ExitSuccess => $"Done: {steps.Count(s => s.Status == SetupHistory.Succeeded)} changed, " +
                           $"{steps.Count(s => s.Status == SetupHistory.Skipped)} already up to date.",
            ExitCancelled => "Setup cancelled.",
            _ => $"Setup finished with {steps.Count(s => s.Status == SetupHistory.Failed)} failed step(s).",
        });
        if (!setup.Request.DryRun && setup.Request.DownloadOnly is not null)
        {
            output.WriteLine($"Copy {Path.GetFullPath(setup.Request.DownloadOnly)} to {AllDrive.CacheDirName} on the all drive " +
                             "(or pass it with --install-cache).");
        }
        else if (!setup.Request.DryRun)
        {
            foreach (var note in services.GetRequiredService<IPlatformIntegration>().EnvironmentNotes)
            {
                output.WriteLine($"Note: {note}");
            }

            output.WriteLine(OperatingSystem.IsWindows()
                ? "Open a new terminal so PATH changes take effect: new cmd and PowerShell windows use the tools " +
                  "installed here before system-wide installations (other programs after logging in again)."
                : "Open a new terminal (or log out and in) so PATH changes take effect.");
        }

        return exitCode;
    }

    private static async Task<int> RunCleanupAsync(IServiceProvider services, RunCleanup cleanup, TextWriter stdout)
    {
        var output = new TextWriterOutput(stdout);
        var platform = services.GetRequiredService<IPlatformIntegration>();
        var service = services.GetRequiredService<CleanupService>();
        var started = DateTimeOffset.Now;
        if (cleanup.DryRun)
        {
            output.WriteLine("Dry run — nothing will be changed.");
        }

        output.WriteLine(DescribeDataDir(platform));
        output.WriteLine(cleanup.All ? "==> Removing everything installed by this tool" : "==> Removing inactive versions");
        var results = cleanup.All
            ? await service.RemoveAllAsync(cleanup.DryRun, cleanup.Force, output)
            : await service.RemoveOldVersionsAsync(cleanup.DryRun, output);
        var steps = results.Select(SetupRunRecord.ToRecord).ToList();
        var failed = steps.Count(s => s.Status == SetupHistory.Failed);

        // After 'cleanup --all' there is no history left to record into.
        if (!cleanup.All || cleanup.DryRun)
        {
            services.GetRequiredService<SetupHistory>().Append(new SetupRunRecord(
                started, DateTimeOffset.Now,
                "cleanup" + (cleanup.All ? " --all" : "") + (cleanup.DryRun ? " --dry-run" : ""), cleanup.DryRun, steps));
        }

        foreach (var note in platform.EnvironmentNotes)
        {
            output.WriteLine($"Note: {note}");
        }

        output.WriteLine("");
        output.WriteLine(failed > 0
            ? $"Cleanup finished with {failed} failed step(s)."
            : cleanup.DryRun
                ? $"Dry run: {steps.Count} item(s) would be removed."
                : $"Done: {steps.Count} item(s) removed." +
                  (cleanup.All ? " Settings of the tools (IDE settings, pi's model configuration) were kept." : ""));

        return failed > 0 ? ExitStepFailed : ExitSuccess;
    }

    /// <summary>"Install location: C:\DevTools\me" plus why, when it is not the default.</summary>
    public static string DescribeDataDir(IPlatformIntegration platform) =>
        $"Install location: {platform.DataDir}" + (platform.DataDirNote.Length > 0 ? $" ({platform.DataDirNote})" : "");

    private static async Task PrintStatusAsync(IServiceProvider services, TextWriter stdout)
    {
        await stdout.WriteLineAsync(DescribeDataDir(services.GetRequiredService<IPlatformIntegration>()));
        await stdout.WriteLineAsync(services.GetRequiredService<InstallCacheReader>().Describe());
        await stdout.WriteLineAsync();
        foreach (var component in await services.GetRequiredService<InventoryService>().GetComponentsAsync())
        {
            var others = component.InstalledVersions.Where(v => v != component.ActiveVersion).ToList();
            await stdout.WriteLineAsync(
                $"{component.Name,-20} {(component.ActiveVersion ?? "-"),-16}" +
                (others.Count > 0 ? $" also installed: {string.Join(", ", others)}" : ""));
            if (component.ActiveVersion is not null || others.Count > 0)
            {
                await stdout.WriteLineAsync($"{"",-20} in {component.Location}");
            }
            if (component.Note.Length > 0)
            {
                await stdout.WriteLineAsync($"{"",-20} {component.Note}");
            }

            foreach (var system in component.SystemInstalls)
            {
                await stdout.WriteLineAsync($"{"",-20} system-wide: {system.DisplayVersion} ({system.Location})");
            }
        }

        var extensions = services.GetRequiredService<VsCodeExtensionManager>();
        foreach (var installation in extensions.DetectInstallations())
        {
            await stdout.WriteLineAsync($"\n{installation.Label}");
            try
            {
                foreach (var ext in await extensions.ListInstalledAsync(installation))
                {
                    await stdout.WriteLineAsync($"  {ext.Id}@{ext.Version}");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                await stdout.WriteLineAsync($"  (could not list extensions: {ex.Message})");
            }
        }

        var lastRun = services.GetRequiredService<SetupHistory>().Load().FirstOrDefault();
        if (lastRun is not null)
        {
            await stdout.WriteLineAsync(
                $"\nLast setup run: {lastRun.StartedAt:yyyy-MM-dd HH:mm} — {(lastRun.Succeeded ? "succeeded" : "had failures")}" +
                $"{(lastRun.DryRun ? " (dry run)" : "")}");
        }
    }

    private sealed class TextWriterOutput(TextWriter writer) : ISetupOutput
    {
        private readonly Lock _lock = new();

        public void WriteLine(string line)
        {
            lock (_lock)
            {
                writer.WriteLine(line);
                writer.Flush();
            }
        }
    }
}
