using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PRISM.Web.Services.Search;

namespace PRISM.Web.Pages;

public class SearchModel : PageModel
{
    private readonly IKnowledgeSearchService _searchService;

    public SearchModel(IKnowledgeSearchService searchService)
    {
        _searchService = searchService;
    }

    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    public SearchResponse SearchResult { get; private set; } = new(string.Empty, 0, Array.Empty<SearchHit>());

    public bool HasQuery => !string.IsNullOrWhiteSpace(Q);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        SearchResult = await _searchService.SearchAsync(Q ?? string.Empty, maxResults: 25, cancellationToken);
    }
}
