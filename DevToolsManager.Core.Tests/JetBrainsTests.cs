using System.Xml.Linq;
using DevToolsManager.Cli;
using DevToolsManager.Core.Discovery;
using DevToolsManager.Core.JetBrains;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.VsCode;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

public sealed class JetBrainsTests
{
    [Fact]
    public void IdeItems_ApplyToThePreviousIde()
    {
        Assert.True(CommandLineParser.TryParseIdeItems("rider:a.b, c ,datagrip:postgres", out var items, out _));
        Assert.Equal(
            [(IdeProduct.Rider, "a.b"), (IdeProduct.Rider, "c"), (IdeProduct.DataGrip, "postgres")],
            items);
    }

    [Theory]
    [InlineData("vscode:x", "unknown JetBrains IDE")]
    [InlineData("x", "needs an IDE first")]
    [InlineData("rider:", "names no item")]
    public void IdeItems_RejectMistakes(string value, string expected)
    {
        Assert.False(CommandLineParser.TryParseIdeItems(value, out _, out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Setup_ParsesPluginsAndDrivers()
    {
        var command = CommandLineParser.ParseConfig("""
            datagrip
            jetbrains-plugin rider:izhangzhihao.rainbow.brackets,Key Promoter X
            db-driver datagrip:postgres,sqlite,mongodb,oracle
            """);
        var request = command switch
        {
            RunSetup setup => setup.Request,
            CliError error => throw new Xunit.Sdk.XunitException(error.Message),
            RunGui or ShowHelp or ShowVersion or ShowStatus or RunCleanup or RunLaunch => throw new Xunit.Sdk.XunitException("not a setup"),
        };

        Assert.Equal(["rider:izhangzhihao.rainbow.brackets", "rider:Key Promoter X"], request.JetBrainsPlugins.Select(p => p.ToString()));
        Assert.Equal(["datagrip:postgresql", "datagrip:sqlite", "datagrip:mongodb", "datagrip:oracle"],
            request.DatabaseDrivers.Select(d => d.ToString()));
    }

    [Theory]
    [InlineData("--db-driver", "datagrip:db2", "Unknown database driver")]
    [InlineData("--jetbrains-plugin", "rider:-bad", "Invalid JetBrains plugin id")]
    public void Setup_RejectsUnknownDriversAndBadPluginIds(string option, string value, string expected)
    {
        var message = CommandLineParser.Parse(["setup", option, value]) switch
        {
            CliError error => error.Message,
            RunSetup or RunGui or ShowHelp or ShowVersion or ShowStatus or RunCleanup or RunLaunch => "",
        };
        Assert.Contains(expected, message);
    }

    [Fact]
    public void InstallPluginsOutput_IsParsedPerPlugin()
    {
        const string output = """
            plugin repositories: [null]
            looking up plugins: [a.one, b.two, c.three]
            installed plugin: PluginNode{id=a.one, name='One'}
            already installed: b.two
            unknown plugins: [c.three]
            """;

        var outcomes = JetBrainsCustomizer.ParseInstallPluginsOutput(output, ["a.one", "b.two", "c.three"]);

        Assert.Equal(PluginOutcome.Installed, outcomes["a.one"]);
        Assert.Equal(PluginOutcome.AlreadyInstalled, outcomes["b.two"]);
        Assert.Equal(PluginOutcome.Unknown, outcomes["c.three"]);
    }

    [Fact]
    public async Task SelectDrivers_UpdatesTheArtifactAndKeepsEverythingElse()
    {
        using var temp = new TempDir();
        var path = temp.Combine("options", "databaseDrivers.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            <application>
              <component name="LocalDatabaseDriverManager" version="201">
                <driver id="postgresql">
                  <artifact id="PostgreSQL" name="PostgreSQL" use="true" version="42.7.3" />
                  <library><url>file://x.jar</url></library>
                </driver>
                <driver id="h2.unified">
                  <artifact id="H2" name="H2" use="true" version="2.2.220" />
                </driver>
              </component>
            </application>
            """, TestContext.Current.CancellationToken);

        await JetBrainsCustomizer.SelectDriversAsync(path, new Dictionary<DatabaseDriver, string>
        {
            [DatabaseDrivers.Find("postgresql")!] = "42.7.13",
            [DatabaseDrivers.Find("sqlite")!] = "3.51.1",
        }, TestContext.Current.CancellationToken);

        var drivers = XDocument.Load(path).Descendants("driver").ToDictionary(d => (string)d.Attribute("id")!);
        Assert.Equal("42.7.13", (string?)drivers["postgresql"].Element("artifact")!.Attribute("version"));
        Assert.Single(drivers["postgresql"].Elements("artifact"));
        Assert.NotNull(drivers["postgresql"].Element("library"));
        Assert.Equal("2.2.220", (string?)drivers["h2.unified"].Element("artifact")!.Attribute("version"));
        Assert.Equal("Xerial SQLiteJDBC", (string?)drivers["sqlite.xerial"].Element("artifact")!.Attribute("id"));
    }

    [Fact]
    public async Task SelectDrivers_CreatesTheFile()
    {
        using var temp = new TempDir();
        var path = temp.Combine("options", "databaseDrivers.xml");

        await JetBrainsCustomizer.SelectDriversAsync(path, new Dictionary<DatabaseDriver, string>
        {
            [DatabaseDrivers.Find("mongo")!] = "1.24",
        }, TestContext.Current.CancellationToken);

        var component = XDocument.Load(path).Root!.Element("component")!;
        Assert.Equal("LocalDatabaseDriverManager", (string?)component.Attribute("name"));
        Assert.Equal("mongo.4", (string?)component.Element("driver")!.Attribute("id"));
    }

    [Theory]
    [InlineData("http://ghost.htl-leonding.ac.at:8081", true)]
    [InlineData("https://fls.example.com/path", true)]
    [InlineData("http://x;rm -rf ~", false)]
    [InlineData("http://x/$(id)", false)]
    [InlineData("ftp://x", false)]
    public void LicenseServerUrls_AreRestrictedToShellSafeHttpUrls(string url, bool valid) =>
        Assert.Equal(valid, JetBrainsLicenseServer.IsValid(url));

    [Fact]
    public void DefaultLicenseServer_IsValid() => Assert.True(JetBrainsLicenseServer.IsValid(JetBrainsLicenseServer.Default));

    [Fact]
    public async Task Locator_FindsManagedIdeInsideTheArchivesInnerDirectory()
    {
        using var temp = new TempDir();
        var platform = PlatformSubstitute.Create(temp.Combine("data"));
        var ideRoot = Directory.CreateDirectory(
            Path.Combine(platform.IdeInstallRoot, "rider", "2026.1", "JetBrains Rider-2026.1")).FullName;
        File.WriteAllText(Path.Combine(ideRoot, "build.txt"), "RD-261.1.1");
        File.WriteAllText(Path.Combine(ideRoot, "product-info.json"),
            """{"version":"2026.1","dataDirectoryName":"Rider2026.1"}""");
        var launcher = Path.Combine(ideRoot, IdeProductInfo.LauncherForCurrentOs(IdeProduct.Rider));
        Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        File.WriteAllText(launcher, "");
        var state = new StateManager(platform);
        state.Update(s => s.ActiveIdes["RD"] = "2026.1");
        var runner = Substitute.For<IProcessRunner>();
        var detector = new SystemToolDetector(platform, runner, new SdkDiscovery(platform),
            new VsCodeExtensionManager(platform, runner), new SystemSearchPaths());

        var ide = await new JetBrainsIdeLocator(new IdeDiscovery(platform), detector, state)
            .FindAsync(IdeProduct.Rider, TestContext.Current.CancellationToken);

        Assert.NotNull(ide);
        Assert.True(ide.IsManaged);
        Assert.Equal(ideRoot, ide.InstallDir);
    }
}
