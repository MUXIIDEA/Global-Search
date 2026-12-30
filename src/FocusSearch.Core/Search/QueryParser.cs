using FocusSearch.Core.Models;
using FocusSearch.Core.Text;

namespace FocusSearch.Core.Search;

/// <summary>
/// 查询解析器（FR-12、FR-13、第七章第二节意图分流）。
/// 负责：剥离过滤语法、判定意图、预计算拼音。
/// </summary>
public sealed class QueryParser
{
    /// <summary>解析原始输入与浏览模式。</summary>
    public SearchQuery Parse(string raw, BrowseMode mode)
    {
        raw ??= string.Empty;
        var text = raw.Trim();

        string? typeFilter = null;
        string? locationFilter = null;
        string? appFilter = null;

        // 「位置名 + Tab」与「应用名 + Tab」：以制表符作为分隔标记
        var tabIndex = text.IndexOf('\t');
        if (tabIndex >= 0)
        {
            var head = text[..tabIndex].Trim();
            var tail = text[(tabIndex + 1)..].Trim();
            if (!string.IsNullOrEmpty(head))
            {
                // 由 UI 层决定 head 是位置还是应用，这里先存为位置，
                // 搜索引擎会按已注册的限定符表再判定一次。
                locationFilter = head;
            }
            text = tail;
        }

        // 「/pdf」类型过滤：只认行首或空格后的斜杠词
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            if (p.Length > 1 && p[0] == '/' && typeFilter is null)
            {
                typeFilter = p[1..].TrimStart('.');
                continue;
            }
            kept.Add(p);
        }

        var keyword = string.Join(' ', kept).Trim();

        var intent = DetectIntent(keyword, mode);

        return new SearchQuery
        {
            Raw = raw,
            Keyword = keyword,
            TypeFilter = string.IsNullOrWhiteSpace(typeFilter) ? null : typeFilter.ToLowerInvariant(),
            LocationFilter = locationFilter,
            AppFilter = appFilter,
            Mode = mode,
            Intent = intent,
            LowerKeyword = keyword.ToLowerInvariant(),
            PinyinFull = PinyinUtil.ContainsChinese(keyword) ? PinyinUtil.ToFullPinyin(keyword) : string.Empty,
            PinyinInitials = PinyinUtil.ContainsChinese(keyword) ? PinyinUtil.ToInitials(keyword) : string.Empty
        };
    }

    private static QueryIntent DetectIntent(string keyword, BrowseMode mode)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return QueryIntent.Empty;

        // 浏览模式优先：用户已经明确只看某类
        if (mode == BrowseMode.Clipboard) return QueryIntent.Clipboard;
        if (mode == BrowseMode.Actions) return QueryIntent.ActionPhrase;

        if (LooksLikeMath(keyword)) return QueryIntent.Math;
        if (UnitConverter.LooksLikeConversion(keyword)) return QueryIntent.UnitConversion;
        if (CurrencyConverter.LooksLikeCurrency(keyword)) return QueryIntent.Currency;

        return QueryIntent.Keyword;
    }

    /// <summary>
    /// 是否为算式。判据是「确实能求值」而不是「看起来像」：
    /// 只看字符的话，2024-12-31、1080p-60 这类关键词都会被判成算式，
    /// 而算式意图会关掉应用/文件/设置与网页兜底，一旦求值失败整页就没有结果。
    /// </summary>
    public static bool LooksLikeMath(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return MathEvaluator.TryEvaluate(text) is not null;
    }
}
