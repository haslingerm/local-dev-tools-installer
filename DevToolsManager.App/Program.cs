using System;
using Avalonia;
using DevToolsManager.Cli;

namespace DevToolsManager.App;

internal sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    //
    // One executable, two modes: without arguments (double-click) it opens the desktop UI;
    // with a command (setup / status / --help) it runs headless and returns an exit code.
    [STAThread]
    public static int Main(string[] args)
    {
        var command = CommandLineParser.Parse(args);
        switch (command)
        {
            case RunGui:
            {
                return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            case RunLaunch:
            {
                // Started from a Start Menu shortcut: no console window, nothing to print.
                return HeadlessHost.RunAsync(command, Console.Out, Console.Error).GetAwaiter().GetResult();
            }
            case ShowHelp or ShowVersion or ShowStatus or RunSetup or RunCleanup or CliError:
            {
                ConsoleAttach.EnsureConsole();
                return HeadlessHost.RunAsync(command, Console.Out, Console.Error).GetAwaiter().GetResult();
            }
            default:
            {
                throw new System.Diagnostics.UnreachableException();
            }
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
