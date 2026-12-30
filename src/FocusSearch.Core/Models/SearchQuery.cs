using FocusSearch.Core.Models;

namespace FocusSearch.Core.Models;

/// <summary>
/// 解析后的查询：原始输入 + 过滤语法 + 意图 + 限定的应用/位置。
/// </summary>
public sealed class SearchQuery
{
    /// <summary>用户原始输入。</summary>
    public required string Raw { get; init; }

    /// <summary>去掉过滤语法后的关键词。</summary>
    public required string Keyword { get; init; }

    /// <summary>类型过滤，如 /pdf 得到的 "pdf"。</summary>
    public string? TypeFilter { get; init; }

    /// <summary>位置过滤（位置名 + Tab）。</summary>
    public string? LocationFilter { get; init; }

    /// <summary>应用内搜索（应用名 + Tab）。</summary>
    public string? AppFilter { get; init; }

    /// <summary>浏览模式（Ctrl+1..4）。</summary>
    public BrowseMode Mode { get; init; } = BrowseMode.All;

    /// <summary>意图。</summary>
    public QueryIntent Intent { get; init; } = QueryIntent.Keyword;

    /// <summary>小写关键词，匹配用。</summary>
    public string LowerKeyword { get; init; } = string.Empty;

    /// <summary>关键词的拼音全拼与首字母，匹配用。</summary>
    public string PinyinFull { get; init; } = string.Empty;
    public string PinyinInitials { get; init; } = string.Empty;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Keyword);
}
