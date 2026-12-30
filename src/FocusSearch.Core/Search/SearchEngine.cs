using System.Diagnostics;
using FocusSearch.Core.Clipboard;
using FocusSearch.Core.Index;
using FocusSearch.Core.Models;
using FocusSearch.Core.Providers;

namespace FocusSearch.Core.Search;

/// <summary>
/// 搜索引擎（第七章第二节查询链路）。
/// 一次查询：意图分流 → 各提供器并行检索 → 合并排序 → 结果收敛。
/// 排序规则（FR-21）：最佳匹配置顶，其余按相关性合并排序，不按类别分组。
/// 收敛规则（FR-22）：无关结果不进前五条，网页兜底恒定垫底。
/// </summary>
public sealed class SearchEngine : IDisposable
{
    private readonly AppProvider _appProvider;
    private readonly SettingsProvider _settingsProvider;
    private readonly FileProvider _fileProvider;
    private readonly CalculationProvider _calculationProvider;
    private readonly ClipboardProvider _clipboardProvider;
    private readonly ActionProvider _actionProvider;
    private readonly WebSearchProvider _webProvider;
    private readonly QueryParser _parser = new();
    private readonly UsageStore _usage;
    private readonly CurrencyConverter _currency = new();

    private Func<AppSettings> _settings;

    public SearchEngine(FileIndex index, ClipboardHistory clipboard, UsageStore usage,
        Func<AppSettings> settings)
    {
        _settings = settings;
        _usage = usage;

        _appProvider = new AppProvider();
        _settingsProvider = new SettingsProvider();
        _fileProvider = new FileProvider(index);
        _calculationProvider = new CalculationProvider(_currency);
        _clipboardProvider = new ClipboardProvider(clipboard, settings);
        _actionProvider = new ActionProvider(settings);
        _webProvider = new WebSearchProvider();

        // 汇率预取：避免第一次输入货币换算时才等网络
        _currency.WarmUp();
    }

    /// <summary>应用提供器，暴露给设置页的「重新扫描应用」。</summary>
    public AppProvider Apps => _appProvider;

    /// <summary>货币转换器，暴露给设置页显示汇率状态。</summary>
    public CurrencyConverter Currency => _currency;

    /// <summary>最近一次查询耗时（毫秒），设置页与日志用。</summary>
    public double LastQueryMilliseconds { get; private set; }

    /// <summary>执行一次查询。</summary>
    public IReadOnlyList<SearchResult> Search(string raw, BrowseMode mode)
    {
        var sw = Stopwatch.StartNew();
        var settings = _settings();
        var query = _parser.Parse(raw, mode);

        var providers = new List<ISearchProvider>();

        if (settings.EnableCalculation) providers.Add(_calculationProvider);
        if (settings.EnableApps) providers.Add(_appProvider);
        if (settings.EnableSettings) providers.Add(_settingsProvider);
        if (settings.EnableFiles) providers.Add(_fileProvider);
        if (settings.EnableActions) providers.Add(_actionProvider);
        providers.Add(_clipboardProvider); // 内部按开关自行判断
        if (settings.EnableWebFallback) providers.Add(_webProvider);

        // 并行检索：各来源互不依赖；整体最多等 1.2s，慢来源（如首次联网取汇率）不拖垮输入
        var tasks = providers
            .Where(p => SafeCanHandle(p, query))
            .Select(p => Task.Run(() =>
            {
                try
                {
                    return (Results: p.Search(query), Error: (Exception?)null);
                }
                catch (Exception ex)
                {
                    return (Results: (IReadOnlyList<SearchResult>)Array.Empty<SearchResult>(), Error: ex);
                }
            }))
            .ToArray();

        Task.WaitAll(tasks, TimeSpan.FromMilliseconds(1200));

        var all = new List<SearchResult>();
        foreach (var task in tasks)
        {
            if (!task.IsCompletedSuccessfully) continue; // 超时或异常：丢弃该来源
            all.AddRange(task.Result.Results);
        }

        // 浏览模式硬过滤：只看某类
        all = mode switch
        {
            BrowseMode.Apps => all.Where(r => r.Kind == ResultKind.App).ToList(),
            BrowseMode.Files => all.Where(r => r.Kind is ResultKind.File or ResultKind.Folder).ToList(),
            BrowseMode.Actions => all.Where(r => r.Kind == ResultKind.Action).ToList(),
            BrowseMode.Clipboard => all.Where(r => r.Kind == ResultKind.Clipboard).ToList(),
            _ => all
        };

        // 使用频次加成
        foreach (var r in all)
        {
            var key = BuildUsageKey(query.Keyword, r);
            r.Score += _usage.GetBoost(key);
        }

        // 排序：最佳匹配置顶，其余按分数合并排序
        var ordered = all
            .OrderByDescending(r => r.IsBestMatch)
            .ThenByDescending(r => r.Score)
            .ThenBy(r => r.Title.Length)
            .ToList();

        // 结果收敛（FR-22）：前五条之外丢弃低分项；网页兜底永远在最后
        var web = ordered.Where(r => r.Kind == ResultKind.Web).ToList();
        var main = ordered.Where(r => r.Kind != ResultKind.Web).ToList();

        // 空查询只可能来自浏览模式（Ctrl+4 翻剪贴板历史），此时没有"相关性"可言，
        // 按相关性阈值收敛会把历史条目全部剔除，所以不设阈值。
        // 收敛规则：前 5 条只要 >= 阈值就留，第 6 条起要求更高一档（阈值 + 10）
        var threshold = query.IsEmpty ? 0.0 : 45.0;
        var converged = new List<SearchResult>();
        for (var i = 0; i < main.Count; i++)
        {
            var r = main[i];
            if (i < 5)
            {
                // 前五条强收敛：低分项直接剔除
                if (r.Score >= threshold || r.IsBestMatch) converged.Add(r);
            }
            else if (r.Score >= threshold + 10)
            {
                converged.Add(r);
            }

            if (converged.Count >= 40) break;
        }

        // 标记最佳匹配：分数显著领先第二名时给首条打标。
        // 排序在上一步已按分数完成，这里只打标，不再重排（早先的 RemoveAt/Insert 是空操作）。
        if (converged.Count > 1)
        {
            var top = converged[0];
            var second = converged[1];
            if (!top.IsBestMatch && top.Score - second.Score >= 12 && top.Score >= 85)
            {
                top.IsBestMatch = true;
            }
        }

        converged.AddRange(web);

        LastQueryMilliseconds = sw.Elapsed.TotalMilliseconds;
        return converged;
    }

    /// <summary>记录一次点击，用于排序上浮。</summary>
    public void RecordUsage(string queryKeyword, SearchResult result)
    {
        _usage.Record(BuildUsageKey(queryKeyword, result));
    }

    public void SaveUsage() => _usage.Save();

    private static string BuildUsageKey(string keyword, SearchResult result)
    {
        var id = result.Path ?? result.ActionArg ?? result.Title;
        return $"{keyword.ToLowerInvariant()}|{result.Kind}|{id}";
    }

    private static bool SafeCanHandle(ISearchProvider provider, SearchQuery query)
    {
        try
        {
            return provider.CanHandle(query);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose() => _currency.Dispose();
}
