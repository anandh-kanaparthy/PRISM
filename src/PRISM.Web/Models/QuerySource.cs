using System.ComponentModel.DataAnnotations;

namespace PRISM.Web.Models;

public class QuerySource
{
    public int Id { get; set; }

    public int QueryHistoryId { get; set; }

    public QueryHistory QueryHistory { get; set; } = null!;

    public int? DocumentChunkId { get; set; }

    public DocumentChunk? DocumentChunk { get; set; }

    public double RelevanceScore { get; set; }

    public int Rank { get; set; }

    public int DocumentIdSnapshot { get; set; }

    [Required]
    [MaxLength(260)]
    public string DocumentNameSnapshot { get; set; } = string.Empty;

    public int ChunkIndexSnapshot { get; set; }

    public int? PageNumberSnapshot { get; set; }

    [Required]
    [MaxLength(1000)]
    public string ExcerptSnapshot { get; set; } = string.Empty;
}
