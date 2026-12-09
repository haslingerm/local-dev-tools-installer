using DevToolsManager.Cli;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Core.Tests;

public sealed class CommandLineParserTests
{
    [Fact]
    public void NoArguments_StartsGui() => AssertKind<RunGui>(CommandLineParser.Parse([]));

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void HelpVariants_ShowHelp(string arg) => AssertKind<ShowHelp>(CommandLineParser.Parse([arg]));

    [Fact]
    public void UnknownCommand_IsAnError() => AssertError(CommandLineParser.Parse(["frobnicate"]), "Unknown command");

    [Fact]
    public void TypicalScriptedSetup_IsParsed()
    {
        var request = AssertSetup(CommandLineParser.Parse(
        [
            "setup", "--dotnet", "11", "--rider", "--vscode",
            "--vscode-extension", "ms-dotnettools.csdevkit", "--vscode-extension", "ms-dotnettools.csharp@2.1.0"
        ]));

        Assert.Equal("11", Specific(request.Dotnet!.Value));
        Assert.True(IsLatest(request.Products[IdeProduct.Rider]));
        Assert.True(IsLatest(request.Products[IdeProduct.VsCode]));
        Assert.Equal(["ms-dotnettools.csdevkit", "ms-dotnettools.csharp@2.1.0"],
            request.VsCodeExtensions.Select(e => e.ToString()));
    }

    [Fact]
    public void InlineValuesAndCommaSeparatedExtensions_AreSupported()
    {
        var request = AssertSetup(CommandLineParser.Parse(
            ["setup", "--node=lts", "--webstorm=2026.1", "--vscode-extension=a.b,c.d", "--dry-run"]));

        Assert.True(IsLatest(request.Products[IdeProduct.NodeJs]));
        Assert.Equal("2026.1", Specific(request.Products[IdeProduct.WebStorm]));
        Assert.Equal(2, request.VsCodeExtensions.Count);
        Assert.True(request.DryRun);
    }

    [Fact]
    public void PiModel_WithoutApiKey_IsAllowed()
    {
        var request = AssertSetup(CommandLineParser.Parse(
            ["setup", "--pi", "--pi-base-url", "https://llm.example.com/v1", "--pi-model", "my-model"]));

        Assert.NotNull(request.PiModel);
        Assert.Null(request.PiModel.ApiKey);
        Assert.Equal("custom", request.PiModel.ProviderId);
    }

    [Fact]
    public void PiModel_ReadsKeyFromEnvironmentVariable()
    {
        var request = AssertSetup(CommandLineParser.Parse(
            ["setup", "--pi-base-url", "https://llm.example.com/v1", "--pi-model", "m", "--pi-api-key-env", "MY_KEY"],
            name => name == "MY_KEY" ? "sk-example" : null));

        Assert.Equal("sk-example", request.PiModel!.ApiKey);
    }

    [Theory]
    [InlineData("--pi-model", "m")]
    [InlineData("--pi-base-url", "https://llm.example.com/v1")]
    public void PiModel_NeedsBaseUrlAndModel(string option, string value) =>
        AssertError(CommandLineParser.Parse(["setup", option, value]), "--pi-base-url and --pi-model");

    [Fact]
    public void PiApiKeyStartingWithBang_IsRejected() =>
        AssertError(CommandLineParser.Parse(
            ["setup", "--pi-base-url", "https://x.example/v1", "--pi-model", "m", "--pi-api-key", "!rm -rf ~"]),
            "shell command");

    [Fact]
    public void Redaction_HidesApiKeyInBothForms()
    {
        var redacted = CommandLineParser.Redact(
            ["setup", "--pi-api-key", "sk-secret", "--pi-api-key=sk-secret2", "--pi-model", "m"]);

        Assert.DoesNotContain("sk-secret", redacted);
        Assert.Contains("--pi-api-key ***", redacted);
        Assert.Contains("--pi-api-key=***", redacted);
    }

    [Fact]
    public void SetupRun_CarriesRedactedCommandLine()
    {
        var command = CommandLineParser.Parse(
            ["setup", "--pi-base-url", "https://x.example/v1", "--pi-model", "m", "--pi-api-key", "sk-secret"]);

        var commandLine = command switch
        {
            RunSetup setup => setup.RedactedCommandLine,
            RunGui or ShowHelp or ShowVersion or ShowStatus or RunCleanup or RunLaunch or CliError => "",
        };
        Assert.DoesNotContain("sk-secret", commandLine);
    }

    [Theory]
    [InlineData("setup")]
    [InlineData("setup --dry-run")]
    public void SetupWithoutComponents_IsAnError(string args) =>
        AssertError(CommandLineParser.Parse(args.Split(' ')), "Nothing to do");

    [Fact]
    public void InvalidVersion_IsAnError() =>
        AssertError(CommandLineParser.Parse(["setup", "--dotnet", "eleven"]), "Invalid version");

    [Fact]
    public void Vsix_MustExist()
    {
        AssertError(CommandLineParser.Parse(["setup", "--vscode-extension", "/nope/missing.vsix"]), "not found");

        using var temp = new TempDir();
        var vsix = temp.Combine("local.vsix");
        File.WriteAllText(vsix, "");
        var request = AssertSetup(CommandLineParser.Parse(["setup", "--vscode-extension", vsix]));
        var path = request.VsCodeExtensions.Single() switch
        {
            VsixFile file => file.Path,
            MarketplaceExtension => null,
        };
        Assert.Equal(vsix, path);
    }

    [Fact]
    public void UnknownOption_IsAnError() =>
        AssertError(CommandLineParser.Parse(["setup", "--dotnet", "--frobnicate"]), "Unknown option");

    [Fact]
    public void ConfigBlock_IsParsedLikeTheCommandLine()
    {
        var command = CommandLineParser.ParseConfig("""
            # Software Development, 3rd year
            dotnet 11

            --rider
            vscode = latest
            vscode-extension: ms-dotnettools.csdevkit   # the C# Dev Kit
            vscode-extension ms-dotnettools.csharp@2.1.0
            node lts
            pi
            pi-base-url: https://llm.example.com:8443/v1
            pi-model my-model
            pi-api-key secret-key
            """);
        var request = AssertSetup(command);

        Assert.Equal("11", Specific(request.Dotnet!.Value));
        Assert.True(IsLatest(request.Products[IdeProduct.Rider]));
        Assert.True(IsLatest(request.Products[IdeProduct.VsCode]));
        Assert.True(IsLatest(request.Products[IdeProduct.NodeJs]));
        Assert.True(request.Pi.HasValue);
        Assert.Equal(["ms-dotnettools.csdevkit", "ms-dotnettools.csharp@2.1.0"],
            request.VsCodeExtensions.Select(e => e.ToString()));
        Assert.Equal("https://llm.example.com:8443/v1", request.PiModel!.BaseUrl);
        Assert.Equal("my-model", request.PiModel.ModelId);

        var commandLine = CommandLineOf(command);
        Assert.DoesNotContain("secret-key", commandLine);
        Assert.Contains("--pi-api-key=***", commandLine);
    }

    [Fact]
    public void IgnoreSystem_IsOffByDefaultAndCanBeSet()
    {
        Assert.False(AssertSetup(CommandLineParser.ParseConfig("dotnet")).IgnoreSystemInstalls);
        Assert.True(AssertSetup(CommandLineParser.ParseConfig("dotnet\nignore-system")).IgnoreSystemInstalls);
        Assert.True(AssertSetup(CommandLineParser.Parse(["setup", "--rider", "--ignore-system"])).IgnoreSystemInstalls);
    }

    [Fact]
    public void ConfigBlock_AcceptsAPastedCommandLine()
    {
        var request = AssertSetup(CommandLineParser.ParseConfig("""
            DevToolsManager setup --dotnet 11 --rider \
              --vscode-extension "ms-python.python"
            """));

        Assert.Equal("11", Specific(request.Dotnet!.Value));
        Assert.True(request.Products.ContainsKey(IdeProduct.Rider));
        Assert.Equal("ms-python.python", Assert.Single(request.VsCodeExtensions).ToString());
    }

    [Theory]
    [InlineData("dotnet 11\nrdier", "Line 2: unknown setting 'rdier'")]
    [InlineData("dotnet banana", "Invalid version for --dotnet")]
    [InlineData("# only a comment", "Nothing to do")]
    [InlineData("config other.txt", "cannot include another config file")]
    [InlineData("dry-run yes", "takes no value")]
    public void ConfigBlock_ReportsMistakes(string text, string expected) =>
        AssertError(CommandLineParser.ParseConfig(text), expected);

    [Fact]
    public void ConfigFile_IsExpandedOnTheCommandLine()
    {
        using var temp = new TempDir();
        var file = temp.Combine("class.txt");
        File.WriteAllText(file, "dotnet 11\nvscode-extension a.b\n");

        var command = CommandLineParser.Parse(["setup", "--config", file, "--rider", "--vscode-extension=c.d"]);
        var request = AssertSetup(command);

        Assert.Equal("11", Specific(request.Dotnet!.Value));
        Assert.True(request.Products.ContainsKey(IdeProduct.Rider));
        Assert.Equal(["a.b", "c.d"], request.VsCodeExtensions.Select(e => e.ToString()));
        Assert.Contains("--config", CommandLineOf(command));
    }

    [Fact]
    public void ConfigFile_MissingFileIsAUsageError() =>
        AssertError(CommandLineParser.Parse(["setup", "--config", "/nonexistent/class.txt"]), "Cannot read config file");

    [Fact]
    public void Setup_ParsesNpmPackagesAndDotnetTools()
    {
        var request = AssertSetup(CommandLineParser.Parse(
            ["setup", "--npm-package", "@angular/cli@19,typescript", "--dotnet-tool", "dotnet-ef@9", "--dotnet-tool=dotnet-outdated-tool"]));

        Assert.Equal(
            ["@angular/cli@19", "typescript", "dotnet-ef@9", "dotnet-outdated-tool"],
            request.Packages.Select(p => p.ToString()));
        Assert.Equal(
            [PackageKind.Npm, PackageKind.Npm, PackageKind.DotnetTool, PackageKind.DotnetTool],
            request.Packages.Select(p => p.Kind));
    }

    [Theory]
    [InlineData("--npm-package", "Angular", "Invalid npm package name")]
    [InlineData("--npm-package", "typescript@5 ;rm", "Invalid version")]
    [InlineData("--dotnet-tool", "-evil", "Invalid .NET tool id")]
    [InlineData("--dotnet-tool", "dotnet-ef@next", "Invalid version")]
    public void Setup_RejectsInvalidPackages(string option, string value, string expected) =>
        AssertError(CommandLineParser.Parse(["setup", option, value]), expected);

    [Fact]
    public void Config_AcceptsPackagesAndNewIdes()
    {
        var request = AssertSetup(CommandLineParser.ParseConfig("intellij\ndatagrip 2026.3\nnpm-package @angular/cli\ndotnet-tool dotnet-ef"));

        Assert.True(request.Products.ContainsKey(IdeProduct.IntelliJ));
        Assert.Equal("2026.3", Specific(request.Products[IdeProduct.DataGrip]));
        Assert.Equal(2, request.Packages.Count);
    }

    [Theory]
    [InlineData(new[] { "cleanup" }, false, false, false)]
    [InlineData(new[] { "cleanup", "--all", "--force" }, true, true, false)]
    [InlineData(new[] { "cleanup", "--all", "--dry-run" }, true, false, true)]
    public void Cleanup_ParsesOptions(string[] args, bool all, bool force, bool dryRun) =>
        Assert.Equal(new RunCleanup(all, force, dryRun), CommandLineParser.Parse(args));

    [Fact]
    public void Launch_AcceptsIdesOnly()
    {
        Assert.Equal(new RunLaunch(IdeProduct.IntelliJ), CommandLineParser.Parse(["launch", "IntelliJ"]));
        AssertError(CommandLineParser.Parse(["launch", "node"]), "Usage: launch <");
    }

    [Fact]
    public void Cleanup_RejectsForceWithoutAll() =>
        AssertError(CommandLineParser.Parse(["cleanup", "--force"]), "--force only applies");

    private static void AssertKind<T>(CliCommand command)
    {
        var actual = command switch
        {
            RunGui => typeof(RunGui),
            ShowHelp => typeof(ShowHelp),
            ShowVersion => typeof(ShowVersion),
            ShowStatus => typeof(ShowStatus),
            RunSetup => typeof(RunSetup),
            RunCleanup => typeof(RunCleanup),
            RunLaunch => typeof(RunLaunch),
            CliError => typeof(CliError),
        };
        Assert.Equal(typeof(T), actual);
    }

    [Fact]
    public void DownloadOnly_WithPlatforms_IsParsed()
    {
        var request = AssertSetup(CommandLineParser.Parse(
            ["setup", "--dotnet", "--download-only", "/tmp/cache", "--platform", "linux-x64,WIN-x64"]));

        Assert.Equal("/tmp/cache", request.DownloadOnly);
        Assert.Equal(["linux-x64", "win-x64"], request.Platforms);
    }

    [Fact]
    public void PlatformAll_ListsEverySupportedPlatform() =>
        Assert.Equal(InstallCacheBuilder.SupportedPlatforms,
            AssertSetup(CommandLineParser.Parse(["setup", "--node", "--download-only=c", "--platform=all"])).Platforms);

    [Fact]
    public void Platform_WithoutDownloadOnly_IsAnError() =>
        AssertError(CommandLineParser.Parse(["setup", "--node", "--platform", "win-x64"]), "only applies with --download-only");

    [Fact]
    public void UnknownPlatform_IsAnError() =>
        AssertError(CommandLineParser.Parse(["setup", "--node", "--download-only", "c", "--platform", "osx-x64"]), "Unknown platform");

    [Fact]
    public void InstallCache_FromAConfigBlock_IsParsed() =>
        Assert.Equal("/mnt/share/_install-cache",
            AssertSetup(CommandLineParser.ParseConfig("dotnet 11\ninstall-cache /mnt/share/_install-cache")).InstallCache);

    private static void AssertError(CliCommand command, string expectedFragment)
    {
        var message = command switch
        {
            CliError error => error.Message,
            RunGui or ShowHelp or ShowVersion or ShowStatus or RunSetup or RunCleanup or RunLaunch => null,
        };
        Assert.NotNull(message);
        Assert.Contains(expectedFragment, message);
    }

    private static string CommandLineOf(CliCommand command) => command switch
    {
        RunSetup setup => setup.RedactedCommandLine,
        RunGui or ShowHelp or ShowVersion or ShowStatus or RunCleanup or RunLaunch or CliError => throw new Xunit.Sdk.XunitException("Not a setup command."),
    };

    private static SetupRequest AssertSetup(CliCommand command)
    {
        var request = command switch
        {
            RunSetup setup => setup.Request,
            CliError error => throw new Xunit.Sdk.XunitException($"Unexpected error: {error.Message}"),
            RunGui or ShowHelp or ShowVersion or ShowStatus or RunCleanup or RunLaunch => null,
        };

        return Assert.IsType<SetupRequest>(request);
    }

    private static bool IsLatest(VersionRequest version) => version switch
    {
        LatestVersion => true,
        SpecificVersion => false,
    };

    private static string? Specific(VersionRequest version) => version switch
    {
        SpecificVersion specific => specific.Version,
        LatestVersion => null,
    };
}
