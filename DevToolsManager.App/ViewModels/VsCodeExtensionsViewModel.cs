using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.App.ViewModels;

public sealed partial class InstalledExtensionItemViewModel(InstalledExtension extension) : ViewModelBase
{
    [ObservableProperty]
    private bool _isRemoving;

    public string Id => extension.Id;
    public string Version => extension.Version;
}

/// <summary>
/// VS Code extensions panel: works with the managed VS Code and with one installed on the system
/// (picked via <see cref="SelectedInstallation" />).
/// </summary>
public sealed partial class VsCodeExtensionsViewModel : ViewModelBase
{
    private readonly VsCodeExtensionManager _manager;

    [ObservableProperty]
    private ObservableCollection<VsCodeInstallation> _installations = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallation))]
    private VsCodeInstallation? _selectedInstallation;

    [ObservableProperty]
    private ObservableCollection<InstalledExtensionItemViewModel> _extensions = [];

    [ObservableProperty]
    private string _newExtension = "";

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeInstallation))]
    private bool _isBusy;

    // Set while Refresh assigns the selection itself, so the change handler does not start a
    // second, concurrent list operation.
    private bool _suppressSelectionLoad;

    public VsCodeExtensionsViewModel(VsCodeExtensionManager manager) => _manager = manager;

    public bool HasInstallation => SelectedInstallation is not null;

    public bool HasMultipleInstallations => Installations.Count > 1;

    /// <summary>
    /// The target can only change while nothing is running — otherwise the list could show one
    /// installation's extensions while another is selected (and Remove would act on that one).
    /// </summary>
    public bool CanChangeInstallation => HasMultipleInstallations && !IsBusy;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var previous = SelectedInstallation?.CliPath;
        try
        {
            Installations = new ObservableCollection<VsCodeInstallation>(_manager.DetectInstallations());
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not look for VS Code: {ex.Message}";
            return;
        }

        OnPropertyChanged(nameof(HasMultipleInstallations));
        OnPropertyChanged(nameof(CanChangeInstallation));
        _suppressSelectionLoad = true;
        try
        {
            SelectedInstallation = Installations.FirstOrDefault(i => i.CliPath == previous) ?? Installations.FirstOrDefault();
        }
        finally
        {
            _suppressSelectionLoad = false;
        }

        if (SelectedInstallation is null)
        {
            Extensions = [];
            StatusMessage = "No VS Code found. Install it above (or install VS Code on the system) to manage extensions.";
            return;
        }

        await LoadExtensionsAsync();
    }

    partial void OnSelectedInstallationChanged(VsCodeInstallation? value)
    {
        if (value is not null && !_suppressSelectionLoad)
        {
            _ = LoadExtensionsAsync();
        }
    }

    private async Task LoadExtensionsAsync()
    {
        if (SelectedInstallation is not { } installation || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = "Loading extensions…";
        try
        {
            var installed = await Task.Run(() => _manager.ListInstalledAsync(installation));
            Extensions = new ObservableCollection<InstalledExtensionItemViewModel>(
                installed.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(e => new InstalledExtensionItemViewModel(e)));
            StatusMessage = Extensions.Count == 0 ? "No extensions installed." : "";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not list extensions: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (SelectedInstallation is not { } installation)
        {
            return;
        }

        if (!ExtensionSources.TryParse(NewExtension, out var source, out var error))
        {
            StatusMessage = error;
            return;
        }

        IsBusy = true;
        StatusMessage = $"Installing {source}…";
        try
        {
            await Task.Run(() => _manager.InstallAsync(installation, source));
            NewExtension = "";
            IsBusy = false;
            await LoadExtensionsAsync();
            StatusMessage = $"Installed {source}.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(InstalledExtensionItemViewModel item)
    {
        if (SelectedInstallation is not { } installation || IsBusy)
        {
            return;
        }

        IsBusy = true;
        item.IsRemoving = true;
        try
        {
            await Task.Run(() => _manager.UninstallAsync(installation, item.Id));
            Extensions.Remove(item);
            StatusMessage = $"Removed {item.Id}.";
        }
        catch (Exception ex)
        {
            item.IsRemoving = false;
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
