using System.Text.Json.Nodes;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Tests.TestSupport;

namespace DevToolsManager.Core.Tests;

public sealed class PiConfigWriterTests
{
    [Fact]
    public async Task Write_WithoutKey_ThenSetKey_ProducesPiModelsJson()
    {
        using var temp = new TempDir();
        var ct = TestContext.Current.CancellationToken;

        await PiConfigWriter.WriteAsync(
            new PiModelConfig("custom", "https://llm.example.com/v1", null, "my-model"), temp.Path, true, ct);

        var before = PiConfigWriter.ReadCurrent(temp.Path);
        Assert.Equal("custom", before.ProviderId);
        Assert.Equal("my-model", before.ModelId);
        Assert.Equal("https://llm.example.com/v1", before.BaseUrl);
        Assert.False(before.HasApiKey);

        await PiConfigWriter.SetApiKeyAsync(temp.Path, "custom", "sk-example-123456", ct);

        var models = JsonNode.Parse(await File.ReadAllTextAsync(temp.Combine("models.json"), ct))!;
        var provider = models["providers"]!["custom"]!;
        Assert.Equal("openai-completions", (string?)provider["api"]);
        Assert.Equal("sk-example-123456", (string?)provider["apiKey"]);
        Assert.Equal("my-model", (string?)provider["models"]![0]!["id"]);

        var after = PiConfigWriter.ReadCurrent(temp.Path);
        Assert.True(after.HasApiKey);
        Assert.DoesNotContain("example-12", after.MaskedApiKey);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(temp.Combine("models.json")));
        }
    }

    [Fact]
    public async Task Write_WithoutKey_KeepsExistingKeyAndOtherContent()
    {
        using var temp = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(temp.Combine("models.json"), """
            { "providers": {
                "ollama": { "baseUrl": "http://localhost:11434/v1", "api": "openai-completions", "apiKey": "ollama", "models": [ { "id": "llama" } ] },
                "custom": { "baseUrl": "https://old.example/v1", "apiKey": "sk-keep", "models": [ { "id": "old" } ] }
            } }
            """, ct);
        await File.WriteAllTextAsync(temp.Combine("settings.json"), """{ "theme": "dark" }""", ct);

        await PiConfigWriter.WriteAsync(
            new PiModelConfig("custom", "https://new.example/v1", null, "new"), temp.Path, true, ct);

        var models = JsonNode.Parse(await File.ReadAllTextAsync(temp.Combine("models.json"), ct))!;
        Assert.Equal("ollama", (string?)models["providers"]!["ollama"]!["apiKey"]);
        Assert.Equal("sk-keep", (string?)models["providers"]!["custom"]!["apiKey"]);
        Assert.Equal("https://new.example/v1", (string?)models["providers"]!["custom"]!["baseUrl"]);
        Assert.Equal(2, models["providers"]!["custom"]!["models"]!.AsArray().Count);

        var settings = JsonNode.Parse(await File.ReadAllTextAsync(temp.Combine("settings.json"), ct))!;
        Assert.Equal("dark", (string?)settings["theme"]);
        Assert.Equal("new", (string?)settings["defaultModel"]);
    }

    [Fact]
    public async Task Write_RefusesToOverwriteInvalidJson()
    {
        using var temp = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(temp.Combine("models.json"), "{ hand-edited, broken", ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => PiConfigWriter.WriteAsync(
            new PiModelConfig("custom", "https://llm.example.com/v1", null, "m"), temp.Path, true, ct));
        Assert.Equal("{ hand-edited, broken", await File.ReadAllTextAsync(temp.Combine("models.json"), ct));
    }

    [Fact]
    public async Task SetApiKey_RequiresExistingProvider()
    {
        using var temp = new TempDir();

        await Assert.ThrowsAsync<InvalidOperationException>(() => PiConfigWriter.SetApiKeyAsync(
            temp.Path, "custom", "sk-example", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("bad id", "https://x.example/v1", "m")]
    [InlineData("custom", "ftp://x.example", "m")]
    [InlineData("custom", "https://x.example/v1", " ")]
    public void Validate_RejectsInvalidConfig(string provider, string baseUrl, string model) =>
        Assert.NotNull(new PiModelConfig(provider, baseUrl, null, model).Validate());
}
