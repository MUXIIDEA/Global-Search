using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 抓取窗口背后的屏幕画面，作为液态玻璃的折射背景。
///
/// 要点：
/// 1) 抓屏区域必须比窗口大一圈（padding）。折射会把背景拉向中心，
///    边缘处要采的是"窗口外面"的内容；抓屏区域等于窗口时，采样越界只能钳位到边缘像素，
///    结果是边缘拉丝。
/// 2) 必须先把窗口自身从抓屏中排除（SetWindowDisplayAffinity + WDA_EXCLUDEFROMCAPTURE），
///    否则抓回来的是窗口自己。代价是窗口可见期间截图、录屏、屏幕共享都拍不到它。
/// 3) 缓冲按最大窗口尺寸一次分配，尺寸动画期间只更新左上角的子矩形，不再每帧重建位图。
/// 4) 缩小抓取：既省抓屏与上传开销，又天然带来模糊——折射背景本来就不需要清晰。
/// </summary>
internal sealed class BackdropCapture : IDisposable
{
    private readonly int _scale;
    private readonly WriteableBitmap _target;
    private readonly System.Drawing.Bitmap _scratch;
    private readonly System.Drawing.Bitmap _small;
    private byte[] _rowBuffer = new byte[4096];
    private bool _disposed;

    /// <param name="maxWidthPx">窗口最大宽度（物理像素），用于一次分配缓冲</param>
    /// <param name="maxHeightPx">窗口最大高度（物理像素）</param>
    /// <param name="padPx">抓屏外扩量（物理像素）</param>
    /// <param name="scale">缩小倍数</param>
    internal BackdropCapture(int maxWidthPx, int maxHeightPx, int padPx, int scale)
    {
        _scale = Math.Max(2, scale);

        var regionWidth = maxWidthPx + padPx * 2;
        var regionHeight = maxHeightPx + padPx * 2;

        // 半分辨率中间缓冲：一次性缩到位会混叠出横向条纹，分两级更干净
        _scratch = new System.Drawing.Bitmap(
            Math.Max(2, regionWidth / 2), Math.Max(2, regionHeight / 2),
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        var texWidth = Math.Max(2, (int)Math.Ceiling(regionWidth / (double)_scale));
        var texHeight = Math.Max(2, (int)Math.Ceiling(regionHeight / (double)_scale));

        _small = new System.Drawing.Bitmap(texWidth, texHeight,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        _target = new WriteableBitmap(texWidth, texHeight, 96, 96, PixelFormats.Bgra32, null);
    }

    /// <summary>抓到的背景位图，可直接作为着色器的采样纹理。</summary>
    internal WriteableBitmap Bitmap => _target;

    /// <summary>背景纹理尺寸（纹素）。</summary>
    internal (int Width, int Height) CaptureSize => (_target.PixelWidth, _target.PixelHeight);

    /// <summary>累计抓取帧数，用于自测统计。</summary>
    internal long FrameCount { get; private set; }

    /// <summary>
    /// 只算几何、不抓屏：窗口尺寸、四周外扩量（钳到虚拟屏幕内）、纹理尺寸与换算系数。
    /// 布局变了着色器就要重新编译，所以这一步必须便宜。
    /// </summary>
    internal bool TryMeasure(IntPtr hwnd, int padPx, out GlassLayout layout)
    {
        layout = default;
        if (_disposed || hwnd == IntPtr.Zero) return false;
        if (!Win32.GetWindowRect(hwnd, out var rect)) return false;
        if (rect.Width < 8 || rect.Height < 8) return false;

        var screen = Win32.GetVirtualScreen();

        var padLeft = Math.Clamp(padPx, 0, Math.Max(0, rect.Left - screen.Left));
        var padTop = Math.Clamp(padPx, 0, Math.Max(0, rect.Top - screen.Top));
        var padRight = Math.Clamp(padPx, 0, Math.Max(0, screen.Right - rect.Right));
        var padBottom = Math.Clamp(padPx, 0, Math.Max(0, screen.Bottom - rect.Bottom));

        var regionWidth = rect.Width + padLeft + padRight;
        var regionHeight = rect.Height + padTop + padBottom;

        var texWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_scale), 1, _small.Width);
        var texHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_scale), 1, _small.Height);

        layout = new GlassLayout(
            rect.Width, rect.Height,
            padLeft, padTop, padRight, padBottom,
            _target.PixelWidth, _target.PixelHeight,
            texWidth / (double)regionWidth,
            texHeight / (double)regionHeight,
            0, 0);

        return true;
    }

    /// <summary>按给定布局抓一帧，写进背景纹理的左上角子矩形。</summary>
    internal bool Capture(IntPtr hwnd, in GlassLayout layout)
    {
        if (_disposed || hwnd == IntPtr.Zero) return false;
        if (!Win32.GetWindowRect(hwnd, out var rect)) return false;

        var regionWidth = layout.Width + layout.PadLeft + layout.PadRight;
        var regionHeight = layout.Height + layout.PadTop + layout.PadBottom;
        if (regionWidth < 8 || regionHeight < 8) return false;

        var halfWidth = Math.Clamp(regionWidth / 2, 1, _scratch.Width);
        var halfHeight = Math.Clamp(regionHeight / 2, 1, _scratch.Height);
        var texWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_scale), 1, _small.Width);
        var texHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_scale), 1, _small.Height);

        try
        {
            using (var g = System.Drawing.Graphics.FromImage(_scratch))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.CopyFromScreen(
                    rect.Left - layout.PadLeft, rect.Top - layout.PadTop, 0, 0,
                    new System.Drawing.Size(halfWidth, halfHeight),
                    System.Drawing.CopyPixelOperation.SourceCopy);
            }

            using (var g = System.Drawing.Graphics.FromImage(_small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(_scratch,
                    new System.Drawing.Rectangle(0, 0, texWidth, texHeight),
                    new System.Drawing.Rectangle(0, 0, halfWidth, halfHeight),
                    System.Drawing.GraphicsUnit.Pixel);
            }

            Upload(texWidth, texHeight);
            FrameCount++;
            return true;
        }
        catch (Exception)
        {
            // 抓屏失败（会话切换、锁屏等）时保留上一帧，不让窗口变黑
            return false;
        }
    }

    private void Upload(int width, int height)
    {
        var rowBytes = width * 4;
        if (_rowBuffer.Length < rowBytes)
        {
            _rowBuffer = new byte[rowBytes];
        }

        var data = _small.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        try
        {
            _target.Lock();
            try
            {
                for (var y = 0; y < height; y++)
                {
                    var srcRow = data.Scan0 + y * data.Stride;
                    var dstRow = _target.BackBuffer + y * _target.BackBufferStride;
                    Marshal.Copy(srcRow, _rowBuffer, 0, rowBytes);
                    Marshal.Copy(_rowBuffer, 0, dstRow, rowBytes);
                }

                _target.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally
            {
                _target.Unlock();
            }
        }
        finally
        {
            _small.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _scratch.Dispose();
        _small.Dispose();
    }
}
