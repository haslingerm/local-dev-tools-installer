using System.Text.RegularExpressions;
using System.Xml.Linq;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.JetBrains;

public enum PluginOutcome
{
    Installed,
    AlreadyInstalled,
    Unknown,
}

/// <summary>
/// Plugins and database drivers for JetBrains IDEs, through the IDE's own headless commands
/// (the IDE must be closed; each command starts it without a window for a few seconds):
/// <list type="bullet">
/// <item><c>&lt;ide&gt; installPlugins &lt;id&gt;...</c> — documented by JetBrains; installs the newest
/// compatible version from the JetBrains Marketplace.</item>
/// <item><c>&lt;ide&gt; dumpArtifacts --output-dir &lt;dir&gt; &lt;artifact&gt;...</c> — the database plugin's
/// command that downloads driver artifacts (with their checksums) in the layout of the IDE's
/// driver cache, <c>&lt;config&gt;/jdbc-drivers/&lt;artifact&gt;/&lt;version&gt;</c>. The drivers are then
/// selected in <c>options/databaseDrivers.xml</c>, exactly as the IDE does after a download.
/// Experimental: the IDE's own <c>dataSources manage</c> command would do both, but it needs a
/// project (and Rider a solution), which ends up in the recent projects.</item>
/// </list>
/// </summary>
public sealed partial class JetBrainsCustomizer
{
    private const int TimeoutSeconds = 900;

    private readonly IProcessRunner _runner;

    public JetBrainsCustomizer(IProcessRunner runner) => _runner = runner;

    // Marketplace plugin ids: "org.jetbrains.plugins.go-template", "Pythonid", "Key Promoter X", ...
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._+-]{0,199}$")]
    private static partial Regex PluginIdRegex();

    public static bool IsValidPluginId(string id) => PluginIdRegex().IsMatch(id) && !id.EndsWith(' ');

    /// <summary>Why nothing can be changed in <paramref name="ide" /> right now (it is running), or <c>null</c>.</summary>
    public static string? Blocker(JetBrainsIde ide) =>
        RunningProcesses.Describe(ide.InstallDir) is { } running
            ? $"{Models.IdeProductInfo.DisplayName(ide.Product)} is running ({running}); close it and run setup again"
            : null;

    public async Task<IReadOnlyDictionary<string, PluginOutcome>> InstallPluginsAsync(
        JetBrainsIde ide, IReadOnlyList<string> pluginIds, CancellationToken ct = default)
    {
        if (pluginIds.FirstOrDefault(id => !IsValidPluginId(id)) is { } invalid)
        {
            throw new ArgumentException($"Invalid plugin id '{invalid}'.", nameof(pluginIds));
        }

        var result = await _runner.RunAsync(ide.Launcher, ["installPlugins", .. pluginIds], TimeoutSeconds, ct);
        var outcomes = ParseInstallPluginsOutput(result.Stdout + "\n" + result.Stderr, pluginIds);

        // The Windows launcher is a GUI program: its output may not reach us. Then the exit code tells.
        if (outcomes.Count < pluginIds.Count)
        {
            if (!result.Success)
            {
                throw new InvalidOperationException(
                    $"installPlugins failed (exit {result.ExitCode}){Tail(result)}");
            }

            foreach (var id in pluginIds)
            {
                outcomes.TryAdd(id, PluginOutcome.Installed);
            }
        }

        return outcomes;
    }

    /// <summary>
    /// Parses <c>installPlugins</c> output: <c>installed plugin: PluginNode{id=X, ...}</c>,
    /// <c>already installed: X</c>, <c>unknown plugins: [X, Y]</c>.
    /// </summary>
    public static Dictionary<string, PluginOutcome> ParseInstallPluginsOutput(string output, IReadOnlyList<string> pluginIds)
    {
        var outcomes = new Dictionary<string, PluginOutcome>(StringComparer.Ordinal);
        foreach (var raw in output.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (InstalledRegex().Match(line) is { Success: true } installed)
            {
                Set(installed.Groups[1].Value, PluginOutcome.Installed);
            }
            else if (line.StartsWith("already installed:", StringComparison.OrdinalIgnoreCase))
            {
                SetAll(line["already installed:".Length..], PluginOutcome.AlreadyInstalled);
            }
            else if (line.StartsWith("unknown plugins:", StringComparison.OrdinalIgnoreCase))
            {
                SetAll(line["unknown plugins:".Length..], PluginOutcome.Unknown);
            }
        }

        return outcomes;

        void SetAll(string list, PluginOutcome outcome)
        {
            foreach (var id in list.Trim().TrimStart('[').TrimEnd(']').Split(','))
            {
                Set(id.Trim(), outcome);
            }
        }

        void Set(string id, PluginOutcome outcome)
        {
            if (pluginIds.FirstOrDefault(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                outcomes[known] = outcome;
            }
        }
    }

    [GeneratedRegex(@"^installed plugin: PluginNode\{id=([^,}]+)")]
    private static partial Regex InstalledRegex();

    /// <summary>Downloads the drivers into the IDE's driver cache and selects them; returns driver → version.</summary>
    public async Task<IReadOnlyDictionary<DatabaseDriver, string>> SetUpDriversAsync(
        JetBrainsIde ide, IReadOnlyList<DatabaseDriver> drivers, CancellationToken ct = default)
    {
        var driverDir = Path.Combine(ide.ConfigDir, "jdbc-drivers");
        Directory.CreateDirectory(driverDir);

        var result = await _runner.RunAsync(
            ide.Launcher, ["dumpArtifacts", "--output-dir", driverDir, .. drivers.Select(d => d.ArtifactId)], TimeoutSeconds, ct);

        var versions = new Dictionary<DatabaseDriver, string>();
        foreach (var driver in drivers)
        {
            if (DownloadedVersion(driverDir, driver) is { } version)
            {
                versions[driver] = version;
            }
        }

        if (versions.Count == 0)
        {
            throw new InvalidOperationException(
                $"The IDE did not download any driver (exit {result.ExitCode}){Tail(result)}");
        }

        await SelectDriversAsync(Path.Combine(ide.ConfigDir, "options", "databaseDrivers.xml"), versions, ct);

        return versions;
    }

    /// <summary>
    /// The newest downloaded version of <paramref name="driver" /> — the one the dump just wrote
    /// (it downloads the newest), or already had.
    /// </summary>
    private static string? DownloadedVersion(string driverDir, DatabaseDriver driver)
    {
        var artifactDir = Path.Combine(driverDir, driver.ArtifactId);
        if (!Directory.Exists(artifactDir))
        {
            return null;
        }

        return new DirectoryInfo(artifactDir).EnumerateDirectories()
            .Where(d => d.EnumerateFileSystemInfos().Any())
            .Select(d => d.Name)
            .Max(VersionComparer.Instance);
    }

    /// <summary>
    /// Records the driver versions in <c>databaseDrivers.xml</c> the way the IDE does after a
    /// download (<c>&lt;driver id&gt;&lt;artifact id name use version/&gt;&lt;/driver&gt;</c>); other
    /// drivers and settings are kept.
    /// </summary>
    public static async Task SelectDriversAsync(
        string path, IReadOnlyDictionary<DatabaseDriver, string> versions, CancellationToken ct = default)
    {
        var doc = File.Exists(path)
            ? XDocument.Parse(await File.ReadAllTextAsync(path, ct))
            : new XDocument(new XElement("application"));
        var application = doc.Root ?? throw new InvalidDataException($"{path} is empty.");
        var component = application.Elements("component")
            .FirstOrDefault(c => (string?)c.Attribute("name") == "LocalDatabaseDriverManager");
        if (component is null)
        {
            component = new XElement("component",
                new XAttribute("name", "LocalDatabaseDriverManager"), new XAttribute("version", "201"));
            application.Add(component);
        }

        foreach (var (driver, version) in versions)
        {
            var element = component.Elements("driver").FirstOrDefault(d => (string?)d.Attribute("id") == driver.DriverId);
            if (element is null)
            {
                element = new XElement("driver", new XAttribute("id", driver.DriverId));
                component.Add(element);
            }

            element.Elements("artifact").Remove();
            element.AddFirst(new XElement("artifact",
                new XAttribute("id", driver.ArtifactId),
                new XAttribute("name", driver.ArtifactId),
                new XAttribute("use", "true"),
                new XAttribute("version", version)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await AtomicFile.WriteAllTextAsync(path, doc.Root!.ToString(), ct);
    }

    private static string Tail(ProcessResult result)
    {
        var text = string.Join('\n', (result.Stderr + "\n" + result.Stdout)
            .ReplaceLineEndings("\n").Split('\n')
            .Where(l => l.Trim().Length > 0 && !l.StartsWith("WARNING", StringComparison.Ordinal))
            .TakeLast(3));

        return text.Length == 0 ? "." : $": {text}";
    }
}
