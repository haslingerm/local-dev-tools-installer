using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Cli;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.App.ViewModels;

public sealed record ComponentRow(string Name, string Active, string Others, string Location, string Note, string System)
{
    /// <summary>Opens the installed IDE / editor; <c>null</c> when there is nothing to open.</summary>
    public IAsyncRelayCommand? OpenCommand { get; init; }

    public bool CanOpen => OpenCommand is not null;

    public bool HasNote => Note.Length > 0;
    public bool HasOthers => Others.Length > 0;
    public bool HasSystem => System.Length > 0;
    public bool HasLocation => Location.Length > 0;
}

public sealed record StepRow(string Icon, string Step, string Detail);

public sealed record SetupRunRow(string Header, string CommandLine, IReadOnlyList<StepRow> Steps);

/// <summary>
/// What is installed (and active) right now — managed and system-wide — plus the recorded headless <c>setup</c> runs —
/// so the result of a scripted setup can be checked in the UI afterwards.
/// </summary>
public sealed partial class OverviewTabViewModel : ViewModelBase
{
    private readonly InventoryService _inventory;
    private readonly SetupHistory _history;
    private readonly VsCodeExtensionManager _extensions;
    private readonly IPlatformIntegration _platform;
    private readonly IdeInstaller _ideInstaller;

    [ObservableProperty]
    private ObservableCollection<ComponentRow> _components = [];

    [ObservableProperty]
    private ObservableCollection<SetupRunRow> _runs = [];

    [ObservableProperty]
    private string _extensionsHeader = "";

    [ObservableProperty]
    private string _extensionsText = "";

    [ObservableProperty]
    private bool _isLoading;

    public OverviewTabViewModel(
        InventoryService inventory,
        SetupHistory history,
        VsCodeExtensionManager extensions,
        IPlatformIntegration platform,
        IdeInstaller ideInstaller)
    {
        _ideInstaller = ideInstaller;
        _platform = platform;
        _inventory = inventory;
        _history = history;
        _extensions = extensions;
    }

    public bool HasRuns => Runs.Count > 0;

    /// <summary>Where this tool installs everything (and why, if it is not the default location).</summary>
    public string DataDirText => HeadlessHost.DescribeDataDir(_platform);

    /// <summary>Navigates to the instructions page; set by the main window.</summary>
    public Action? ShowInstructions { get; set; }

    [RelayCommand]
    private void OpenInstructions() => ShowInstructions?.Invoke();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var components = await Task.Run(() => _inventory.GetComponentsAsync());
            Components = new ObservableCollection<ComponentRow>(components.Select(c => new ComponentRow(
                c.Name,
                c.ActiveVersion ?? (c.SystemInstalls.Count > 0 ? "not installed by this tool" : "not installed"),
                string.Join(", ", c.InstalledVersions.Where(v => v != c.ActiveVersion)),
                c.ActiveVersion is null && c.InstalledVersions.Count == 0 ? "" : c.Location,
                c.Note,
                string.Join(Environment.NewLine, c.SystemInstalls.Select(i => $"{i.DisplayVersion}  —  {i.Location}")))
            {
                OpenCommand = c is { Product: { } product, ActiveVersion: not null } && IdeProductInfo.HasShortcut(product)
                    ? new AsyncRelayCommand(() => OpenAsync(product))
                    : null,
            }));

            Runs = new ObservableCollection<SetupRunRow>(_history.Load().Take(5).Select(ToRow));
            OnPropertyChanged(nameof(HasRuns));

            await LoadExtensionsAsync();
        }
        catch (Exception ex)
        {
            // A command's exception would otherwise be rethrown on the UI thread and end the app.
            OpenError = $"Could not load the overview: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [ObservableProperty]
    private string _openError = "";

    private async Task OpenAsync(IdeProduct product)
    {
        OpenError = "";
        try
        {
            await _ideInstaller.LaunchAsync(product);
        }
        catch (Exception ex)
        {
            OpenError = $"Could not open {IdeProductInfo.DisplayName(product)}: {ex.Message}";
        }
    }

    private async Task LoadExtensionsAsync()
    {
        var installation = _extensions.DefaultInstallation();
        if (installation is null)
        {
            ExtensionsHeader = "VS Code extensions";
            ExtensionsText = "No VS Code installation found.";
            return;
        }

        ExtensionsHeader = $"VS Code extensions — {installation.Label}";
        try
        {
            var installed = await Task.Run(() => _extensions.ListInstalledAsync(installation));
            ExtensionsText = installed.Count == 0
                ? "No extensions installed."
                : string.Join(Environment.NewLine, installed.Select(e => $"{e.Id}  {e.Version}"));
        }
        catch (Exception ex)
        {
            ExtensionsText = $"Could not list extensions: {ex.Message}";
        }
    }

    private static SetupRunRow ToRow(SetupRunRecord run)
    {
        var outcome = run.Succeeded ? "succeeded" : "had failures";
        var header = $"{run.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm} — {outcome}{(run.DryRun ? " (dry run)" : "")}";
        return new SetupRunRow(header, run.CommandLine, run.Steps.Select(ToStepRow).ToList());
    }

    public static StepRow ToStepRow(SetupStepRecord step) => new(
        step.Status switch
        {
            SetupHistory.Succeeded => "✓",
            SetupHistory.Skipped => "–",
            _ => "✗",
        },
        step.Step,
        step.Detail);
}
