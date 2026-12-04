using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsManager.Core.Models;

namespace DevToolsManager.App.ViewModels;

public partial class CleanupItemViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    [NotifyPropertyChangedFor(nameof(HasSize))]
    private long _sizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveLabel))]
    private bool _isConfirming;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private bool _isRemoving;

    [ObservableProperty]
    private string _statusMessage = "";

    public ManagedInstall Install { get; }
    public string Version { get; }
    public bool IsActive { get; }
    public string InstallPath { get; }

    public CleanupItemViewModel(ManagedInstall install)
    {
        Install = install;
        (Version, IsActive, InstallPath) = install switch
        {
            SdkInfo sdk => (sdk.Version, sdk.IsActive, sdk.InstallPath),
            IdeInfo ide => (ide.Version, ide.IsActive, ide.InstallPath),
        };
    }

    public bool HasSize => SizeBytes > 0;

    public string SizeLabel => SizeBytes switch
    {
        <= 0 => "Computing…",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:F0} KB",
        < 1024 * 1024 * 1024L => $"{SizeBytes / 1_048_576.0:F0} MB",
        _ => $"{SizeBytes / 1_073_741_824.0:F2} GB",
    };

    public bool CanRemove => !IsRemoving;

    public string RemoveLabel => IsConfirming ? "Confirm?" : "Remove";

    public string ActiveTooltip => IsActive
        ? "This is the active version: removing it switches to the newest other version (if any)."
        : "";
}
