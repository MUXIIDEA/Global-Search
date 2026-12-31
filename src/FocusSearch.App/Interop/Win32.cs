using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FocusSearch.App.Interop;

/// <summary>
/// 窗口相关的 Win32 能力：材质、圆角、深色模式、无边框、置顶、剪贴板监听、图标提取。
/// </summary>
internal static class Win32
{
    // —— DWM 属性 ——
    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    internal const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    internal const int DWMWA_MICA_EFFECT = 1029;

    internal const int DWMSBT_NONE = 1;
    internal const int DWMSBT_TRANSIENTWINDOW = 3; // 桌面亚克力
    internal const int DWMWCP_ROUND = 2;

    // —— 窗口样式 ——
    internal const int GWL_EXSTYLE = -20;
    internal const int WS_EX_TOOLWINDOW = 0x00000080; // 不出现在任务栏与 Alt+Tab
    internal const int WS_EX_NOACTIVATE = 0x08000000;
    internal const int WS_EX_LAYERED = 0x00080000;

    internal const int WM_HOTKEY = 0x0312;
    internal const int WM_CLIPBOARDUPDATE = 0x031D;
    internal const int WM_NCCALCSIZE = 0x0083;
    internal const int WM_DPICHANGED = 0x02E0;

    internal const uint MOD_ALT = 0x0001;
    internal const uint MOD_CONTROL = 0x0002;
    internal const uint MOD_SHIFT = 0x0004;
    internal const uint MOD_WIN = 0x0008;
    internal const uint MOD_NOREPEAT = 0x4000;

    internal const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("user32.dll")]
    internal static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    internal static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr SHGetFileInfo(
        string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge,
        IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    // —— 抓屏排除自身（液态玻璃折射需要窗口背后的画面）——
    internal const uint WDA_NONE = 0x00;
    internal const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <summary>
    /// 把窗口从抓屏中排除。窗口可见期间，截图、录屏、屏幕共享都拍不到它——这是抓取
    /// 窗口背后画面的必要代价。窗口隐藏后应调用 <see cref="RestoreCaptureAffinity"/> 恢复。
    /// </summary>
    internal static bool ExcludeFromCapture(IntPtr hwnd) =>
        SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);

    /// <summary>恢复窗口在抓屏中的可见性。</summary>
    internal static void RestoreCaptureAffinity(IntPtr hwnd) =>
        SetWindowDisplayAffinity(hwnd, WDA_NONE);

    private const int SM_REMOTESESSION = 0x1000;

    // 虚拟屏幕（多显示器并集），抓屏外扩量要钳在它之内
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetrics(int nIndex);

    /// <summary>虚拟屏幕矩形（物理像素）。</summary>
    internal static RECT GetVirtualScreen()
    {
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new RECT
        {
            Left = left,
            Top = top,
            Right = left + GetSystemMetrics(SM_CXVIRTUALSCREEN),
            Bottom = top + GetSystemMetrics(SM_CYVIRTUALSCREEN)
        };
    }

    /// <summary>当前是否处于远程桌面会话（材质会被系统抑制）。</summary>
    private static bool IsRemoteSession()
    {
        try
        {
            return GetSystemMetrics(SM_REMOTESESSION) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    internal const uint SHGFI_ICON = 0x000000100;
    internal const uint SHGFI_SMALLICON = 0x000000001;
    internal const uint SHGFI_LARGEICON = 0x000000000;
    internal const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;

    // —— 未公开 API：Win10 亚克力兜底 ——
    [StructLayout(LayoutKind.Sequential)]
    internal struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attrib;
        public IntPtr pvData;
        public int cbData;
    }

    internal const int WCA_ACCENT_POLICY = 19;
    internal const int ACCENT_DISABLED = 0;
    internal const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [DllImport("user32.dll")]
    internal static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    /// <summary>当前系统是否为 Windows 11 22H2 及以上。</summary>
    internal static bool IsWindows11_22H2OrLater =>
        Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22621;

    /// <summary>当前系统是否为 Windows 11 22000（第一版）。</summary>
    internal static bool IsWindows11_22000 =>
        Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000;

    /// <summary>当前系统是否为 Windows 10 1809 及以上。</summary>
    internal static bool IsWindows10_1809OrLater =>
        Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 17763;

    /// <summary>
    /// 材质三层降级（第五章第二节）。
    /// 1) Win11 22H2+：官方 DWMWA_SYSTEMBACKDROP_TYPE，桌面亚克力
    /// 2) Win11 22000：未公开的 Mica 开关
    /// 3) Win10 1809+：未公开的 SetWindowCompositionAttribute，失败则纯色兜底
    /// 返回值：材质模式标识；失败原因写入 <see cref="LastBackdropError"/>。
    /// </summary>
    internal static string ApplyBackdrop(IntPtr hwnd)
    {
        LastBackdropError = null;

        // 系统级抑制：关闭透明效果 / 高对比度 / 远程桌面，材质会被系统直接关掉
        if (!IsTransparencyEffectsEnabled())
        {
            LastBackdropError = "系统已关闭「透明效果」";
            return "solid";
        }

        if (System.Windows.SystemParameters.HighContrast)
        {
            LastBackdropError = "高对比度模式";
            return "solid";
        }

        if (IsRemoteSession())
        {
            LastBackdropError = "远程桌面会话";
            return "solid";
        }

        if (IsWindows11_22H2OrLater)
        {
            var type = DWMSBT_TRANSIENTWINDOW;
            var hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
            if (hr == 0)
            {
                return "acrylic-win11";
            }

            LastBackdropError = $"DWMWA_SYSTEMBACKDROP_TYPE 失败 hr=0x{hr:X8}";
            return "solid";
        }

        if (IsWindows11_22000)
        {
            var on = 1;
            var hr = DwmSetWindowAttribute(hwnd, DWMWA_MICA_EFFECT, ref on, sizeof(int));
            if (hr == 0)
            {
                return "mica-win11";
            }

            LastBackdropError = $"DWMWA_MICA_EFFECT 失败 hr=0x{hr:X8}";
            return "solid";
        }

        if (IsWindows10_1809OrLater)
        {
            var policy = new ACCENT_POLICY
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 0,
                GradientColor = 0x80FFFFFF,
                AnimationId = 0
            };

            var size = Marshal.SizeOf<ACCENT_POLICY>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attrib = WCA_ACCENT_POLICY,
                    pvData = ptr,
                    cbData = size
                };

                if (SetWindowCompositionAttribute(hwnd, ref data) != 0)
                {
                    return "acrylic-win10";
                }

                LastBackdropError = "SetWindowCompositionAttribute 返回失败";
                return "solid";
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        LastBackdropError = "系统版本低于 Windows 10 1809";
        return "solid";
    }

    /// <summary>最近一次 ApplyBackdrop 的失败原因，成功时为 null。</summary>
    internal static string? LastBackdropError { get; private set; }

    /// <summary>读系统「设置 → 个性化 → 颜色 → 透明效果」开关。</summary>
    private static bool IsTransparencyEffectsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("EnableTransparency");
            return value is not int i || i != 0;
        }
        catch (Exception)
        {
            // 读不到就按开启处理，交给后续探测
            return true;
        }
    }

    /// <summary>
    /// 关闭材质。液态玻璃运行时要走这条：玻璃层是不透明的，DWM 材质只会被白白盖住，
    /// 还会在四角留下一圈两种材质拼贴的月牙。三种材质模式都要能关干净，
    /// 否则窗口四角会露出没被玻璃覆盖的亚克力。
    /// </summary>
    internal static void ClearBackdrop(IntPtr hwnd)
    {
        if (IsWindows11_22H2OrLater)
        {
            var type = DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
            return;
        }

        if (IsWindows11_22000)
        {
            var off = 0;
            DwmSetWindowAttribute(hwnd, DWMWA_MICA_EFFECT, ref off, sizeof(int));
            return;
        }

        if (IsWindows10_1809OrLater)
        {
            var policy = new ACCENT_POLICY
            {
                AccentState = ACCENT_DISABLED,
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };

            var size = Marshal.SizeOf<ACCENT_POLICY>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attrib = WCA_ACCENT_POLICY,
                    pvData = ptr,
                    cbData = size
                };

                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
    }


    /// <summary>窗口圆角（Win11）。</summary>
    internal static void ApplyRoundedCorners(IntPtr hwnd)
    {
        if (!IsWindows11_22000) return;
        var preference = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }

    /// <summary>深色标题栏，与系统主题同步。</summary>
    internal static void ApplyDarkMode(IntPtr hwnd, bool dark)
    {
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>把窗口从任务栏与 Alt+Tab 列表中隐藏。</summary>
    internal static void HideFromTaskbar(IntPtr hwnd)
    {
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_TOOLWINDOW);
    }
}
