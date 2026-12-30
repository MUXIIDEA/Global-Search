using FocusSearch.Core.Index;
using FocusSearch.Core.Models;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 文件搜索（FR-08、FR-09）。
/// 走自建索引，不依赖 Windows Search；结果带完整路径，支持 Ctrl 显示路径与 Ctrl+R 定位。
/// </summary>
public sealed class FileProvider : ISearchProvider
{
    private readonly FileIndex _index;

    public FileProvider(FileIndex index) => _index = index;

    public string Name => "文件";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Apps or BrowseMode.Clipboard or BrowseMode.Actions) return false;
        return query.Intent == QueryIntent.Keyword;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        if (!_index.IsReady) return Array.Empty<SearchResult>();

        var hits = _index.Search(query.LowerKeyword, query.TypeFilter, query.LocationFilter, 40);
        var results = new List<SearchResult>(hits.Count);

        foreach (var hit in hits)
        {
            var metadata = new List<(string, string)>(4);
            string subtitle;

            if (hit.IsDirectory)
            {
                subtitle = "文件夹";
                metadata.Add(("类型", "文件夹"));
            }
            else
            {
                var ext = Path.GetExtension(hit.Name).TrimStart('.');
                subtitle = string.IsNullOrEmpty(ext) ? "文件" : $"{ext.ToUpperInvariant()} 文件";
                metadata.Add(("类型", subtitle));
            }

            try
            {
                if (hit.IsDirectory)
                {
                    var dir = new DirectoryInfo(hit.FullPath);
                    if (dir.Exists)
                    {
                        metadata.Add(("修改时间", dir.LastWriteTime.ToString("yyyy-MM-dd HH:mm")));
                    }
                }
                else
                {
                    var file = new FileInfo(hit.FullPath);
                    if (file.Exists)
                    {
                        subtitle += $" · {FormatSize(file.Length)}";
                        metadata.Add(("大小", FormatSize(file.Length)));
                        metadata.Add(("修改时间", file.LastWriteTime.ToString("yyyy-MM-dd HH:mm")));
                    }
                }
            }
            catch (Exception)
            {
                // 文件可能刚被删除
            }

            metadata.Add(("路径", hit.FullPath));

            results.Add(new SearchResult
            {
                Kind = hit.IsDirectory ? ResultKind.Folder : ResultKind.File,
                Title = hit.Name,
                Subtitle = subtitle,
                Path = hit.FullPath,
                IconPath = hit.FullPath,
                ActionId = hit.IsDirectory ? "folder.open" : "file.open",
                ActionArg = hit.FullPath,
                Score = 55 + ScoreByNamePosition(query.LowerKeyword, hit.Name),
                Source = Name,
                Metadata = metadata,
                QuickActions = new[]
                {
                    new QuickAction { Label = "在资源管理器中显示", ActionId = "file.reveal", ActionArg = hit.FullPath },
                    new QuickAction { Label = "复制路径", ActionId = "clip.copy", ActionArg = hit.FullPath }
                }
            });
        }

        return results;
    }

    private static double ScoreByNamePosition(string keyword, string name)
    {
        var idx = name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 0;
        var baseScore = idx == 0 ? 25 : 12;
        return baseScore + 8.0 * keyword.Length / Math.Max(name.Length, 1);
    }

    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }
}
