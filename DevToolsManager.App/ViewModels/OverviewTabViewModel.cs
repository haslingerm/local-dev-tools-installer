using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.App.ViewModels;

public sealed record ComponentRow(string Name, string Active, string Others, string Location, string Note)
{
    public bool HasNote => Note.Length > 0;
    public bool HasOthers => Others.Length > 0;
}

public sealed record StepRow(string Icon, string Step, string Detail);

public sealed record SetupRunRow(string Header, string CommandLine, IReadOnlyList<StepRow> Steps);

/// <summary>
/// What is installed (and active) right now, plus the recorded headless <c>setup</c> runs —
/// so the result of a scripted setup can be checked in the UI afterwards.
/// </summary>
public sealed partial class OverviewTabViewModel : ViewModelBase
{
    private readonly InventoryService _inventory;
    private readonly SetupHistory _history;
    private readonly VsCodeExtensionManager _extensions;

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

    public OverviewTabViewModel(InventoryService inventory, SetupHistory history, VsCodeExtensionManager extensions)
    {
        _inventory = inventory;
        _history = history;
        _extensions = extensions;
    }

    public bool HasRuns => Runs.Count > 0;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var components = await Task.Run(_inventory.GetComponents);
            Components = new ObservableCollection<ComponentRow>(components.Select(c => new ComponentRow(
                c.Name,
                c.ActiveVersion ?? "not installed",
                string.Join(", ", c.InstalledVersions.Where(v => v != c.ActiveVersion)),
                c.Location,
                c.Note)));

            Runs = new ObservableCollection<SetupRunRow>(_history.Load().Take(5).Select(ToRow));
            OnPropertyChanged(nameof(HasRuns));

            await LoadExtensionsAsync();
        }
        finally
        {
            IsLoading = false;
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
        var steps = run.Steps.Select(s => new StepRow(
            s.Status switch
            {
                SetupHistory.Succeeded => "✓",
                SetupHistory.Skipped => "–",
                _ => "✗",
            },
            s.Step,
            s.Detail)).ToList();

        return new SetupRunRow(header, run.CommandLine, steps);
    }
}
