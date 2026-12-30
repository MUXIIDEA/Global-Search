using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 图标缓存（第七章第五节）。
/// 用 SHGetFileInfo 提取，Convert 后立即 DestroyIcon；按路径做 LRU 缓存，
/// 避免每次渲染都走一次 shell 调用（首次约 100ms）。
/// </summary>
public sealed class IconCache
{
    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();
    private readonly object _gate = new();
    private const int MaxEntries = 600;

    /// <summary>取图标；无图标时返回 null，由 UI 回落线性图标。</summary>
    public ImageSource? GetIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        lock (_gate)
        {
            if (_cache.TryGetValue(path, out var cached)) return cached;
        }

        var icon = Extract(path);

        lock (_gate)
        {
            if (_cache.ContainsKey(path)) return _cache[path];

            _cache[path] = icon;
            _order.Enqueue(path);
            while (_order.Count > MaxEntries)
            {
                var old = _order.Dequeue();
                _cache.Remove(old);
            }
        }

        return icon;
    }

    private static ImageSource? Extract(string path)
    {
        try
        {
            var info = default(Win32.SHFILEINFO);
            var flags = Win32.SHGFI_ICON | Win32.SHGFI_SMALLICON;
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                flags |= Win32.SHGFI_USEFILEATTRIBUTES;
            }

            var result = Win32.SHGetFileInfo(path, 0, ref info,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), flags);

            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                Win32.DestroyIcon(info.hIcon);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
