using Microsoft.EntityFrameworkCore;
using PRISM.Web.Data;
using PRISM.Web.Models;

namespace PRISM.Web.Services.Search;

public record SearchHistoryItemDto(int Id, string Query, int ResultCount, DateTime SearchedAt);

public interface ISearchHistoryService
{
    Task RecordSearchAsync(string query, int resultCount, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SearchHistoryItemDto>> GetRecentSearchesAsync(int count = 5, CancellationToken cancellationToken = default);
}

public class SearchHistoryService : ISearchHistoryService
{
    private readonly PrismDbContext _db;

    public SearchHistoryService(PrismDbContext db)
    {
        _db = db;
    }

    public async Task RecordSearchAsync(string query, int resultCount, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        var normalized = query.Trim();
        if (normalized.Length > 300)
        {
            normalized = normalized[..300];
        }

        // Avoid recording identical immediate consecutive searches
        var latest = await _db.SearchHistories
            .OrderByDescending(s => s.SearchedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (latest is not null &&
            string.Equals(latest.Query, normalized, StringComparison.OrdinalIgnoreCase) &&
            (DateTime.UtcNow - latest.SearchedAt).TotalMinutes < 5)
        {
            latest.ResultCount = resultCount;
            latest.SearchedAt = DateTime.UtcNow;
        }
        else
        {
            _db.SearchHistories.Add(new SearchHistory
            {
                Query = normalized,
                ResultCount = resultCount,
                SearchedAt = DateTime.UtcNow
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchHistoryItemDto>> GetRecentSearchesAsync(int count = 5, CancellationToken cancellationToken = default)
    {
        return await _db.SearchHistories
            .AsNoTracking()
            .OrderByDescending(s => s.SearchedAt)
            .Take(Math.Clamp(count, 1, 20))
            .Select(s => new SearchHistoryItemDto(s.Id, s.Query, s.ResultCount, s.SearchedAt))
            .ToListAsync(cancellationToken);
    }
}
