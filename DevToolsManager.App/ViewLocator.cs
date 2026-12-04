using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DevToolsManager.App.ViewModels;
using DevToolsManager.App.Views;

namespace DevToolsManager.App;

/// <summary>
/// Maps a view model to its view. An explicit table instead of name-based reflection keeps the
/// app trimming / Native AOT safe; add a line here for every new view.
/// </summary>
public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param) => param switch
    {
        null => null,
        HomeTabViewModel => new HomeTabView(),
        OverviewTabViewModel => new OverviewTabView(),
        ClassSetupViewModel => new ClassSetupView(),
        // .NET, Node.js, pi, the JetBrains IDEs and VS Code share one page layout.
        ProductTabViewModel => new ProductTabView(),
        CleanupTabViewModel => new CleanupTabView(),
        CatalogPageViewModel => new CatalogPageView(),
        IdeCatalogBrowserViewModel => new IdeCatalogBrowserView(),
        PiConfigViewModel => new PiConfigView(),
        VsCodeExtensionsViewModel => new VsCodeExtensionsView(),
        _ => new TextBlock { Text = "No view for " + param.GetType().Name },
    };

    public bool Match(object? data) => data is ViewModelBase;
}
