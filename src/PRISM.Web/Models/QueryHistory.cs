using System.ComponentModel.DataAnnotations;

namespace PRISM.Web.Models;

public class QueryHistory
{
    public int Id { get; set; }

    [Required]
    [MaxLength(2000)]
    public string Question { get; set; } = string.Empty;

    [Required]
    public string Answer { get; set; } = string.Empty;

    public AnswerMode AnswerMode { get; set; } = AnswerMode.RetrievalOnly;

    [MaxLength(120)]
    public string? ModelUsed { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<QuerySource> Sources { get; set; } = new List<QuerySource>();
}
