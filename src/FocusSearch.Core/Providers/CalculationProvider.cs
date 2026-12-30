using FocusSearch.Core.Models;
using FocusSearch.Core.Search;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 计算与换算提供器（FR-14、FR-15、FR-16）。
/// 走本地求值，不查索引；回车复制结果。
/// </summary>
public sealed class CalculationProvider : ISearchProvider
{
    private readonly CurrencyConverter _currency;

    public CalculationProvider(CurrencyConverter currency) => _currency = currency;

    public string Name => "计算";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Apps or BrowseMode.Files or BrowseMode.Clipboard or BrowseMode.Actions)
        {
            return false;
        }

        return query.Intent is QueryIntent.Math or QueryIntent.UnitConversion or QueryIntent.Currency;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        var results = new List<SearchResult>();

        switch (query.Intent)
        {
            case QueryIntent.Math:
            {
                var value = MathEvaluator.TryEvaluate(query.Keyword);
                if (value is null) break;

                var text = MathEvaluator.Format(value.Value);
                results.Add(new SearchResult
                {
                    Kind = ResultKind.Calculation,
                    Title = text,
                    Subtitle = $"{query.Keyword} =",
                    ActionId = "clip.copy",
                    ActionArg = text,
                    Score = 200, // 计算结果置顶
                    IsBestMatch = true,
                    Source = Name,
                    Metadata = new[] { ("算式", query.Keyword), ("结果", text) },
                    QuickActions = new[]
                    {
                        new QuickAction { Label = "复制结果", ActionId = "clip.copy", ActionArg = text }
                    }
                });
                break;
            }

            case QueryIntent.UnitConversion:
            {
                var text = UnitConverter.Convert(query.Keyword);
                if (text is null) break;

                var value = UnitConverter.ConvertValue(query.Keyword);
                results.Add(new SearchResult
                {
                    Kind = ResultKind.Conversion,
                    Title = text,
                    Subtitle = "单位换算",
                    ActionId = "clip.copy",
                    ActionArg = value is null ? text : MathEvaluator.Format(value.Value),
                    Score = 190,
                    IsBestMatch = true,
                    Source = Name,
                    Metadata = new[] { ("输入", query.Keyword), ("结果", text) },
                    QuickActions = new[]
                    {
                        new QuickAction { Label = "复制结果", ActionId = "clip.copy",
                            ActionArg = value is null ? text : MathEvaluator.Format(value.Value) }
                    }
                });
                break;
            }

            case QueryIntent.Currency:
            {
                var text = _currency.Convert(query.Keyword, out var isError);
                if (string.IsNullOrEmpty(text)) break;

                var value = isError ? null : _currency.ConvertValue(query.Keyword);
                results.Add(new SearchResult
                {
                    Kind = ResultKind.Currency,
                    Title = text,
                    Subtitle = isError ? "货币换算不可用" : "货币换算",
                    ActionId = "clip.copy",
                    ActionArg = value is null ? text : MathEvaluator.Format(value.Value),
                    Score = isError ? 60 : 185,
                    IsBestMatch = !isError,
                    Source = Name,
                    Metadata = new[]
                    {
                        ("输入", query.Keyword),
                        ("汇率来源", "open.er-api.com"),
                        ("更新时间", _currency.LastUpdated == DateTime.MinValue
                            ? "未获取" : _currency.LastUpdated.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                    },
                    QuickActions = new[]
                    {
                        new QuickAction { Label = "复制结果", ActionId = "clip.copy",
                            ActionArg = value is null ? text : MathEvaluator.Format(value.Value) }
                    }
                });
                break;
            }
        }

        return results;
    }
}
