using System.Diagnostics;
using FocusSearch.Core.Interop;
using FocusSearch.Core.Models;
using FocusSearch.Core.Text;
using Microsoft.Win32;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 应用搜索与启动（FR-07）。
/// 数据源：开始菜单快捷方式（用户 + 全局）、注册表 App Paths、Program Files 顶层可执行文件。
/// 支持中文名、英文名与拼音首字母；已运行的应用排序上浮。
/// </summary>
public sealed class AppProvider : ISearchProvider
{
    private sealed class AppEntry
    {
        public required string Name { get; init; }
        public required string LaunchPath { get; init; }
        public string? Arguments { get; init; }
        public string? IconPath { get; init; }
        public int IconIndex { get; init; }
        public required string LowerName { get; init; }
        public required string PinyinFull { get; init; }
        public required string PinyinInitials { get; init; }
        public required string LowerFileName { get; init; }
    }

    private readonly List<AppEntry> _entries = new();
    private readonly object _gate = new();
    private bool _loaded;
    private DateTime _lastLoad = DateTime.MinValue;

    public string Name => "应用";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Files or BrowseMode.Clipboard or BrowseMode.Actions) return false;
        return query.Intent == QueryIntent.Keyword;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        EnsureLoaded();

        var running = GetRunningProcessNames();
        var results = new List<SearchResult>();

        lock (_gate)
        {
            foreach (var entry in _entries)
            {
                var match = TextMatcher.Match(
                    query.LowerKeyword, entry.Name, entry.PinyinFull, entry.PinyinInitials);
                var highlights = match.Highlights;

                if (!match.IsMatch)
                {
                    // 允许用可执行文件名匹配（如输入 "word" 命中 "Microsoft Word"）。
                    // 但这条 match 的高亮区间是按 xxx.exe 算的，套到标题上会错位，只取分数。
                    match = TextMatcher.Match(query.LowerKeyword, entry.LowerFileName);
                    if (!match.IsMatch) continue;
                    highlights = Array.Empty<(int, int)>();
                }

                var score = match.Score;
                if (running.Contains(entry.LowerFileName)) score += 8; // 已运行优先

                results.Add(new SearchResult
                {
                    Kind = ResultKind.App,
                    Title = entry.Name,
                    Subtitle = "应用程序",
                    Path = entry.LaunchPath,
                    IconPath = entry.IconPath ?? entry.LaunchPath,
                    IconIndex = entry.IconIndex,
                    ActionId = "app.launch",
                    ActionArg = entry.LaunchPath,
                    ActionArguments = entry.Arguments,
                    Score = score,
                    Highlights = highlights,
                    Source = Name,
                    QuickActions = new[]
                    {
                        new QuickAction { Label = "打开文件位置", ActionId = "file.reveal", ActionArg = entry.LaunchPath },
                        new QuickAction { Label = "复制路径", ActionId = "clip.copy", ActionArg = entry.LaunchPath }
                    }
                });
            }
        }

        return results;
    }

    /// <summary>强制重新扫描应用列表。</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _loaded = false;
        }
        EnsureLoaded();
    }

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_loaded && DateTime.Now - _lastLoad < TimeSpan.FromMinutes(10)) return;

            _entries.Clear();
            ScanStartMenu();
            ScanAppPaths();
            ScanProgramFiles();

            _loaded = true;
            _lastLoad = DateTime.Now;
        }
    }

    private void ScanStartMenu()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs",
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) + @"\Programs"
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var lnk in files)
            {
                var displayName = Path.GetFileNameWithoutExtension(lnk);
                if (string.IsNullOrWhiteSpace(displayName)) continue;
                if (!seen.Add(displayName)) continue;

                var resolved = LnkResolver.Resolve(lnk);
                if (resolved is null) continue;

                var (target, args, iconPath, iconIndex) = resolved.Value;
                if (!File.Exists(target)) continue;

                // 跳过卸载程序与帮助文件
                var fileName = Path.GetFileName(target);
                if (fileName.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("uninst", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Add(displayName, target, args, iconPath ?? target, iconIndex);
            }
        }
    }

    private void ScanAppPaths()
    {
        const string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var key = root.OpenSubKey(subKey);
            if (key is null) continue;

            foreach (var name in key.GetSubKeyNames())
            {
                using var appKey = key.OpenSubKey(name);
                var path = appKey?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(path)) continue;

                path = path.Trim('"');
                if (!File.Exists(path)) continue;

                var display = Path.GetFileNameWithoutExtension(name);
                Add(display, path, null, path, 0);
            }
        }
    }

    private void ScanProgramFiles()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;

            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(root);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                // 只取每个程序目录下的第一个可执行文件，避免把成千上万个 dll/exe 都塞进应用表
                string[] exes;
                try
                {
                    exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var exe in exes.Take(2))
                {
                    var name = Path.GetFileNameWithoutExtension(exe);
                    if (name.Contains("unins", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(name, exe, null, exe, 0);
                }
            }
        }
    }

    private void Add(string name, string launchPath, string? args, string iconPath, int iconIndex)
    {
        _entries.Add(new AppEntry
        {
            Name = name,
            LaunchPath = launchPath,
            Arguments = args,
            IconPath = iconPath,
            IconIndex = iconIndex,
            LowerName = name.ToLowerInvariant(),
            PinyinFull = PinyinUtil.ContainsChinese(name) ? PinyinUtil.ToFullPinyin(name) : string.Empty,
            PinyinInitials = PinyinUtil.ContainsChinese(name) ? PinyinUtil.ToInitials(name) : string.Empty,
            LowerFileName = Path.GetFileName(launchPath).ToLowerInvariant()
        });
    }

    private static HashSet<string> GetRunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (!string.IsNullOrEmpty(p.ProcessName)) set.Add(p.ProcessName + ".exe");
                }
                catch (Exception)
                {
                    // 进程已退出
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch (Exception)
        {
            // 忽略
        }
        return set;
    }
}
