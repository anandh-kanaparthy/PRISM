using System.ComponentModel.DataAnnotations;

namespace PRISM.Web.Models;

public class Document
{
    public int Id { get; set; }

    [Required]
    [MaxLength(260)]
    public string OriginalFileName { get; set; } = string.Empty;

    [Required]
    [MaxLength(120)]
    public string StoredFileName { get; set; } = string.Empty;

    [Required]
    [MaxLength(16)]
    public string FileExtension { get; set; } = string.Empty;

    [Required]
    [MaxLength(128)]
    public string ContentType { get; set; } = string.Empty;

    public long FileSize { get; set; }

    [Required]
    [MaxLength(500)]
    public string StoragePath { get; set; } = string.Empty;

    public string ExtractedText { get; set; } = string.Empty;

    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Pending;

    [MaxLength(1000)]
    public string ProcessingMessage { get; set; } = string.Empty;

    public int? PageCount { get; set; }

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;

    public ICollection<DocumentChunk> Chunks { get; set; } = new List<DocumentChunk>();
}
