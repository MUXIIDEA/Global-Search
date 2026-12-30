namespace FocusSearch.Core.Models;

/// <summary>主题档位。</summary>
public enum ThemeMode
{
    Light,
    Dark,
    System
}

/// <summary>剪贴板保留时长。</summary>
public enum ClipboardRetention
{
    Minutes30,
    Hours8,
    Days7
}

/// <summary>
/// 应用配置，持久化为 %APPDATA%\FocusSearch\settings.json。
/// 所有默认值与需求报告的建议初值对齐。
/// </summary>
public sealed class AppSettings
{
    // —— FR-01 热键 ——
    /// <summary>修饰键位掩码（MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8）。</summary>
    public uint HotkeyModifiers { get; set; } = 0x0001;

    /// <summary>主键虚拟键码，默认 VK_SPACE=0x20。</summary>
    public uint HotkeyVirtualKey { get; set; } = 0x20;

    // —— FR-06 开机自启 ——
    public bool AutoStart { get; set; } = true;

    // —— FR-24 结果来源开关 ——
    public bool EnableApps { get; set; } = true;
    public bool EnableFiles { get; set; } = true;
    public bool EnableSettings { get; set; } = true;
    public bool EnableCalculation { get; set; } = true;
    public bool EnableActions { get; set; } = true;
    public bool EnableWebFallback { get; set; } = true;

    // —— FR-17 剪贴板 ——
    /// <summary>默认关闭，需用户显式开启。</summary>
    public bool ClipboardEnabled { get; set; }
    public ClipboardRetention ClipboardRetention { get; set; } = ClipboardRetention.Hours8;

    // —— FR-24 索引 ——
    /// <summary>索引范围：空表示全部本地固定盘。</summary>
    public List<string> IndexRoots { get; set; } = new();

    public List<string> ExcludedDirectories { get; set; } = new()
    {
        @"C:\Windows\WinSxS",
        @"C:\$Recycle.Bin",
        @"C:\System Volume Information",
        @"C:\ProgramData\Microsoft\Windows\WER"
    };

    // —— FR-25 主题 / 动效 ——
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public bool ReduceMotion { get; set; }

    /// <summary>
    /// 液态玻璃：窗口边缘折射背后的画面，带色散与轮廓高光。
    /// 开启后窗口可见期间会被排除出抓屏，截图、录屏、屏幕共享都拍不到它。
    /// </summary>
    public bool LiquidGlass { get; set; } = true;

    // —— FR-03 位置记忆 ——
    public double? LastLeft { get; set; }
    public double? LastTop { get; set; }

    // —— FR-16 货币 ——
    /// <summary>汇率数据源说明，设置中可见。</summary>
    public string CurrencySource { get; set; } = "https://open.er-api.com/v6/latest/USD（每 6 小时刷新）";

    // —— FR-19 脚本动作 ——
    public List<ScriptActionEntry> ScriptActions { get; set; } = new();

    // —— FR-20 快捷短语 ——
    public Dictionary<string, string> Phrases { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["锁屏"] = "sys.lock",
        ["截图"] = "sys.screenshot",
        ["计算器"] = "sys.calc",
        ["深色"] = "sys.theme.dark",
        ["浅色"] = "sys.theme.light"
    };

    // —— FR-26 搜索历史 ——
    public List<string> SearchHistory { get; set; } = new();
}

/// <summary>用户注册的脚本动作。</summary>
public sealed class ScriptActionEntry
{
    public required string Name { get; init; }
    public required string Command { get; init; }

    /// <summary>参数模板，可用 {query} 占位当前输入。</summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>工作目录。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>是否高风险（执行前确认）。</summary>
    public bool HighRisk { get; init; }

    /// <summary>触发短语，2~3 个字母。</summary>
    public string? Phrase { get; init; }

    /// <summary>关键词别名。</summary>
    public List<string> Keywords { get; init; } = new();
}
