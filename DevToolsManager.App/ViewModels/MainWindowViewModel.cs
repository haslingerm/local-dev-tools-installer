using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DevToolsManager.App.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    public HomeTabViewModel HomeTab { get; }
    public OverviewTabViewModel OverviewTab { get; }
    public ObservableCollection<ProductTabViewModel> ProductTabs { get; }
    public CleanupTabViewModel CleanupTab { get; }

    // Tab order: 0 Home, 1 Overview, 2..N+1 ProductTabs, N+2 Cleanup.
    private const int OverviewTabIndex = 1;
    private const int FirstProductTabIndex = 2;

    [ObservableProperty]
    private int _selectedTabIndex;

    public MainWindowViewModel(
        HomeTabViewModel home,
        OverviewTabViewModel overview,
        DotnetTabViewModel dotnet,
        NodeTabViewModel node,
        PiTabViewModel pi,
        RiderTabViewModel rider,
        WebStormTabViewModel webStorm,
        VsCodeTabViewModel vsCode,
        CleanupTabViewModel cleanup)
    {
        HomeTab = home;
        OverviewTab = overview;
        // Keep in sync with the TabItems in MainWindow.axaml.
        ProductTabs = [dotnet, node, pi, rider, webStorm, vsCode];
        CleanupTab = cleanup;

        // Kick off each tab's initial load — they all start in Loading state.
        foreach (var tab in ProductTabs)
        {
            _ = tab.RefreshCommand.ExecuteAsync(null);
        }
        _ = CleanupTab.RefreshCommand.ExecuteAsync(null);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        // Re-fetch on tab entry. Plan §5.5: no auto-update notifications;
        // freshness is bounded by tab entry.
        var productIdx = value - FirstProductTabIndex;
        if (value == OverviewTabIndex)
        {
            _ = OverviewTab.RefreshCommand.ExecuteAsync(null);
        }
        else if (productIdx >= 0 && productIdx < ProductTabs.Count)
        {
            _ = ProductTabs[productIdx].RefreshCommand.ExecuteAsync(null);
        }
        else if (value == FirstProductTabIndex + ProductTabs.Count)
        {
            _ = CleanupTab.RefreshCommand.ExecuteAsync(null);
        }
        // value == 0 (Home) is a static page — nothing to refresh.
    }
}
