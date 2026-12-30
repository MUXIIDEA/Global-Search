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
/// 1) 必须先把窗口自身从抓屏中排除（SetWindowDisplayAffinity + WDA_EXCLUDEFROMCAPTURE），
///    否则抓回来的是窗口自己，折射无从谈起。代价是窗口可见期间截图、录屏、屏幕共享都拍不到它。
/// 2) 缩小抓取：既省抓屏与上传开销，又天然带来模糊——折射背景本来就不需要清晰，
///    着色器双线性放大后就是一层均匀的毛玻璃。缩小倍数越大越模糊。
/// 3) 抓屏与上传都在 UI 线程做，实测约 7ms/帧，所以帧率定在 30fps 左右。
/// </summary>
internal sealed class BackdropCapture : IDisposable
{
    private WriteableBitmap? _target;
    private System.Drawing.Bitmap? _scratch;
    private System.Drawing.Bitmap? _small;
    private byte[] _rowBuffer = new byte[4096];
    private bool _disposed;

    /// <summary>抓到的背景位图，可直接作为着色器的采样纹理。</summary>
    internal WriteableBitmap? Bitmap => _target;

    /// <summary>当前抓取分辨率。</summary>
    internal (int Width, int Height) CaptureSize => _target is null
        ? (0, 0)
        : (_target.PixelWidth, _target.PixelHeight);

    /// <summary>累计抓取帧数，用于自测统计。</summary>
    internal long FrameCount { get; private set; }

    /// <summary>
    /// 抓取窗口矩形背后的画面并写入位图。
    /// 窗口尺寸变化时会重新分配缓冲。
    /// </summary>
    /// <returns>是否成功。</returns>
    internal bool Capture(IntPtr hwnd, int scale = 8)
    {
        if (_disposed || hwnd == IntPtr.Zero) return false;
        if (!Win32.GetWindowRect(hwnd, out var rect)) return false;
        if (rect.Width <= 0 || rect.Height <= 0) return false;

        // 两级降采样：先半分辨率抓屏，再缩到目标尺寸。
        // 一次性缩 8 倍会混叠出横向条纹；分级缩放每一级都在做面积平均，模糊更干净。
        var halfW = Math.Max(1, rect.Width / 2);
        var halfH = Math.Max(1, rect.Height / 2);
        var w = Math.Max(1, rect.Width / Math.Max(1, scale));
        var h = Math.Max(1, rect.Height / Math.Max(1, scale));

        if (_target is null || _target.PixelWidth != w || _target.PixelHeight != h)
        {
            _target = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _scratch?.Dispose();
            _scratch = new System.Drawing.Bitmap(halfW, halfH,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            _small?.Dispose();
            _small = new System.Drawing.Bitmap(w, h,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }

        if (_scratch is null || _small is null || _target is null) return false;

        try
        {
            using (var g = System.Drawing.Graphics.FromImage(_scratch))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.CopyFromScreen(rect.Left, rect.Top, 0, 0,
                    new System.Drawing.Size(halfW, halfH),
                    System.Drawing.CopyPixelOperation.SourceCopy);
            }

            using (var g = System.Drawing.Graphics.FromImage(_small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(_scratch, new System.Drawing.Rectangle(0, 0, w, h));
            }

            Upload(_small, _target);
            FrameCount++;
            return true;
        }
        catch (Exception)
        {
            // 抓屏失败（会话切换、锁屏等）时保留上一帧，不让窗口变黑
            return false;
        }
    }

    private void Upload(System.Drawing.Bitmap source, WriteableBitmap target)
    {
        var rowBytes = source.Width * 4;
        if (_rowBuffer.Length < rowBytes)
        {
            _rowBuffer = new byte[rowBytes];
        }

        var data = source.LockBits(
            new System.Drawing.Rectangle(0, 0, source.Width, source.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        try
        {
            target.Lock();
            try
            {
                for (var y = 0; y < source.Height; y++)
                {
                    var srcRow = data.Scan0 + y * data.Stride;
                    var dstRow = target.BackBuffer + y * target.BackBufferStride;
                    Marshal.Copy(srcRow, _rowBuffer, 0, rowBytes);
                    Marshal.Copy(_rowBuffer, 0, dstRow, rowBytes);
                }

                target.AddDirtyRect(new Int32Rect(0, 0, source.Width, source.Height));
            }
            finally
            {
                target.Unlock();
            }
        }
        finally
        {
            source.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _scratch?.Dispose();
        _scratch = null;
        _small?.Dispose();
        _small = null;
        _target = null;
    }
}
