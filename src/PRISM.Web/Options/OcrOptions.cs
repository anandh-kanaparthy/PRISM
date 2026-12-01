namespace PRISM.Web.Options;

public class OcrOptions
{
    public const string SectionName = "Ocr";

    public bool Enabled { get; set; } = true;

    public string? TesseractExecutablePath { get; set; }

    public string? TessdataPath { get; set; }

    public string Language { get; set; } = "eng";

    public int TimeoutSeconds { get; set; } = 30;
}
