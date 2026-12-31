using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FocusSearch.App.Services;

/// <summary>
/// 生成位移向量场贴图。
///
/// 物理含义：一块凸透镜式的玻璃，中心处光线与表面正交、不折射；越靠近边缘折射越强，
/// 背景被拉向中心。贴图编码：
///   R = U 方向偏移，G = V 方向偏移，各自按 <see cref="MaxOffset"/> 归一化到 128±127
///   B = 位移长度（0~255），仅供调试与后续景深混合使用
///   A = 255
///
/// 两个轴分别归一化：位移是像素量，换算到 UV 后宽高两轴差着十几倍
/// （空态 680×52 时 U 偏移 0.02、V 偏移 0.26），共用一个上限会让短边方向被截断。
/// 贴图按归一化坐标计算，窗口缩放时只需重算分辨率。
/// </summary>
internal static class DisplacementMap
{
    /// <summary>位移贴图在某一轴上的编码上限（UV 单位），着色器内联同一组常量。</summary>
    internal static double MaxOffset(GlassShape shape, int sizePx) =>
        shape.Refraction / Math.Max(1, sizePx) * 1.05 + 1e-6;

    /// <summary>
    /// 生成位移贴图。
    /// </summary>
    /// <param name="widthPx">窗口宽度（物理像素）</param>
    /// <param name="heightPx">窗口高度（物理像素）</param>
    /// <param name="scale">贴图相对窗口的缩小倍数。位移场是平滑的，降采样不影响观感。</param>
    internal static BitmapSource Create(int widthPx, int heightPx,
        LiquidGlassParameters parameters, double dpiScale, int scale = 2)
    {
        var shape = GlassShape.Create(widthPx, heightPx, parameters, dpiScale);

        var w = Math.Max(8, widthPx / scale);
        var h = Math.Max(8, heightPx / scale);
        var halfWidth = widthPx / 2.0;
        var halfHeight = heightPx / 2.0;

        var maxU = MaxOffset(shape, widthPx);
        var maxV = MaxOffset(shape, heightPx);

        var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        var stride = w * 4;
        var buffer = new byte[stride * h];

        for (var y = 0; y < h; y++)
        {
            // 贴图像素 → 窗口像素坐标（原点移到中心）
            var py = (y + 0.5) / h * heightPx - halfHeight;

            for (var x = 0; x < w; x++)
            {
                var px = (x + 0.5) / w * widthPx - halfWidth;
                var i = y * stride + x * 4;

                var depth = -shape.SignedDistance(px, py);

                double nx = 0, ny = 0, mag = 0;

                if (depth < shape.Bevel)
                {
                    // 斜面：位移随深度按正弦增长（凸透镜剖面）
                    var t = 1.0 - Math.Clamp(depth / shape.Bevel, 0, 1);
                    mag = Math.Sin(t * Math.PI / 2);

                    // 折射把背景拉向中心，与外法线反向
                    var (gx, gy) = shape.OutwardNormal(px, py);
                    nx = -gx;
                    ny = -gy;
                }

                // 像素位移 → UV 偏移。UV 是归一化的，所以两个轴要分别除以各自的边长。
                var u = nx * mag * shape.Refraction / widthPx;
                var v = ny * mag * shape.Refraction / heightPx;

                buffer[i + 0] = (byte)Math.Clamp(mag * 255.0, 0, 255);              // B：位移长度
                buffer[i + 1] = (byte)Math.Clamp(128 + (v / maxV) * 127, 0, 255);    // G
                buffer[i + 2] = (byte)Math.Clamp(128 + (u / maxU) * 127, 0, 255);    // R
                buffer[i + 3] = 255;                                                  // A
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, w, h), buffer, stride, 0);
        bitmap.Freeze();
        return bitmap;
    }
}
