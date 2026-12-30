using System.Text.Json;

namespace FocusSearch.Core.Search;

/// <summary>
/// 使用频次与最近使用时间记录（FR-21）。
/// 同一查询多次使用后常用项稳定上浮。数据落盘到 %APPDATA%\FocusSearch\usage.json。
/// </summary>
public sealed class UsageStore
{
    private sealed class Entry
    {
        public int Count { get; set; }
        public DateTime LastUsed { get; set; }
    }

    private readonly string _filePath;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public UsageStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "usage.json");
        Load();
    }

    /// <summary>记录一次使用。key 建议为「查询词|结果标识」。</summary>
    public void Record(string key)
    {
        if (string.IsNullOrEmpty(key)) return;

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.Count++;
                entry.LastUsed = DateTime.Now;
            }
            else
            {
                _entries[key] = new Entry { Count = 1, LastUsed = DateTime.Now };
            }

            // 控制规模
            if (_entries.Count > 5000)
            {
                var stale = _entries
                    .OrderBy(kv => kv.Value.LastUsed)
                    .Take(1000)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in stale) _entries.Remove(k);
            }
        }
    }

    /// <summary>取排序加成：频次 + 最近使用时间衰减。</summary>
    public double GetBoost(string key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return 0;

            var ageDays = (DateTime.Now - entry.LastUsed).TotalDays;
            var recency = Math.Exp(-ageDays / 14.0); // 两周半衰
            var frequency = Math.Min(Math.Log2(entry.Count + 1), 6);

            return frequency * 3 + recency * 6;
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = false });
                File.WriteAllText(_filePath, json);
            }
            catch (Exception)
            {
                // 落盘失败不影响运行
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            try { File.Delete(_filePath); } catch (Exception) { /* 忽略 */ }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var data = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json);
            if (data is null) return;

            foreach (var kv in data)
            {
                _entries[kv.Key] = kv.Value;
            }
        }
        catch (Exception)
        {
            // 损坏则忽略，从空开始
        }
    }
}
