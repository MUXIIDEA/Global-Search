using System.Text.Json;
using FocusSearch.Core.Models;

namespace FocusSearch.Core.Config;

/// <summary>
/// 配置持久化。存放于 %APPDATA%\FocusSearch\settings.json。
/// </summary>
public sealed class SettingsService
{
    private readonly string _filePath;
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public SettingsService(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "settings.json");
        Current = Load();
    }

    /// <summary>数据目录（配置、使用记录、剪贴板图片都在这里）。</summary>
    public string DataDirectory { get; }

    /// <summary>当前生效的配置。</summary>
    public AppSettings Current { get; private set; }

    public AppSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_filePath)) return new AppSettings();

                var json = File.ReadAllText(_filePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (settings is null) return new AppSettings();

                // JSON 反序列化会重建字典、丢掉声明时指定的比较器，
                // 补回来，否则英文快捷短语重启后变成大小写敏感
                if (!ReferenceEquals(settings.Phrases.Comparer, StringComparer.OrdinalIgnoreCase))
                {
                    settings.Phrases = new Dictionary<string, string>(settings.Phrases,
                        StringComparer.OrdinalIgnoreCase);
                }

                return settings;
            }
            catch (Exception)
            {
                // 配置损坏时用默认值，不让程序起不来
                return new AppSettings();
            }
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var json = JsonSerializer.Serialize(Current, Options);
                File.WriteAllText(_filePath, json);
            }
            catch (Exception)
            {
                // 落盘失败只影响持久化
            }
        }
    }

    /// <summary>替换当前配置并保存。</summary>
    public void Update(AppSettings settings)
    {
        Current = settings;
        Save();
    }
}
