using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FocusSearch.App.Services;

/// <summary>
/// 边缘高光贴图：按玻璃形状生成一张预乘 alpha 的 RGBA 贴图，铺在内容之上。
///
/// 之前高光画在玻璃层里，上面压着整块色罩，实际只剩四成；浅色主题下白叠白基本看不见。
/// 独立成顶层后，高光不再被色罩吃掉，形状也能按像素精确控制。
///
/// 四层叠加（光源在左上）：
///   1) 细镜面线：外缘约 1.5px 处，线宽约 1px，受光面最亮、背光面保留四分之一
///   2) 柔光：斜面外侧四成范围内渐弱，给受光面一层薄薄的光晕
///   3) 背光暗边：背光侧外缘压一条暗线，这是"有厚度"的关键读数
///   4) 厚度暗影：背光侧最外 5px 极淡的暗影，暗示玻璃边缘向内收
/// </summary>
internal static class RimMap
{
    internal static BitmapSource Create(int widthPx, int heightPx,
        LiquidGlassParameters parameters, double dpiScale, bool isDark, int scale = 1)
    {
        // 整体内缩：让高光落在窗口轮廓（DWM 系统圆角）之内，不被裁断
        var inset = Math.Max(1, (int)Math.Round(parameters.RimInsetDip * dpiScale));
        var shape = GlassShape.Create(widthPx, heightPx, parameters, dpiScale, inset);

        var w = Math.Max(8, widthPx / scale);
        var h = Math.Max(8, heightPx / scale);
        var halfWidth = widthPx / 2.0;
        var halfHeight = heightPx / 2.0;

        var highlight = isDark ? parameters.HighlightDark : parameters.HighlightLight;
        var shadow = isDark ? parameters.ShadowDark : parameters.ShadowLight;

        // 超过这个深度就不可能再有边缘效果，先用它做保守预筛，省掉大部分像素的 SDF 计算
        var band = shape.Bevel * 0.5 + 6 * dpiScale;
        var lineOffset = 1.5 * dpiScale;
        var lineWidth = 1.1 * dpiScale;
        var shadowOffset = 1.2 * dpiScale;
        var shadowWidth = 1.4 * dpiScale;
        var thicknessDepth = 5.0 * dpiScale;

        var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
        var stride = w * 4;
        var buffer = new byte[stride * h];

        for (var y = 0; y < h; y++)
        {
            var py = (y + 0.5) / h * heightPx - halfHeight;

            for (var x = 0; x < w; x++)
            {
                var px = (x + 0.5) / w * widthPx - halfWidth;
                var i = y * stride + x * 4;

                // 到直边的距离大于带宽 ⇒ 一定在深处（全透明）。
                // 圆角矩形是外包矩形的子集，所以到边界的真实距离不小于到直边的距离。
                var edgeDistance = Math.Min(halfWidth - Math.Abs(px), halfHeight - Math.Abs(py));
                if (edgeDistance > band)
                {
                    buffer[i + 3] = 0;
                    continue;
                }

                var depth = -shape.SignedDistance(px, py);
                if (depth < -1.0)
                {
                    buffer[i + 3] = 0; // 形状之外，交给窗口轮廓
                    continue;
                }

                var (gx, gy) = shape.OutwardNormal(px, py);

                // 外法线朝左上的面受光
                var lit = Math.Clamp(0.5 - 0.5 * (gx * 0.6 + gy * 0.8), 0, 1);
                var unlit = 1.0 - lit;

                var specular = Math.Exp(-Math.Pow((depth - lineOffset) / lineWidth, 2))
                               * (0.25 + 0.75 * lit);

                var sheen = SmoothStep(1.0 - depth / (shape.Bevel * 0.45)) * lit * 0.16;

                var darkEdge = Math.Exp(-Math.Pow((depth - shadowOffset) / shadowWidth, 2))
                               * unlit * shadow;

                var thickness = Math.Clamp(1.0 - depth / thicknessDepth, 0, 1) * 0.05 * unlit;

                var white = Math.Clamp(specular * highlight + sheen, 0, 1);
                var black = Math.Clamp(darkEdge + thickness, 0, 1);

                // 白层压在黑层之上：预乘后 RGB 只剩白层的贡献
                var alpha = white + black * (1 - white);
                var premultiplied = (byte)Math.Clamp(255 * white, 0, 255);

                buffer[i + 0] = premultiplied;
                buffer[i + 1] = premultiplied;
                buffer[i + 2] = premultiplied;
                buffer[i + 3] = (byte)Math.Clamp(255 * alpha, 0, 255);
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, w, h), buffer, stride, 0);
        bitmap.Freeze();
        return bitmap;
    }

    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
