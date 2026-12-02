using System.ComponentModel.DataAnnotations;

namespace PRISM.Web.Models;

public class SearchHistory
{
    public int Id { get; set; }

    [Required]
    [MaxLength(300)]
    public string Query { get; set; } = string.Empty;

    public int ResultCount { get; set; }

    public DateTime SearchedAt { get; set; } = DateTime.UtcNow;
}
