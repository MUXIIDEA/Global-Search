using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FocusSearch.App.Services;

/// <summary>
/// 生成圆角矩形的位移向量场贴图。
///
/// 物理含义：一块凸透镜式的玻璃，中心处光线与表面正交、不折射；越靠近边缘折射越强，
/// 背景被拉向中心。贴图编码：
///   R、G = 该点背景应偏移的 UV 量（已按宽高比校正），编码为 128 + 值/上限 * 127
///   B    = 位移矢量长度，直接线性编码为 0~255（着色器读到 0~1，与 RimStart 同量纲）
///   A    = 255
///
/// 贴图按归一化坐标计算，所以生成一次可以复用于任意窗口尺寸；窗口缩放时只需重算分辨率。
/// </summary>
internal static class DisplacementMap
{
    /// <summary>
    /// 生成位移贴图。
    /// </summary>
    /// <param name="elementWidth">元素宽度（设备像素）</param>
    /// <param name="elementHeight">元素高度（设备像素）</param>
    /// <param name="parameters">玻璃参数</param>
    /// <param name="scale">贴图相对元素的缩小倍数。位移场是平滑的，降采样不影响观感。</param>
    internal static BitmapSource Create(int elementWidth, int elementHeight,
        LiquidGlassParameters parameters, int scale = 2)
    {
        var w = Math.Max(8, elementWidth / scale);
        var h = Math.Max(8, elementHeight / scale);

        var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        var stride = w * 4;
        var buffer = new byte[stride * h];

        var hw = elementWidth / 2.0;
        var hh = elementHeight / 2.0;
        var radius = Math.Min(parameters.CornerRadius, Math.Min(hw, hh));

        // 斜面不能占满矮窗口：空态搜索框只有 52 高，30 的斜面会让整条都在折射。
        // 斜面与折射按同一比例缩放，保持透镜剖面不变形。
        var minSide = Math.Min(elementWidth, elementHeight);
        var bevel = Math.Max(1.0, Math.Min(parameters.BevelPx, minSide * 0.3));
        var maxUv = parameters.MaxUv;
        var refraction = parameters.RefractionPx * (bevel / Math.Max(1.0, parameters.BevelPx));

        for (var y = 0; y < h; y++)
        {
            // 贴图像素 → 元素像素坐标（原点移到中心）
            var py = (y + 0.5) / h * elementHeight - hh;

            for (var x = 0; x < w; x++)
            {
                var px = (x + 0.5) / w * elementWidth - hw;

                // 圆角矩形有符号距离：内部为负
                var qx = Math.Abs(px) - (hw - radius);
                var qy = Math.Abs(py) - (hh - radius);
                var ox = Math.Max(qx, 0);
                var oy = Math.Max(qy, 0);
                var outside = Math.Sqrt(ox * ox + oy * oy);
                var inside = Math.Min(Math.Max(qx, qy), 0);
                var sd = outside + inside - radius;

                var depth = -sd; // 到边缘的内部距离

                double nx = 0, ny = 0, mag = 0;

                if (depth < bevel)
                {
                    // 斜面：位移随深度按正弦增长（凸透镜剖面）
                    var t = 1.0 - Math.Clamp(depth / bevel, 0, 1);
                    mag = Math.Sin(t * Math.PI / 2);

                    // 外法线方向
                    double gx, gy;
                    if (qx > 0 || qy > 0)
                    {
                        gx = outside > 1e-6 ? ox / outside : 0;
                        gy = outside > 1e-6 ? oy / outside : 0;
                    }
                    else if (qx > qy)
                    {
                        gx = 1;
                        gy = 0;
                    }
                    else
                    {
                        gx = 0;
                        gy = 1;
                    }

                    var sx = px >= 0 ? 1.0 : -1.0;
                    var sy = py >= 0 ? 1.0 : -1.0;

                    // 折射把背景拉向中心，与外法线反向
                    nx = -gx * sx;
                    ny = -gy * sy;
                }

                // 像素位移 → UV 偏移。UV 是归一化的，所以两个轴要分别除以各自的边长。
                var u = nx * mag * refraction / elementWidth;
                var v = ny * mag * refraction / elementHeight;

                var i = y * stride + x * 4;
                buffer[i + 0] = (byte)Math.Clamp(mag * 255.0, 0, 255);                          // B：位移长度
                buffer[i + 1] = (byte)Math.Clamp(128 + (v / maxUv) * 127, 0, 255);                // G
                buffer[i + 2] = (byte)Math.Clamp(128 + (u / maxUv) * 127, 0, 255);                // R
                buffer[i + 3] = 255;                                                              // A
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, w, h), buffer, stride, 0);
        bitmap.Freeze();
        return bitmap;
    }
}
