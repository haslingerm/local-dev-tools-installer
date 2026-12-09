using System.Text.RegularExpressions;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.JetBrains;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Cli;

/// <summary>
/// Parses the process arguments. Options accept both <c>--name value</c> and <c>--name=value</c>;
/// product options take an optional version (<c>--rider</c>, <c>--rider 2026.1</c>).
/// </summary>
public static partial class CommandLineParser
{
    private const string Redacted = "***";

    private static readonly Dictionary<string, IdeProduct> ProductOptions = new(StringComparer.Ordinal)
    {
        ["--node"] = IdeProduct.NodeJs,
        ["--rider"] = IdeProduct.Rider,
        ["--webstorm"] = IdeProduct.WebStorm,
        ["--intellij"] = IdeProduct.IntelliJ,
        ["--datagrip"] = IdeProduct.DataGrip,
        ["--vscode"] = IdeProduct.VsCode,
    };

    private static readonly HashSet<string> SecretOptions = new(StringComparer.Ordinal) { "--pi-api-key" };

    [GeneratedRegex(@"^\d+(?:\.\d+){0,3}(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex VersionRegex();

    // An npm version, range or dist-tag: 19, 19.2.1, ^19.1, next, 5.x (no spaces, no shell syntax).
    [GeneratedRegex(@"^[0-9A-Za-z.^~*-]{1,64}$")]
    private static partial Regex NpmVersionSpecRegex();

    [GeneratedRegex(@"^(?:@[a-z0-9][a-z0-9._~-]*/)?[a-z0-9][a-z0-9._~-]*$")]
    private static partial Regex NpmNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}$")]
    private static partial Regex NuGetIdRegex();

    public static CliCommand Parse(IReadOnlyList<string> args, Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        if (args.Count == 0)
        {
            return new RunGui();
        }

        return args[0] switch
        {
            "-h" or "--help" or "help" or "/?" => new ShowHelp(),
            "--version" or "version" => new ShowVersion(),
            "status" => args.Count == 1 ? new ShowStatus() : new CliError("'status' takes no options."),
            "cleanup" => ParseCleanup(args),
            "launch" => ParseLaunch(args),
            "setup" => ExpandConfigFiles(args) switch
            {
                (null, var error) => new CliError(error),
                (var expanded, _) => ParseSetup(expanded, getEnvironmentVariable, Redact(args)),
            },
            _ => new CliError($"Unknown command '{args[0]}'. Run 'DevToolsManager --help' for usage."),
        };
    }

    /// <summary>
    /// Parses a setup config block (see <see cref="SetupConfig" />), e.g. one pasted into the UI.
    /// The redacted command line of the result names the settings, with secrets masked.
    /// </summary>
    public static CliCommand ParseConfig(string text, Func<string, string?>? getEnvironmentVariable = null)
    {
        if (!SetupConfig.TryToArguments(text, out var configArgs, out var error))
        {
            return new CliError(error);
        }

        List<string> args = ["setup", .. configArgs];

        return ParseSetup(args, getEnvironmentVariable ?? Environment.GetEnvironmentVariable, Redact(args));
    }

    /// <summary>Replaces each <c>--config &lt;file&gt;</c> with the settings in that file.</summary>
    private static (IReadOnlyList<string>? Args, string Error) ExpandConfigFiles(IReadOnlyList<string> args)
    {
        var result = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            string? path;
            if (args[i] == "--config")
            {
                path = i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
            }
            else if (args[i].StartsWith("--config=", StringComparison.Ordinal))
            {
                path = args[i]["--config=".Length..];
            }
            else
            {
                result.Add(args[i]);
                continue;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return (null, "--config needs the path of a setup config file.");
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return (null, $"Cannot read config file '{path}': {ex.Message}");
            }

            if (!SetupConfig.TryToArguments(text, out var configArgs, out var error))
            {
                return (null, $"{path}: {error}");
            }

            result.AddRange(configArgs);
        }

        return (result, "");
    }

    private static CliCommand ParseSetup(IReadOnlyList<string> args, Func<string, string?> getEnv, string redactedCommandLine)
    {
        VersionRequest? dotnet = null;
        VersionRequest? pi = null;
        var products = new Dictionary<IdeProduct, VersionRequest>();
        var extensions = new List<ExtensionSource>();
        var packages = new List<PackageRequest>();
        var jetBrainsPlugins = new List<JetBrainsPluginRequest>();
        var databaseDrivers = new List<DatabaseDriverRequest>();
        string? vsCodeCli = null;
        string? installCache = null;
        string? downloadOnly = null;
        var platforms = new List<string>();
        string? piBaseUrl = null;
        string? piApiKey = null;
        string? piModel = null;
        var piProvider = PiModelConfig.DefaultProviderId;
        var dryRun = false;
        var ignoreSystem = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                return new CliError($"Unexpected argument '{token}'.");
            }

            var eq = token.IndexOf('=');
            var name = eq < 0 ? token : token[..eq];
            var inline = eq < 0 ? null : token[(eq + 1)..];

            // Optional value: inline, or the next token unless it is another option.
            string? OptionalValue()
            {
                if (inline is not null)
                {
                    return inline;
                }

                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return args[++i];
                }

                return null;
            }

            string? RequiredValue() =>
                inline ?? (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null);

            if (name == "--dotnet" || name == "--pi" || ProductOptions.ContainsKey(name))
            {
                var parsed = ParseVersion(OptionalValue(), name == "--node");
                if (!parsed.HasValue)
                {
                    return new CliError($"Invalid version for {name}. Use 'latest' or a version like 11, 11.0 or 11.0.100.");
                }

                if (name == "--dotnet")
                {
                    dotnet = parsed;
                }
                else if (name == "--pi")
                {
                    pi = parsed;
                }
                else
                {
                    products[ProductOptions[name]] = parsed.Value;
                }

                continue;
            }

            switch (name)
            {
                case "--dry-run":
                {
                    dryRun = true;
                    break;
                }
                case "--ignore-system":
                {
                    ignoreSystem = true;
                    break;
                }
                case "--vscode-extension" or "--vscode-extensions":
                {
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError($"{name} needs an extension id (publisher.name[@version]) or a .vsix path.");
                    }

                    foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!ExtensionSources.TryParse(item, out var source, out var error))
                        {
                            return new CliError(error);
                        }

                        extensions.Add(source);
                    }

                    break;
                }
                case "--npm-package" or "--npm-packages" or "--dotnet-tool" or "--dotnet-tools":
                {
                    var kind = name.StartsWith("--npm", StringComparison.Ordinal) ? PackageKind.Npm : PackageKind.DotnetTool;
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError(kind == PackageKind.Npm
                            ? $"{name} needs a package name, e.g. @angular/cli or typescript@5."
                            : $"{name} needs a tool id, e.g. dotnet-ef or dotnet-ef@9.");
                    }

                    foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!TryParsePackage(kind, item, out var package, out var error))
                        {
                            return new CliError(error);
                        }

                        packages.RemoveAll(p => p.Kind == package.Kind && p.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
                        packages.Add(package);
                    }

                    break;
                }
                case "--jetbrains-plugin" or "--jetbrains-plugins":
                {
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError($"{name} needs <ide>:<plugin id>, e.g. rider:izhangzhihao.rainbow.brackets.");
                    }

                    if (!TryParseIdeItems(value, out var items, out var itemsError))
                    {
                        return new CliError($"{name}: {itemsError}");
                    }

                    foreach (var (product, id) in items)
                    {
                        if (!JetBrainsCustomizer.IsValidPluginId(id))
                        {
                            return new CliError($"Invalid JetBrains plugin id '{id}' (the Plugin ID from its Marketplace page).");
                        }

                        jetBrainsPlugins.Add(new JetBrainsPluginRequest(product, id));
                    }

                    break;
                }
                case "--db-driver" or "--db-drivers":
                {
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError($"{name} needs <ide>:<driver>, e.g. datagrip:postgresql,sqlite.");
                    }

                    if (!TryParseIdeItems(value, out var items, out var itemsError))
                    {
                        return new CliError($"{name}: {itemsError}");
                    }

                    foreach (var (product, driverName) in items)
                    {
                        if (DatabaseDrivers.Find(driverName) is not { } driver)
                        {
                            return new CliError($"Unknown database driver '{driverName}'. Known: {DatabaseDrivers.Names}.");
                        }

                        databaseDrivers.Add(new DatabaseDriverRequest(product, driver));
                    }

                    break;
                }
                case "--install-cache":
                {
                    installCache = RequiredValue();
                    if (installCache is null)
                    {
                        return new CliError("--install-cache needs a directory (one with a manifest.json from --download-only).");
                    }

                    break;
                }
                case "--download-only":
                {
                    downloadOnly = RequiredValue();
                    if (downloadOnly is null)
                    {
                        return new CliError("--download-only needs the directory to download into.");
                    }

                    break;
                }
                case "--platform" or "--platforms":
                {
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError(
                            $"{name} needs one or more of {string.Join(", ", InstallCacheBuilder.SupportedPlatforms)} (or 'all').");
                    }

                    foreach (var rid in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (rid.Equals("all", StringComparison.OrdinalIgnoreCase))
                        {
                            platforms.AddRange(InstallCacheBuilder.SupportedPlatforms);
                        }
                        else if (InstallCacheBuilder.SupportedPlatforms.Contains(rid.ToLowerInvariant()))
                        {
                            platforms.Add(rid.ToLowerInvariant());
                        }
                        else
                        {
                            return new CliError(
                                $"Unknown platform '{rid}'. Use {string.Join(", ", InstallCacheBuilder.SupportedPlatforms)} or 'all'.");
                        }
                    }

                    break;
                }
                case "--vscode-cli":
                {
                    vsCodeCli = RequiredValue();
                    if (vsCodeCli is null)
                    {
                        return new CliError("--vscode-cli needs the path of a VS Code 'code' launcher.");
                    }

                    break;
                }
                case "--pi-base-url":
                {
                    piBaseUrl = RequiredValue();
                    if (piBaseUrl is null)
                    {
                        return new CliError("--pi-base-url needs a URL.");
                    }

                    break;
                }
                case "--pi-api-key":
                {
                    piApiKey = RequiredValue();
                    if (piApiKey is null)
                    {
                        return new CliError("--pi-api-key needs a value.");
                    }

                    break;
                }
                case "--pi-api-key-env":
                {
                    var variable = RequiredValue();
                    if (variable is null)
                    {
                        return new CliError("--pi-api-key-env needs an environment variable name.");
                    }

                    piApiKey = getEnv(variable);
                    if (string.IsNullOrEmpty(piApiKey))
                    {
                        return new CliError($"Environment variable '{variable}' (from --pi-api-key-env) is not set.");
                    }

                    break;
                }
                case "--pi-model":
                {
                    piModel = RequiredValue();
                    if (piModel is null)
                    {
                        return new CliError("--pi-model needs a model name.");
                    }

                    break;
                }
                case "--pi-provider":
                {
                    var value = RequiredValue();
                    if (value is null)
                    {
                        return new CliError("--pi-provider needs an id.");
                    }

                    piProvider = value;
                    break;
                }
                default:
                {
                    return new CliError($"Unknown option '{name}'. Run 'DevToolsManager --help' for usage.");
                }
            }
        }

        PiModelConfig? piModelConfig = null;
        if (piBaseUrl is not null || piApiKey is not null || piModel is not null)
        {
            // The key is optional: it can be entered later in the UI (pi tab).
            if (piBaseUrl is null || piModel is null)
            {
                return new CliError("Configuring a pi model needs --pi-base-url and --pi-model (the API key is optional).");
            }

            piModelConfig = new PiModelConfig(piProvider, piBaseUrl, piApiKey, piModel);
            if (piModelConfig.Validate() is { } error)
            {
                return new CliError(error);
            }
        }

        var request = new SetupRequest
        {
            Dotnet = dotnet,
            Products = products,
            Pi = pi,
            PiModel = piModelConfig,
            VsCodeExtensions = extensions,
            Packages = packages,
            JetBrainsPlugins = jetBrainsPlugins,
            DatabaseDrivers = databaseDrivers,
            VsCodeCli = vsCodeCli,
            InstallCache = installCache,
            DownloadOnly = downloadOnly,
            Platforms = platforms.Distinct().ToList(),
            DryRun = dryRun,
            IgnoreSystemInstalls = ignoreSystem,
        };

        if (platforms.Count > 0 && downloadOnly is null)
        {
            return new CliError("--platform only applies with --download-only (an install is for this computer).");
        }

        if (downloadOnly is not null && (piModelConfig is not null || vsCodeCli is not null))
        {
            return new CliError("--download-only only downloads: leave out the pi model and --vscode-cli options.");
        }

        return request.IsEmpty
            ? new CliError("Nothing to do: name at least one component (e.g. --dotnet, --rider, --vscode).")
            : new RunSetup(request, redactedCommandLine);
    }

    private static CliCommand ParseLaunch(IReadOnlyList<string> args)
    {
        var launchable = IdeProductInfo.All.Where(IdeProductInfo.HasShortcut).ToList();
        foreach (var product in launchable)
        {
            if (args.Count == 2 && string.Equals(IdeProductInfo.Slug(product), args[1], StringComparison.OrdinalIgnoreCase))
            {
                return new RunLaunch(product);
            }
        }

        return new CliError($"Usage: launch <{string.Join('|', launchable.Select(IdeProductInfo.Slug))}>");
    }

    private static CliCommand ParseCleanup(IReadOnlyList<string> args)
    {
        bool all = false, force = false, dryRun = false;
        foreach (var arg in args.Skip(1))
        {
            switch (arg)
            {
                case "--all":
                    all = true;
                    break;
                case "--force":
                    force = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                default:
                    return new CliError($"Unknown cleanup option '{arg}'. Use --all, --force and/or --dry-run.");
            }
        }

        return force && !all
            ? new CliError("--force only applies to 'cleanup --all'.")
            : new RunCleanup(all, force, dryRun);
    }

    /// <summary>
    /// <c>rider:a,b,datagrip:c</c>: a JetBrains IDE (<c>rider</c>, <c>webstorm</c>, <c>intellij</c>,
    /// <c>datagrip</c>) followed by items; an item without an IDE belongs to the previous one.
    /// </summary>
    public static bool TryParseIdeItems(string value, out List<(IdeProduct Product, string Item)> items, out string error)
    {
        items = [];
        error = "";
        IdeProduct? current = null;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var item = part;
            var colon = part.IndexOf(':');
            if (colon >= 0)
            {
                var ide = part[..colon].Trim();
                current = IdeProductInfo.All
                    .Where(p => IdeProductInfo.Family(p) == IdeFamily.JetBrains &&
                                string.Equals(IdeProductInfo.Slug(p), ide, StringComparison.OrdinalIgnoreCase))
                    .Cast<IdeProduct?>()
                    .FirstOrDefault();
                if (current is null)
                {
                    error = $"unknown JetBrains IDE '{ide}' (rider, webstorm, intellij or datagrip).";
                    return false;
                }

                item = part[(colon + 1)..].Trim();
            }

            if (current is null)
            {
                error = $"'{part}' needs an IDE first, e.g. rider:{part}.";
                return false;
            }

            if (item.Length == 0)
            {
                error = $"'{part}' names no item.";
                return false;
            }

            items.Add((current.Value, item));
        }

        if (items.Count == 0)
        {
            error = "nothing given.";
            return false;
        }

        return true;
    }

    /// <summary><c>name</c> or <c>name@version</c>; npm scopes (<c>@angular/cli@19</c>) are kept.</summary>
    public static bool TryParsePackage(PackageKind kind, string text, out PackageRequest package, out string error)
    {
        package = null!;
        var at = text.LastIndexOf('@');
        var (id, version) = at > 0 ? (text[..at], text[(at + 1)..]) : (text, "");

        var validId = kind == PackageKind.Npm ? NpmNameRegex().IsMatch(id) : NuGetIdRegex().IsMatch(id);
        if (!validId)
        {
            error = kind == PackageKind.Npm
                ? $"Invalid npm package name '{id}' (lowercase, e.g. @angular/cli or typescript)."
                : $"Invalid .NET tool id '{id}' (e.g. dotnet-ef).";
            return false;
        }

        VersionRequest request;
        if (version.Length == 0 || version.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            request = new LatestVersion();
        }
        else if (kind == PackageKind.Npm ? NpmVersionSpecRegex().IsMatch(version) : VersionRegex().IsMatch(version))
        {
            request = new SpecificVersion(version);
        }
        else
        {
            error = $"Invalid version '{version}' for {id}.";
            return false;
        }

        package = new PackageRequest(kind, id, request);
        error = "";
        return true;
    }

    /// <summary><c>latest</c> (or <c>lts</c> for Node.js) or a version / version line.</summary>
    private static VersionRequest? ParseVersion(string? value, bool allowLts)
    {
        if (value is null || value.Equals("latest", StringComparison.OrdinalIgnoreCase) ||
            (allowLts && value.Equals("lts", StringComparison.OrdinalIgnoreCase)))
        {
            return new LatestVersion();
        }

        var trimmed = value.TrimStart('v');
        if (!VersionRegex().IsMatch(trimmed))
        {
            return null;
        }

        return new SpecificVersion(trimmed);
    }

    /// <summary>The command line with secret option values replaced, safe for logs and history.</summary>
    public static string Redact(IReadOnlyList<string> args)
    {
        var parts = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var eq = arg.IndexOf('=');
            var name = eq < 0 ? arg : arg[..eq];
            if (SecretOptions.Contains(name))
            {
                if (eq >= 0)
                {
                    parts.Add($"{name}={Redacted}");
                }
                else
                {
                    parts.Add(arg);
                    if (i + 1 < args.Count)
                    {
                        parts.Add(Redacted);
                        i++;
                    }
                }

                continue;
            }

            parts.Add(arg.Contains(' ') ? $"\"{arg}\"" : arg);
        }

        return string.Join(' ', parts);
    }
}
