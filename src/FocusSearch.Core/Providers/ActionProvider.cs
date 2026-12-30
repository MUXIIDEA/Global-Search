using FocusSearch.Core.Models;
using FocusSearch.Core.Text;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 动作提供器（FR-18、FR-19、FR-20）。
/// 系统动作内置；脚本动作来自设置；快捷短语优先匹配。
/// 高风险动作标记 RequiresConfirm，由 UI 在执行前二次确认。
/// </summary>
public sealed class ActionProvider : ISearchProvider
{
    private sealed record BuiltinAction(
        string Id,
        string Title,
        string[] Keywords,
        bool HighRisk,
        string? ConfirmMessage);

    private static readonly BuiltinAction[] Builtin =
    {
        new("sys.lock", "锁定屏幕", new[]{"锁屏","锁定","lock"}, false, null),
        new("sys.logoff", "注销", new[]{"注销","登出","logoff"}, true, "确认注销当前用户？未保存的工作将丢失。"),
        new("sys.restart", "重启电脑", new[]{"重启","重新启动","restart"}, true, "确认立即重启电脑？"),
        new("sys.shutdown", "关闭电脑", new[]{"关机","关闭","shutdown"}, true, "确认立即关闭电脑？"),
        new("sys.screenshot", "截图", new[]{"截图","截屏","screenshot","snip"}, false, null),
        new("sys.theme.dark", "切换到深色主题", new[]{"深色","暗色","dark"}, false, null),
        new("sys.theme.light", "切换到浅色主题", new[]{"浅色","亮色","light"}, false, null),
        new("sys.calc", "打开计算器", new[]{"计算器","calc","calculator"}, false, null),
        new("sys.kill", "结束指定进程", new[]{"结束进程","杀掉进程","kill","taskkill"}, true, "结束进程可能导致数据丢失，确认继续？"),
        new("sys.emptybin", "清空回收站", new[]{"回收站","清空回收站","recycle"}, true, "确认清空回收站？此操作不可撤销。"),
        new("sys.settings", "打开设置", new[]{"设置","settings"}, false, null),
        new("sys.explorer", "打开文件资源管理器", new[]{"资源管理器","文件夹","explorer"}, false, null),
        new("sys.taskmgr", "打开任务管理器", new[]{"任务管理器","taskmgr"}, false, null),
        new("sys.copy", "复制当前输入", new[]{"复制"}, false, null)
    };

    private readonly Func<AppSettings> _settings;

    public ActionProvider(Func<AppSettings> settings) => _settings = settings;

    public string Name => "动作";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Apps or BrowseMode.Files or BrowseMode.Clipboard) return false;
        return true;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        var settings = _settings();
        var results = new List<SearchResult>();

        // —— 快捷短语：完全匹配即直接置顶 ——
        if (settings.Phrases.TryGetValue(query.Keyword.Trim(), out var phraseActionId))
        {
            var builtin = Builtin.FirstOrDefault(b => b.Id == phraseActionId);
            if (builtin is not null)
            {
                results.Add(Build(builtin, 120, query, Array.Empty<(int, int)>()));
            }
        }

        // —— 内置系统动作 ——
        foreach (var action in Builtin)
        {
            if (results.Any(r => r.ActionArg == action.Id)) continue;

            var match = TextMatcher.Match(query.LowerKeyword, action.Title,
                PinyinUtil.ContainsChinese(action.Title) ? PinyinUtil.ToFullPinyin(action.Title) : null,
                PinyinUtil.ContainsChinese(action.Title) ? PinyinUtil.ToInitials(action.Title) : null);

            if (!match.IsMatch)
            {
                var keywordHit = action.Keywords.Any(k =>
                    k.Contains(query.LowerKeyword, StringComparison.OrdinalIgnoreCase));
                if (!keywordHit) continue;

                results.Add(Build(action, 70, query, Array.Empty<(int, int)>()));
                continue;
            }

            results.Add(Build(action, match.Score, query, match.Highlights));
        }

        // —— 用户脚本动作 ——
        foreach (var script in settings.ScriptActions)
        {
            var match = TextMatcher.Match(query.LowerKeyword, script.Name);
            var keywordHit = script.Keywords.Any(k =>
                k.Contains(query.LowerKeyword, StringComparison.OrdinalIgnoreCase));

            if (!match.IsMatch && !keywordHit) continue;

            results.Add(new SearchResult
            {
                Kind = ResultKind.Action,
                Title = script.Name,
                Subtitle = $"脚本动作 · {Path.GetFileName(script.Command)}",
                Path = script.Command,
                ActionId = "script.run",
                ActionArg = script.Name,
                Score = match.IsMatch ? match.Score : 68,
                Highlights = match.Highlights,
                Source = Name,
                RequiresConfirm = script.HighRisk,
                ConfirmMessage = script.HighRisk ? $"确认执行脚本动作「{script.Name}」？" : null,
                QuickActions = new[]
                {
                    new QuickAction { Label = "复制命令", ActionId = "clip.copy", ActionArg = script.Command }
                }
            });
        }

        return results;
    }

    private SearchResult Build(BuiltinAction action, double score, SearchQuery query,
        IReadOnlyList<(int, int)> highlights)
    {
        return new SearchResult
        {
            Kind = ResultKind.Action,
            Title = action.Title,
            Subtitle = "系统动作",
            ActionId = action.Id,
            ActionArg = action.Id,
            Score = score,
            Highlights = highlights,
            Source = Name,
            RequiresConfirm = action.HighRisk,
            ConfirmMessage = action.ConfirmMessage,
            QuickActions = new[]
            {
                new QuickAction { Label = "复制动作标识", ActionId = "clip.copy", ActionArg = action.Id }
            }
        };
    }
}
