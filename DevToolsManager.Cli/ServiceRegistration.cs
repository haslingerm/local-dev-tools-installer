using System.Reflection;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.JetBrains;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Sideload;
using DevToolsManager.Core.State;
using DevToolsManager.Core.VsCode;
using Microsoft.Extensions.DependencyInjection;

namespace DevToolsManager.Cli;

/// <summary>Core service graph, shared by the desktop UI and the headless host.</summary>
public static class ServiceRegistration
{
    /// <summary>Product version without the "+commit" build metadata suffix.</summary>
    public static string AppVersion =>
        (typeof(ServiceRegistration).Assembly
             .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    public static IServiceCollection AddDevToolsManagerCore(this IServiceCollection sc)
    {
        sc.AddSingleton<HttpClient>(_ => new HttpClient
        {
            DefaultRequestHeaders = { { "User-Agent", $"DevToolsManager/{AppVersion}" } },
        });
        sc.AddSingleton<IProcessRunner, CliWrapProcessRunner>();

        if (OperatingSystem.IsWindows())
        {
            sc.AddSingleton<IPlatformIntegration, WindowsPlatformIntegration>();
        }
        else if (OperatingSystem.IsLinux())
        {
            sc.AddSingleton<IPlatformIntegration, LinuxPlatformIntegration>();
        }
        else
        {
            throw new PlatformNotSupportedException(
                "DevToolsManager currently supports only Windows and Linux.");
        }

        sc.AddSingleton<StateManager>();
        sc.AddSingleton<SdkDiscovery>();
        sc.AddSingleton<IdeDiscovery>();
        sc.AddSingleton<ReleasesCatalogClient>();
        sc.AddSingleton<JetBrainsCatalogClient>();
        sc.AddSingleton<VsCodeCatalogClient>();
        sc.AddSingleton<NodeCatalogClient>();
        sc.AddSingleton<IdeCatalog>();
        sc.AddSingleton<InstallCacheReader>();
        sc.AddSingleton<InstallCacheBuilder>();
        sc.AddSingleton<VsCodeMarketplaceClient>();
        sc.AddSingleton<ProductInstaller>();
        sc.AddSingleton<SdkInstaller>();
        sc.AddSingleton<IdeInstaller>();
        sc.AddSingleton<SideloadScanner>();
        sc.AddSingleton<IdeSideloadScanner>();
        sc.AddSingleton<StubManager>();
        sc.AddSingleton<BootstrapManager>();
        sc.AddSingleton<SdkUninstaller>();
        sc.AddSingleton<IdeUninstaller>();
        sc.AddSingleton<VsCodeExtensionManager>();
        sc.AddSingleton<NpmGlobalPackages>();
        sc.AddSingleton<DotnetToolPackages>();
        sc.AddSingleton<PiAgentManager>();
        sc.AddSingleton<SetupHistory>();
        sc.AddSingleton<SetupRunner>();
        sc.AddSingleton(_ => SystemSearchPaths.FromEnvironment());
        sc.AddSingleton<SystemToolDetector>();
        sc.AddSingleton<InventoryService>();
        sc.AddSingleton<CleanupService>();
        sc.AddSingleton<JetBrainsIdeLocator>();
        sc.AddSingleton<JetBrainsCustomizer>();

        return sc;
    }
}
