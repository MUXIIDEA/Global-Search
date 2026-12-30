using System.Text.Json;
using FocusSearch.Core.Models;

namespace FocusSearch.Core.Clipboard;

/// <summary>剪贴板条目类型（FR-17 四类）。</summary>
public enum ClipboardItemKind
{
    Text,
    Link,
    Image,
    Files
}

/// <summary>一条剪贴板历史记录。</summary>
public sealed class ClipboardItem
{
    public required long Id { get; init; }
    public required ClipboardItemKind Kind { get; init; }
    public required DateTime CapturedAt { get; init; }

    /// <summary>文本内容或链接。</summary>
    public string? Text { get; init; }

    /// <summary>图片落地文件路径。</summary>
    public string? ImagePath { get; init; }

    /// <summary>文件拖放列表。</summary>
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();

    /// <summary>用于检索的小写文本。</summary>
    public string SearchText { get; init; } = string.Empty;

    /// <summary>来源进程名，用于识别密码管理器并跳过。</summary>
    public string? SourceProcess { get; init; }

    /// <summary>展示标题。</summary>
    public string DisplayTitle => Kind switch
    {
        ClipboardItemKind.Text => Text is null ? "文本" : Truncate(Text.ReplaceLineEndings(" "), 80),
        ClipboardItemKind.Link => Text ?? "链接",
        ClipboardItemKind.Image => "图片",
        ClipboardItemKind.Files => Files.Count == 1 ? Path.GetFileName(Files[0]) : $"{Files.Count} 个文件",
        _ => "条目"
    };

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}

/// <summary>
/// 剪贴板历史存储（FR-17）。
/// 默认关闭；开启后记录文本、链接、图片、文件四类条目；
/// 支持保留时长、按关键词检索、一键清空。
/// 密码管理器来源的条目直接丢弃。
/// 条目本身落盘到 clipboard.json（图片是 clipboard-images 下的 PNG），
/// 重启后历史仍在；启动时顺带清掉没有被任何条目引用的孤儿图片。
/// </summary>
public sealed class ClipboardHistory
{
    private readonly object _gate = new();
    private readonly List<ClipboardItem> _items = new();
    private long _nextId = 1;
    private readonly string _imageDirectory;
    private readonly string _filePath;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>已知密码管理器进程名，命中即跳过记录。</summary>
    private static readonly HashSet<string> PasswordManagers = new(StringComparer.OrdinalIgnoreCase)
    {
        "1password", "1Password", "keepass", "keepassxc", "bitwarden", "lastpass",
        "dashlane", "enpass", "roboform", "nordpass", "passwords", "credentialmgr"
    };

    public ClipboardHistory(string dataDirectory)
    {
        _imageDirectory = Path.Combine(dataDirectory, "clipboard-images");
        Directory.CreateDirectory(_imageDirectory);
        _filePath = Path.Combine(dataDirectory, "clipboard.json");

        if (Load())
        {
            RemoveOrphanImages();
        }
    }

    public string ImageDirectory => _imageDirectory;

    /// <summary>新增文本或链接。返回是否记录。</summary>
    public bool AddText(string text, string? sourceProcess, ClipboardRetention retention)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (IsPasswordManager(sourceProcess)) return false;

        var kind = Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? ClipboardItemKind.Link
            : ClipboardItemKind.Text;

        lock (_gate)
        {
            // 与上一条重复则只更新时间，避免历史被同一内容刷屏
            if (_items.Count > 0 && _items[0].Kind == kind && _items[0].Text == text)
            {
                _items[0] = CloneWithTime(_items[0], DateTime.Now);
                Save();
                return true;
            }

            _items.Insert(0, new ClipboardItem
            {
                Id = _nextId++,
                Kind = kind,
                CapturedAt = DateTime.Now,
                Text = text,
                SearchText = text.ToLowerInvariant(),
                SourceProcess = sourceProcess
            });

            Prune(retention);
            Save();
        }
        return true;
    }

    /// <summary>新增图片。imageBytes 为 PNG 数据。</summary>
    public bool AddImage(byte[] imageBytes, string? sourceProcess, ClipboardRetention retention)
    {
        if (imageBytes.Length == 0) return false;
        if (IsPasswordManager(sourceProcess)) return false;

        var fileName = $"clip-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.png";
        var path = Path.Combine(_imageDirectory, fileName);

        try
        {
            File.WriteAllBytes(path, imageBytes);
        }
        catch (Exception)
        {
            return false;
        }

        lock (_gate)
        {
            _items.Insert(0, new ClipboardItem
            {
                Id = _nextId++,
                Kind = ClipboardItemKind.Image,
                CapturedAt = DateTime.Now,
                ImagePath = path,
                SearchText = "图片 image",
                SourceProcess = sourceProcess
            });
            Prune(retention);
            Save();
        }
        return true;
    }

    /// <summary>新增文件列表。</summary>
    public bool AddFiles(IReadOnlyList<string> files, string? sourceProcess, ClipboardRetention retention)
    {
        if (files.Count == 0) return false;
        if (IsPasswordManager(sourceProcess)) return false;

        lock (_gate)
        {
            _items.Insert(0, new ClipboardItem
            {
                Id = _nextId++,
                Kind = ClipboardItemKind.Files,
                CapturedAt = DateTime.Now,
                Files = files.ToArray(),
                SearchText = string.Join(' ', files.Select(Path.GetFileName)).ToLowerInvariant(),
                SourceProcess = sourceProcess
            });
            Prune(retention);
            Save();
        }
        return true;
    }

    /// <summary>按关键词检索；关键词为空返回全部。</summary>
    public IReadOnlyList<ClipboardItem> Search(string? keyword, ClipboardRetention retention)
    {
        lock (_gate)
        {
            Prune(retention);

            if (string.IsNullOrWhiteSpace(keyword))
            {
                return _items.ToList();
            }

            var lower = keyword.ToLowerInvariant();
            return _items
                .Where(i => i.SearchText.Contains(lower, StringComparison.Ordinal))
                .ToList();
        }
    }

    /// <summary>按 ID 取条目。</summary>
    public ClipboardItem? GetById(long id)
    {
        lock (_gate)
        {
            return _items.FirstOrDefault(i => i.Id == id);
        }
    }

    /// <summary>删除单条记录，同时清理其落地图片。</summary>
    public bool Remove(long id)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(i => i.Id == id);
            if (index < 0) return false;

            var item = _items[index];
            if (item.ImagePath is not null)
            {
                try { File.Delete(item.ImagePath); } catch (Exception) { /* 忽略 */ }
            }

            _items.RemoveAt(index);
            Save();
            return true;
        }
    }

    /// <summary>一键清空，同时删除落地图片。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(i => i.ImagePath is not null))
            {
                try { File.Delete(item.ImagePath!); } catch (Exception) { /* 忽略 */ }
            }
            _items.Clear();
            Save();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate) return _items.Count;
        }
    }

    private void Prune(ClipboardRetention retention)
    {
        var cutoff = retention switch
        {
            ClipboardRetention.Minutes30 => DateTime.Now.AddMinutes(-30),
            ClipboardRetention.Hours8 => DateTime.Now.AddHours(-8),
            ClipboardRetention.Days7 => DateTime.Now.AddDays(-7),
            _ => DateTime.Now.AddHours(-8)
        };

        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].CapturedAt < cutoff)
            {
                var item = _items[i];
                if (item.ImagePath is not null)
                {
                    try { File.Delete(item.ImagePath); } catch (Exception) { /* 忽略 */ }
                }
                _items.RemoveAt(i);
            }
        }

        // 硬上限，避免无限增长
        const int maxItems = 500;
        while (_items.Count > maxItems)
        {
            var item = _items[^1];
            if (item.ImagePath is not null)
            {
                try { File.Delete(item.ImagePath); } catch (Exception) { /* 忽略 */ }
            }
            _items.RemoveAt(_items.Count - 1);
        }
    }

    private static bool IsPasswordManager(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        foreach (var pm in PasswordManagers)
        {
            if (processName.Contains(pm, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ———————————————————————————— 落盘 ————————————————————————————

    /// <summary>落盘用的外壳：条目与自增 ID 一起存，重启后 ID 不重复。</summary>
    private sealed class PersistedState
    {
        public long NextId { get; set; }
        public List<ClipboardItem> Items { get; set; } = new();
    }

    /// <summary>写入剪贴板历史。调用方必须已持有 <see cref="_gate"/>。</summary>
    private void Save()
    {
        try
        {
            var state = new PersistedState { NextId = _nextId, Items = _items };
            File.WriteAllText(_filePath, JsonSerializer.Serialize(state, JsonOptions));
        }
        catch (Exception)
        {
            // 落盘失败只影响重启后能否恢复，不影响本次使用
        }
    }

    /// <summary>读取剪贴板历史；返回是否成功读到（用于决定要不要清理孤儿图片）。</summary>
    private bool Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return true;

            var state = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(_filePath), JsonOptions);
            if (state?.Items is null) return true;

            foreach (var item in state.Items)
            {
                if (item is not null) _items.Add(item);
            }

            var maxId = _items.Count == 0 ? 0 : _items.Max(i => i.Id);
            _nextId = Math.Max(state.NextId, maxId + 1);
            return true;
        }
        catch (Exception)
        {
            // 文件损坏：从空开始，但不删已有图片，避免不可逆的数据丢失
            _items.Clear();
            return false;
        }
    }

    /// <summary>
    /// 清掉没有被任何条目引用的落地图片。
    /// 早先图片会一直堆在 clipboard-images 里：条目只在内存中，进程重启后全部失联，
    /// 那些 PNG 就再也没人删得掉了。
    /// </summary>
    private void RemoveOrphanImages()
    {
        try
        {
            if (!Directory.Exists(_imageDirectory)) return;

            var referenced = new HashSet<string>(
                _items.Where(i => !string.IsNullOrEmpty(i.ImagePath)).Select(i => i.ImagePath!),
                StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.EnumerateFiles(_imageDirectory, "*.png"))
            {
                if (referenced.Contains(file)) continue;
                try { File.Delete(file); } catch (Exception) { /* 忽略 */ }
            }
        }
        catch (Exception)
        {
            // 清理失败不影响使用
        }
    }

    private static ClipboardItem CloneWithTime(ClipboardItem item, DateTime time) => new()
    {
        Id = item.Id,
        Kind = item.Kind,
        CapturedAt = time,
        Text = item.Text,
        ImagePath = item.ImagePath,
        Files = item.Files,
        SearchText = item.SearchText,
        SourceProcess = item.SourceProcess
    };
}
