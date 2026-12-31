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
/// 4) 降采样用面积平均（box filter）而不是 GDI+ 的双三次缩放：
///    双三次在 4 倍以上的缩小里会混叠出横向条纹，面积平均不会。
/// 5) 同时产出两层：近景（略清晰）与远景（更糊）。着色器按位移长度在两者之间混合，
///    中心保留一点清晰、边缘更糊，这就是景深。
/// 6) 带脏检测：抓屏后按 8px 网格稀疏采样与上一帧比对，背景没变就跳过降采样与纹理上传。
///    降采样是整条链路里最贵的一步，桌面静止时跳过它能省下大部分 CPU。
/// </summary>
internal sealed class BackdropCapture : IDisposable
{
    /// <summary>脏检测的采样步长（物理像素）：每 8px 取一个点。</summary>
    private const int ProbeStep = 8;

    /// <summary>单个采样点允许的通道误差；超过才算"变了"。</summary>
    private const int ProbeTolerance = 3;

    /// <summary>至少这么多采样点超差才判定背景变了，滤掉压缩噪声之类的单点抖动。</summary>
    private const int ProbeChangedSamples = 2;

    /// <summary>连续跳过这么多帧后强制刷新一次，防止采样网格漏掉细小变化。</summary>
    private const int MaxSkippedFrames = 20;

    private readonly int _nearScale;
    private readonly int _farScale;
    private readonly System.Drawing.Bitmap _scratch;
    private readonly WriteableBitmap _near;
    private readonly WriteableBitmap _far;

    private byte[] _scratchPixels = Array.Empty<byte>();
    private byte[] _horizontal = Array.Empty<byte>();
    private byte[] _nearPixels = Array.Empty<byte>();
    private byte[] _farPixels = Array.Empty<byte>();

    private Weights? _nearX;
    private Weights? _nearY;
    private Weights? _farX;
    private Weights? _farY;

    private byte[] _probe = Array.Empty<byte>();
    private int _probeWidth;
    private int _probeHeight;
    private int _skippedFrames;

    private bool _disposed;

    /// <param name="maxWidthPx">窗口最大宽度（物理像素），用于一次分配缓冲</param>
    /// <param name="maxHeightPx">窗口最大高度（物理像素）</param>
    /// <param name="padPx">抓屏外扩量（物理像素）</param>
    /// <param name="nearScale">近景层的缩小倍数（物理像素 / 纹素）</param>
    /// <param name="farScale">远景层的缩小倍数（物理像素 / 纹素）</param>
    internal BackdropCapture(int maxWidthPx, int maxHeightPx, int padPx, int nearScale, int farScale)
    {
        _nearScale = Math.Max(2, nearScale);
        _farScale = Math.Max(_nearScale + 1, farScale);

        var regionWidth = maxWidthPx + padPx * 2;
        var regionHeight = maxHeightPx + padPx * 2;

        // 抓屏缓冲按抓屏区域原尺寸分配：CopyFromScreen 是 1:1 的块拷贝，不做缩放，
        // 缓冲比区域小就只会抓到左上角那一块，纹理被拉伸后模糊半径和折射全错。
        _scratch = new System.Drawing.Bitmap(
            Math.Max(2, regionWidth), Math.Max(2, regionHeight),
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        _near = new WriteableBitmap(
            Math.Max(2, (int)Math.Ceiling(regionWidth / (double)_nearScale)),
            Math.Max(2, (int)Math.Ceiling(regionHeight / (double)_nearScale)),
            96, 96, PixelFormats.Bgra32, null);

        _far = new WriteableBitmap(
            Math.Max(2, (int)Math.Ceiling(regionWidth / (double)_farScale)),
            Math.Max(2, (int)Math.Ceiling(regionHeight / (double)_farScale)),
            96, 96, PixelFormats.Bgra32, null);
    }

    /// <summary>近景纹理：轻微模糊，中心区域用。</summary>
    internal WriteableBitmap NearBitmap => _near;

    /// <summary>远景纹理：模糊得更狠，斜面与边缘用。</summary>
    internal WriteableBitmap FarBitmap => _far;

    /// <summary>两层背景纹理的尺寸（纹素），自测与日志用。</summary>
    internal (int NearWidth, int NearHeight, int FarWidth, int FarHeight) CaptureSize =>
        (_near.PixelWidth, _near.PixelHeight, _far.PixelWidth, _far.PixelHeight);

    /// <summary>累计抓取帧数，用于自测统计。</summary>
    internal long FrameCount { get; private set; }

    /// <summary>累计真正写进纹理的帧数；背景没变时会跳过上传，这个数增长得比 <see cref="FrameCount"/> 慢。</summary>
    internal long UploadCount { get; private set; }

    /// <summary>累计因背景未变而跳过上传的帧数。</summary>
    internal long SkippedCount { get; private set; }

    /// <summary>最近一帧背景是否与上一帧不同。</summary>
    internal bool LastFrameChanged { get; private set; } = true;

    /// <summary>连续抓屏失败次数；成功一帧即清零。</summary>
    internal int ConsecutiveFailures { get; private set; }

    /// <summary>
    /// 只算几何、不抓屏：窗口尺寸、四周外扩量（钳到虚拟屏幕内）、两层纹理的尺寸与换算系数。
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

        var nearWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_nearScale), 1, _near.PixelWidth);
        var nearHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_nearScale), 1, _near.PixelHeight);
        var farWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_farScale), 1, _far.PixelWidth);
        var farHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_farScale), 1, _far.PixelHeight);

        layout = new GlassLayout(
            rect.Width, rect.Height,
            padLeft, padTop, padRight, padBottom,
            _near.PixelWidth, _near.PixelHeight,
            _far.PixelWidth, _far.PixelHeight,
            nearWidth / (double)regionWidth,
            nearHeight / (double)regionHeight,
            farWidth / (double)regionWidth,
            farHeight / (double)regionHeight,
            0, 0, 0);

        return true;
    }

    /// <summary>按给定布局抓一帧，写进两层背景纹理的左上角子矩形。</summary>
    internal bool Capture(IntPtr hwnd, in GlassLayout layout)
    {
        if (_disposed || hwnd == IntPtr.Zero) return Fail();
        if (!Win32.GetWindowRect(hwnd, out var rect)) return Fail();

        var regionWidth = layout.Width + layout.PadLeft + layout.PadRight;
        var regionHeight = layout.Height + layout.PadTop + layout.PadBottom;
        if (regionWidth < 8 || regionHeight < 8) return Fail();

        var srcWidth = Math.Clamp(regionWidth, 1, _scratch.Width);
        var srcHeight = Math.Clamp(regionHeight, 1, _scratch.Height);

        var nearWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_nearScale), 1, _near.PixelWidth);
        var nearHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_nearScale), 1, _near.PixelHeight);
        var farWidth = Math.Clamp((int)Math.Ceiling(regionWidth / (double)_farScale), 1, _far.PixelWidth);
        var farHeight = Math.Clamp((int)Math.Ceiling(regionHeight / (double)_farScale), 1, _far.PixelHeight);

        try
        {
            using (var g = System.Drawing.Graphics.FromImage(_scratch))
            {
                g.CopyFromScreen(
                    rect.Left - layout.PadLeft, rect.Top - layout.PadTop, 0, 0,
                    new System.Drawing.Size(srcWidth, srcHeight),
                    System.Drawing.CopyPixelOperation.SourceCopy);
            }

            ReadScratch(srcWidth, srcHeight);

            FrameCount++;
            ConsecutiveFailures = 0;
            LastFrameChanged = ProbeChanged(srcWidth, srcHeight);

            // 背景没变就不必重新降采样与上传：降采样是整条链路里最贵的一步，
            // 桌面静止时跳过它，CPU 占用能降一大截。连续跳过到上限后强制刷新一次，
            // 防止采样网格漏掉网格之间的细小变化。
            if (!LastFrameChanged && _skippedFrames < MaxSkippedFrames)
            {
                _skippedFrames++;
                SkippedCount++;
                return true;
            }

            _skippedFrames = 0;
            EnsureBuffers(srcWidth, srcHeight, nearWidth, nearHeight, farWidth, farHeight);

            Downsample(srcWidth, srcHeight, nearWidth, nearHeight, ref _nearX, ref _nearY, _nearPixels);
            Downsample(srcWidth, srcHeight, farWidth, farHeight, ref _farX, ref _farY, _farPixels);

            _near.WritePixels(new Int32Rect(0, 0, nearWidth, nearHeight), _nearPixels, nearWidth * 4, 0);
            _far.WritePixels(new Int32Rect(0, 0, farWidth, farHeight), _farPixels, farWidth * 4, 0);

            UploadCount++;
            return true;
        }
        catch (Exception)
        {
            // 抓屏失败（会话切换、锁屏等）时保留上一帧，不让窗口变黑
            return Fail();
        }
    }

    /// <summary>
    /// 脏检测：在抓屏缓冲上按 8px 网格稀疏采样，与上一帧逐点比较。
    /// 采样而不是逐像素比对，是因为后者本身就不比降采样便宜；
    /// 网格足够密，窗口背后任何成片的变化都会命中。
    /// </summary>
    private bool ProbeChanged(int width, int height)
    {
        var cols = (width + ProbeStep - 1) / ProbeStep;
        var rows = (height + ProbeStep - 1) / ProbeStep;
        var needed = cols * rows * 3;

        // 抓屏区域尺寸变了：采样布局跟着变，没法比，直接当"变了"
        if (_probe.Length < needed || _probeWidth != width || _probeHeight != height)
        {
            _probe = new byte[needed];
            _probeWidth = width;
            _probeHeight = height;
            FillProbe(width, height);
            return true;
        }

        var src = _scratchPixels;
        var stride = width * 4;
        var changed = 0;
        var index = 0;

        for (var y = 0; y < height; y += ProbeStep)
        {
            var row = y * stride;

            for (var x = 0; x < width; x += ProbeStep)
            {
                var i = row + x * 4;
                var delta = Math.Abs(src[i] - _probe[index])
                    | Math.Abs(src[i + 1] - _probe[index + 1])
                    | Math.Abs(src[i + 2] - _probe[index + 2]);

                if (delta > ProbeTolerance && ++changed >= ProbeChangedSamples)
                {
                    FillProbe(width, height);
                    return true;
                }

                index += 3;
            }
        }

        return false;
    }

    private void FillProbe(int width, int height)
    {
        var src = _scratchPixels;
        var stride = width * 4;
        var index = 0;

        for (var y = 0; y < height; y += ProbeStep)
        {
            var row = y * stride;

            for (var x = 0; x < width; x += ProbeStep)
            {
                var i = row + x * 4;
                _probe[index] = src[i];
                _probe[index + 1] = src[i + 1];
                _probe[index + 2] = src[i + 2];
                index += 3;
            }
        }
    }

    /// <summary>丢弃脏检测基准：下一次抓屏一定重新上传（写测试图案、几何变化时用）。</summary>
    internal void Invalidate()
    {
        _probeWidth = 0;
        _probeHeight = 0;
        _skippedFrames = 0;
    }

    private bool Fail()
    {
        ConsecutiveFailures++;
        return false;
    }

    /// <summary>
    /// 自测用：绕过抓屏，往两层纹理写同一张测试图案（48px 网格 + 斜向色带）。
    /// 图案按屏幕像素坐标生成，两层天然对齐：网格用来量模糊半径与景深，色带用来看折射位移。
    /// 线宽取 6px——再细的话远景层（纹素约 12px）的面积平均会把它整个抹掉，量不出差异。
    /// </summary>
    internal void WriteTestPattern(in GlassLayout layout)
    {
        var regionWidth = layout.Width + layout.PadLeft + layout.PadRight;
        var regionHeight = layout.Height + layout.PadTop + layout.PadBottom;

        WritePattern(_near, _nearScale, regionWidth, regionHeight);
        WritePattern(_far, _farScale, regionWidth, regionHeight);

        // 纹理内容已经不是抓屏结果了，下一帧必须重新上传，否则脏检测会把图案当成"没变"
        Invalidate();
    }

    private static void WritePattern(WriteableBitmap target, int scale, int regionWidth, int regionHeight)
    {
        var width = Math.Clamp((int)Math.Ceiling(regionWidth / (double)scale), 1, target.PixelWidth);
        var height = Math.Clamp((int)Math.Ceiling(regionHeight / (double)scale), 1, target.PixelHeight);
        var stride = width * 4;
        var buffer = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            var py = (y + 0.5) * scale;

            for (var x = 0; x < width; x++)
            {
                var px = (x + 0.5) * scale;
                var i = y * stride + x * 4;

                if (px % 48 < 6 || py % 48 < 6)
                {
                    // 网格线：白
                    buffer[i] = 255;
                    buffer[i + 1] = 255;
                    buffer[i + 2] = 255;
                }
                else if (((int)((px + py) / 96) & 1) == 0)
                {
                    // 色带：蓝（Bgra32 的顺序是 B、G、R）
                    buffer[i] = 200;
                    buffer[i + 1] = 90;
                    buffer[i + 2] = 40;
                }
                else
                {
                    buffer[i] = 30;
                    buffer[i + 1] = 30;
                    buffer[i + 2] = 30;
                }

                buffer[i + 3] = 255;
            }
        }

        target.WritePixels(new Int32Rect(0, 0, width, height), buffer, stride, 0);
    }

    /// <summary>把抓屏缓冲整块读进托管数组，后续的面积平均全在托管内存里做。</summary>
    private void ReadScratch(int width, int height)
    {
        var stride = width * 4;
        var needed = stride * height;
        if (_scratchPixels.Length < needed)
        {
            _scratchPixels = new byte[needed];
        }

        var data = _scratch.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        try
        {
            if (data.Stride == stride)
            {
                Marshal.Copy(data.Scan0, _scratchPixels, 0, needed);
                return;
            }

            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, _scratchPixels, y * stride, stride);
            }
        }
        finally
        {
            _scratch.UnlockBits(data);
        }
    }

    private void EnsureBuffers(int srcWidth, int srcHeight, int nearWidth, int nearHeight,
        int farWidth, int farHeight)
    {
        var horizontalNeeded = nearWidth * 4 * srcHeight;
        if (_horizontal.Length < horizontalNeeded)
        {
            _horizontal = new byte[horizontalNeeded];
        }

        var nearNeeded = nearWidth * 4 * nearHeight;
        if (_nearPixels.Length < nearNeeded)
        {
            _nearPixels = new byte[nearNeeded];
        }

        var farNeeded = farWidth * 4 * farHeight;
        if (_farPixels.Length < farNeeded)
        {
            _farPixels = new byte[farNeeded];
        }
    }

    /// <summary>
    /// 可分离的面积平均：先横向、再纵向。权重表按（源尺寸, 目标尺寸）缓存，
    /// 尺寸不变时每帧只做整数乘加。
    /// </summary>
    private void Downsample(int srcWidth, int srcHeight, int dstWidth, int dstHeight,
        ref Weights? weightsX, ref Weights? weightsY, byte[] destination)
    {
        if (weightsX is null || weightsX.SourceSize != srcWidth || weightsX.TargetSize != dstWidth)
        {
            weightsX = new Weights(srcWidth, dstWidth);
        }

        if (weightsY is null || weightsY.SourceSize != srcHeight || weightsY.TargetSize != dstHeight)
        {
            weightsY = new Weights(srcHeight, dstHeight);
        }

        var src = _scratchPixels;
        var mid = _horizontal;
        var srcStride = srcWidth * 4;
        var dstStride = dstWidth * 4;

        // 横向：src(srcWidth×srcHeight) → mid(dstWidth×srcHeight)
        for (var y = 0; y < srcHeight; y++)
        {
            var srcRow = y * srcStride;
            var midRow = y * dstStride;

            for (var x = 0; x < dstWidth; x++)
            {
                var count = weightsX.Count[x];
                var table = weightsX.Table;
                var offsets = weightsX.Offsets;
                var tableOffset = x * weightsX.Stride;

                int b = 0, g = 0, r = 0;
                for (var k = 0; k < count; k++)
                {
                    var i = srcRow + offsets[tableOffset + k] * 4;
                    var w = table[tableOffset + k];
                    b += src[i] * w;
                    g += src[i + 1] * w;
                    r += src[i + 2] * w;
                }

                var d = midRow + x * 4;
                mid[d] = (byte)(b >> 8);
                mid[d + 1] = (byte)(g >> 8);
                mid[d + 2] = (byte)(r >> 8);
                mid[d + 3] = 255;
            }
        }

        // 纵向：mid(dstWidth×srcHeight) → destination(dstWidth×dstHeight)
        for (var y = 0; y < dstHeight; y++)
        {
            var count = weightsY.Count[y];
            var table = weightsY.Table;
            var offsets = weightsY.Offsets;
            var tableOffset = y * weightsY.Stride;
            var dstRow = y * dstStride;

            for (var x = 0; x < dstWidth; x++)
            {
                int b = 0, g = 0, r = 0;
                for (var k = 0; k < count; k++)
                {
                    var i = offsets[tableOffset + k] * dstStride + x * 4;
                    var w = table[tableOffset + k];
                    b += mid[i] * w;
                    g += mid[i + 1] * w;
                    r += mid[i + 2] * w;
                }

                var d = dstRow + x * 4;
                destination[d] = (byte)(b >> 8);
                destination[d + 1] = (byte)(g >> 8);
                destination[d + 2] = (byte)(r >> 8);
                destination[d + 3] = 255;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _scratch.Dispose();
    }

    /// <summary>
    /// 面积平均的权重表：每个目标像素对应一段源像素，权重是它们与目标像素的重叠长度，
    /// 归一化到 256（整数累加后右移 8 位即可）。源与目标尺寸不成整数比时同样成立。
    /// </summary>
    private sealed class Weights
    {
        internal Weights(int sourceSize, int targetSize)
        {
            SourceSize = sourceSize;
            TargetSize = targetSize;

            var ratio = (double)sourceSize / targetSize;
            Stride = (int)Math.Ceiling(ratio) + 2;
            Count = new int[targetSize];
            Table = new int[targetSize * Stride];
            Offsets = new int[targetSize * Stride];

            for (var i = 0; i < targetSize; i++)
            {
                var from = i * ratio;
                var to = (i + 1) * ratio;
                var first = Math.Clamp((int)Math.Floor(from), 0, sourceSize - 1);
                var last = Math.Clamp((int)Math.Ceiling(to) - 1, first, sourceSize - 1);

                var sum = 0;
                var n = 0;
                for (var s = first; s <= last && n < Stride; s++)
                {
                    var overlap = Math.Min(to, s + 1) - Math.Max(from, s);
                    if (overlap <= 0) continue;

                    var w = (int)Math.Round(overlap * 256);
                    if (w <= 0) continue;

                    Table[i * Stride + n] = w;
                    Offsets[i * Stride + n] = s;
                    sum += w;
                    n++;
                }

                if (n == 0)
                {
                    // 理论上不会发生（目标尺寸不大于源尺寸），兜底成最近邻
                    Table[i * Stride] = 256;
                    Offsets[i * Stride] = first;
                    n = 1;
                    sum = 256;
                }

                // 权重和必须正好是 256，误差补到最后一个抽头上
                Table[i * Stride + n - 1] += 256 - sum;

                Count[i] = n;
            }
        }

        internal int SourceSize { get; }

        internal int TargetSize { get; }

        /// <summary>每个目标像素的权重个数上限。</summary>
        internal int Stride { get; }

        internal int[] Count { get; }

        /// <summary>扁平权重表：第 i 个目标像素的抽头从 i*Stride 起，共 Count[i] 个。</summary>
        internal int[] Table { get; }

        /// <summary>与权重表同形的源像素下标。</summary>
        internal int[] Offsets { get; }
    }
}
