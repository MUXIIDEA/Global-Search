using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 液态玻璃效果的可调参数。着色器以源码形式分发、运行时编译，
/// 所以参数直接内联进 HLSL，改动后需要重新编译（1~5ms）。
///
/// 长度类参数一律以 DIP 为基准，由调用方乘上 DPI 缩放后再用，
/// 否则高分屏上透镜会变薄、圆角会错位。
/// </summary>
internal sealed record LiquidGlassParameters
{
    /// <summary>折射强度：边缘处背景被拉向中心的最大位移。</summary>
    internal double RefractionDip { get; init; } = 26;

    /// <summary>斜面宽度：距边缘多少像素内产生折射。中心区域不折射。</summary>
    internal double BevelDip { get; init; } = 30;

    /// <summary>目标圆角半径。实际半径会按连续曲率折算，保证高光不被窗口轮廓裁断。</summary>
    internal double CornerRadiusDip { get; init; } = 7;

    /// <summary>内部平滑带宽度：消掉 45° 对角线上折射与高光的折痕。</summary>
    internal double CornerSmoothingDip { get; init; } = 6;

    /// <summary>超椭圆指数。2 是圆，5 接近苹果的连续曲率圆角。</summary>
    internal double SquircleExponent { get; init; } = 5;

    /// <summary>边缘高光整体内缩，让它落在窗口轮廓之内。</summary>
    internal double RimInsetDip { get; init; } = 1.5;

    /// <summary>色散强度：R、B 通道相对主偏移的额外错位比例。0 表示关闭色散。</summary>
    internal double Dispersion { get; init; } = 0.22;

    /// <summary>折射内容的饱和度补偿，抵消色罩带来的发灰。</summary>
    internal double Saturation { get; init; } = 1.15;

    /// <summary>折射内容的亮度补偿。</summary>
    internal double Brightness { get; init; } = 1.04;

    /// <summary>背景纹理的抽头半径（纹素），用来抹平降采样后的网格感。</summary>
    internal double BlurTexels { get; init; } = 1.2;

    /// <summary>深色主题下的镜面线强度。</summary>
    internal double HighlightDark { get; init; } = 0.7;

    /// <summary>浅色主题下的镜面线强度。白叠白看不出高光，必须比深色弱。</summary>
    internal double HighlightLight { get; init; } = 0.4;

    /// <summary>深色主题下的背光暗边强度。</summary>
    internal double ShadowDark { get; init; } = 0.22;

    /// <summary>浅色主题下的背光暗边强度。</summary>
    internal double ShadowLight { get; init; } = 0.12;

    /// <summary>背景抓取的缩小倍数。越大越糊，也越省。</summary>
    internal int CaptureScale { get; init; } = 8;

    /// <summary>抓屏区域相对窗口的外扩量：折射要采到窗外的内容，否则边缘只能钳位拉丝。</summary>
    internal int PaddingDip { get; init; } = 48;
}

/// <summary>
/// 一次抓屏的几何布局：窗口尺寸、四周外扩量、背景纹理尺寸与两个轴的换算系数。
/// 尺寸或外扩量一变，着色器就要按新的常量重新编译。
/// </summary>
internal readonly record struct GlassLayout(
    int Width,
    int Height,
    int PadLeft,
    int PadTop,
    int PadRight,
    int PadBottom,
    int TexWidth,
    int TexHeight,
    double InvScaleX,
    double InvScaleY,
    double MaxU,
    double MaxV)
{
    /// <summary>是否与另一份布局在几何上一致（决定要不要重新编译着色器）。</summary>
    internal bool Matches(in GlassLayout other) =>
        Width == other.Width && Height == other.Height &&
        PadLeft == other.PadLeft && PadTop == other.PadTop &&
        PadRight == other.PadRight && PadBottom == other.PadBottom &&
        TexWidth == other.TexWidth && TexHeight == other.TexHeight;
}

/// <summary>
/// 液态玻璃着色器效果。
///
/// 只做一件事：按位移向量场折射窗口背后的画面，叠色散与轻微的色彩补偿。
/// 边缘高光不在这里——它独立成顶层贴图（<see cref="RimMap"/>），
/// 否则会被内容层上方的色罩压掉。
///
/// 两个采样器都走显式注册：WPF 的隐式输入在探测中返回全透明，不可用。
/// </summary>
internal sealed class LiquidGlassEffect : ShaderEffect
{
    public static readonly DependencyProperty BackdropProperty =
        ShaderEffect.RegisterPixelShaderSamplerProperty("Backdrop", typeof(LiquidGlassEffect), 0);

    public static readonly DependencyProperty DisplacementProperty =
        ShaderEffect.RegisterPixelShaderSamplerProperty("Displacement", typeof(LiquidGlassEffect), 1);

    private LiquidGlassEffect(PixelShader shader)
    {
        PixelShader = shader;
        UpdateShaderValue(BackdropProperty);
        UpdateShaderValue(DisplacementProperty);
    }

    /// <summary>背景纹理：抓屏得到的窗口背后画面（含四周外扩）。</summary>
    internal Brush? Backdrop
    {
        get => (Brush?)GetValue(BackdropProperty);
        set => SetValue(BackdropProperty, value);
    }

    /// <summary>位移向量场贴图。</summary>
    internal Brush? Displacement
    {
        get => (Brush?)GetValue(DisplacementProperty);
        set => SetValue(DisplacementProperty, value);
    }

    /// <summary>编译并创建效果；失败时 error 带编译器报错。</summary>
    internal static bool TryCreate(LiquidGlassParameters parameters, in GlassLayout layout,
        out LiquidGlassEffect? effect, out string? error)
    {
        effect = null;

        if (!HlslCompiler.TryCompile(BuildHlsl(parameters, layout), out var bytecode, out error))
        {
            return false;
        }

        try
        {
            var shader = new PixelShader();
            using var stream = new MemoryStream(bytecode!);
            shader.SetStreamSource(stream);

            effect = new LiquidGlassEffect(shader);
            return true;
        }
        catch (Exception ex)
        {
            error = $"构建 ShaderEffect 失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 生成 HLSL 源码。参数与布局内联成字面量——WPF 的 ShaderEffect 不提供设置常量缓冲区的入口，
    /// 窗口尺寸或外扩量变化时重新编译（实测 1~5ms）。
    /// 位移贴图已在生成阶段按宽高比校正成 UV 偏移，所以着色器不需要为它再除一次边长。
    /// </summary>
    private static string BuildHlsl(LiquidGlassParameters p, in GlassLayout l)
    {
        static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

        // 像素 → 纹理 UV 的换算系数（纹理是抓屏区域按 InvScale 缩小后的结果）
        var texScaleX = l.InvScaleX / Math.Max(1, l.TexWidth);
        var texScaleY = l.InvScaleY / Math.Max(1, l.TexHeight);
        var dispR = 1.0 + p.Dispersion;
        var dispB = 1.0 - p.Dispersion;
        var blurX = p.BlurTexels / Math.Max(1, l.TexWidth);
        var blurY = p.BlurTexels / Math.Max(1, l.TexHeight);

        return $@"
sampler2D backdrop : register(S0);   // 窗口背后的画面（含四周外扩）
sampler2D dispMap  : register(S1);   // 位移向量场：R=U 偏移，G=V 偏移，B=位移长度

// 三抽头：抹平降采样纹理被双线性放大后的网格感
float3 tap3(float2 uv, float2 d)
{{
    return (tex2D(backdrop, uv).rgb + tex2D(backdrop, uv + d).rgb + tex2D(backdrop, uv - d).rgb) * 0.33333;
}}

float4 main(float2 uv : TEXCOORD) : COLOR
{{
    float4 disp = tex2D(dispMap, uv);

    // 两个轴各自归一化：短边方向的偏移量远大于长边，共用上限会被截断
    float2 offsetUV = float2((disp.x * 2.0 - 1.0) * {F(l.MaxU)}, (disp.y * 2.0 - 1.0) * {F(l.MaxV)});

    float2 win = float2({F(l.Width)}, {F(l.Height)});
    float2 texScale = float2({F(texScaleX)}, {F(texScaleY)});

    // 元素 UV → 抓屏纹理 UV：抓屏区域 = 窗口 + 四周 padding
    float2 baseUV = (uv * win + float2({F(l.PadLeft)}, {F(l.PadTop)})) * texScale;
    float2 offTex = offsetUV * win * texScale;

    float2 d = float2({F(blurX)}, {F(blurY)});

    // 色散以主偏移为中心对称展开；抓屏区域带外扩，正常不会越界
    float3 g = tap3(saturate(baseUV + offTex), d);
    float3 r = tap3(saturate(baseUV + offTex * {F(dispR)}), d);
    float3 b = tap3(saturate(baseUV + offTex * {F(dispB)}), d);

    float3 color = float3(r.r, g.g, b.b);

    // 饱和度与亮度补偿：折射内容被色罩压过一层，不补会发灰
    float luma = dot(color, float3(0.299, 0.587, 0.114));
    color = saturate(lerp(float3(luma, luma, luma), color, {F(p.Saturation)}) * {F(p.Brightness)});

    return float4(color, 1.0);
}}";
    }
}
