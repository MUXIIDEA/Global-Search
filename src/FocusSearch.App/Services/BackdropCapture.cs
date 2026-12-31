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
/// </summary>
internal sealed class BackdropCapture : IDisposable
{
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

            EnsureBuffers(srcWidth, srcHeight, nearWidth, nearHeight, farWidth, farHeight);

            Downsample(srcWidth, srcHeight, nearWidth, nearHeight, ref _nearX, ref _nearY, _nearPixels);
            Downsample(srcWidth, srcHeight, farWidth, farHeight, ref _farX, ref _farY, _farPixels);

            _near.WritePixels(new Int32Rect(0, 0, nearWidth, nearHeight), _nearPixels, nearWidth * 4, 0);
            _far.WritePixels(new Int32Rect(0, 0, farWidth, farHeight), _farPixels, farWidth * 4, 0);

            FrameCount++;
            ConsecutiveFailures = 0;
            return true;
        }
        catch (Exception)
        {
            // 抓屏失败（会话切换、锁屏等）时保留上一帧，不让窗口变黑
            return Fail();
        }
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
