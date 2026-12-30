using FocusSearch.Core.Models;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 网页搜索兜底（FR-13）。固定出现在结果列表底部，回车用默认浏览器打开。
/// </summary>
public sealed class WebSearchProvider : ISearchProvider
{
    public string Name => "网页搜索";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Apps or BrowseMode.Files or BrowseMode.Clipboard or BrowseMode.Actions)
        {
            return false;
        }

        // 算式与换算不该跳网页
        return query.Intent == QueryIntent.Keyword;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        var url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(query.Keyword);

        return new[]
        {
            new SearchResult
            {
                Kind = ResultKind.Web,
                Title = $"在浏览器中搜索「{query.Keyword}」",
                Subtitle = "回车用默认浏览器打开",
                Path = url,
                ActionId = "web.search",
                ActionArg = url,
                Score = 1, // 恒定垫底
                Source = Name
            }
        };
    }
}
