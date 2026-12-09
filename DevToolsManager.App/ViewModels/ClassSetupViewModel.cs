using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Cli;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Setup;

namespace DevToolsManager.App.ViewModels;

/// <summary>
/// Installs everything listed in a setup config block (see <see cref="SetupConfig" />) — e.g. one a
/// teacher hands out to a class. Runs the same engine as the headless <c>setup</c> command, so
/// every step is idempotent, and records the run in the setup history.
/// </summary>
public sealed partial class ClassSetupViewModel : ViewModelBase
{
    public const string Example = """
        # Example: .NET development with Rider and VS Code
        dotnet 11
        rider
        vscode
        vscode-extension ms-dotnettools.csdevkit
        vscode-extension ms-dotnettools.csharp

        # Node.js and the pi coding agent with a school model
        # (each student enters their own API key on the pi page)
        node lts
        pi
        pi-base-url https://llm.example.com/v1
        pi-model my-model
        """;

    private readonly SetupRunner _runner;
    private readonly SetupHistory _history;
    private readonly IPlatformIntegration _platform;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string _configText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(NavSubtitle))]
    private bool _isRunning;

    [ObservableProperty]
    private string _errorMessage = "";

    [ObservableProperty]
    private string _summary = "";

    [ObservableProperty]
    private string _log = "";

    [ObservableProperty]
    private ObservableCollection<StepRow> _steps = [];

    public ClassSetupViewModel(SetupRunner runner, SetupHistory history, IPlatformIntegration platform)
    {
        _platform = platform;
        _runner = runner;
        _history = history;
    }

    /// <summary>Raised after a real (not dry) run, so other pages can refresh.</summary>
    public event EventHandler? Installed;

    public override string NavSubtitle => IsRunning ? "running…" : "";

    private bool CanRun => !IsRunning && !string.IsNullOrWhiteSpace(ConfigText);

    [RelayCommand]
    private void InsertExample() => ConfigText = Example;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task PreviewAsync() => RunAsync(dryRun: true);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task InstallAsync() => RunAsync(dryRun: false);

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => _cts?.Cancel();

    private async Task RunAsync(bool dryRun)
    {
        ErrorMessage = "";
        Summary = "";
        Log = "";
        Steps = [];

        var parsed = CommandLineParser.ParseConfig(ConfigText);
        if (parsed is CliError error)
        {
            ErrorMessage = error.Message.Replace("Nothing to do: name at least one component (e.g. --dotnet, --rider, --vscode).",
                "Nothing to do: list at least one tool, e.g. 'dotnet', 'rider' or 'vscode'.", StringComparison.Ordinal);
            return;
        }

        if (parsed is not RunSetup setup)
        {
            ErrorMessage = "Unexpected result while reading the config.";
            return;
        }

        if (setup.Request.DownloadOnly is not null)
        {
            ErrorMessage = "'download-only' fills an install cache: run it on the command line (DevToolsManager setup --config <file>).";
            return;
        }

        var request = setup.Request with { DryRun = dryRun };
        var output = new UiOutput(this);
        var results = new List<StepResult>();
        var started = DateTimeOffset.Now;
        var cancelled = false;

        IsRunning = true;
        _cts = new CancellationTokenSource();
        try
        {
            if (dryRun)
            {
                output.WriteLine("Preview — nothing will be changed.");
            }

            output.WriteLine(HeadlessHost.DescribeDataDir(_platform));

            var token = _cts.Token;
            await Task.Run(() => _runner.RunAsync(request, output, results, token), token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }

        var records = results.Select(SetupRunRecord.ToRecord).ToList();
        if (cancelled)
        {
            records.Add(new SetupStepRecord("run", SetupHistory.Failed, "cancelled"));
        }

        Steps = new ObservableCollection<StepRow>(records.Select(OverviewTabViewModel.ToStepRow));
        var changed = records.Count(r => r.Status == SetupHistory.Succeeded);
        var upToDate = records.Count(r => r.Status == SetupHistory.Skipped);
        var failed = records.Count(r => r.Status == SetupHistory.Failed);
        Summary = cancelled
            ? "Cancelled."
            : failed > 0
                ? $"Finished with {failed} failed step(s). See the log below."
                : dryRun
                    ? $"Preview: {changed} step(s) would change something, {upToDate} already up to date."
                    : $"Done: {changed} changed, {upToDate} already up to date. Open a new terminal (or log out and in) so PATH changes take effect.";
        if (!dryRun && !cancelled)
        {
            foreach (var note in _platform.EnvironmentNotes)
            {
                output.WriteLine($"Note: {note}");
            }
        }

        try
        {
            _history.Append(new SetupRunRecord(
                started, DateTimeOffset.Now, $"class setup: {setup.RedactedCommandLine}", dryRun, records));
        }
        catch (Exception ex)
        {
            Log += $"(could not record this run: {ex.Message}){Environment.NewLine}";
        }

        if (!dryRun)
        {
            Installed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Appends the runner's line output to <see cref="Log" /> on the UI thread.</summary>
    private sealed class UiOutput(ClassSetupViewModel owner) : ISetupOutput
    {
        public void WriteLine(string line) =>
            Dispatcher.UIThread.Post(() => owner.Log += line + Environment.NewLine);
    }
}
