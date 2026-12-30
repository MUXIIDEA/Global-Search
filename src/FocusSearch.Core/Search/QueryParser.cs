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

    /// <summary>粗判是否为算式：含运算符且含数字，避免把 "3dmark" 误判。</summary>
    public static bool LooksLikeMath(string text)
    {
        var hasDigit = false;
        var hasOperator = false;
        var parenDepth = 0;

        foreach (var c in text)
        {
            if (char.IsDigit(c)) hasDigit = true;
            else if (c is '+' or '-' or '*' or '/' or '^' or '%' or '×' or '÷' or '√') hasOperator = true;
            else if (c == '(') parenDepth++;
            else if (c == ')') parenDepth--;
            else if (char.IsLetter(c) && !IsMathFunctionPrefix(text, c)) return false;
            else if (c is ' ' or '.' or ',') { }
            else return false;
        }

        if (!hasDigit || !hasOperator) return false;
        return parenDepth >= 0;
    }

    private static bool IsMathFunctionPrefix(string text, char c)
    {
        // 允许 sqrt / sin / cos / log 等函数名
        var lower = text.ToLowerInvariant();
        foreach (var fn in MathEvaluator.KnownFunctions)
        {
            if (lower.Contains(fn, StringComparison.Ordinal)) return true;
        }
        return c is 'e' or 'p' or 'i'; // 科学计数法 e、pi
    }
}
