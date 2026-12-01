namespace PRISM.Web.Models;

public class QuerySource
{
    public int Id { get; set; }

    public int QueryHistoryId { get; set; }

    public QueryHistory QueryHistory { get; set; } = null!;

    public int DocumentChunkId { get; set; }

    public DocumentChunk DocumentChunk { get; set; } = null!;

    public double RelevanceScore { get; set; }

    public int Rank { get; set; }
}
