using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsManager.Core.Pi;

namespace DevToolsManager.App.ViewModels;

/// <summary>
/// Shows and edits pi's default model (an OpenAI-compatible chat-completions endpoint). The API
/// key is entered separately, so a scripted setup can prepare base URL and model and users only
/// paste their key here.
/// </summary>
public sealed partial class PiConfigViewModel : ViewModelBase
{
    private readonly string _agentDir = PiConfigWriter.DefaultAgentDir();

    // The saved custom provider the key belongs to — not the (possibly edited, unsaved) form value.
    private string? _configuredProviderId;

    [ObservableProperty]
    private string _currentSummary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissingKeyWarning))]
    private bool _hasApiKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissingKeyWarning))]
    private bool _isConfigured;

    [ObservableProperty]
    private string _apiKeyStatus = "";

    [ObservableProperty]
    private string _providerId = PiModelConfig.DefaultProviderId;

    [ObservableProperty]
    private string _baseUrl = "";

    [ObservableProperty]
    private string _modelId = "";

    [ObservableProperty]
    private string _apiKey = "";

    [ObservableProperty]
    private string _statusMessage = "";

    public string AgentDir => _agentDir;

    public bool ShowMissingKeyWarning => IsConfigured && !HasApiKey;

    public void Reload()
    {
        var current = PiConfigWriter.ReadCurrent(_agentDir);
        IsConfigured = current.IsCustomProvider && current.ModelId is not null;
        _configuredProviderId = current.IsCustomProvider ? current.ProviderId : null;
        HasApiKey = current.HasApiKey;
        CurrentSummary = IsConfigured
            ? $"{current.ModelId} via provider '{current.ProviderId}' at {current.BaseUrl ?? "(no base URL)"} ({current.Api ?? "api not set"})"
            : "No default model configured yet.";
        ApiKeyStatus = current.HasApiKey ? $"set ({current.MaskedApiKey})" : "not set";

        // A built-in default provider (e.g. "anthropic") is shown above but never prefilled:
        // saving would overwrite pi's built-in provider with an OpenAI-compatible entry.
        ProviderId = _configuredProviderId ?? PiModelConfig.DefaultProviderId;
        BaseUrl = _configuredProviderId is null ? "" : current.BaseUrl ?? "";
        ModelId = _configuredProviderId is null ? "" : current.ModelId ?? "";
    }

    [RelayCommand]
    private async Task SaveModelAsync()
    {
        var config = new PiModelConfig(ProviderId.Trim(), BaseUrl.Trim(), null, ModelId.Trim());
        if (config.Validate() is { } error)
        {
            StatusMessage = error;
            return;
        }

        try
        {
            await PiConfigWriter.WriteAsync(config, _agentDir, true);
            Reload();
            StatusMessage = HasApiKey ? "Saved." : "Saved. Now enter the API key below.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SaveApiKeyAsync()
    {
        if (PiModelConfig.ValidateApiKey(ApiKey) is { } error)
        {
            StatusMessage = error;
            return;
        }

        try
        {
            if (_configuredProviderId is { } providerId)
            {
                await PiConfigWriter.SetApiKeyAsync(_agentDir, providerId, ApiKey);
            }
            else
            {
                // Nothing saved yet: store the whole form including the key.
                var config = new PiModelConfig(ProviderId.Trim(), BaseUrl.Trim(), ApiKey, ModelId.Trim());
                if (config.Validate() is { } configError)
                {
                    StatusMessage = $"Fill in base URL and model first: {configError}";
                    return;
                }

                await PiConfigWriter.WriteAsync(config, _agentDir, true);
            }

            ApiKey = "";
            Reload();
            StatusMessage = "API key saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }
}
