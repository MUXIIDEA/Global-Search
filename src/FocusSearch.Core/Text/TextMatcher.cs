namespace FocusSearch.Core.Text;

/// <summary>匹配结果：得分与主标题高亮区间。</summary>
public readonly struct MatchResult
{
    public static readonly MatchResult None = new(0, Array.Empty<(int, int)>());

    public MatchResult(double score, IReadOnlyList<(int Start, int Length)> highlights)
    {
        Score = score;
        Highlights = highlights;
    }

    public double Score { get; }
    public IReadOnlyList<(int Start, int Length)> Highlights { get; }
    public bool IsMatch => Score > 0;
}

/// <summary>
/// 相关性匹配器（FR-21）。
/// 打分维度：匹配位置（越靠前越高）、字符连续性、是否命中词边界、匹配长度占比、是否走拼音。
/// 分数区间约定：
///   100  完全相等
///   90+  前缀命中
///   80+  词边界命中
///   70+  子串命中
///   40+  跳字（subsequence）命中
///   拼音命中按对应形态折算 0.92
/// </summary>
public static class TextMatcher
{
    private const double PinyinPenalty = 0.92;

    /// <summary>
    /// 计算关键词与候选文本的相关性。keyword 与候选均需已转小写。
    /// </summary>
    /// <param name="keyword">小写关键词。</param>
    /// <param name="candidate">候选文本（原样，内部转小写比较）。</param>
    /// <param name="candidatePinyinFull">候选全拼，可为空。</param>
    /// <param name="candidatePinyinInitials">候选拼音首字母，可为空。</param>
    public static MatchResult Match(
        string keyword,
        string candidate,
        string? candidatePinyinFull = null,
        string? candidatePinyinInitials = null)
    {
        if (string.IsNullOrEmpty(keyword)) return MatchResult.None;
        if (string.IsNullOrEmpty(candidate)) return MatchResult.None;

        var lower = candidate.ToLowerInvariant();

        // 直接命中
        var direct = MatchCore(keyword, lower);
        if (direct.IsMatch)
        {
            return direct;
        }

        // 拼音命中（仅当候选含中文时才有意义）
        if (!string.IsNullOrEmpty(candidatePinyinInitials))
        {
            var byInitials = MatchCore(keyword, candidatePinyinInitials);
            if (byInitials.IsMatch)
            {
                return new MatchResult(byInitials.Score * PinyinPenalty, Array.Empty<(int, int)>());
            }
        }

        if (!string.IsNullOrEmpty(candidatePinyinFull))
        {
            var byFull = MatchCore(keyword, candidatePinyinFull);
            if (byFull.IsMatch)
            {
                return new MatchResult(byFull.Score * PinyinPenalty, Array.Empty<(int, int)>());
            }
        }

        return MatchResult.None;
    }

    /// <summary>仅做布尔判断的快速路径，用于百万级索引的粗筛。</summary>
    public static bool QuickContains(string keyword, string lowerCandidate)
    {
        if (string.IsNullOrEmpty(keyword)) return false;
        if (lowerCandidate.Contains(keyword, StringComparison.Ordinal)) return true;

        // 跳字粗筛：关键词每个字符按顺序出现
        return IsSubsequence(keyword, lowerCandidate);
    }

    private static MatchResult MatchCore(string keyword, string lowerCandidate)
    {
        if (keyword.Length == lowerCandidate.Length &&
            string.Equals(keyword, lowerCandidate, StringComparison.Ordinal))
        {
            return new MatchResult(100, new[] { (0, lowerCandidate.Length) });
        }

        var idx = lowerCandidate.IndexOf(keyword, StringComparison.Ordinal);
        if (idx >= 0)
        {
            double score;
            if (idx == 0)
            {
                // 前缀：越短的候选越精准
                var ratio = (double)keyword.Length / lowerCandidate.Length;
                score = 92 + 6 * ratio;
            }
            else if (IsWordBoundary(lowerCandidate, idx))
            {
                var ratio = (double)keyword.Length / lowerCandidate.Length;
                score = 80 + 6 * ratio;
            }
            else
            {
                var posPenalty = Math.Min(idx, 20) * 0.6;
                var ratio = (double)keyword.Length / lowerCandidate.Length;
                score = 72 - posPenalty + 6 * ratio;
            }

            return new MatchResult(score, new[] { (idx, keyword.Length) });
        }

        // 跳字匹配：容忍中间插入字符，但要求顺序一致
        var sub = SubsequenceScore(keyword, lowerCandidate, out var ranges);
        if (sub <= 0) return MatchResult.None;

        return new MatchResult(sub, ranges);
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index == 0) return true;
        var prev = text[index - 1];
        return prev is ' ' or '-' or '_' or '.' or '\\' or '/' or '(' or '（' or '\t';
    }

    private static bool IsSubsequence(string keyword, string candidate)
    {
        var ki = 0;
        for (var i = 0; i < candidate.Length && ki < keyword.Length; i++)
        {
            if (candidate[i] == keyword[ki]) ki++;
        }
        return ki == keyword.Length;
    }

    private static double SubsequenceScore(string keyword, string candidate, out IReadOnlyList<(int, int)> ranges)
    {
        ranges = Array.Empty<(int, int)>();
        if (keyword.Length < 2) return 0;

        var positions = new List<int>(keyword.Length);
        var ki = 0;
        for (var i = 0; i < candidate.Length && ki < keyword.Length; i++)
        {
            if (candidate[i] == keyword[ki])
            {
                positions.Add(i);
                ki++;
            }
        }
        if (ki < keyword.Length) return 0;

        var span = positions[^1] - positions[0] + 1;
        var compactness = (double)keyword.Length / span; // 越接近 1 越连续
        var startBonus = positions[0] == 0 ? 6 : 0;
        var score = 40 + 20 * compactness + startBonus;

        ranges = MergeRanges(positions);
        return score;
    }

    private static IReadOnlyList<(int, int)> MergeRanges(List<int> positions)
    {
        var result = new List<(int, int)>();
        if (positions.Count == 0) return result;

        var start = positions[0];
        var prev = positions[0];
        for (var i = 1; i < positions.Count; i++)
        {
            if (positions[i] == prev + 1)
            {
                prev = positions[i];
                continue;
            }
            result.Add((start, prev - start + 1));
            start = positions[i];
            prev = positions[i];
        }
        result.Add((start, prev - start + 1));
        return result;
    }
}
