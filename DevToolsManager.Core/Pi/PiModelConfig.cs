using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Pi;

/// <summary>An OpenAI-compatible (chat completions) model for pi.</summary>
/// <param name="ProviderId">Key under <c>providers</c> in models.json (e.g. "custom").</param>
/// <param name="BaseUrl">API base URL, e.g. <c>https://llm.example.com/v1</c>.</param>
/// <param name="ApiKey">
/// API key, stored literally. <c>null</c> leaves an already configured key untouched (or the key
/// unset), so scripts can prepare everything else and users enter the key in the UI.
/// </param>
/// <param name="ModelId">Model id passed to the API.</param>
public sealed partial record PiModelConfig(string ProviderId, string BaseUrl, string? ApiKey, string ModelId)
{
    public const string DefaultProviderId = "custom";

    /// <summary>Keeps the API key out of the compiler-generated ToString (logs, debugger).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"ProviderId = {ProviderId}, BaseUrl = {BaseUrl}, ApiKey = {(ApiKey is null ? "(none)" : "***")}, ModelId = {ModelId}");

        return true;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex ProviderIdRegex();

    /// <summary>Returns an error message, or <c>null</c> when the configuration is usable.</summary>
    public string? Validate()
    {
        if (!ProviderIdRegex().IsMatch(ProviderId))
        {
            return $"Invalid provider id '{ProviderId}' (letters, digits, '-', '_', '.').";
        }

        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return $"Invalid base URL '{BaseUrl}' (expected http(s)://...).";
        }

        // The base URL is shown in the UI, printed and recorded in the setup history.
        if (uri.UserInfo.Length > 0)
        {
            return "The base URL must not contain credentials; use the API key instead.";
        }

        if (ApiKey is not null && ValidateApiKey(ApiKey) is { } keyError)
        {
            return keyError;
        }

        if (string.IsNullOrWhiteSpace(ModelId) || ModelId.Any(char.IsControl))
        {
            return "The model name must not be empty.";
        }

        return null;
    }

    public static string? ValidateApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Any(char.IsControl))
        {
            return "The API key must not be empty.";
        }

        // pi executes apiKey values starting with '!' as shell commands.
        return apiKey.StartsWith('!')
            ? "API keys starting with '!' are not supported (pi would run them as a shell command)."
            : null;
    }
}

/// <summary>What pi is currently configured to use by default (never includes the key itself).</summary>
/// <param name="IsCustomProvider">
/// The default provider has an entry in models.json. <c>false</c> for pi's built-in providers
/// (e.g. "anthropic"), which must not be overwritten with an OpenAI-compatible entry.
/// </param>
public sealed record PiCurrentConfig(
    string? ProviderId,
    string? ModelId,
    string? BaseUrl,
    string? Api,
    bool HasApiKey,
    string MaskedApiKey,
    bool IsCustomProvider);

/// <summary>
/// Writes pi's custom model configuration: the provider/model into <c>models.json</c> and,
/// optionally, the default model into <c>settings.json</c> — both in pi's agent dir
/// (<c>$PI_CODING_AGENT_DIR</c> or <c>~/.pi/agent</c>). Existing content (other providers,
/// other settings) is preserved.
/// </summary>
public static class PiConfigWriter
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static string DefaultAgentDir()
    {
        var env = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(env))
        {
            return env == "~" ? home : env.StartsWith("~/", StringComparison.Ordinal) ? home + env[1..] : env;
        }

        return Path.Combine(home, ".pi", "agent");
    }

    public static async Task WriteAsync(PiModelConfig config, string agentDir, bool setAsDefault, CancellationToken ct = default)
    {
        if (config.Validate() is { } error)
        {
            throw new ArgumentException(error, nameof(config));
        }

        EnsureAgentDir(agentDir);

        var modelsPath = Path.Combine(agentDir, "models.json");
        var models = await LoadObjectAsync(modelsPath, ct);
        var providers = models["providers"] as JsonObject ?? new JsonObject();
        models["providers"] = providers;

        var provider = providers[config.ProviderId] as JsonObject ?? new JsonObject();
        providers[config.ProviderId] = provider;
        provider["baseUrl"] = config.BaseUrl;
        provider["api"] = "openai-completions";
        if (config.ApiKey is not null)
        {
            provider["apiKey"] = config.ApiKey;
        }

        var modelList = provider["models"] as JsonArray ?? new JsonArray();
        provider["models"] = modelList;
        if (!modelList.OfType<JsonObject>().Any(m => (string?)m["id"] == config.ModelId))
        {
            // Cast: the JsonNode overload; Add<T>(T) would serialize via reflection (not trim-safe).
            modelList.Add((JsonNode)new JsonObject { ["id"] = config.ModelId });
        }

        await WriteSecretObjectAsync(modelsPath, models, ct); // contains the API key

        if (setAsDefault)
        {
            var settingsPath = Path.Combine(agentDir, "settings.json");
            var settings = await LoadObjectAsync(settingsPath, ct);
            settings["defaultProvider"] = config.ProviderId;
            settings["defaultModel"] = config.ModelId;
            await WriteObjectAsync(settingsPath, settings, ct);
        }
    }

    /// <summary>Sets only the API key of an existing provider entry in models.json.</summary>
    public static async Task SetApiKeyAsync(string agentDir, string providerId, string apiKey, CancellationToken ct = default)
    {
        if (PiModelConfig.ValidateApiKey(apiKey) is { } error)
        {
            throw new ArgumentException(error, nameof(apiKey));
        }

        var modelsPath = Path.Combine(agentDir, "models.json");
        var models = await LoadObjectAsync(modelsPath, ct);
        if (models["providers"]?[providerId] is not JsonObject provider)
        {
            throw new InvalidOperationException(
                $"pi has no provider '{providerId}' yet; save base URL and model first.");
        }

        provider["apiKey"] = apiKey;
        await WriteSecretObjectAsync(modelsPath, models, ct);
    }

    /// <summary>
    /// The default provider/model from settings.json plus that provider's entry from
    /// models.json. Returns an empty config when nothing is configured or files are unreadable.
    /// </summary>
    public static PiCurrentConfig ReadCurrent(string agentDir)
    {
        var empty = new PiCurrentConfig(null, null, null, null, false, "", false);
        try
        {
            var settingsPath = Path.Combine(agentDir, "settings.json");
            var settings = File.Exists(settingsPath) ? JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject : null;
            var providerId = (string?)settings?["defaultProvider"];
            var modelId = (string?)settings?["defaultModel"];
            if (providerId is null)
            {
                return empty with { ModelId = modelId };
            }

            var modelsPath = Path.Combine(agentDir, "models.json");
            var models = File.Exists(modelsPath) ? JsonNode.Parse(File.ReadAllText(modelsPath)) as JsonObject : null;
            var provider = models?["providers"]?[providerId] as JsonObject;
            var apiKey = (string?)provider?["apiKey"];

            return new PiCurrentConfig(
                providerId,
                modelId,
                (string?)provider?["baseUrl"],
                (string?)provider?["api"],
                !string.IsNullOrEmpty(apiKey),
                Mask(apiKey),
                provider is not null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException
                                       or UnauthorizedAccessException)
        {
            return empty;
        }
    }

    /// <summary>"provider/model (baseUrl)" of the default model, or <c>null</c>. Never the key.</summary>
    public static string? TryReadDefaultModel(string agentDir)
    {
        var current = ReadCurrent(agentDir);
        if (current.ProviderId is null || current.ModelId is null)
        {
            return null;
        }

        var text = current.BaseUrl is null
            ? $"{current.ProviderId}/{current.ModelId}"
            : $"{current.ProviderId}/{current.ModelId} ({current.BaseUrl})";

        return current.HasApiKey ? text : text + " — API key not set";
    }

    /// <summary>Short keys are fully hidden; long ones show a 3-char prefix and 4-char suffix.</summary>
    internal static string Mask(string? apiKey) => apiKey switch
    {
        null or "" => "",
        { Length: < 20 } => "••••••••",
        _ => $"{apiKey[..3]}…{apiKey[^4..]}",
    };

    private static async Task<JsonObject> LoadObjectAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return new JsonObject();
        }

        var text = await File.ReadAllTextAsync(path, ct);
        try
        {
            return JsonNode.Parse(text) as JsonObject
                   ?? throw new InvalidDataException($"{path} does not contain a JSON object.");
        }
        catch (JsonException ex)
        {
            // Never clobber a file the user may have hand-edited.
            throw new InvalidDataException($"{path} is not valid JSON ({ex.Message}); fix or remove it first.", ex);
        }
    }

    private static Task WriteObjectAsync(string path, JsonObject value, CancellationToken ct) =>
        AtomicFile.WriteAllTextAsync(path, value.ToJsonString(WriteOptions) + Environment.NewLine, ct);

    /// <summary>Owner-only (0600) from the moment the temp file is created — never briefly world-readable.</summary>
    private static Task WriteSecretObjectAsync(string path, JsonObject value, CancellationToken ct) =>
        AtomicFile.WriteAllTextAsync(
            path, value.ToJsonString(WriteOptions) + Environment.NewLine, ct,
            UnixFileMode.UserRead | UnixFileMode.UserWrite);

    /// <summary>A newly created agent dir is owner-only (0700); an existing one is left as the user set it.</summary>
    private static void EnsureAgentDir(string agentDir)
    {
        if (Directory.Exists(agentDir))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(agentDir);
        }
        else
        {
            Directory.CreateDirectory(agentDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
