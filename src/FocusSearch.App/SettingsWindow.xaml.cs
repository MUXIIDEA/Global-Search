using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FocusSearch.App.Services;
using FocusSearch.Core.Models;

namespace FocusSearch.App;

/// <summary>
/// 设置面板（FR-24）。可配置热键、结果来源开关、索引范围与排除目录、
/// 剪贴板保留时长、主题、开机自启。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly AppHost _host;
    private bool _loading;
    private readonly DispatcherTimer _statusTimer;

    public SettingsWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => RefreshStatus();

        Loaded += (_, _) =>
        {
            LoadFromSettings();
            RefreshStatus();
            _statusTimer.Start();
        };

        Closed += (_, _) => _statusTimer.Stop();
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = _host.Settings.Current;

        SelectByTag(HotkeyPreset, DescribePreset(s.HotkeyModifiers, s.HotkeyVirtualKey));
        SelectByTag(ThemeBox, s.Theme switch
        {
            ThemeMode.Light => "light",
            ThemeMode.Dark => "dark",
            _ => "system"
        });

        AutoStartBox.IsChecked = s.AutoStart;
        ReduceMotionBox.IsChecked = s.ReduceMotion;
        LiquidGlassBox.IsChecked = s.LiquidGlass;

        EnableAppsBox.IsChecked = s.EnableApps;
        EnableFilesBox.IsChecked = s.EnableFiles;
        EnableSettingsBox.IsChecked = s.EnableSettings;
        EnableCalculationBox.IsChecked = s.EnableCalculation;
        EnableActionsBox.IsChecked = s.EnableActions;
        EnableWebBox.IsChecked = s.EnableWebFallback;

        ClipboardEnabledBox.IsChecked = s.ClipboardEnabled;
        SelectByTag(RetentionBox, s.ClipboardRetention switch
        {
            ClipboardRetention.Minutes30 => "m30",
            ClipboardRetention.Days7 => "d7",
            _ => "h8"
        });

        IndexRootsBox.Text = string.Join(Environment.NewLine, s.IndexRoots);
        ExcludedBox.Text = string.Join(Environment.NewLine, s.ExcludedDirectories);

        ScriptList.ItemsSource = s.ScriptActions;
        PhraseList.ItemsSource = s.Phrases.Select(kv => new { kv.Key, kv.Value }).ToList();

        _loading = false;
    }

    private static void SelectByTag(ComboBox box, string tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if ((item.Tag as string) == tag)
            {
                box.SelectedItem = item;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    private static string DescribePreset(uint modifiers, uint vk)
    {
        if (vk != 0x20) return "alt-space";
        return modifiers switch
        {
            0x0001 => "alt-space",
            0x0003 => "ctrl-alt-space",
            0x0005 => "alt-shift-space",
            0x0006 => "ctrl-shift-space",
            0x0002 => "ctrl-space",
            _ => "alt-space"
        };
    }

    private static (uint Modifiers, uint Vk) ParsePreset(string tag) => tag switch
    {
        "ctrl-alt-space" => (0x0003u, 0x20u),
        "alt-shift-space" => (0x0005u, 0x20u),
        "ctrl-shift-space" => (0x0006u, 0x20u),
        "ctrl-space" => (0x0002u, 0x20u),
        _ => (0x0001u, 0x20u)
    };

    private void HotkeyPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (HotkeyPreset.SelectedItem is not ComboBoxItem { Tag: string tag }) return;

        var (modifiers, vk) = ParsePreset(tag);
        var s = _host.Settings.Current;
        s.HotkeyModifiers = modifiers;
        s.HotkeyVirtualKey = vk;
        _host.Settings.Save();

        var ok = _host.ApplyHotkey();
        HotkeyStatus.Text = ok
            ? $"已注册：{HotkeyService.Describe(modifiers, vk)}"
            : $"注册失败：{_host.Hotkey.LastError}";
    }

    private void SettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var s = _host.Settings.Current;

        s.AutoStart = AutoStartBox.IsChecked == true;
        s.ReduceMotion = ReduceMotionBox.IsChecked == true;
        s.LiquidGlass = LiquidGlassBox.IsChecked == true;

        s.EnableApps = EnableAppsBox.IsChecked == true;
        s.EnableFiles = EnableFilesBox.IsChecked == true;
        s.EnableSettings = EnableSettingsBox.IsChecked == true;
        s.EnableCalculation = EnableCalculationBox.IsChecked == true;
        s.EnableActions = EnableActionsBox.IsChecked == true;
        s.EnableWebFallback = EnableWebBox.IsChecked == true;

        s.ClipboardEnabled = ClipboardEnabledBox.IsChecked == true;
        s.ClipboardRetention = ((RetentionBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "m30" => ClipboardRetention.Minutes30,
            "d7" => ClipboardRetention.Days7,
            _ => ClipboardRetention.Hours8
        };

        if (ThemeBox.SelectedItem is ComboBoxItem { Tag: string themeTag })
        {
            s.Theme = themeTag switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                _ => ThemeMode.System
            };
        }

        s.IndexRoots = SplitLines(IndexRootsBox.Text);
        s.ExcludedDirectories = SplitLines(ExcludedBox.Text);

        _host.Settings.Save();
        _host.ApplySettings();
        RefreshStatus();
    }

    private static List<string> SplitLines(string text) =>
        text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

    private void RefreshStatus()
    {
        var stats = _host.Index.Statistics;

        IndexStatus.Text =
            $"状态：{stats.State}　模式：{stats.Mode}\r\n" +
            $"文件 {stats.FileCount:N0} 个，文件夹 {stats.DirectoryCount:N0} 个，" +
            $"索引内存估算 {stats.MemoryEstimateBytes / 1024.0 / 1024.0:F1} MB\r\n" +
            $"卷：{string.Join("、", stats.Volumes)}\r\n" +
            $"最近全量构建：{(stats.LastFullBuild?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未完成")}\r\n" +
            $"最近增量更新：{(stats.LastIncremental?.ToString("yyyy-MM-dd HH:mm:ss") ?? "无")}\r\n" +
            $"消息：{stats.Message}";

        ClipboardCount.Text = $"当前 { _host.Clipboard.Count } 条";
        HistoryCount.Text = $"当前 { _host.Settings.Current.SearchHistory.Count } 条";

        var currency = _host.Engine.Currency;
        CurrencyStatus.Text = currency.IsAvailable
            ? $"汇率来源：{_host.Settings.Current.CurrencySource}；最近更新 {currency.LastUpdated.ToLocalTime():yyyy-MM-dd HH:mm}"
            : $"汇率来源：{_host.Settings.Current.CurrencySource}；当前不可用（离线或未获取）";
    }

    private void RebuildIndex_Click(object sender, RoutedEventArgs e)
    {
        // Reset 里要等构建线程收尾（最多 5 秒），放后台跑，免得设置窗与主窗一起卡住
        Task.Run(() => _host.RebuildIndex());
        RefreshStatus();
    }

    private void ClearClipboard_Click(object sender, RoutedEventArgs e)
    {
        _host.Clipboard.Clear();
        RefreshStatus();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _host.Settings.Current.SearchHistory.Clear();
        _host.Settings.Save();
        RefreshStatus();
    }

    private void AddScript_Click(object sender, RoutedEventArgs e)
    {
        var name = ScriptName.Text.Trim();
        var command = ScriptCommand.Text.Trim();
        if (name.Length == 0 || command.Length == 0) return;

        var entry = new ScriptActionEntry
        {
            Name = name,
            Command = command,
            Arguments = ScriptArgs.Text.Trim(),
            HighRisk = ScriptHighRisk.IsChecked == true
        };

        var list = _host.Settings.Current.ScriptActions;
        list.Add(entry);
        _host.Settings.Save();

        ScriptList.ItemsSource = null;
        ScriptList.ItemsSource = list;

        ScriptName.Text = string.Empty;
        ScriptCommand.Text = string.Empty;
        ScriptArgs.Text = string.Empty;
    }

    private void RemoveScript_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptList.SelectedItem is not ScriptActionEntry entry) return;

        var list = _host.Settings.Current.ScriptActions;
        list.Remove(entry);
        _host.Settings.Save();

        ScriptList.ItemsSource = null;
        ScriptList.ItemsSource = list;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
