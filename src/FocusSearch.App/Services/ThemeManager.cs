using System.Windows;
using FocusSearch.Core.Models;
using Microsoft.Win32;

namespace FocusSearch.App.Services;

/// <summary>
/// 主题管理（FR-25）。支持浅色、深色、跟随系统三档；
/// 系统主题切换后无需重启即生效（轮询注册表，避开额外依赖）。
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private readonly System.Windows.Threading.DispatcherTimer _pollTimer;
    private ThemeMode _mode = ThemeMode.System;
    private bool _lastSystemDark;

    private const string PersonalizeKey =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public ThemeManager()
    {
        _lastSystemDark = ReadSystemDark();
        _pollTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _pollTimer.Tick += (_, _) => CheckSystemTheme();
        _pollTimer.Start();
    }

    /// <summary>主题变化事件，参数为当前是否深色。</summary>
    public event Action<bool>? ThemeChanged;

    /// <summary>当前生效的深色状态。</summary>
    public bool IsDark { get; private set; }

    public void Apply(ThemeMode mode)
    {
        _mode = mode;
        var dark = mode == ThemeMode.Dark || (mode == ThemeMode.System && ReadSystemDark());
        IsDark = dark;
        SwapDictionary(dark);
        ThemeChanged?.Invoke(dark);
    }

    private void CheckSystemTheme()
    {
        var systemDark = ReadSystemDark();
        if (systemDark == _lastSystemDark) return;
        _lastSystemDark = systemDark;

        if (_mode == ThemeMode.System)
        {
            Apply(ThemeMode.System);
        }
    }

    private static void SwapDictionary(bool dark)
    {
        var app = Application.Current;
        if (app is null) return;

        var dicts = app.Resources.MergedDictionaries;

        // 移除旧主题字典
        for (var i = dicts.Count - 1; i >= 0; i--)
        {
            var src = dicts[i].Source?.OriginalString ?? string.Empty;
            if (src.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dicts.RemoveAt(i);
            }
        }

        var uri = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative);
        dicts.Insert(0, new ResourceDictionary { Source = uri });

        // 保证通用样式在主题之后
        var hasCommon = dicts.Any(d =>
            (d.Source?.OriginalString ?? string.Empty).EndsWith("Common.xaml", StringComparison.OrdinalIgnoreCase));
        if (!hasCommon)
        {
            dicts.Add(new ResourceDictionary
            {
                Source = new Uri("Themes/Common.xaml", UriKind.Relative)
            });
        }
    }

    /// <summary>读系统主题：AppsUseLightTheme 为 0 表示深色。</summary>
    public static bool ReadSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int i) return i == 0;
        }
        catch (Exception)
        {
            // 读不到按浅色处理
        }
        return false;
    }

    public void Dispose() => _pollTimer.Stop();
}
