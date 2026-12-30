using FocusSearch.Core.Clipboard;
using FocusSearch.Core.Models;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 剪贴板历史检索（FR-17）。仅在用户显式开启后参与查询。
/// </summary>
public sealed class ClipboardProvider : ISearchProvider
{
    private readonly ClipboardHistory _history;
    private readonly Func<AppSettings> _settings;

    public ClipboardProvider(ClipboardHistory history, Func<AppSettings> settings)
    {
        _history = history;
        _settings = settings;
    }

    public string Name => "剪贴板";

    public bool CanHandle(SearchQuery query)
    {
        var settings = _settings();
        if (!settings.ClipboardEnabled) return false;
        if (query.Mode is BrowseMode.Apps or BrowseMode.Files or BrowseMode.Actions) return false;
        return true;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        var settings = _settings();
        var items = _history.Search(query.IsEmpty ? null : query.Keyword, settings.ClipboardRetention);

        var results = new List<SearchResult>(items.Count);
        foreach (var item in items.Take(30))
        {
            var subtitle = item.Kind switch
            {
                ClipboardItemKind.Text => "文本",
                ClipboardItemKind.Link => "链接",
                ClipboardItemKind.Image => "图片",
                ClipboardItemKind.Files => "文件",
                _ => "条目"
            };

            results.Add(new SearchResult
            {
                Kind = ResultKind.Clipboard,
                Title = item.DisplayTitle,
                Subtitle = $"{subtitle} · {item.CapturedAt:HH:mm}",
                Path = item.ImagePath,
                IconPath = item.ImagePath,
                PreviewText = item.Text,
                PreviewImagePath = item.ImagePath,
                ActionId = "clip.paste",
                ActionArg = item.Id.ToString(),
                ClipboardId = item.Id,
                Score = query.IsEmpty ? 30 : 45,
                Source = Name,
                Metadata = new[]
                {
                    ("类型", subtitle),
                    ("复制时间", item.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss")),
                    ("来源", item.SourceProcess ?? "未知")
                },
                QuickActions = new[]
                {
                    new QuickAction { Label = "复制到剪贴板", ActionId = "clip.copy", ActionArg = item.Text },
                    new QuickAction { Label = "删除此条", ActionId = "clip.delete", ActionArg = item.Id.ToString() }
                }
            });
        }

        return results;
    }
}
