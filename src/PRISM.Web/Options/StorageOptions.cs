namespace PRISM.Web.Options;

public class StorageOptions
{
    public const string SectionName = "Storage";

    public string UploadDirectory { get; set; } = "App_Data/Uploads";

    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024; // 10 MB default
}
