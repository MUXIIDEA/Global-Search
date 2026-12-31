namespace FocusSearch.App.Services;

/// <summary>
/// 玻璃几何：连续曲率圆角矩形的有符号距离与外法线。
/// 位移场（折射）与边缘高光共用这一份几何，保证两者描出的是同一条边。
///
/// 连续曲率的做法：
/// 1) 外侧用 Lp 范数（n&gt;2）代替欧氏范数——轴点处曲率为 0，与直边天然 G2 连续，
///    不会出现"直线接圆弧"的生硬折角；
/// 2) 内侧用多项式平滑最大值代替 max(qx,qy)——消掉 45° 对角线上的折痕，
///    折痕会让折射位移与边缘高光在四个角上断开。
/// </summary>
internal sealed class GlassShape
{
    private readonly double _halfWidth;
    private readonly double _halfHeight;
    private readonly double _radius;
    private readonly double _exponent;
    private readonly double _smooth;

    private GlassShape(double halfWidth, double halfHeight, double radius,
        double exponent, double smooth, double bevel, double refraction)
    {
        _halfWidth = halfWidth;
        _halfHeight = halfHeight;
        _radius = radius;
        _exponent = exponent;
        _smooth = smooth;
        Bevel = bevel;
        Refraction = refraction;
    }

    /// <summary>斜面宽度（物理像素）：距边缘多少像素内产生折射。</summary>
    internal double Bevel { get; }

    /// <summary>边缘处的最大折射位移（物理像素）。</summary>
    internal double Refraction { get; }

    /// <summary>实际采用的圆角半径（已按连续曲率折算，物理像素）。</summary>
    internal double Radius => _radius;

    /// <summary>
    /// 按窗口物理像素与 DPI 生成形状。
    /// </summary>
    /// <param name="insetPx">整体内缩像素，让边缘高光落在窗口轮廓之内。</param>
    internal static GlassShape Create(int widthPx, int heightPx,
        LiquidGlassParameters parameters, double dpiScale, int insetPx = 0)
    {
        var w = Math.Max(2, widthPx - insetPx * 2);
        var h = Math.Max(2, heightPx - insetPx * 2);
        var hw = w / 2.0;
        var hh = h / 2.0;

        // 超椭圆在 45° 方向比同半径的圆更"鼓"：按 2^(1/n - 1/2) 折算半径，
        // 让它在 45° 处与目标圆角相切、其余位置都落在目标圆角内侧，
        // 这样高光不会被窗口轮廓（DWM 系统圆角）裁断。
        var target = Math.Min(parameters.CornerRadiusDip * dpiScale, Math.Min(hw, hh));
        var radius = target * Math.Pow(2.0, 1.0 / parameters.SquircleExponent - 0.5);
        radius = Math.Min(radius, Math.Min(hw, hh));

        // 斜面不能占满矮窗口：空态搜索框只有 52 高，30 的斜面会让整条都在折射。
        // 斜面与折射按同一比例缩放，保持透镜剖面不变形。
        var minSide = Math.Min(w, h);
        var bevelDip = Math.Max(1.0, parameters.BevelDip * dpiScale);
        var bevel = Math.Max(1.0, Math.Min(bevelDip, minSide * 0.3));
        var refraction = parameters.RefractionDip * dpiScale * (bevel / bevelDip);

        var smooth = Math.Max(1.0, parameters.CornerSmoothingDip * dpiScale);

        return new GlassShape(hw, hh, radius, parameters.SquircleExponent, smooth, bevel, refraction);
    }

    /// <summary>有符号距离：内部为负。坐标以形状中心为原点。</summary>
    internal double SignedDistance(double px, double py)
    {
        var qx = Math.Abs(px) - (_halfWidth - _radius);
        var qy = Math.Abs(py) - (_halfHeight - _radius);

        var ox = Math.Max(qx, 0);
        var oy = Math.Max(qy, 0);
        var outside = ox > 0 || oy > 0 ? LpNorm(ox, oy) : 0;

        // 内部：平滑最大值。混合区（一个分量正一个负）时它大于 0，截到 0 后与外侧连续。
        var inside = Math.Min(SmoothMax(qx, qy, _smooth), 0);

        return outside + inside - _radius;
    }

    /// <summary>外法线（单位向量）。用数值梯度取，梯度场处处连续，没有解析分支的跳变。</summary>
    internal (double X, double Y) OutwardNormal(double px, double py)
    {
        const double epsilon = 0.75;
        var dx = SignedDistance(px + epsilon, py) - SignedDistance(px - epsilon, py);
        var dy = SignedDistance(px, py + epsilon) - SignedDistance(px, py - epsilon);
        var length = Math.Sqrt(dx * dx + dy * dy);
        return length < 1e-9 ? (0, 0) : (dx / length, dy / length);
    }

    private double LpNorm(double a, double b)
    {
        if (a <= 0) return b;
        if (b <= 0) return a;
        return Math.Pow(Math.Pow(a, _exponent) + Math.Pow(b, _exponent), 1.0 / _exponent);
    }

    /// <summary>多项式平滑最大值：|a-b| 超过 k 时严格等于 max，否则在带内平滑过渡。</summary>
    private static double SmoothMax(double a, double b, double k)
    {
        var h = Math.Clamp(0.5 + 0.5 * (b - a) / k, 0, 1);
        return a * (1 - h) + b * h + k * h * (1 - h);
    }
}
