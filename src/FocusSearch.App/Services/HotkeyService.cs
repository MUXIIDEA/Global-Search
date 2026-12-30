using System.Runtime.InteropServices;
using System.Windows.Interop;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 全局热键（FR-01）。
/// 用 RegisterHotKey + MOD_NOREPEAT，不用低级键盘钩子：
/// 钩子会经过全系统每次按键、超过阈值被静默移除、前台为管理员窗口时收不到按键，还易被误判为键盘记录。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _registered;
    private const int HotkeyId = 0x0001; // 必须在 0x0000..=0xBFFF

    /// <summary>热键被按下。</summary>
    public event Action? Pressed;

    /// <summary>当前是否已注册成功。</summary>
    public bool IsRegistered => _registered;

    /// <summary>最近一次注册失败的原因。</summary>
    public string? LastError { get; private set; }

    /// <summary>注册热键。返回是否成功。</summary>
    public bool Register(uint modifiers, uint virtualKey)
    {
        EnsureMessageWindow();

        Unregister();

        var ok = Win32.RegisterHotKey(_hwnd, HotkeyId, modifiers | Win32.MOD_NOREPEAT, virtualKey);
        if (!ok)
        {
            var err = Marshal.GetLastWin32Error();
            LastError = err == Win32.ERROR_HOTKEY_ALREADY_REGISTERED
                ? "该组合键已被其他程序或系统占用，请更换组合键"
                : $"热键注册失败（错误码 {err}），请更换组合键";
            _registered = false;
            return false;
        }

        LastError = null;
        _registered = true;
        return true;
    }

    public void Unregister()
    {
        if (_hwnd != IntPtr.Zero && _registered)
        {
            Win32.UnregisterHotKey(_hwnd, HotkeyId);
        }
        _registered = false;
    }

    private void EnsureMessageWindow()
    {
        if (_source is not null) return;

        // 消息专用窗口：只用来收 WM_HOTKEY，不参与显示
        var parameters = new HwndSourceParameters("FocusSearchHotkeyWindow")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        _source?.RemoveHook(WndProc);
        _source?.Dispose();
        _source = null;
    }

    /// <summary>把修饰键与虚拟键码转成可读文本。</summary>
    public static string Describe(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>(4);
        if ((modifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & Win32.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & Win32.MOD_WIN) != 0) parts.Add("Win");

        var keyName = virtualKey switch
        {
            0x20 => "空格",
            0x0D => "Enter",
            0x1B => "Esc",
            0x09 => "Tab",
            >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
            >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
            >= 0x70 and <= 0x87 => "F" + (virtualKey - 0x6F),
            _ => $"VK_{virtualKey:X2}"
        };

        parts.Add(keyName);
        return string.Join("+", parts);
    }
}
