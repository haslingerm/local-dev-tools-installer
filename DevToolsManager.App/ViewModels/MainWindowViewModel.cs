using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsManager.Cli;

namespace DevToolsManager.App.ViewModels;

/// <summary>An entry in the navigation sidebar: a page, or a non-selectable section header.</summary>
public sealed record NavItem(string Title, ViewModelBase? Page)
{
    public bool IsHeader => Page is null;

    public static NavItem Header(string title) => new(title, null);
}

/// <summary>Sidebar navigation (left) with the selected page as content (right).</summary>
public partial class MainWindowViewModel : ViewModelBase
{
    public HomeTabViewModel HomeTab { get; }
    public OverviewTabViewModel OverviewTab { get; }
    public ClassSetupViewModel ClassSetup { get; }
    public IReadOnlyList<ProductTabViewModel> ProductTabs { get; }
    public CleanupTabViewModel CleanupTab { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    public string AppVersion => $"Version {ServiceRegistration.AppVersion}";

    public string WindowTitle => $"Dev Tools Manager {ServiceRegistration.AppVersion}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage))]
    private NavItem _selectedNavItem;

    public ViewModelBase? CurrentPage => SelectedNavItem.Page;

    public MainWindowViewModel(
        HomeTabViewModel home,
        OverviewTabViewModel overview,
        ClassSetupViewModel classSetup,
        DotnetTabViewModel dotnet,
        NodeTabViewModel node,
        PiTabViewModel pi,
        RiderTabViewModel rider,
        WebStormTabViewModel webStorm,
        IntelliJTabViewModel intelliJ,
        DataGripTabViewModel dataGrip,
        VsCodeTabViewModel vsCode,
        CleanupTabViewModel cleanup)
    {
        HomeTab = home;
        OverviewTab = overview;
        ClassSetup = classSetup;
        ProductTabs = [dotnet, node, pi, rider, webStorm, intelliJ, dataGrip, vsCode];
        CleanupTab = cleanup;

        NavItems =
        [
            new NavItem("Overview", overview),
            new NavItem("Instructions", home),
            new NavItem("Class setup", classSetup),
            NavItem.Header("TOOLS"),
            new NavItem(".NET SDK", dotnet),
            new NavItem("Node.js", node),
            new NavItem("pi", pi),
            new NavItem("Rider", rider),
            new NavItem("WebStorm", webStorm),
            new NavItem("IntelliJ IDEA", intelliJ),
            new NavItem("DataGrip", dataGrip),
            new NavItem("VS Code", vsCode),
            NavItem.Header("MAINTENANCE"),
            new NavItem("Cleanup", cleanup),
        ];
        _selectedNavItem = NavItems[0];
        overview.ShowInstructions = () => SelectedNavItem = NavItems.First(i => i.Page == home);
        _ = overview.RefreshCommand.ExecuteAsync(null);

        // Every product page starts loading right away, so the sidebar shows versions at once.
        foreach (var tab in ProductTabs)
        {
            _ = tab.RefreshCommand.ExecuteAsync(null);
        }
        _ = CleanupTab.RefreshCommand.ExecuteAsync(null);

        cleanup.RemovedEverything += (_, _) =>
        {
            _ = overview.RefreshCommand.ExecuteAsync(null);
            foreach (var tab in ProductTabs)
            {
                _ = tab.RefreshCommand.ExecuteAsync(null);
            }
        };

        classSetup.Installed += (_, _) =>
        {
            foreach (var tab in ProductTabs)
            {
                _ = tab.RefreshCommand.ExecuteAsync(null);
            }
        };
    }

    partial void OnSelectedNavItemChanged(NavItem? oldValue, NavItem newValue)
    {
        // Section headers are not pages; a null selection (e.g. while the list rebuilds) keeps the page.
        if (newValue is null || newValue.IsHeader)
        {
            SelectedNavItem = oldValue is { IsHeader: false } ? oldValue : NavItems.First(i => !i.IsHeader);
            return;
        }

        // Re-fetch on entry: freshness is bounded by navigation (no background polling).
        switch (newValue.Page)
        {
            case OverviewTabViewModel overview:
            {
                _ = overview.RefreshCommand.ExecuteAsync(null);
                break;
            }
            case ProductTabViewModel product:
            {
                _ = product.RefreshCommand.ExecuteAsync(null);
                break;
            }
            case CleanupTabViewModel cleanup:
            {
                _ = cleanup.RefreshCommand.ExecuteAsync(null);
                break;
            }
        }
    }
}
