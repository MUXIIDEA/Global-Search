using System.Collections.Concurrent;
using TinyPinyin;

namespace FocusSearch.Core.Text;

/// <summary>
/// 拼音工具。对 TinyPinyin 做一层薄封装：非汉字字符原样保留、全小写输出、结果按字符缓存。
/// 中文应用名与文件名检索的召回依赖这一层，不能依赖 SQLite FTS5 默认分词。
/// </summary>
public static class PinyinUtil
{
    private static readonly ConcurrentDictionary<char, string> CharCache = new();

    public static bool IsChinese(char c) => PinyinHelper.IsChinese(c);

    /// <summary>是否包含至少一个汉字。</summary>
    public static bool ContainsChinese(string text)
    {
        foreach (var c in text)
        {
            if (IsChinese(c)) return true;
        }
        return false;
    }

    private static string PinyinOf(char c)
    {
        if (!IsChinese(c)) return c.ToString().ToLowerInvariant();
        return CharCache.GetOrAdd(c, static ch => PinyinHelper.GetPinyin(ch).ToLowerInvariant());
    }

    /// <summary>全拼（无分隔符，小写）。非汉字字符保留。</summary>
    public static string ToFullPinyin(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!ContainsChinese(text)) return text.ToLowerInvariant();

        var sb = new System.Text.StringBuilder(text.Length * 3);
        foreach (var c in text)
        {
            sb.Append(PinyinOf(c));
        }
        return sb.ToString();
    }

    /// <summary>拼音首字母（小写）。非汉字字符保留。</summary>
    public static string ToInitials(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!ContainsChinese(text)) return text.ToLowerInvariant();

        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            var p = PinyinOf(c);
            sb.Append(p.Length > 0 ? p[0] : c);
        }
        return sb.ToString();
    }
}
