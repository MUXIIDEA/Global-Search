using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using FocusSearch.App.Interop;
using FocusSearch.Core.Models;

namespace FocusSearch.App.Services;

/// <summary>剪贴板变化载荷。</summary>
public sealed class ClipboardPayload
{
    public string? Text { get; init; }
    public byte[]? ImagePng { get; init; }
    public IReadOnlyList<string>? Files { get; init; }
    public string? SourceProcess { get; init; }
}

/// <summary>
/// 剪贴板监听（FR-17、第七章第五节）。
/// 用 AddClipboardFormatListener + WM_CLIPBOARDUPDATE，
/// 优于旧剪贴板查看器链；不用 GetClipboardSequenceNumber 轮询。
/// </summary>
public sealed class ClipboardListener : IDisposable
{
    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _listening;
    private bool _suppressNext;

    /// <summary>剪贴板出现新内容。</summary>
    public event Action<ClipboardPayload>? Changed;

    /// <summary>本程序自己写入剪贴板时调用，避免把自己的写入记进历史。</summary>
    public void SuppressNext() => _suppressNext = true;

    public void Start()
    {
        EnsureWindow();
        if (_listening) return;
        _listening = Win32.AddClipboardFormatListener(_hwnd);
    }

    public void Stop()
    {
        if (_listening && _hwnd != IntPtr.Zero)
        {
            Win32.RemoveClipboardFormatListener(_hwnd);
        }
        _listening = false;
    }

    private void EnsureWindow()
    {
        if (_source is not null) return;

        var parameters = new HwndSourceParameters("FocusSearchClipboardWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_CLIPBOARDUPDATE)
        {
            handled = true;
            if (_suppressNext)
            {
                _suppressNext = false;
                return IntPtr.Zero;
            }

            // 剪贴板可能正被别的进程占用，延后一点再读
            _ = Task.Delay(60).ContinueWith(_ =>
            {
                Application.Current?.Dispatcher.BeginInvoke(ReadClipboard);
            });
        }
        return IntPtr.Zero;
    }

    private void ReadClipboard()
    {
        try
        {
            var source = GetForegroundProcessName();

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (files.Count > 0)
                {
                    Changed?.Invoke(new ClipboardPayload { Files = files, SourceProcess = source });
                    return;
                }
            }

            if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image is not null)
                {
                    using var ms = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    encoder.Save(ms);

                    Changed?.Invoke(new ClipboardPayload
                    {
                        ImagePng = ms.ToArray(),
                        SourceProcess = source
                    });
                    return;
                }
            }

            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    Changed?.Invoke(new ClipboardPayload { Text = text, SourceProcess = source });
                }
            }
        }
        catch (Exception)
        {
            // 剪贴板被占用或内容格式异常，跳过本次
        }
    }

    private static string? GetForegroundProcessName()
    {
        try
        {
            var hwnd = Win32.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;

            Win32.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return null;

            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        Stop();
        _source?.RemoveHook(WndProc);
        _source?.Dispose();
        _source = null;
    }
}
