using System.Collections.ObjectModel;
using AITranslate.Core.Models;
using AITranslate.LLM.Registry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class ProviderItemViewModel : ObservableObject
{
    private readonly Action<ProviderItemViewModel, bool>? _onEnabledToggled;
    private readonly Action<ProviderItemViewModel, bool>? _onPrimaryVlmToggled;
    private bool _suppressCallbacks;

    public ProviderItemViewModel(
        ProviderConfig config,
        bool isPrimaryVlm = false,
        Action<ProviderItemViewModel, bool>? onEnabledToggled = null,
        Action<ProviderItemViewModel, bool>? onPrimaryVlmToggled = null)
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
        _onEnabledToggled = onEnabledToggled;
        _onPrimaryVlmToggled = onPrimaryVlmToggled;

        _displayName = config.DisplayName;
        _protocol = config.Protocol;
        _baseUrl = config.BaseUrl;
        _apiKey = config.ApiKey;
        _model = config.Model;
        _isEnabled = config.IsEnabled;
        _sortOrder = config.SortOrder;
        _supportsVision = config.SupportsVision;
        _isPrimaryVlm = isPrimaryVlm;
        _temperature = config.Temperature;
        _sendTemperature = config.SendTemperature;
        _extraBodyJson = config.ExtraBodyJson ?? string.Empty;

        AvailableModels = new ObservableCollection<string>(
            config.AvailableModels.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(config.Model) &&
            !AvailableModels.Contains(config.Model, StringComparer.OrdinalIgnoreCase))
        {
            AvailableModels.Insert(0, config.Model);
        }
    }

    public ProviderConfig Config { get; }

    public string Id => Config.Id;

    public string PresetId => Config.PresetId;

    public bool IsCustom => string.Equals(Config.PresetId, BuiltInProviderRegistry.CustomPresetId, StringComparison.OrdinalIgnoreCase);

    public ObservableCollection<string> AvailableModels { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrandBadgeText))]
    private string _displayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtocolBadge))]
    [NotifyPropertyChangedFor(nameof(IsApiKeyRequired))]
    private LlmProtocolKind _protocol;

    [ObservableProperty]
    private string _baseUrl;

    [ObservableProperty]
    private string _apiKey;

    [ObservableProperty]
    private string _model;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private int _sortOrder;

    [ObservableProperty]
    private bool _supportsVision;

    [ObservableProperty]
    private bool _isPrimaryVlm;

    [ObservableProperty]
    private double _temperature;

    [ObservableProperty]
    private bool _sendTemperature;

    [ObservableProperty]
    private string _extraBodyJson;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyPasswordChar))]
    private bool _isApiKeyVisible;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    public char ApiKeyPasswordChar => IsApiKeyVisible ? '\0' : '\u2022';

    public bool IsApiKeyRequired => Protocol != LlmProtocolKind.Ollama;

    public string ProtocolBadge => Protocol switch
    {
        LlmProtocolKind.OpenAICompatible => "OpenAI",
        LlmProtocolKind.GeminiNative => "Gemini",
        LlmProtocolKind.ClaudeNative => "Claude",
        LlmProtocolKind.Ollama => "Ollama",
        _ => Protocol.ToString()
    };

    public string BrandBadgeText => ComputeBrandBadge(PresetId, DisplayName);

    [RelayCommand]
    private void ToggleApiKeyVisibility()
    {
        IsApiKeyVisible = !IsApiKeyVisible;
    }

    internal void SetPrimaryVlmSilent(bool value)
    {
        _suppressCallbacks = true;
        try
        {
            IsPrimaryVlm = value;
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }

    internal void UpdateSortOrder(int sortOrder, int totalCount)
    {
        SortOrder = sortOrder;
        CanMoveUp = sortOrder > 0;
        CanMoveDown = sortOrder >= 0 && sortOrder < totalCount - 1;
    }

    internal void ReplaceAvailableModels(IEnumerable<string> models)
    {
        var unique = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in models)
        {
            var trimmed = raw?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
            {
                unique.Add(trimmed);
            }
        }

        if (!string.IsNullOrWhiteSpace(Model) && seen.Add(Model.Trim()))
        {
            unique.Insert(0, Model.Trim());
        }

        AvailableModels.Clear();
        Config.AvailableModels.Clear();

        foreach (var item in unique)
        {
            AvailableModels.Add(item);
            Config.AvailableModels.Add(item);
        }

        if (string.IsNullOrWhiteSpace(Model) && unique.Count > 0)
        {
            Model = unique[0];
        }
    }

    partial void OnDisplayNameChanged(string value)
    {
        Config.DisplayName = value ?? string.Empty;
    }

    partial void OnProtocolChanged(LlmProtocolKind value)
    {
        Config.Protocol = value;
    }

    partial void OnBaseUrlChanged(string value)
    {
        Config.BaseUrl = value?.Trim() ?? string.Empty;
    }

    partial void OnApiKeyChanged(string value)
    {
        Config.ApiKey = value ?? string.Empty;
    }

    partial void OnModelChanged(string value)
    {
        Config.Model = value?.Trim() ?? string.Empty;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        Config.IsEnabled = value;
        if (!_suppressCallbacks)
        {
            _onEnabledToggled?.Invoke(this, value);
        }
    }

    partial void OnSortOrderChanged(int value)
    {
        Config.SortOrder = value;
    }

    partial void OnSupportsVisionChanged(bool value)
    {
        Config.SupportsVision = value;
    }

    partial void OnIsPrimaryVlmChanged(bool value)
    {
        if (!_suppressCallbacks)
        {
            _onPrimaryVlmToggled?.Invoke(this, value);
        }
    }

    partial void OnTemperatureChanged(double value)
    {
        Config.Temperature = value;
    }

    partial void OnSendTemperatureChanged(bool value)
    {
        Config.SendTemperature = value;
    }

    partial void OnExtraBodyJsonChanged(string value)
    {
        Config.ExtraBodyJson = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string ComputeBrandBadge(string presetId, string displayName)
    {
        return presetId.ToLowerInvariant() switch
        {
            "deepseek" => "DS",
            "gemini" => "Ge",
            "claude" => "Cl",
            "openai" => "OA",
            "qwen" => "Qw",
            "doubao" => "Db",
            "siliconflow" => "SF",
            "openrouter" => "OR",
            "groq" => "Gq",
            "glm" => "GL",
            "ollama" => "Ol",
            _ => BuildMonogram(displayName)
        };
    }

    private static string BuildMonogram(string displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "AI";
        }

        return trimmed.Length == 1
            ? trimmed.ToUpperInvariant()
            : trimmed[..2].ToUpperInvariant();
    }
}
