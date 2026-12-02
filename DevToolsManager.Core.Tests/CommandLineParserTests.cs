using DevToolsManager.Cli;
using DevToolsManager.Core.Models;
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
            RunGui or ShowHelp or ShowVersion or ShowStatus or CliError => "",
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

    private static void AssertKind<T>(CliCommand command)
    {
        var actual = command switch
        {
            RunGui => typeof(RunGui),
            ShowHelp => typeof(ShowHelp),
            ShowVersion => typeof(ShowVersion),
            ShowStatus => typeof(ShowStatus),
            RunSetup => typeof(RunSetup),
            CliError => typeof(CliError),
        };
        Assert.Equal(typeof(T), actual);
    }

    private static void AssertError(CliCommand command, string expectedFragment)
    {
        var message = command switch
        {
            CliError error => error.Message,
            RunGui or ShowHelp or ShowVersion or ShowStatus or RunSetup => null,
        };
        Assert.NotNull(message);
        Assert.Contains(expectedFragment, message);
    }

    private static SetupRequest AssertSetup(CliCommand command)
    {
        var request = command switch
        {
            RunSetup setup => setup.Request,
            CliError error => throw new Xunit.Sdk.XunitException($"Unexpected error: {error.Message}"),
            RunGui or ShowHelp or ShowVersion or ShowStatus => null,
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
