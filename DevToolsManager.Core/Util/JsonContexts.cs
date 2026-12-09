using System.Text.Json.Serialization;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Setup;

namespace DevToolsManager.Core.Util;

// Source-generated (reflection-free) JSON metadata, required for trimmed / Native AOT builds,
// where reflection-based System.Text.Json is disabled.

/// <summary>Vendor catalog responses.</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ReleasesIndex))]
[JsonSerializable(typeof(ChannelReleases))]
[JsonSerializable(typeof(Dictionary<string, List<JetBrainsReleaseDto>>))]
[JsonSerializable(typeof(List<NodeCatalogClient.NodeIndexEntryDto>))]
[JsonSerializable(typeof(VsCodeCatalogClient.VsCodeBuildDto))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;

/// <summary>Files this tool writes itself (<c>state.json</c>, <c>setup-history.json</c>).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppState))]
[JsonSerializable(typeof(List<SetupRunRecord>))]
internal sealed partial class StorageJsonContext : JsonSerializerContext;

/// <summary><c>manifest.json</c> of an install cache; camelCase and indented, as people may read it.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InstallCacheManifest))]
internal sealed partial class InstallCacheJsonContext : JsonSerializerContext;
