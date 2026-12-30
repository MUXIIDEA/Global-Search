using System.Drawing;
using System.Windows;
using FocusSearch.App.Services;
using FocusSearch.Core.Clipboard;
using FocusSearch.Core.Config;
using FocusSearch.Core.Index;
using FocusSearch.Core.Models;
using FocusSearch.Core.Search;
using Forms = System.Windows.Forms;

namespace FocusSearch.App;

/// <summary>
/// 应用宿主：组装各服务、管理托盘、热键、索引与设置窗口。
/// 主窗口默认隐藏，只在托盘留图标（FR-05）。
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly ClipboardHistory _clipboard;
    private readonly UsageStore _usage;
    private readonly FileIndex _index;
    private readonly SearchEngine _engine;
    private readonly IconCache _icons;
    private readonly ThemeManager _theme;
    private readonly ClipboardListener _clipboardListener;
    private readonly HotkeyService _hotkey;
    private readonly ActionExecutor _executor;
    private readonly MainWindow _window;
    private readonly Forms.NotifyIcon _tray;

    private SettingsWindow? _settingsWindow;

    public AppHost()
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FocusSearch");

        _settingsService = new SettingsService(dataDir);
        _clipboard = new ClipboardHistory(dataDir);
        _usage = new UsageStore(dataDir);

        _index = new FileIndex
        {
            ExcludedDirectories = _settingsService.Current.ExcludedDirectories,
            IndexRoots = _settingsService.Current.IndexRoots
        };

        _engine = new SearchEngine(_index, _clipboard, _usage, () => _settingsService.Current);

        _icons = new IconCache();
        _theme = new ThemeManager();
        _clipboardListener = new ClipboardListener();
        _hotkey = new HotkeyService();

        _executor = new ActionExecutor(_settingsService, _clipboard, _clipboardListener, _theme);

        _window = new MainWindow(_engine, _settingsService, _icons, _executor, _theme, _clipboard);

        _theme.Apply(_settingsService.Current.Theme);

        _hotkey.Pressed += () => _window.ToggleWindow();

        _clipboardListener.Changed += payload =>
        {
            var settings = _settingsService.Current;
            if (!settings.ClipboardEnabled) return;

            if (payload.Files is { Count: > 0 })
            {
                _clipboard.AddFiles(payload.Files, payload.SourceProcess, settings.ClipboardRetention);
            }
            else if (payload.ImagePng is { Length: > 0 })
            {
                _clipboard.AddImage(payload.ImagePng, payload.SourceProcess, settings.ClipboardRetention);
            }
            else if (!string.IsNullOrEmpty(payload.Text))
            {
                _clipboard.AddText(payload.Text, payload.SourceProcess, settings.ClipboardRetention);
            }
        };

        _tray = CreateTray();

        // 开机自启：与设置保持一致
        AutoStartService.SetEnabled(_settingsService.Current.AutoStart);

        ApplyHotkey();
    }

    /// <summary>启动后调用：开始建索引、启动剪贴板监听。</summary>
    public void Start()
    {
        _window.EnsureHandle();   // 只建句柄，不显示，避免启动闪屏

        var settings = _settingsService.Current;
        var hotkeyOk = ApplyHotkey();

        Log($"启动：热键 {HotkeyService.Describe(settings.HotkeyModifiers, settings.HotkeyVirtualKey)} " +
            $"注册={(hotkeyOk ? "成功" : "失败：" + _hotkey.LastError)}；主题={settings.Theme}；" +
            $"剪贴板历史={(settings.ClipboardEnabled ? "开" : "关")}");

        Log($"材质：模式={_window.BackdropMode}" +
            (_window.BackdropError is null ? string.Empty : $" 降级原因={_window.BackdropError}") +
            $"；液态玻璃={_window.GlassMode}");

        _index.StartBuild();
        _index.StartIncrementalWatcher();

        if (settings.ClipboardEnabled)
        {
            _clipboardListener.Start();
        }

        // 索引构建完成后记一条日志，方便排查降级原因
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        timer.Tick += (_, _) =>
        {
            var state = _index.Statistics.State;
            if (state is IndexState.Building or IndexState.NotStarted) return;

            var s = _index.Statistics;
            Log($"索引：状态={s.State} 模式={s.Mode} 文件={s.FileCount} 目录={s.DirectoryCount} " +
                $"内存估算={s.MemoryEstimateBytes / 1024.0 / 1024.0:F1}MB 消息={s.Message}");
            timer.Stop();
        };
        timer.Start();
    }

    private void Log(string message)
    {
        try
        {
            var path = Path.Combine(_settingsService.DataDirectory, "focussearch.log");
            File.AppendAllText(path,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 日志写不进去不影响运行
        }
    }

    public MainWindow Window => _window;

    public SettingsService Settings => _settingsService;

    public FileIndex Index => _index;

    public ClipboardHistory Clipboard => _clipboard;

    public SearchEngine Engine => _engine;

    public HotkeyService Hotkey => _hotkey;

    // ———————————————————————————— 热键 ————————————————————————————

    /// <summary>按当前设置注册热键，返回是否成功。</summary>
    public bool ApplyHotkey()
    {
        var s = _settingsService.Current;
        return _hotkey.Register(s.HotkeyModifiers, s.HotkeyVirtualKey);
    }

    // ———————————————————————————— 设置 ————————————————————————————

    public void OpenSettings()
    {
        if (_settingsWindow is null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>设置变更后统一生效。</summary>
    public void ApplySettings()
    {
        var s = _settingsService.Current;

        _theme.Apply(s.Theme);
        AutoStartService.SetEnabled(s.AutoStart);

        // 索引范围/排除目录改了必须重建，否则用户改完看不到任何变化
        var indexScopeChanged =
            !s.IndexRoots.SequenceEqual(_index.IndexRoots, StringComparer.OrdinalIgnoreCase) ||
            !s.ExcludedDirectories.SequenceEqual(_index.ExcludedDirectories, StringComparer.OrdinalIgnoreCase);

        _index.ExcludedDirectories = s.ExcludedDirectories;
        _index.IndexRoots = s.IndexRoots;

        if (indexScopeChanged) Task.Run(() => RebuildIndex());

        if (s.ClipboardEnabled) _clipboardListener.Start();
        else _clipboardListener.Stop();

        _window.ApplyGlassSetting();
    }

    /// <summary>重建索引。</summary>
    public void RebuildIndex()
    {
        _index.Reset();
        _index.StartBuild();
    }

    // ———————————————————————————— 托盘 ————————————————————————————

    private Forms.NotifyIcon CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开聚焦搜索", null, (_, _) => _window.ShowWindow());
        menu.Items.Add("设置…", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Shutdown());

        var icon = new Forms.NotifyIcon
        {
            Text = "聚焦搜索",
            Visible = true,
            ContextMenuStrip = menu,
            Icon = LoadAppIcon()
        };

        icon.DoubleClick += (_, _) => _window.ShowWindow();
        return icon;
    }

    /// <summary>托盘图标取可执行文件自带的图标，取不到时退回系统默认图标。</summary>
    private static Icon LoadAppIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                var icon = Icon.ExtractAssociatedIcon(path);
                if (icon is not null) return icon;
            }
        }
        catch (Exception)
        {
            // 提取失败就用默认图标，不影响启动
        }

        return SystemIcons.Application;
    }

    /// <summary>退出：释放热键与图标（FR-05 退出后热键立即释放）。</summary>
    public void Shutdown()
    {
        _engine.SaveUsage();
        _settingsService.Save();

        Dispose();

        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _tray.Visible = false; _tray.Dispose(); } catch (Exception) { /* 忽略 */ }
        try { _hotkey.Dispose(); } catch (Exception) { /* 忽略 */ }
        try { _clipboardListener.Dispose(); } catch (Exception) { /* 忽略 */ }
        try { _index.Dispose(); } catch (Exception) { /* 忽略 */ }
        try { _theme.Dispose(); } catch (Exception) { /* 忽略 */ }
        try { _engine.Dispose(); } catch (Exception) { /* 忽略 */ }
    }

    private bool _disposed;
}
