using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Util;

namespace DevToolsManager.App.ViewModels;

public sealed partial class CleanupGroupViewModel : ViewModelBase
{
    public string Header { get; }
    public ObservableCollection<CleanupItemViewModel> Items { get; } = [];

    public CleanupGroupViewModel(string header) => Header = header;

    public bool IsEmpty => Items.Count == 0;
}

/// <summary>
/// Lists managed installs (SDKs + IDEs) grouped per product, with lazy size
/// computation and per-row removal (two clicks; removing the active version
/// switches to the newest other one).
/// </summary>
public sealed partial class CleanupTabViewModel : ViewModelBase
{
    private readonly SdkDiscovery _sdkDiscovery;
    private readonly IdeDiscovery _ideDiscovery;
    private readonly SdkUninstaller _sdkUninstaller;
    private readonly IdeUninstaller _ideUninstaller;
    private readonly StateManager _stateManager;
    private readonly CleanupService _cleanup;

    /// <summary>Raised after a removal (a version or everything), so the other pages and the sidebar can refresh.</summary>
    public event EventHandler? Removed;

    /// <summary>First click on "Remove everything" arms it; the second (within a few seconds) runs it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveAllLabel))]
    private bool _isConfirmingRemoveAll;

    [ObservableProperty]
    private bool _isRemovingAll;

    /// <summary>
    /// A removal (one version or everything) is running. Removals run one at a time: the commands
    /// allow concurrent executions (see <see cref="RemoveAsync" />), so this is what keeps two
    /// uninstalls from deleting / relinking the same product at once.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveAll))]
    [NotifyPropertyChangedFor(nameof(CanRemoveVersions))]
    private bool _isBusy;

    /// <summary>End programs (IDEs, node, ...) still running from the install location.</summary>
    [ObservableProperty]
    private bool _endRunningPrograms;

    [ObservableProperty]
    private string _removeAllLog = "";

    private CancellationTokenSource? _removeAllConfirmCts;

    public bool CanRemoveAll => !IsBusy;

    /// <summary>The version rows are disabled while a removal runs (also rows rebuilt by a refresh meanwhile).</summary>
    public bool CanRemoveVersions => !IsBusy;

    public string RemoveAllLabel => IsConfirmingRemoveAll ? "Click again to remove everything" : "Remove everything…";

    [ObservableProperty]
    private ObservableCollection<CleanupGroupViewModel> _groups = [];

    [ObservableProperty]
    private string _totalLabel = "";

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Result of the last removal (e.g. which version became active).</summary>
    [ObservableProperty]
    private string _statusMessage = "";

    private CancellationTokenSource? _confirmCts;
    private CleanupItemViewModel? _confirmingItem;
    private CancellationTokenSource? _sizeCts;

    public CleanupTabViewModel(
        SdkDiscovery sdkDiscovery,
        IdeDiscovery ideDiscovery,
        SdkUninstaller sdkUninstaller,
        IdeUninstaller ideUninstaller,
        StateManager stateManager,
        CleanupService cleanup)
    {
        _cleanup = cleanup;
        _sdkDiscovery = sdkDiscovery;
        _ideDiscovery = ideDiscovery;
        _sdkUninstaller = sdkUninstaller;
        _ideUninstaller = ideUninstaller;
        _stateManager = stateManager;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct)
    {
        // Cancel any in-progress size computation from a previous refresh.
        _sizeCts?.Cancel();
        _sizeCts?.Dispose();
        _sizeCts = new CancellationTokenSource();
        var sizeCt = _sizeCts.Token;

        IsLoading = true;
        try
        {
            var state = _stateManager.Load();

            var sdks = _sdkDiscovery.Scan(state.ActiveVersion)
                .Where(s => s.Source == SdkSource.Managed)
                .ToList();

            var sdkGroup = new CleanupGroupViewModel(".NET SDKs");
            foreach (var sdk in sdks.OrderByDescending(s => s.Version, VersionComparer.Instance))
            {
                sdkGroup.Items.Add(new CleanupItemViewModel(sdk));
            }

            var groups = new List<CleanupGroupViewModel> { sdkGroup };

            foreach (var product in IdeProductInfo.All)
            {
                var ides = _ideDiscovery.Scan(
                    product,
                    state.ActiveIdes.TryGetValue(IdeProductInfo.Code(product), out var v) ? v : null);

                var group = new CleanupGroupViewModel(IdeProductInfo.DisplayName(product));
                foreach (var ide in ides)
                {
                    group.Items.Add(new CleanupItemViewModel(ide));
                }
                groups.Add(group);
            }

            Groups = new ObservableCollection<CleanupGroupViewModel>(groups);
            TotalLabel = "";
            _ = Task.Run(() => ComputeSizes(groups, sizeCt), sizeCt);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not list the installed versions: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ComputeSizes(IReadOnlyList<CleanupGroupViewModel> groups, CancellationToken ct)
    {
        long total = 0;
        foreach (var group in groups)
        {
            foreach (var item in group.Items)
            {
                if (ct.IsCancellationRequested) return;
                var size = DirectorySize(item.InstallPath);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => item.SizeBytes = size);
                total += size;
            }
        }
        var snapshot = total;
        if (!ct.IsCancellationRequested)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => TotalLabel = FormatSize(snapshot));
        }
    }

    // Skips what it cannot read instead of giving up on the whole tree, and does not follow
    // links (they would count another tree's size, or loop).
    private static readonly EnumerationOptions SizeEnumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private static long DirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            long total = 0;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SizeEnumeration))
            {
                total += file.Length;
            }
            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0; // removed meanwhile
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 * 1024L => $"Total managed: {bytes / 1_048_576.0:F0} MB",
        _ => $"Total managed: {bytes / 1_073_741_824.0:F2} GB",
    };

    /// <summary>
    /// Removes everything this tool installed and changed (like <c>cleanup --all</c>): all versions,
    /// global packages, shortcuts, PATH / terminal setup. Two clicks, like the per-row removal.
    /// AllowConcurrentExecutions: the first click's command keeps running while it waits for the
    /// confirming second click, and the toolkit disables a running async command (and so its
    /// button), which made the second click impossible. Re-entry is guarded by IsBusy.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RemoveAllAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!IsConfirmingRemoveAll)
        {
            DisarmRemoveAll();
            var cts = new CancellationTokenSource();
            _removeAllConfirmCts = cts;
            IsConfirmingRemoveAll = true;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4), cts.Token);
                // Only this arming's own timeout disarms (not a newer arming).
                if (ReferenceEquals(_removeAllConfirmCts, cts))
                {
                    DisarmRemoveAll();
                }
            }
            catch (OperationCanceledException)
            {
                // second click
            }

            return;
        }

        DisarmRemoveAll();
        DisarmConfirmation();
        IsBusy = true;
        IsRemovingAll = true;
        StatusMessage = "";
        RemoveAllLog = "";
        var output = new UiOutput(line => RemoveAllLog += (RemoveAllLog.Length == 0 ? "" : "\n") + line);
        var force = EndRunningPrograms;
        try
        {
            // Deleting gigabytes is synchronous I/O: keep it off the UI thread.
            var results = await Task.Run(() => _cleanup.RemoveAllAsync(dryRun: false, force, output));
            var failed = results.Count(r => r is StepFailed);
            StatusMessage = failed == 0
                ? "Everything this tool installed was removed. Settings of the tools themselves were kept."
                : $"{failed} step(s) failed — see below.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed: {ex.Message}";
        }
        finally
        {
            IsRemovingAll = false;
            IsBusy = false;
            await RefreshAfterRemovalAsync();
        }
    }

    private void DisarmRemoveAll()
    {
        _removeAllConfirmCts?.Cancel();
        _removeAllConfirmCts?.Dispose();
        _removeAllConfirmCts = null;
        IsConfirmingRemoveAll = false;
    }

    /// <summary>Reloads this page and tells the other pages (sidebar versions, Overview) to reload.</summary>
    private async Task RefreshAfterRemovalAsync()
    {
        try
        {
            await RefreshAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            StatusMessage += $" (Reloading the list failed: {ex.Message})";
        }

        Removed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Collects the cleanup's output lines on the UI thread.</summary>
    private sealed class UiOutput(Action<string> append) : ISetupOutput
    {
        public void WriteLine(string line) => Avalonia.Threading.Dispatcher.UIThread.Post(() => append(line));
    }

    /// <summary>
    /// Two clicks: "Remove", then "Confirm?". Removing the active version is allowed: the
    /// uninstaller switches to the newest other version, or clears it if none is left. Refused
    /// while a program runs from the version's folder. One removal at a time (<see cref="IsBusy" />).
    /// AllowConcurrentExecutions: as with <see cref="RemoveAllAsync"/>, the first click's command
    /// is still running (waiting for the confirmation) when the second click comes, and this one
    /// command is shared by every row, so without it all Remove buttons were greyed out.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RemoveAsync(CleanupItemViewModel item)
    {
        if (item.IsRemoving || IsBusy)
        {
            return;
        }

        if (!item.IsConfirming)
        {
            await ArmConfirmationAsync(item);
            return;
        }

        // Second click within the window → real removal.
        DisarmConfirmation();
        DisarmRemoveAll();
        IsBusy = true;
        item.IsRemoving = true;
        item.StatusMessage = "Removing…";
        StatusMessage = "";

        try
        {
            // Deleting an install is synchronous I/O: off the UI thread, so the window (and the
            // row's progress bar) stays responsive.
            var outcome = await Task.Run(() => item.Install switch
            {
                SdkInfo sdk => _sdkUninstaller.UninstallAsync(sdk, _sdkDiscovery.Scan(null)),
                IdeInfo ide => _ideUninstaller.UninstallAsync(ide),
            });

            StatusMessage = outcome switch
            {
                ActiveUnchanged => $"Removed {item.Version}.",
                ActiveSwitched switched => $"Removed {item.Version}; {switched.Version} is now active.",
                ActiveCleared => $"Removed {item.Version}; no other version installed by this tool is left.",
            };
        }
        catch (Exception ex)
        {
            StatusMessage = $"{item.Version} was not removed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            // Also after a failure: the active version may have been switched before the delete failed.
            await RefreshAfterRemovalAsync();
        }
    }

    /// <summary>
    /// First click: show "Confirm?" for two seconds. Only one row can be armed at a time —
    /// arming another row disarms the previous one (it used to stay stuck in "Confirm?" and
    /// then delete on its next single click).
    /// </summary>
    private async Task ArmConfirmationAsync(CleanupItemViewModel item)
    {
        DisarmConfirmation();
        var cts = new CancellationTokenSource();
        _confirmCts = cts;
        _confirmingItem = item;
        item.IsConfirming = true;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
            // Only this arming's own timeout disarms: its continuation may run just after another
            // row was armed.
            if (ReferenceEquals(_confirmCts, cts))
            {
                DisarmConfirmation();
            }
        }
        catch (OperationCanceledException)
        {
            // superseded by a second click or by arming another row
        }
    }

    private void DisarmConfirmation()
    {
        _confirmCts?.Cancel();
        _confirmCts?.Dispose();
        _confirmCts = null;

        if (_confirmingItem is not null)
        {
            _confirmingItem.IsConfirming = false;
            _confirmingItem = null;
        }
    }
}
