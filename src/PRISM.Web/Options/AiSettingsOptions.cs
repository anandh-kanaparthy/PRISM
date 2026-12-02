namespace PRISM.Web.Options;

public enum AiProviderKind
{
    Groq = 0,
    Gemini = 1
}

public class ProviderEndpointOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
}

public class AiSettingsOptions
{
    public const string SectionName = "Ai";

    /// <summary>
    /// "Auto", "Groq", or "Gemini".
    /// </summary>
    public string ActiveProvider { get; set; } = "Auto";

    public int TimeoutSeconds { get; set; } = 30;

    public int MaxRetries { get; set; } = 2;

    public int MaxContextPassages { get; set; } = 6;

    public int MaxContextCharacters { get; set; } = 14000;

    public ProviderEndpointOptions Groq { get; set; } = new()
    {
        BaseUrl = "https://api.groq.com/openai/v1/chat/completions",
        Model = "llama-3.3-70b-versatile"
    };

    public ProviderEndpointOptions Gemini { get; set; } = new()
    {
        BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
        Model = "gemini-2.5-flash"
    };
}
