using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Services.Search;

namespace PRISM.Web.Pages;

public class SearchModel : PageModel
{
    private readonly IKnowledgeSearchService _searchService;
    private readonly ISearchHistoryService _searchHistoryService;

    public SearchModel(
        IKnowledgeSearchService searchService,
        ISearchHistoryService searchHistoryService)
    {
        _searchService = searchService;
        _searchHistoryService = searchHistoryService;
    }

    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Type { get; set; }

    public SearchResponse SearchResult { get; private set; } = new(string.Empty, 0, Array.Empty<SearchHit>());
    public IReadOnlyList<SearchHistoryItemDto> RecentSearches { get; private set; } = Array.Empty<SearchHistoryItemDto>();

    public bool HasQuery => !string.IsNullOrWhiteSpace(Q);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        SearchResult = await _searchService.SearchAsync(
            Q ?? string.Empty,
            maxResults: 25,
            cancellationToken: cancellationToken,
            fileExtensionFilter: Type);

        if (HasQuery)
        {
            await _searchHistoryService.RecordSearchAsync(Q!, SearchResult.Hits.Count, cancellationToken);
        }

        RecentSearches = await _searchHistoryService.GetRecentSearchesAsync(6, cancellationToken);
    }
}
