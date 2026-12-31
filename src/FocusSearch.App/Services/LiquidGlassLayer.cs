using System.Diagnostics;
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
/// 2) 抓窗口背后那一圈画面（含外扩），面积平均缩成近景、远景两层写进固定容量的纹理；
/// 3) 尺寸稳定后重算位移场与边缘高光贴图（两者都按归一化坐标生成，动画期间可复用）。
///
/// 抓屏与上传都在 UI 线程做，实测约 7ms/帧，所以帧率定在 30fps；拖动窗口时由
/// <see cref="RequestPump"/> 额外补帧，避免折射背景慢半拍。
/// </summary>
internal sealed class LiquidGlassLayer : IDisposable
{
    /// <summary>连续抓屏失败到这个帧数就判定背景不可用，交给调用方退回 DWM 材质。</summary>
    private const int FailureLimit = 30;

    /// <summary>背景在动时的帧间隔（约 30fps）。</summary>
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(33);

    /// <summary>背景静止时的帧间隔（约 4fps）：只抓屏做脏检测，不降采样、不上传。</summary>
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>窗口正在移动时的帧间隔（约 60fps）：拖动时背景每个像素都在变，值得多抓几帧。</summary>
    private static readonly TimeSpan MovingInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>连续这么多帧背景没变就降帧；背景一动立刻回到活跃帧率。</summary>
    private const int IdleFrames = 3;

    /// <summary>距上次窗口移动不超过这个时长就按"移动中"处理（拖动是成串的事件）。</summary>
    private const long MovingWindowMs = 180;

    private readonly BackdropCapture _capture;
    private readonly DispatcherTimer _timer;
    private readonly ImageBrush _farBrush = new()
    {
        Stretch = Stretch.Fill,
        TileMode = TileMode.None
    };
    private readonly ImageBrush _nearBrush = new()
    {
        Stretch = Stretch.Fill,
        TileMode = TileMode.None
    };
    private readonly int _padPx;
    private readonly double _dpiScale;
    private readonly double _blurPx;
    private readonly int _nearScale;
    private readonly int _farScale;
    private readonly double _farTap;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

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
    private long _lastPumpMs;
    private long _lastMoveMs = -1_000_000;
    private int _idleFrames;
    private TimeSpan _interval = ActiveInterval;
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

        // 模糊按物理像素定义：远景纹素约为模糊半径的 2.3 分之一，
        // 面积平均先给出大半模糊，着色器再用 3 个抽头把半径补到位。
        // 窗口从 52 高长到 420 高，模糊强度不变。
        _blurPx = Math.Max(4.0, parameters.BlurRadiusDip * _dpiScale);
        _farScale = Math.Clamp((int)Math.Round(_blurPx / 2.3), 4, 16);
        _nearScale = Math.Clamp(_farScale / 2, 2, 8);
        _farTap = Math.Clamp(_blurPx / _farScale - 0.5, 0.75, 2.0);

        _capture = new BackdropCapture(
            (int)Math.Ceiling(maxWidthDip * _dpiScale),
            (int)Math.Ceiling(maxHeightDip * _dpiScale),
            _padPx,
            _nearScale,
            _farScale);

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = _interval
        };
        _timer.Tick += (_, _) => Pump();

        // 采样器输入会被 WPF 缩放到元素尺寸再喂给着色器。不指定缩放方式时是最近邻，
        // 降采样纹理会被放大成一块块硬边马赛克，模糊与折射全被它盖住。
        RenderOptions.SetBitmapScalingMode(_farBrush, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_nearBrush, BitmapScalingMode.HighQuality);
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

    /// <summary>累计真正写进背景纹理的帧数。</summary>
    internal long UploadCount => _capture.UploadCount;

    /// <summary>累计因背景未变而跳过上传的帧数。</summary>
    internal long SkippedCount => _capture.SkippedCount;

    /// <summary>当前帧间隔（毫秒），自测与日志用。</summary>
    internal double IntervalMs => _interval.TotalMilliseconds;

    /// <summary>连续抓屏失败次数。</summary>
    internal int ConsecutiveFailures => _capture.ConsecutiveFailures;

    /// <summary>背景不可用（连续抓屏失败）时抛出，参数是原因。调用方应退回 DWM 材质。</summary>
    internal event Action<string>? Failed;

    /// <summary>当前几何布局，自测与日志用。</summary>
    internal string Describe() =>
        $"窗口={_layout.Width}×{_layout.Height} " +
        $"外扩={_layout.PadLeft}/{_layout.PadTop}/{_layout.PadRight}/{_layout.PadBottom} " +
        $"纹理=近{_layout.NearTexWidth}×{_layout.NearTexHeight}/远{_layout.FarTexWidth}×{_layout.FarTexHeight} " +
        $"折射上限 U/V={_layout.MaxU:0.####}/{_layout.MaxV:0.####}" +
        (Error is null ? string.Empty : $" 错误={Error}");

    /// <summary>自测断言：每行一条 PASS / FAIL / WARN / INFO。</summary>
    internal IReadOnlyList<string> Verify()
    {
        var lines = new List<string>
        {
            $"{(IsRunning ? "PASS" : "FAIL")} 逐帧更新在跑",
            $"{(FrameCount > 0 ? "PASS" : "FAIL")} 已抓取背景帧（{FrameCount} 帧）",
            $"{(Error is null ? "PASS" : "FAIL")} 着色器与抓屏无错误" +
            (Error is null ? string.Empty : $"：{Error}"),
            $"{(ConsecutiveFailures == 0 ? "PASS" : "WARN")} 连续抓屏失败={ConsecutiveFailures}",
            $"INFO 景深：近景 {_nearScale}× / 远景 {_farScale}×，模糊半径≈{_blurPx:0}px，" +
            $"远景抽头间距={_farTap:0.##} 纹素，中心远景占比={Parameters.DepthBias:0.##}",
            $"INFO 脏检测：抓取 {FrameCount} 帧 / 上传 {UploadCount} 帧 / 跳过 {SkippedCount} 帧，" +
            $"当前帧间隔={IntervalMs:0}ms"
        };

        return lines;
    }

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

        var layout = WithOffsets(measured);

        // 先挂占位纹理：窗口真正显示、第一帧抓回来之前，着色器不能采样空纹理
        var placeholder = CreatePlaceholder();
        _farBrush.ImageSource = placeholder;
        _nearBrush.ImageSource = placeholder;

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

    /// <summary>
    /// 窗口移动时立即补一帧。拖动走的是嵌套消息循环，定时器会掉拍，
    /// 不补帧的话折射背景会明显慢半拍。带节流，最多约 80fps。
    /// </summary>
    internal void RequestPump()
    {
        if (_disposed) return;

        var now = _clock.ElapsedMilliseconds;
        _lastMoveMs = now;

        if (!_timer.IsEnabled) return;
        if (now - _lastPumpMs < 12) return;

        Pump();
    }

    /// <summary>
    /// 自测用：把两层背景纹理导出成 PNG，离线核对抓屏范围与降采样是否正确
    /// （纹理内容不对时，窗口里看到的折射背景也会跟着不对）。
    /// </summary>
    internal void DumpTextures(string directory)
    {
        Directory.CreateDirectory(directory);
        Save(_capture.NearBitmap, Path.Combine(directory, "backdrop-near.png"));
        Save(_capture.FarBitmap, Path.Combine(directory, "backdrop-far.png"));
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>自测用：往两层背景纹理写测试图案（调用前应先 <see cref="Stop"/>，否则下一帧就被抓屏覆盖）。</summary>
    internal void InjectTestPattern()
    {
        if (!_layoutValid) return;
        _capture.WriteTestPattern(_layout);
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
        _lastPumpMs = _clock.ElapsedMilliseconds;

        if (!_capture.TryMeasure(_hwnd, _padPx, out var measured)) return;

        var layout = _layout;
        if (!_layoutValid || !measured.Matches(_layout))
        {
            layout = WithOffsets(measured);
            if (!TryBuildEffect(layout, out var error))
            {
                Error = error;
                return;
            }
        }

        if (!ReferenceEquals(_farBrush.ImageSource, _capture.FarBitmap))
        {
            _farBrush.ImageSource = _capture.FarBitmap;
        }

        if (!ReferenceEquals(_nearBrush.ImageSource, _capture.NearBitmap))
        {
            _nearBrush.ImageSource = _capture.NearBitmap;
        }

        if (!_capture.Capture(_hwnd, layout))
        {
            if (_capture.ConsecutiveFailures >= FailureLimit)
            {
                var reason = $"连续 {_capture.ConsecutiveFailures} 帧抓屏失败，背景不可用";
                Error = reason;
                _timer.Stop();
                Failed?.Invoke(reason);
            }

            return;
        }

        UpdateCadence();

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

    /// <summary>
    /// 按背景活动度调帧间隔：窗口在动 → 60fps；背景在变 → 30fps；背景连续静止 → 4fps。
    /// 静止时每帧仍然抓屏做脏检测（很便宜），只是不降采样、不上传纹理。
    /// </summary>
    private void UpdateCadence()
    {
        var now = _clock.ElapsedMilliseconds;
        var moving = now - _lastMoveMs <= MovingWindowMs;

        if (moving || _capture.LastFrameChanged)
        {
            _idleFrames = 0;
        }
        else if (_idleFrames < IdleFrames)
        {
            _idleFrames++;
        }

        var target = moving ? MovingInterval
            : _idleFrames >= IdleFrames ? IdleInterval
            : ActiveInterval;

        if (target == _interval) return;

        _interval = target;
        _timer.Interval = target;
    }

    /// <summary>给布局补上两个轴的位移编码上限与远景抽头间距——着色器内联的是同一组常量。</summary>
    private GlassLayout WithOffsets(in GlassLayout measured)
    {
        var shape = GlassShape.Create(measured.Width, measured.Height, Parameters, _dpiScale);
        return measured with
        {
            MaxU = DisplacementMap.MaxOffset(shape, measured.Width),
            MaxV = DisplacementMap.MaxOffset(shape, measured.Height),
            FarTap = _farTap
        };
    }

    private bool TryBuildEffect(in GlassLayout layout, out string? error)
    {
        if (!LiquidGlassEffect.TryCreate(Parameters, layout, out var effect, out error) || effect is null)
        {
            Error = error;
            return false;
        }

        effect.Far = _farBrush;
        effect.Near = _nearBrush;
        effect.Displacement = _displacementBrush ?? _farBrush;

        var previous = _effect;
        _effect = effect;
        if (_glassTarget is not null)
        {
            _glassTarget.Effect = effect;
        }

        // 旧效果先摘掉纹理引用再丢弃，避免它继续持有上一帧的贴图
        if (previous is not null && !ReferenceEquals(previous, effect))
        {
            previous.Far = null;
            previous.Near = null;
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
