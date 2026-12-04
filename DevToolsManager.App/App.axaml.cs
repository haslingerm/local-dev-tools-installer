using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DevToolsManager.App.ViewModels;
using DevToolsManager.App.Views;
using DevToolsManager.Cli;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.State;
using Microsoft.Extensions.DependencyInjection;
using System;

namespace DevToolsManager.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = BuildServices();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = CreateMainViewModel(services);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            RegisterSelfInBackground(services.GetRequiredService<IPlatformIntegration>());
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>JetBrains license server, and the application menu / Start Menu entry for this program (best-effort, off the UI thread).</summary>
    private static void RegisterSelfInBackground(IPlatformIntegration platform)
    {
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                // The school's JetBrains license server, also when nothing else is installed.
                await DevToolsManager.Core.JetBrains.JetBrainsLicenseServer.EnsureAsync(platform);
                await using var icon = Avalonia.Platform.AssetLoader.Open(new Uri("avares://DevToolsManager/Assets/app-icon.png"));
                await platform.RegisterSelfAsync(icon);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Registering the menu entry failed: {ex.Message}");
            }
        });
    }

    private static MainWindowViewModel CreateMainViewModel(IServiceProvider services)
    {
        var platform = services.GetRequiredService<IPlatformIntegration>();
        var stateManager = services.GetRequiredService<StateManager>();
        var state = stateManager.Load();

        // Reconcile saved Bootstrapped flag with the live environment. If the
        // user edited their shell rc files or registry, IsBootstrapped() returns
        // false even when state.Bootstrapped was true. Trust the live check.
        var liveBootstrapped = platform.IsBootstrapped();
        if (state.Bootstrapped != liveBootstrapped)
        {
            stateManager.Update(s => s.Bootstrapped = liveBootstrapped);
        }

        return services.GetRequiredService<MainWindowViewModel>();
    }

    private static IServiceProvider BuildServices()
    {
        var sc = new ServiceCollection().AddDevToolsManagerCore();

        sc.AddTransient<CatalogPageViewModel>();
        sc.AddTransient<HomeTabViewModel>();
        sc.AddTransient<OverviewTabViewModel>();
        sc.AddTransient<ClassSetupViewModel>();
        sc.AddTransient<DotnetTabViewModel>();
        sc.AddTransient<NodeTabViewModel>();
        sc.AddTransient<PiTabViewModel>();
        sc.AddTransient<RiderTabViewModel>();
        sc.AddTransient<WebStormTabViewModel>();
        sc.AddTransient<IntelliJTabViewModel>();
        sc.AddTransient<DataGripTabViewModel>();
        sc.AddTransient<VsCodeTabViewModel>();
        sc.AddTransient<CleanupTabViewModel>();
        sc.AddTransient<MainWindowViewModel>();

        return sc.BuildServiceProvider();
    }
}
