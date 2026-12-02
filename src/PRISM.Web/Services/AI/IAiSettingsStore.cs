using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public record EffectiveProviderConfig(
    AiProviderKind Kind,
    string BaseUrl,
    string Model,
    string ApiKey,
    string KeySource,
    bool IsConfigured,
    string? DiagnosticMessage);

public record EffectiveAiSettings(
    string ActiveSelection,
    AiProviderKind? ResolvedProvider,
    EffectiveProviderConfig Groq,
    EffectiveProviderConfig Gemini,
    int TimeoutSeconds,
    int MaxRetries,
    int MaxContextPassages,
    int MaxContextCharacters);

public record AiSettingsUpdateRequest(
    string ActiveProvider,
    string? GroqModel,
    string? GroqApiKey,
    string? GeminiModel,
    string? GeminiApiKey);

public interface IAiSettingsStore
{
    EffectiveAiSettings GetEffectiveSettings();
    Task SaveSettingsAsync(AiSettingsUpdateRequest request, CancellationToken cancellationToken = default);
    Task ClearStoredApiKeyAsync(AiProviderKind provider, CancellationToken cancellationToken = default);
}

public class ProtectedAiSettingsStore : IAiSettingsStore
{
    private const string ProtectorPurpose = "PRISM.AiCredentials.v1";

    private readonly IDataProtector _protector;
    private readonly IOptionsMonitor<AiSettingsOptions> _aiOptions;
    private readonly IOptionsMonitor<AiProviderOptions> _legacyOptions;
    private readonly string _settingsFilePath;
    private readonly object _sync = new();

    private sealed class PersistedAiOverrides
    {
        public string? ActiveProvider { get; set; }
        public string? GroqModel { get; set; }
        public string? GroqApiKey { get; set; }
        public string? GeminiModel { get; set; }
        public string? GeminiApiKey { get; set; }
    }

    public ProtectedAiSettingsStore(
        IDataProtectionProvider dataProtectionProvider,
        IOptionsMonitor<AiSettingsOptions> aiOptions,
        IOptionsMonitor<AiProviderOptions> legacyOptions,
        IWebHostEnvironment environment)
    {
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        _aiOptions = aiOptions;
        _legacyOptions = legacyOptions;

        var dataDir = Path.Combine(environment.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dataDir);
        _settingsFilePath = Path.Combine(dataDir, "ai-settings.protected.json");
    }

    public EffectiveAiSettings GetEffectiveSettings()
    {
        var overrides = ReadProtectedOverrides();
        var options = _aiOptions.CurrentValue;
        var legacy = _legacyOptions.CurrentValue;

        var activeSelection = NormalizeActiveSelection(
            !string.IsNullOrWhiteSpace(overrides.ActiveProvider)
                ? overrides.ActiveProvider
                : options.ActiveProvider);

        var groq = ResolveGroqConfig(options.Groq, legacy, overrides);
        var gemini = ResolveGeminiConfig(options.Gemini, legacy, overrides);

        AiProviderKind? resolved = activeSelection switch
        {
            "Groq" => groq.IsConfigured ? AiProviderKind.Groq : null,
            "Gemini" => gemini.IsConfigured ? AiProviderKind.Gemini : null,
            _ => gemini.IsConfigured
                ? AiProviderKind.Gemini
                : (groq.IsConfigured ? AiProviderKind.Groq : null)
        };

        return new EffectiveAiSettings(
            activeSelection,
            resolved,
            groq,
            gemini,
            Math.Clamp(options.TimeoutSeconds, 5, 120),
            Math.Clamp(options.MaxRetries, 0, 3),
            Math.Clamp(options.MaxContextPassages, 1, 10),
            Math.Clamp(options.MaxContextCharacters, 2000, 30000));
    }

    public Task SaveSettingsAsync(AiSettingsUpdateRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            var current = ReadProtectedOverrides();
            current.ActiveProvider = NormalizeActiveSelection(request.ActiveProvider);

            if (!string.IsNullOrWhiteSpace(request.GroqModel))
            {
                current.GroqModel = request.GroqModel.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.GroqApiKey))
            {
                current.GroqApiKey = request.GroqApiKey.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.GeminiModel))
            {
                current.GeminiModel = request.GeminiModel.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.GeminiApiKey))
            {
                current.GeminiApiKey = request.GeminiApiKey.Trim();
            }

            WriteProtectedOverrides(current);
        }

        return Task.CompletedTask;
    }

    public Task ClearStoredApiKeyAsync(AiProviderKind provider, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            var current = ReadProtectedOverrides();
            if (provider == AiProviderKind.Groq)
            {
                current.GroqApiKey = null;
            }
            else
            {
                current.GeminiApiKey = null;
            }

            WriteProtectedOverrides(current);
        }

        return Task.CompletedTask;
    }

    private EffectiveProviderConfig ResolveGroqConfig(
        ProviderEndpointOptions configured,
        AiProviderOptions legacy,
        PersistedAiOverrides overrides)
    {
        var baseUrl = string.IsNullOrWhiteSpace(configured.BaseUrl)
            ? "https://api.groq.com/openai/v1/chat/completions"
            : configured.BaseUrl.Trim();
        var model = !string.IsNullOrWhiteSpace(overrides.GroqModel)
            ? overrides.GroqModel.Trim()
            : (string.IsNullOrWhiteSpace(configured.Model) ? "llama-3.3-70b-versatile" : configured.Model.Trim());

        var (apiKey, keySource) = ResolveSecret(
            overrides.GroqApiKey,
            configured.ApiKey,
            new[] { "GROQ_API_KEY" },
            legacy.Enabled && !string.IsNullOrWhiteSpace(legacy.BaseUrl) && legacy.BaseUrl.Contains("groq", StringComparison.OrdinalIgnoreCase)
                ? legacy.ApiKey
                : null);

        var diagnostic = ValidateEndpoint(baseUrl, model, apiKey);
        return new EffectiveProviderConfig(
            AiProviderKind.Groq,
            baseUrl,
            model,
            apiKey,
            keySource,
            diagnostic is null,
            diagnostic);
    }

    private EffectiveProviderConfig ResolveGeminiConfig(
        ProviderEndpointOptions configured,
        AiProviderOptions legacy,
        PersistedAiOverrides overrides)
    {
        var baseUrl = string.IsNullOrWhiteSpace(configured.BaseUrl)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : configured.BaseUrl.Trim();
        var model = !string.IsNullOrWhiteSpace(overrides.GeminiModel)
            ? overrides.GeminiModel.Trim()
            : (string.IsNullOrWhiteSpace(configured.Model) ? "gemini-2.5-flash" : configured.Model.Trim());

        var (apiKey, keySource) = ResolveSecret(
            overrides.GeminiApiKey,
            configured.ApiKey,
            new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY" },
            legacy.Enabled && !string.IsNullOrWhiteSpace(legacy.BaseUrl) && legacy.BaseUrl.Contains("generativelanguage", StringComparison.OrdinalIgnoreCase)
                ? legacy.ApiKey
                : null);

        var diagnostic = ValidateEndpoint(baseUrl, model, apiKey);
        return new EffectiveProviderConfig(
            AiProviderKind.Gemini,
            baseUrl,
            model,
            apiKey,
            keySource,
            diagnostic is null,
            diagnostic);
    }

    private static (string Key, string Source) ResolveSecret(
        string? protectedOverride,
        string? configValue,
        string[] envVarNames,
        string? legacyValue)
    {
        if (!string.IsNullOrWhiteSpace(protectedOverride) && !IsPlaceholder(protectedOverride))
        {
            return (protectedOverride.Trim(), "Encrypted Local Store");
        }

        if (!string.IsNullOrWhiteSpace(configValue) && !IsPlaceholder(configValue))
        {
            return (configValue.Trim(), "App Configuration / User Secrets");
        }

        foreach (var envName in envVarNames)
        {
            var envVal = Environment.GetEnvironmentVariable(envName)
                ?? Environment.GetEnvironmentVariable(envName, EnvironmentVariableTarget.User)
                ?? Environment.GetEnvironmentVariable(envName, EnvironmentVariableTarget.Machine);
            if (!string.IsNullOrWhiteSpace(envVal) && !IsPlaceholder(envVal))
            {
                return (envVal.Trim(), $"Environment ({envName})");
            }
        }

        if (!string.IsNullOrWhiteSpace(legacyValue) && !IsPlaceholder(legacyValue))
        {
            return (legacyValue.Trim(), "Legacy AiProvider Config");
        }

        return (string.Empty, "Not configured");
    }

    private static string? ValidateEndpoint(string baseUrl, string model, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return "API key is not configured.";
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            return "Model identifier is not configured.";
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return "Endpoint URL must be a valid HTTP or HTTPS URI.";
        }

        return null;
    }

    private static bool IsPlaceholder(string value)
    {
        var trimmed = value.Trim();
        return trimmed.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("REPLACE_ME", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeActiveSelection(string? selection)
    {
        if (string.Equals(selection, "Groq", StringComparison.OrdinalIgnoreCase))
        {
            return "Groq";
        }

        if (string.Equals(selection, "Gemini", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini";
        }

        return "Auto";
    }

    private PersistedAiOverrides ReadProtectedOverrides()
    {
        lock (_sync)
        {
            if (!File.Exists(_settingsFilePath))
            {
                return new PersistedAiOverrides();
            }

            try
            {
                var protectedPayload = File.ReadAllText(_settingsFilePath);
                if (string.IsNullOrWhiteSpace(protectedPayload))
                {
                    return new PersistedAiOverrides();
                }

                var json = _protector.Unprotect(protectedPayload);
                return JsonSerializer.Deserialize<PersistedAiOverrides>(json) ?? new PersistedAiOverrides();
            }
            catch
            {
                return new PersistedAiOverrides();
            }
        }
    }

    private void WriteProtectedOverrides(PersistedAiOverrides overrides)
    {
        var json = JsonSerializer.Serialize(overrides);
        var protectedPayload = _protector.Protect(json);
        File.WriteAllText(_settingsFilePath, protectedPayload);
    }
}
