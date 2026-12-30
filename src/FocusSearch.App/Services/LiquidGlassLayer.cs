using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 液态玻璃层：把位移向量场 + 折射着色器 + 背景抓取串成一条逐帧链路。
///
/// 每帧三步：
/// 1) 抓窗口背后的屏幕画面（窗口自身已被排除在抓屏之外），半分辨率；
/// 2) 窗口尺寸变了就重算位移向量场；
/// 3) 着色器按位移场折射背景、错位色散、叠轮廓高光。
///
/// 抓屏与上传都在 UI 线程做，实测约 7ms/帧，所以帧率定在 30fps。
/// </summary>
internal sealed class LiquidGlassLayer : IDisposable
{
    private readonly BackdropCapture _capture = new();
    private readonly DispatcherTimer _timer;
    private readonly ImageBrush _backdropBrush = new()
    {
        Stretch = Stretch.Fill,
        TileMode = TileMode.None
    };

    private LiquidGlassEffect? _effect;
    private UIElement? _target;
    private IntPtr _hwnd;
    private (int Width, int Height) _dispSize;
    private bool _disposed;

    public LiquidGlassLayer()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += (_, _) => Pump();
    }

    /// <summary>生效的玻璃参数。改参数后需要重新 Attach。</summary>
    internal LiquidGlassParameters Parameters { get; set; } = new();

    /// <summary>
    /// 背景抓取的缩小倍数。折射背景不需要清晰，缩小后再由着色器双线性放大，
    /// 就得到约 <c>CaptureScale</c> 像素的均匀模糊——这是最省的一次性模糊，
    /// 而且模糊量在两个方向上一致，不随窗口尺寸变化。
    /// </summary>
    internal int CaptureScale { get; set; } = 8;

    /// <summary>是否已成功挂上着色器。</summary>
    internal bool IsAttached { get; private set; }

    /// <summary>逐帧更新是否在跑。</summary>
    internal bool IsRunning => _timer.IsEnabled;

    /// <summary>失败原因，成功时为 null。</summary>
    internal string? Error { get; private set; }

    /// <summary>累计抓取帧数，用于自测统计。</summary>
    internal long FrameCount => _capture.FrameCount;

    /// <summary>当前抓取分辨率。</summary>
    internal (int Width, int Height) CaptureSize => _capture.CaptureSize;

    /// <summary>
    /// 编译着色器并挂到目标元素上。失败时目标元素保持原样（继续走 DWM 材质）。
    /// </summary>
    internal bool TryAttach(UIElement target, IntPtr hwnd, out string? error)
    {
        error = null;
        _target = target;
        _hwnd = hwnd;

        if (!LiquidGlassEffect.TryCreate(Parameters, out var effect, out error) || effect is null)
        {
            Error = error;
            return false;
        }

        _effect = effect;

        // 先挂占位纹理：窗口真正显示、第一帧抓回来之前，着色器不能采样空纹理
        _backdropBrush.ImageSource = CreatePlaceholder();
        _effect.Backdrop = _backdropBrush;
        _effect.Displacement = CreateDisplacement(680, 52);
        _dispSize = (680, 52);

        target.Effect = _effect;
        IsAttached = true;
        return true;
    }

    /// <summary>
    /// 开始逐帧更新，并把窗口排除出抓屏（否则抓回来的是窗口自己）。
    /// 首次抓屏失败时返回 false，调用方应退回 DWM 材质。
    /// </summary>
    internal bool Start()
    {
        if (!IsAttached || _hwnd == IntPtr.Zero) return false;

        Win32.ExcludeFromCapture(_hwnd);
        Pump();

        if (_capture.Bitmap is null)
        {
            Win32.RestoreCaptureAffinity(_hwnd);
            Error = "首次抓屏失败，背景不可用";
            return false;
        }

        _timer.Start();
        return true;
    }

    /// <summary>停止更新，并恢复窗口的抓屏可见性（否则截图、录屏都拍不到它）。</summary>
    internal void Stop()
    {
        _timer.Stop();
        if (_hwnd != IntPtr.Zero)
        {
            Win32.RestoreCaptureAffinity(_hwnd);
        }
    }

    /// <summary>抓一帧并按需重算位移场。</summary>
    private void Pump()
    {
        if (_effect is null || _hwnd == IntPtr.Zero) return;
        if (!Win32.GetWindowRect(_hwnd, out var rect)) return;

        var w = rect.Width;
        var h = rect.Height;
        if (w < 8 || h < 8) return;

        var before = _capture.Bitmap;
        if (!_capture.Capture(_hwnd, CaptureScale)) return;

        // 抓屏缓冲重建过（窗口尺寸变了）就换纹理
        if (!ReferenceEquals(before, _capture.Bitmap))
        {
            _backdropBrush.ImageSource = _capture.Bitmap;
            _effect.Backdrop = _backdropBrush;
        }

        if (_dispSize != (w, h))
        {
            _dispSize = (w, h);
            _effect.Displacement = CreateDisplacement(w, h);
        }
    }

    private ImageBrush CreateDisplacement(int width, int height) => new(
        DisplacementMap.Create(width, height, Parameters))
    {
        Stretch = Stretch.Fill,
        TileMode = TileMode.None
    };

    /// <summary>首帧之前的占位背景：中性深灰，避免窗口闪一下透明。</summary>
    private static BitmapSource CreatePlaceholder()
    {
        var bitmap = new WriteableBitmap(2, 2, 96, 96, PixelFormats.Bgra32, null);
        var buffer = new byte[16];
        for (var i = 0; i < 16; i += 4)
        {
            buffer[i + 0] = 0x40;
            buffer[i + 1] = 0x40;
            buffer[i + 2] = 0x40;
            buffer[i + 3] = 0xFF;
        }

        bitmap.WritePixels(new Int32Rect(0, 0, 2, 2), buffer, 8, 0);
        bitmap.Freeze();
        return bitmap;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Stop();
        if (_hwnd != IntPtr.Zero)
        {
            Win32.RestoreCaptureAffinity(_hwnd);
        }

        if (_target is not null)
        {
            _target.Effect = null;
        }

        _capture.Dispose();
        _effect = null;
        _target = null;
        IsAttached = false;
    }
}
