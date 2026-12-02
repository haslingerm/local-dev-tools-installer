using System.Diagnostics;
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

            await services.GetRequiredService<SetupRunner>().RunAsync(setup.Request, output, results, cts.Token);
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
        if (!setup.Request.DryRun)
        {
            output.WriteLine("Open a new terminal (or log out and in) so PATH changes take effect.");
        }

        return exitCode;
    }

    private static async Task PrintStatusAsync(IServiceProvider services, TextWriter stdout)
    {
        foreach (var component in await services.GetRequiredService<InventoryService>().GetComponentsAsync())
        {
            var others = component.InstalledVersions.Where(v => v != component.ActiveVersion).ToList();
            await stdout.WriteLineAsync(
                $"{component.Name,-20} {(component.ActiveVersion ?? "-"),-16}" +
                (others.Count > 0 ? $" also installed: {string.Join(", ", others)}" : ""));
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
