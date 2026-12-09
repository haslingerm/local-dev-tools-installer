using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Models;

namespace DevToolsManager.App.ViewModels;

public enum ProductInstallStatus
{
    Loading,
    NotInstalled,
    NeedsUpdate,
    UpToDate,
    Installing,
    Failed,
    CatalogUnavailable,
}

/// <summary>
/// Shared view-model shape for the per-product tabs (.NET, Rider, WebStorm).
/// Surfaces "latest" + "currently installed" + a single big action button.
/// Concrete subclasses supply the catalog query, installer call, and (for
/// IDEs) launch logic.
/// </summary>
public abstract partial class ProductTabViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(IsInstalling))]
    [NotifyPropertyChangedFor(nameof(ShowLatestCard))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(ShowOpenButton))]
    [NotifyPropertyChangedFor(nameof(ShowProgress))]
    [NotifyPropertyChangedFor(nameof(InstallButtonLabel))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(NavSubtitle))]
    private ProductInstallStatus _status = ProductInstallStatus.Loading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallButtonLabel))]
    [NotifyPropertyChangedFor(nameof(SystemInstallsHint))]
    private string? _latestVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallButtonLabel))]
    private long _latestSizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(NavSubtitle))]
    [NotifyPropertyChangedFor(nameof(ShowOpenButton))]
    private string? _installedVersion;

    /// <summary>Directory of the installed (active) version; empty when none is installed here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstalledLocation))]
    private string _installedLocation = "";

    public bool HasInstalledLocation => InstalledLocation.Length > 0;

    /// <summary>Installations of this product that this tool did not create (package manager, Toolbox, ...).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSystemInstalls))]
    [NotifyPropertyChangedFor(nameof(SystemInstallsHint))]
    [NotifyPropertyChangedFor(nameof(NavSubtitle))]
    private IReadOnlyList<SystemInstall> _systemInstalls = [];

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressMessage = "";

    [ObservableProperty]
    private string _errorMessage = "";

    [ObservableProperty]
    private string _toastMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllVersionsToggleLabel))]
    private bool _showAllVersions;

    public string AllVersionsToggleLabel =>
        ShowAllVersions ? "▾ Hide all versions" : "▸ Show all versions";

    public abstract string DisplayName { get; }

    public bool HasSystemInstalls => SystemInstalls.Count > 0;

    public string SystemInstallsHint =>
        LatestVersion is not null && SystemInstalls.Any(i => string.Equals(i.Version, LatestVersion, StringComparison.OrdinalIgnoreCase))
            ? $"The latest version ({LatestVersion}) is already installed on this computer — you probably don't need to install it here."
            : "Installed by other means, so this tool leaves it alone. Install it here only if you need a different version.";

    public override string NavSubtitle => Status switch
    {
        ProductInstallStatus.Installing => "installing…",
        _ when InstalledVersion is not null && Status == ProductInstallStatus.NeedsUpdate => $"{InstalledVersion} · update available",
        _ when InstalledVersion is not null => InstalledVersion,
        _ when HasSystemInstalls => $"system: {SystemInstalls[0].DisplayVersion}",
        ProductInstallStatus.Loading => "…",
        _ => "not installed",
    };

    /// <summary>Tagline below the header — "The cross-platform .NET IDE" etc.</summary>
    public virtual string Tagline => "";

    /// <summary>Whether the tab exposes a launch action when the product is up-to-date.</summary>
    public virtual bool SupportsOpen => false;

    /// <summary>VM hosted in the "Show all versions" expander. Concrete subclasses supply.</summary>
    public virtual ViewModelBase? AllVersionsBrowser => null;

    public bool HasAllVersionsBrowser => AllVersionsBrowser is not null;

    /// <summary>Optional product-specific panel below the install card (VS Code extensions, pi config).</summary>
    public virtual ViewModelBase? ExtraPanel => null;

    public bool HasExtraPanel => ExtraPanel is not null;

    public bool IsLoading => Status == ProductInstallStatus.Loading;
    public bool IsInstalling => Status == ProductInstallStatus.Installing;
    public bool ShowProgress => IsInstalling;

    public bool ShowLatestCard =>
        Status != ProductInstallStatus.Loading
        && Status != ProductInstallStatus.CatalogUnavailable;

    public bool ShowInstallButton =>
        Status == ProductInstallStatus.NotInstalled
        || Status == ProductInstallStatus.NeedsUpdate
        || Status == ProductInstallStatus.Failed;

    /// <summary>Whenever a version is installed here — also while an update is available.</summary>
    public bool ShowOpenButton => SupportsOpen && InstalledVersion is not null && !IsInstalling;

    public string InstallButtonLabel
    {
        get
        {
            var size = LatestSizeBytes > 0 ? $" ({LatestSizeBytes / 1_048_576.0:F0} MB)" : "";
            return Status switch
            {
                ProductInstallStatus.NotInstalled => $"Install {LatestVersion}{size}",
                ProductInstallStatus.NeedsUpdate => $"Update to {LatestVersion}{size}",
                ProductInstallStatus.Failed => $"Retry install of {LatestVersion}{size}",
                _ => $"Install {LatestVersion}{size}",
            };
        }
    }

    public string StatusLabel => Status switch
    {
        ProductInstallStatus.Loading => "Loading…",
        ProductInstallStatus.NotInstalled => "Not installed",
        ProductInstallStatus.NeedsUpdate when InstalledVersion is not null
            => $"Currently installed: {InstalledVersion}",
        ProductInstallStatus.NeedsUpdate => "Older version installed",
        ProductInstallStatus.UpToDate when LatestVersion is not null
            => $"✓ {LatestVersion} — up to date",
        ProductInstallStatus.UpToDate => "✓ Up to date",
        ProductInstallStatus.Installing => ProgressMessage,
        ProductInstallStatus.Failed => "Install failed",
        ProductInstallStatus.CatalogUnavailable => "Catalog unavailable",
        _ => "",
    };

    /// <summary>
    /// Refresh the latest version and installed version. Called on tab entry.
    /// </summary>
    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        // Tab entry triggers a refresh. Doing that mid-install used to reset the tab to
        // "Loading", hide the progress and re-enable the install button, which allowed a
        // second concurrent install of the same archive.
        if (IsInstalling)
        {
            return;
        }

        Status = ProductInstallStatus.Loading;
        ErrorMessage = "";
        // Independent of the catalog, so it also works offline.
        var systemInstalls = DetectSystemInstallsSafeAsync(ct);
        try
        {
            await LoadStateAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // ignore
        }
        catch (Exception ex)
        {
            // Also an HttpClient timeout (a TaskCanceledException nobody asked for) with no cached
            // catalog: ignoring it left the page on "Loading…" for good.
            Status = ProductInstallStatus.CatalogUnavailable;
            ErrorMessage = ex.Message;
        }

        SystemInstalls = await systemInstalls;
    }

    private async Task<IReadOnlyList<SystemInstall>> DetectSystemInstallsSafeAsync(CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => DetectSystemInstallsAsync(ct), ct);
        }
        catch (Exception)
        {
            return SystemInstalls;
        }
    }

    /// <summary>System-wide installations of this product (not created by this tool).</summary>
    protected abstract Task<IReadOnlyList<SystemInstall>> DetectSystemInstallsAsync(CancellationToken ct);

    [RelayCommand]
    public async Task InstallLatestAsync(CancellationToken ct)
    {
        if (LatestVersion is null || IsInstalling)
        {
            return;
        }

        Status = ProductInstallStatus.Installing;
        ErrorMessage = "";
        ToastMessage = "";
        ProgressPercent = 0;
        ProgressMessage = "Starting…";

        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressPercent = p.Percent ?? 0;
            ProgressMessage = p.Phase switch
            {
                InstallPhase.Downloading => FormatDownloadProgress(p),
                InstallPhase.Verifying => "Verifying…",
                InstallPhase.Extracting => "Extracting…",
                InstallPhase.SmokeTesting => "Running smoke test…",
                InstallPhase.Done => p.Message,
                InstallPhase.Failed => p.Message,
                _ => p.Message,
            };
            OnPropertyChanged(nameof(StatusLabel));
        });

        try
        {
            await PerformInstallAsync(progress, ct);
            InstalledVersion = LatestVersion;
            Status = ProductInstallStatus.UpToDate;
            ToastMessage = HasInstalledLocation ? $"Installed successfully in {InstalledLocation}." : "Installed successfully.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Status = ProductInstallStatus.Failed;
            ErrorMessage = "Cancelled.";
        }
        catch (Exception ex)
        {
            Status = ProductInstallStatus.Failed;
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task OpenAsync()
    {
        if (!SupportsOpen)
        {
            return;
        }
        try
        {
            await LaunchInstalledAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not launch: {ex.Message}";
        }
    }

    [RelayCommand]
    public Task ToggleAllVersionsAsync()
    {
        ShowAllVersions = !ShowAllVersions;
        return ShowAllVersions ? OnAllVersionsExpandedAsync() : Task.CompletedTask;
    }

    /// <summary>"Downloading… 42%", or the downloaded amount when the total size is unknown.</summary>
    public static string FormatDownloadProgress(InstallProgress p) => p.Percent is { } percent
        ? $"Downloading… {percent:F0}%"
        : $"Downloading… {p.Bytes / 1_048_576.0:F0} MB";

    /// <summary>Load the latest version + installed-version state. Sets <see cref="Status"/>.</summary>
    protected abstract Task LoadStateAsync(CancellationToken ct);

    /// <summary>Perform the actual install of <see cref="LatestVersion"/>.</summary>
    protected abstract Task PerformInstallAsync(IProgress<InstallProgress> progress, CancellationToken ct);

    /// <summary>Optional. Launch the installed product. Only invoked when <see cref="SupportsOpen"/> is true.</summary>
    protected virtual Task LaunchInstalledAsync() => Task.CompletedTask;

    /// <summary>Optional hook called the first time the user expands "Show all versions".</summary>
    protected virtual Task OnAllVersionsExpandedAsync() => Task.CompletedTask;
}
