using System.Security.Cryptography;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Setup;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;

namespace DevToolsManager.Core.InstallCache;

/// <summary>
/// <c>setup ... --download-only &lt;dir&gt;</c>: instead of installing, downloads everything the
/// request needs — for several platforms — into an install cache directory (to be copied to the
/// all drive), verified against the vendors' checksums, and records it in its <c>manifest.json</c>.
/// Adding to an existing cache keeps what is there; files already in it are not downloaded again.
/// </summary>
public sealed class InstallCacheBuilder
{
    /// <summary>The platforms the release binaries of this tool exist for.</summary>
    public static readonly IReadOnlyList<string> DefaultPlatforms = ["linux-x64", "win-x64"];

    public static readonly IReadOnlyList<string> SupportedPlatforms = ["linux-x64", "linux-arm64", "win-x64", "win-arm64"];

    private const string NpmCacheDir = "npm-cache";

    private static readonly IdeProduct[] ProductOrder =
        [IdeProduct.NodeJs, IdeProduct.Rider, IdeProduct.WebStorm, IdeProduct.IntelliJ, IdeProduct.DataGrip, IdeProduct.VsCode];

    private readonly HttpClient _http;
    private readonly ReleasesCatalogClient _dotnetCatalog;
    private readonly IdeCatalog _ideCatalog;
    private readonly DotnetToolPackages _dotnetTools;
    private readonly NpmGlobalPackages _npm;
    private readonly VsCodeMarketplaceClient _marketplace;
    private readonly IPlatformIntegration _platform;

    public InstallCacheBuilder(
        HttpClient http,
        ReleasesCatalogClient dotnetCatalog,
        IdeCatalog ideCatalog,
        DotnetToolPackages dotnetTools,
        NpmGlobalPackages npm,
        VsCodeMarketplaceClient marketplace,
        IPlatformIntegration platform)
    {
        _http = http;
        _dotnetCatalog = dotnetCatalog;
        _ideCatalog = ideCatalog;
        _dotnetTools = dotnetTools;
        _npm = npm;
        _marketplace = marketplace;
        _platform = platform;
    }

    /// <summary>Fills <see cref="SetupRequest.DownloadOnly" />; a result per item and platform.</summary>
    public async Task RunAsync(SetupRequest request, ISetupOutput output, ICollection<StepResult> results, CancellationToken ct = default)
    {
        var dir = Path.GetFullPath(request.DownloadOnly ?? throw new ArgumentException("No --download-only directory.", nameof(request)));
        var platforms = request.Platforms.Count > 0 ? request.Platforms : DefaultPlatforms;
        var run = new Run(dir, platforms, request.DryRun, output, results, ct);

        output.WriteLine($"Filling the install cache {dir} for {string.Join(", ", platforms)} — nothing is installed.");
        if (!request.DryRun)
        {
            Directory.CreateDirectory(dir);
        }

        var manifestPath = Path.Combine(dir, InstallCacheReader.ManifestName);
        run.Manifest = File.Exists(manifestPath) ? InstallCacheReader.Read(manifestPath) : new InstallCacheManifest();

        if (request.Dotnet is { } dotnet)
        {
            foreach (var rid in platforms)
            {
                await run.StepAsync($".NET SDK ({rid})", () => DotnetAsync(run, dotnet, rid));
            }
        }

        foreach (var package in request.Packages.Where(p => p.Kind == PackageKind.DotnetTool))
        {
            await run.StepAsync($".NET tool {package.Id}", () => DotnetToolAsync(run, package));
        }

        foreach (var product in ProductOrder)
        {
            if (request.Products.TryGetValue(product, out var version))
            {
                foreach (var rid in platforms)
                {
                    await run.StepAsync($"{IdeProductInfo.DisplayName(product)} ({rid})", () => ProductAsync(run, product, version, rid));
                }
            }
        }

        var npmPackages = request.Packages.Where(p => p.Kind == PackageKind.Npm).ToList();
        if (request.Pi is { } pi)
        {
            npmPackages.Insert(0, new PackageRequest(PackageKind.Npm, PiAgentManager.PackageName, pi));
        }

        foreach (var package in npmPackages)
        {
            await run.StepAsync($"npm package {package.Id}", () => NpmAsync(run, package));
        }

        foreach (var extension in request.VsCodeExtensions)
        {
            foreach (var rid in platforms)
            {
                await run.StepAsync($"extension {extension} ({rid})", () => ExtensionAsync(run, extension, rid));
            }
        }

        foreach (var item in request.JetBrainsPlugins.Select(p => p.ToString()).Concat(request.DatabaseDrivers.Select(d => d.ToString())))
        {
            results.Add(Report(output, new StepSkipped(item, "not cached: the IDE downloads JetBrains plugins and drivers itself")));
        }

        run.Cleanup();
    }

    private async Task<StepResult> DotnetAsync(Run run, VersionRequest version, string rid)
    {
        var step = $".NET SDK ({rid})";
        var index = await _dotnetCatalog.GetIndexAsync(run.Ct);
        string? exactSdk = null;
        var channel = version switch
        {
            LatestVersion => DotnetReleaseSelector.LatestStableChannel(index),
            SpecificVersion specific => SetupRunner.FindChannel(index, specific.Version, out exactSdk),
        };
        if (channel is null)
        {
            return new StepFailed(step, $"No .NET channel matches '{Describe(version)}'.");
        }

        var releases = await _dotnetCatalog.GetReleasesForChannelAsync(channel, run.Ct, rid);
        var release = exactSdk is null
            ? DotnetReleaseSelector.LatestSdk(releases)
            : releases.FirstOrDefault(r => string.Equals(r.Version, exactSdk, StringComparison.OrdinalIgnoreCase));
        if (release is null)
        {
            return new StepFailed(step, $"No SDK '{exactSdk ?? channel.ChannelVersion}' for {rid}.");
        }

        return await run.AddFileAsync(step, new InstallCacheEntry
        {
            Kind = InstallCacheKinds.DotnetSdk,
            Id = "dotnet",
            Version = release.Version,
            Rid = rid,
            File = $"dotnet/{release.FileName}",
            Sha512 = release.Hash,
            Size = release.Size,
            DownloadUrl = release.DownloadUrl,
            ChannelVersion = release.ChannelVersion,
        }, HashAlgorithmName.SHA512, _http);
    }

    private async Task<StepResult> ProductAsync(Run run, IdeProduct product, VersionRequest version, string rid)
    {
        var step = $"{IdeProductInfo.DisplayName(product)} ({rid})";
        var releases = await _ideCatalog.GetReleasesAsync(product, version is LatestVersion, run.Ct, rid);
        var release = version switch
        {
            LatestVersion => releases.FirstOrDefault(),
            SpecificVersion specific => SetupRunner.MatchVersion(releases, specific.Version, r => r.Version),
        };
        if (release is null)
        {
            return new StepFailed(step, $"No release matches '{Describe(version)}' for {rid}.");
        }

        var slug = IdeProductInfo.Slug(product);
        var existing = run.Find(InstallCacheKinds.Ide, slug, release.Version, rid);
        // Inline (VS Code's catalog), else what the cache recorded, else the vendor's checksum file.
        var sha256 = release.Sha256 is { Length: 64 } inline
            ? inline
            : existing?.Sha256 is { Length: 64 } known && run.FileIsThere(existing)
                ? known
                : await _ideCatalog.FetchSha256Async(release, run.Ct);

        return await run.AddFileAsync(step, new InstallCacheEntry
        {
            Kind = InstallCacheKinds.Ide,
            Id = slug,
            Version = release.Version,
            Rid = rid,
            File = $"{slug}/{release.FileName}",
            Sha256 = sha256,
            Size = release.Size,
            DownloadUrl = release.DownloadUrl,
            Build = release.Build,
        }, HashAlgorithmName.SHA256, _http);
    }

    private async Task<StepResult> DotnetToolAsync(Run run, PackageRequest package)
    {
        var step = $".NET tool {package.Id}";
        var version = await _dotnetTools.ResolveVersionAsync(package.Id, Spec(package.Version), run.Ct);

        // nuget.org packages are signed; the hash taken here lets installs detect a damaged copy.
        return await run.AddFileAsync(step, new InstallCacheEntry
        {
            Kind = InstallCacheKinds.DotnetTool,
            Id = package.Id,
            Version = version,
            File = $"dotnet-tools/{DotnetToolPackages.NupkgFileName(package.Id, version)}",
            DownloadUrl = DotnetToolPackages.NupkgUrl(package.Id, version),
        }, HashAlgorithmName.SHA512, _http);
    }

    private async Task<StepResult> NpmAsync(Run run, PackageRequest package)
    {
        var step = $"npm package {package.Id}";
        if (await run.NodeAsync(_platform, _npm) is not { } node)
        {
            if (run.DryRun)
            {
                // A real run takes the Node.js it downloads (or needs one installed).
                return new StepSucceeded(step,
                    $"would download {Spec(package.Version)} and its dependencies for {string.Join(", ", run.Platforms)} (needs Node.js)");
            }

            return new StepFailed(step,
                "needs Node.js to run npm: add 'node' to the setup (its archive is then used) or install Node.js with this tool first");
        }

        var version = await _npm.ResolveVersionAsync(node, package.Id, Spec(package.Version), run.Ct);
        var existing = run.Find(InstallCacheKinds.Npm, package.Id, version, null);
        if (existing is not null && run.Platforms.All(rid => existing.Build?.Split(',').Contains(rid) == true))
        {
            return new StepSkipped(step, $"{version} already in the install cache");
        }

        if (run.DryRun)
        {
            return new StepSucceeded(step, $"would download {version} and its dependencies for {string.Join(", ", run.Platforms)}");
        }

        foreach (var rid in run.Platforms)
        {
            run.Output.WriteLine($"    {rid}…");
            await _npm.FillNpmCacheAsync(node, package.Id, version, Path.Combine(run.Dir, NpmCacheDir), rid, run.Ct);
        }

        run.Put(new InstallCacheEntry
        {
            Kind = InstallCacheKinds.Npm,
            Id = package.Id,
            Version = version,
            File = NpmCacheDir,
            // The platforms its dependencies were fetched for, this run's and earlier ones' (npm
            // still fetches others' online).
            Build = string.Join(',', (existing?.Build?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [])
                .Concat(run.Platforms).Distinct().Order(StringComparer.Ordinal)),
            Added = DateTimeOffset.Now,
        });

        return new StepSucceeded(step, $"{version} with its dependencies in {NpmCacheDir}/");
    }

    private async Task<StepResult> ExtensionAsync(Run run, ExtensionSource source, string rid)
    {
        var step = $"extension {source} ({rid})";
        if (source is not MarketplaceExtension extension)
        {
            return new StepSkipped(step, "a local .vsix is not copied into the install cache");
        }

        var added = new List<string>();
        var queue = new Queue<(string Id, string? Version)>([(extension.Id, extension.Version)]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        StepResult? first = null;
        while (queue.TryDequeue(out var item))
        {
            if (!seen.Add(item.Id))
            {
                continue;
            }

            var vsix = await _marketplace.FindAsync(item.Id, item.Version, rid, run.Ct);
            if (vsix is null)
            {
                if (first is null)
                {
                    return new StepFailed(step, item.Version is null
                        ? $"no such extension on the Marketplace (for {rid})"
                        : $"no version {item.Version} on the Marketplace (for {rid})");
                }

                added.Add($"{item.Id} (dependency not found)");
                continue;
            }

            var platformSuffix = vsix.TargetPlatform ?? "universal";
            var result = await run.AddFileAsync(item.Id == extension.Id ? step : $"{step}: {item.Id}", new InstallCacheEntry
            {
                Kind = InstallCacheKinds.VsCodeExtension,
                Id = vsix.Id,
                Version = vsix.Version,
                Rid = vsix.TargetPlatform is null ? null : rid,
                File = $"vscode-extensions/{vsix.Id.ToLowerInvariant()}-{vsix.Version}-{platformSuffix}.vsix",
                Sha256 = vsix.Sha256,
                DownloadUrl = vsix.Url,
                Dependencies = vsix.Dependencies.Count > 0 ? vsix.Dependencies.ToList() : null,
            }, HashAlgorithmName.SHA256, _http);
            first ??= result;
            if (item.Id != extension.Id)
            {
                added.Add($"{vsix.Id} {vsix.Version}");
            }

            foreach (var dependency in vsix.Dependencies)
            {
                queue.Enqueue((dependency, null));
            }
        }

        if (first is not { } main)
        {
            throw new InvalidOperationException($"Nothing was looked up for {extension.Id}.");
        }

        return added.Count == 0 ? main : WithNote(main, $"dependencies: {string.Join(", ", added)}");
    }

    private static StepResult WithNote(StepResult result, string note) => result switch
    {
        StepSucceeded ok => ok with { Detail = $"{ok.Detail}; {note}" },
        StepSkipped skipped => skipped with { Reason = $"{skipped.Reason}; {note}" },
        StepFailed failed => failed,
    };

    private static string Spec(VersionRequest version) => version switch
    {
        LatestVersion => "latest",
        SpecificVersion specific => specific.Version,
    };

    private static string Describe(VersionRequest version) => Spec(version);

    private static StepResult Report(ISetupOutput output, StepResult result)
    {
        output.WriteLine(SetupRunner.Describe(result));
        return result;
    }

    /// <summary>State of one run: the cache directory, its manifest and the results.</summary>
    private sealed class Run(
        string dir, IReadOnlyList<string> platforms, bool dryRun, ISetupOutput output, ICollection<StepResult> results, CancellationToken ct)
    {
        private string? _extractedNode;
        private bool _nodeLookedUp;
        private NodeToolchain? _node;

        public string Dir => dir;
        public IReadOnlyList<string> Platforms => platforms;
        public bool DryRun => dryRun;
        public ISetupOutput Output => output;
        public CancellationToken Ct => ct;
        public InstallCacheManifest Manifest { get; set; } = new();

        public async Task StepAsync(string step, Func<Task<StepResult>> run)
        {
            output.WriteLine($"==> {step}");
            StepResult result;
            try
            {
                result = await run();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new StepFailed(step, ex.Message);
            }

            output.WriteLine(SetupRunner.Describe(result));
            results.Add(result);
        }

        public InstallCacheEntry? Find(string kind, string id, string version, string? rid) =>
            Manifest.Entries.FirstOrDefault(e => e.Kind == kind && e.Rid == rid &&
                                                 string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) &&
                                                 string.Equals(e.Version, version, StringComparison.OrdinalIgnoreCase));

        public bool FileIsThere(InstallCacheEntry entry) =>
            InstallCacheReader.ResolveFile(dir, entry.File) is { } path && File.Exists(path) &&
            (entry.Size <= 0 || new FileInfo(path).Length == entry.Size);

        /// <summary>
        /// Downloads the entry's file (unless the cache has it already), checks it against the
        /// entry's checksum when there is one (otherwise records the computed one) and records it.
        /// </summary>
        public async Task<StepResult> AddFileAsync(string step, InstallCacheEntry entry, HashAlgorithmName algorithm, HttpClient http)
        {
            var path = InstallCacheReader.ResolveFile(dir, entry.File)
                       ?? throw new InvalidOperationException($"Invalid file name '{entry.File}'.");
            var expected = algorithm == HashAlgorithmName.SHA512 ? entry.Sha512 : entry.Sha256;
            if (Find(entry.Kind, entry.Id, entry.Version, entry.Rid) is { } existing && existing.File == entry.File &&
                FileIsThere(existing) && (expected is null || string.Equals(expected,
                    algorithm == HashAlgorithmName.SHA512 ? existing.Sha512 : existing.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                return new StepSkipped(step, $"{entry.Version} already in the install cache ({entry.File})");
            }

            if (dryRun)
            {
                return new StepSucceeded(step, $"would download {entry.Version} ({entry.File})");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var hash = await FileDownloader.DownloadAsync(
                http, entry.DownloadUrl!, path, algorithm, entry.Size, new ConsoleProgress(output), ct);
            if (expected is not null && !FileDownloader.HashEquals(hash, expected))
            {
                File.Delete(path);
                return new StepFailed(step, $"checksum mismatch for {entry.File}: expected {expected}, got {hash}");
            }

            if (algorithm == HashAlgorithmName.SHA512)
            {
                entry.Sha512 = hash;
            }
            else
            {
                entry.Sha256 = hash;
            }

            entry.Size = new FileInfo(path).Length;
            entry.Added = DateTimeOffset.Now;
            Put(entry);

            return new StepSucceeded(step, $"{entry.Version}: {entry.File} ({entry.Size / 1_048_576.0:F0} MB)");
        }

        /// <summary>Records the entry (replacing the same item) and saves the manifest, so an interrupted run keeps what it got.</summary>
        public void Put(InstallCacheEntry entry)
        {
            Manifest.Entries.RemoveAll(e => e.Kind == entry.Kind && e.Rid == entry.Rid &&
                                            string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase) &&
                                            string.Equals(e.Version, entry.Version, StringComparison.OrdinalIgnoreCase));
            Manifest.Entries.Add(entry);
            Manifest.Entries.Sort((a, b) => (a.Kind, a.Id, a.Rid ?? "", a.Version).CompareTo((b.Kind, b.Id, b.Rid ?? "", b.Version)));
            AtomicFile.WriteAllText(
                Path.Combine(dir, InstallCacheReader.ManifestName),
                System.Text.Json.JsonSerializer.Serialize(Manifest, InstallCacheJsonContext.Default.InstallCacheManifest));
        }

        /// <summary>
        /// A Node.js to run npm with: the managed one, else the one this run put into the cache for
        /// this computer's platform (extracted into a temporary directory).
        /// </summary>
        public async Task<NodeToolchain?> NodeAsync(IPlatformIntegration platform, NpmGlobalPackages npm)
        {
            if (_nodeLookedUp)
            {
                return _node;
            }

            _nodeLookedUp = true;
            _node = NodeToolchain.FindManaged(platform);
            if (_node is not null || dryRun)
            {
                return _node;
            }

            var cached = Manifest.Entries
                .Where(e => e.Kind == InstallCacheKinds.Ide && e.Id == IdeProductInfo.Slug(IdeProduct.NodeJs) && e.Rid == platform.CurrentRid)
                .OrderByDescending(e => e.Version, VersionComparer.Instance)
                .Select(e => InstallCacheReader.ResolveFile(dir, e.File))
                .FirstOrDefault(p => p is not null && File.Exists(p));
            if (cached is null)
            {
                return null;
            }

            _extractedNode = Path.Combine(platform.CacheDir, $"node-for-npm-{Guid.NewGuid():N}");
            await ArchiveExtractor.ExtractAsync(cached, _extractedNode, null, ct);
            var root = IdeInstaller.ResolveIdeRoot(_extractedNode, IdeProduct.NodeJs);
            var nodeExe = Path.Combine(root, IdeProductInfo.RootMarker(IdeProduct.NodeJs));
            var npmCli = OperatingSystem.IsWindows()
                ? Path.Combine(root, "node_modules", "npm", "bin", "npm-cli.js")
                : Path.Combine(root, "lib", "node_modules", "npm", "bin", "npm-cli.js");
            _node = File.Exists(nodeExe) && File.Exists(npmCli) ? new NodeToolchain(nodeExe, npmCli) : null;

            return _node;
        }

        public void Cleanup()
        {
            if (_extractedNode is not null)
            {
                DirectoryTree.TryDelete(_extractedNode);
            }
        }
    }
}
