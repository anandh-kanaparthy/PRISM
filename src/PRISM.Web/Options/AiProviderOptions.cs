namespace PRISM.Web.Options;

public class AiProviderOptions
{
    public const string SectionName = "AiProvider";

    public bool Enabled { get; set; } = true;

    public string? BaseUrl { get; set; }

    public string? Model { get; set; }

    public string? ApiKey { get; set; }

    public int TimeoutSeconds { get; set; } = 30;

    public int MaxContextPassages { get; set; } = 5;

    public int MaxContextCharacters { get; set; } = 12000;
}
