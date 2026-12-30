using FocusSearch.Core.Models;
using FocusSearch.Core.Text;

namespace FocusSearch.Core.Providers;

/// <summary>
/// 系统设置搜索（FR-10）。
/// 覆盖 ms-settings 常用 URI 与控制面板经典项。表为内置静态数据，可随版本补充。
/// </summary>
public sealed class SettingsProvider : ISearchProvider
{
    private sealed record SettingItem(string Title, string Uri, string[] Keywords, string Category);

    private static readonly SettingItem[] Items =
    {
        // —— 网络与 Internet ——
        new("网络和 Internet", "ms-settings:network", new[]{"网络","internet","wifi","无线"}, "网络"),
        new("WLAN", "ms-settings:network-wifi", new[]{"wifi","wlan","无线网络","无线"}, "网络"),
        new("以太网", "ms-settings:network-ethernet", new[]{"以太网","有线","ethernet"}, "网络"),
        new("VPN", "ms-settings:network-vpn", new[]{"vpn","虚拟专用网"}, "网络"),
        new("飞行模式", "ms-settings:network-airplanemode", new[]{"飞行模式","airplane"}, "网络"),
        new("移动热点", "ms-settings:network-mobilehotspot", new[]{"热点","移动热点","hotspot"}, "网络"),
        new("代理", "ms-settings:network-proxy", new[]{"代理","proxy"}, "网络"),

        // —— 蓝牙与设备 ——
        new("蓝牙和其他设备", "ms-settings:bluetooth", new[]{"蓝牙","bluetooth","设备"}, "设备"),
        new("打印机和扫描仪", "ms-settings:printers", new[]{"打印机","打印","扫描仪","printer"}, "设备"),
        new("鼠标", "ms-settings:mousemain", new[]{"鼠标","mouse"}, "设备"),
        new("触控板", "ms-settings:devices-touchpad", new[]{"触控板","触摸板","touchpad"}, "设备"),
        new("键盘", "ms-settings:keyboard", new[]{"键盘","keyboard"}, "设备"),
        new("电源和电池", "ms-settings:powersleep", new[]{"电源","电池","省电","power","battery"}, "设备"),
        new("存储", "ms-settings:storagesense", new[]{"存储","储存空间","磁盘","storage"}, "系统"),
        new("存储感知", "ms-settings:storagepolicies", new[]{"存储感知","自动清理"}, "系统"),

        // —— 系统 ——
        new("显示", "ms-settings:display", new[]{"显示","显示器","屏幕","分辨率","display"}, "系统"),
        new("声音", "ms-settings:sound", new[]{"声音","音频","音量","sound"}, "系统"),
        new("通知", "ms-settings:notifications", new[]{"通知","消息","notification"}, "系统"),
        new("专注助手", "ms-settings:quiethours", new[]{"专注","勿扰","专注助手"}, "系统"),
        new("电源", "ms-settings:powersleep", new[]{"电源","睡眠","休眠"}, "系统"),
        new("多任务", "ms-settings:multitasking", new[]{"多任务","虚拟桌面","snap"}, "系统"),
        new("平板模式", "ms-settings:tabletmode", new[]{"平板模式","tablet"}, "系统"),
        new("关于", "ms-settings:about", new[]{"关于","系统信息","版本","about"}, "系统"),
        new("重命名此电脑", "ms-settings:about", new[]{"重命名","计算机名"}, "系统"),

        // —— 个性化 ——
        new("个性化", "ms-settings:personalization", new[]{"个性化","主题","壁纸","personalization"}, "个性化"),
        new("背景", "ms-settings:personalization-background", new[]{"背景","壁纸","桌面背景","wallpaper"}, "个性化"),
        new("颜色", "ms-settings:personalization-colors", new[]{"颜色","深色","浅色","主题色","color"}, "个性化"),
        new("主题", "ms-settings:personalization-themes", new[]{"主题","theme"}, "个性化"),
        new("锁屏界面", "ms-settings:lockscreen", new[]{"锁屏","锁屏界面","lock screen"}, "个性化"),
        new("任务栏", "ms-settings:taskbar", new[]{"任务栏","taskbar"}, "个性化"),
        new("开始菜单", "ms-settings:personalization-start", new[]{"开始","开始菜单","start"}, "个性化"),
        new("字体", "ms-settings:fonts", new[]{"字体","font"}, "个性化"),

        // —— 应用 ——
        new("应用和功能", "ms-settings:appsfeatures", new[]{"应用","程序","卸载","apps"}, "应用"),
        new("默认应用", "ms-settings:defaultapps", new[]{"默认应用","默认程序"}, "应用"),
        new("启动", "ms-settings:startupapps", new[]{"启动","开机启动","登录项","startup"}, "应用"),
        new("可选功能", "ms-settings:optionalfeatures", new[]{"可选功能","功能"}, "应用"),

        // —— 账户 ——
        new("账户", "ms-settings:yourinfo", new[]{"账户","用户","账号","account"}, "账户"),
        new("登录选项", "ms-settings:signinoptions", new[]{"登录","密码","指纹","pin","登录选项"}, "账户"),
        new("家庭和其他用户", "ms-settings:otherusers", new[]{"家庭","其他用户"}, "账户"),

        // —— 时间和语言 ——
        new("时间和语言", "ms-settings:dateandtime", new[]{"时间","日期","时区","time","date"}, "时间"),
        new("区域和语言", "ms-settings:regionlanguage", new[]{"区域","语言","language"}, "时间"),
        new("输入法", "ms-settings:keyboard", new[]{"输入法","输入法设置"}, "时间"),

        // —— 隐私与安全 ——
        new("隐私和安全性", "ms-settings:privacy", new[]{"隐私","安全","privacy"}, "隐私"),
        new("Windows 安全中心", "ms-settings:windowsdefender", new[]{"安全","病毒","防火墙","defender","杀毒"}, "隐私"),
        new("防火墙和网络保护", "ms-settings:windowsdefender-firewall", new[]{"防火墙","firewall"}, "隐私"),
        new("位置", "ms-settings:privacy-location", new[]{"位置","定位","location"}, "隐私"),
        new("摄像头", "ms-settings:privacy-webcam", new[]{"摄像头","相机","camera"}, "隐私"),
        new("麦克风", "ms-settings:privacy-microphone", new[]{"麦克风","话筒","microphone"}, "隐私"),
        new("屏幕使用时间", "ms-settings:privacy", new[]{"屏幕使用时间"}, "隐私"),

        // —— 更新 ——
        new("Windows 更新", "ms-settings:windowsupdate", new[]{"更新","windows更新","update"}, "更新"),
        new("恢复", "ms-settings:recovery", new[]{"恢复","重置","还原"}, "更新"),

        // —— 控制面板经典项 ——
        new("控制面板", "control", new[]{"控制面板","control panel"}, "控制面板"),
        new("设备管理器", "devmgmt.msc", new[]{"设备管理器","驱动","device manager"}, "控制面板"),
        new("磁盘管理", "diskmgmt.msc", new[]{"磁盘管理","分区","disk"}, "控制面板"),
        new("任务管理器", "taskmgr", new[]{"任务管理器","进程","task manager"}, "控制面板"),
        new("注册表编辑器", "regedit", new[]{"注册表","regedit"}, "控制面板"),
        new("命令提示符", "cmd", new[]{"命令提示符","cmd","终端"}, "控制面板"),
        new("服务", "services.msc", new[]{"服务","services"}, "控制面板"),
        new("计算机管理", "compmgmt.msc", new[]{"计算机管理"}, "控制面板"),
        new("系统配置", "msconfig", new[]{"系统配置","msconfig"}, "控制面板"),
        new("环境变量", "rundll32.exe sysdm.cpl,EditEnvironmentVariables", new[]{"环境变量","environment"}, "控制面板"),
        new("系统属性", "sysdm.cpl", new[]{"系统属性","高级系统设置"}, "控制面板"),
        new("网络连接", "ncpa.cpl", new[]{"网络连接","网卡"}, "控制面板"),
        new("声音设置（控制面板）", "mmsys.cpl", new[]{"声音设备","播放设备"}, "控制面板"),
        new("日期和时间（控制面板）", "timedate.cpl", new[]{"日期时间","时钟"}, "控制面板"),
        new("用户账户（控制面板）", "netplwiz", new[]{"用户账户","netplwiz"}, "控制面板"),
        new("程序和功能", "appwiz.cpl", new[]{"程序和功能","卸载程序"}, "控制面板"),
        new("电源选项", "powercfg.cpl", new[]{"电源选项","电源计划"}, "控制面板"),
        new("显示设置（控制面板）", "desk.cpl", new[]{"显示设置","屏幕分辨率"}, "控制面板")
    };

    private readonly List<(SettingItem Item, string PinyinFull, string PinyinInitials)> _indexed;

    public SettingsProvider()
    {
        _indexed = Items.Select(i => (
            i,
            PinyinUtil.ContainsChinese(i.Title) ? PinyinUtil.ToFullPinyin(i.Title) : string.Empty,
            PinyinUtil.ContainsChinese(i.Title) ? PinyinUtil.ToInitials(i.Title) : string.Empty
        )).ToList();
    }

    public string Name => "系统设置";

    public bool CanHandle(SearchQuery query)
    {
        if (query.IsEmpty) return false;
        if (query.Mode is BrowseMode.Files or BrowseMode.Clipboard or BrowseMode.Actions) return false;
        return query.Intent == QueryIntent.Keyword;
    }

    public IReadOnlyList<SearchResult> Search(SearchQuery query)
    {
        var results = new List<SearchResult>();

        foreach (var (item, pinyinFull, pinyinInitials) in _indexed)
        {
            var match = TextMatcher.Match(query.LowerKeyword, item.Title, pinyinFull, pinyinInitials);

            if (!match.IsMatch)
            {
                // 关键词命中也算（例如输入「蓝牙」命中「蓝牙和其他设备」，输入 bluetooth 命中英文关键词）
                var keywordHit = item.Keywords.Any(k =>
                    k.Contains(query.LowerKeyword, StringComparison.OrdinalIgnoreCase) ||
                    query.LowerKeyword.Contains(k, StringComparison.OrdinalIgnoreCase));

                if (!keywordHit) continue;

                results.Add(Build(item, 74, Array.Empty<(int, int)>()));
                continue;
            }

            results.Add(Build(item, match.Score, match.Highlights));
        }

        return results;
    }

    private SearchResult Build(SettingItem item, double score, IReadOnlyList<(int, int)> highlights)
    {
        return new SearchResult
        {
            Kind = ResultKind.Setting,
            Title = item.Title,
            Subtitle = $"系统设置 · {item.Category}",
            Path = item.Uri,
            ActionId = "setting.open",
            ActionArg = item.Uri,
            Score = score,
            Highlights = highlights,
            Source = Name,
            QuickActions = new[]
            {
                new QuickAction { Label = "复制设置 URI", ActionId = "clip.copy", ActionArg = item.Uri }
            }
        };
    }
}
