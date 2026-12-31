using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 液态玻璃层：把位移向量场 + 折射着色器 + 背景抓取 + 顶层边缘高光串成一条逐帧链路。
///
/// 每帧三步：
/// 1) 量一次几何（窗口尺寸与四周外扩量），变了就按新常量重新编译着色器；
/// 2) 抓窗口背后那一圈画面（含外扩），缩到 1/8 后写进固定容量的纹理；
/// 3) 尺寸稳定后重算位移场与边缘高光贴图（两者都按归一化坐标生成，动画期间可复用）。
///
/// 抓屏与上传都在 UI 线程做，实测约 7ms/帧，所以帧率定在 30fps。
/// </summary>
internal sealed class LiquidGlassLayer : IDisposable
{
    private readonly BackdropCapture _capture;
    private readonly DispatcherTimer _timer;
    private readonly ImageBrush _backdropBrush = new()
    {
        Stretch = Stretch.Fill,
        TileMode = TileMode.None
    };
    private readonly int _padPx;
    private readonly double _dpiScale;

    private LiquidGlassEffect? _effect;
    private ImageBrush? _displacementBrush;
    private UIElement? _glassTarget;
    private Border? _rimTarget;
    private IntPtr _hwnd;
    private GlassLayout _layout;
    private bool _layoutValid;
    private (int Width, int Height) _mapSize;
    private int _stableFrames;
    private bool _mapsDirty;
    private bool _disposed;

    /// <param name="maxWidthDip">窗口最大宽度（DIP），用于一次分配抓屏缓冲</param>
    /// <param name="maxHeightDip">窗口最大高度（DIP）</param>
    /// <param name="dpiScale">当前显示器的 DPI 缩放，所有长度参数都要乘它</param>
    /// <param name="parameters">玻璃参数</param>
    internal LiquidGlassLayer(double maxWidthDip, double maxHeightDip, double dpiScale,
        LiquidGlassParameters parameters)
    {
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;
        Parameters = parameters;
        _padPx = Math.Max(8, (int)Math.Round(parameters.PaddingDip * _dpiScale));

        _capture = new BackdropCapture(
            (int)Math.Ceiling(maxWidthDip * _dpiScale),
            (int)Math.Ceiling(maxHeightDip * _dpiScale),
            _padPx,
            parameters.CaptureScale);

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += (_, _) => Pump();
    }

    /// <summary>生效的玻璃参数。改参数后需要重新 Attach。</summary>
    internal LiquidGlassParameters Parameters { get; }

    /// <summary>当前主题是否为深色，决定边缘高光用哪套强度。Attach 之前设置。</summary>
    internal bool IsDark { get; set; }

    /// <summary>是否已成功挂上着色器。</summary>
    internal bool IsAttached { get; private set; }

    /// <summary>逐帧更新是否在跑。</summary>
    internal bool IsRunning => _timer.IsEnabled;

    /// <summary>失败原因，成功时为 null。</summary>
    internal string? Error { get; private set; }

    /// <summary>累计抓取帧数，用于自测统计。</summary>
    internal long FrameCount => _capture.FrameCount;

    /// <summary>背景纹理分辨率。</summary>
    internal (int Width, int Height) CaptureSize => _capture.CaptureSize;

    /// <summary>当前几何布局，自测与日志用。</summary>
    internal string Describe() =>
        $"窗口={_layout.Width}×{_layout.Height} " +
        $"外扩={_layout.PadLeft}/{_layout.PadTop}/{_layout.PadRight}/{_layout.PadBottom} " +
        $"纹理={_layout.TexWidth}×{_layout.TexHeight} " +
        $"折射上限 U/V={_layout.MaxU:0.####}/{_layout.MaxV:0.####}" +
        (Error is null ? string.Empty : $" 错误={Error}");

    /// <summary>
    /// 编译着色器并挂到目标元素上，边缘高光挂到顶层元素上。
    /// 失败时目标元素保持原样（继续走 DWM 材质）。
    /// </summary>
    internal bool TryAttach(UIElement glassTarget, Border rimTarget, IntPtr hwnd, out string? error)
    {
        error = null;
        _glassTarget = glassTarget;
        _rimTarget = rimTarget;
        _hwnd = hwnd;

        if (!_capture.TryMeasure(hwnd, _padPx, out var measured))
        {
            error = "取不到窗口矩形";
            Error = error;
            return false;
        }

        var layout = WithMaxOffset(measured);

        // 先挂占位纹理：窗口真正显示、第一帧抓回来之前，着色器不能采样空纹理
        _backdropBrush.ImageSource = CreatePlaceholder();

        if (!TryBuildEffect(layout, out error))
        {
            return false;
        }

        RebuildDisplacement(layout.Width, layout.Height);
        RebuildRim(layout.Width, layout.Height);

        _mapSize = (layout.Width, layout.Height);
        _mapsDirty = false;
        _stableFrames = 0;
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

        // 返回值必须检查：WDA_EXCLUDEFROMCAPTURE 需要 Win10 2004 及以上，
        // 失败时抓屏会把窗口自己抓回来，折射变成自反馈，越叠越糊。
        if (!Win32.ExcludeFromCapture(_hwnd))
        {
            Error = "窗口无法从抓屏中排除（系统版本过低或接口被拒绝）";
            return false;
        }

        var before = _capture.FrameCount;
        Pump();

        if (_capture.FrameCount == before)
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

    /// <summary>主题切换后重算边缘高光（高光强度分深浅两套）。</summary>
    internal void SetDark(bool dark)
    {
        if (IsDark == dark) return;
        IsDark = dark;
        if (IsAttached)
        {
            RebuildRim(_mapSize.Width, _mapSize.Height);
        }
    }

    /// <summary>量一帧几何并按需重编译着色器，然后抓屏、按需重算贴图。</summary>
    private void Pump()
    {
        if (_disposed || _effect is null || _hwnd == IntPtr.Zero) return;
        if (!_capture.TryMeasure(_hwnd, _padPx, out var measured)) return;

        var layout = _layout;
        if (!_layoutValid || !measured.Matches(_layout))
        {
            layout = WithMaxOffset(measured);
            if (!TryBuildEffect(layout, out var error))
            {
                Error = error;
                return;
            }
        }

        if (!ReferenceEquals(_backdropBrush.ImageSource, _capture.Bitmap))
        {
            _backdropBrush.ImageSource = _capture.Bitmap;
        }

        if (!_capture.Capture(_hwnd, layout)) return;

        // 位移场与高光贴图按归一化坐标生成，尺寸动画期间可以先复用旧的；
        // 尺寸连续稳定两帧后再重算，避免每帧重算十几万像素。
        if (_mapSize != (layout.Width, layout.Height))
        {
            _mapSize = (layout.Width, layout.Height);
            _stableFrames = 0;
            _mapsDirty = true;
        }
        else if (_mapsDirty && ++_stableFrames >= 2)
        {
            RebuildDisplacement(layout.Width, layout.Height);
            RebuildRim(layout.Width, layout.Height);
            _mapsDirty = false;
        }
    }

    /// <summary>给布局补上两个轴的位移编码上限——着色器内联的是同一组常量。</summary>
    private GlassLayout WithMaxOffset(in GlassLayout measured)
    {
        var shape = GlassShape.Create(measured.Width, measured.Height, Parameters, _dpiScale);
        return measured with
        {
            MaxU = DisplacementMap.MaxOffset(shape, measured.Width),
            MaxV = DisplacementMap.MaxOffset(shape, measured.Height)
        };
    }

    private bool TryBuildEffect(in GlassLayout layout, out string? error)
    {
        if (!LiquidGlassEffect.TryCreate(Parameters, layout, out var effect, out error) || effect is null)
        {
            Error = error;
            return false;
        }

        effect.Backdrop = _backdropBrush;
        effect.Displacement = _displacementBrush ?? _backdropBrush;

        var previous = _effect;
        _effect = effect;
        if (_glassTarget is not null)
        {
            _glassTarget.Effect = effect;
        }

        // 旧效果先摘掉纹理引用再丢弃，避免它继续持有上一帧的贴图
        if (previous is not null && !ReferenceEquals(previous, effect))
        {
            previous.Backdrop = null;
            previous.Displacement = null;
        }

        _layout = layout;
        _layoutValid = true;
        return true;
    }

    private void RebuildDisplacement(int width, int height)
    {
        _displacementBrush = new ImageBrush(
            DisplacementMap.Create(width, height, Parameters, _dpiScale))
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.None
        };

        if (_effect is not null)
        {
            _effect.Displacement = _displacementBrush;
        }
    }

    private void RebuildRim(int width, int height)
    {
        if (_rimTarget is null) return;

        _rimTarget.Background = new ImageBrush(
            RimMap.Create(width, height, Parameters, _dpiScale, IsDark))
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.None
        };
    }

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

        if (_glassTarget is not null)
        {
            _glassTarget.Effect = null;
        }

        if (_rimTarget is not null)
        {
            _rimTarget.Background = null;
        }

        _capture.Dispose();
        _effect = null;
        _glassTarget = null;
        _rimTarget = null;
        IsAttached = false;
    }
}
