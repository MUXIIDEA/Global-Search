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

    /// <summary>
    /// 远景模糊半径（DIP）。模糊按物理像素定义、与窗口尺寸解耦：
    /// 抓屏缩小倍数与着色器抽头间距都由它推出来，窗口从 52 高长到 420 高时模糊强度不变。
    /// </summary>
    internal double BlurRadiusDip { get; init; } = 28;

    /// <summary>
    /// 景深：中心区域混入远景（更糊那层）的比例。
    /// 0 表示中心完全用近景，1 表示关闭景深、整块一样糊。
    /// </summary>
    internal double DepthBias { get; init; } = 0.45;

    /// <summary>深色主题下的镜面线强度。</summary>
    internal double HighlightDark { get; init; } = 0.7;

    /// <summary>浅色主题下的镜面线强度。白叠白看不出高光，必须比深色弱。</summary>
    internal double HighlightLight { get; init; } = 0.4;

    /// <summary>深色主题下的背光暗边强度。</summary>
    internal double ShadowDark { get; init; } = 0.22;

    /// <summary>浅色主题下的背光暗边强度。</summary>
    internal double ShadowLight { get; init; } = 0.12;

    /// <summary>抓屏区域相对窗口的外扩量：折射要采到窗外的内容，否则边缘只能钳位拉丝。</summary>
    internal int PaddingDip { get; init; } = 48;
}

/// <summary>
/// 一次抓屏的几何布局：窗口尺寸、四周外扩量、两层背景纹理的尺寸与换算系数。
/// 尺寸或外扩量一变，着色器就要按新的常量重新编译。
/// </summary>
internal readonly record struct GlassLayout(
    int Width,
    int Height,
    int PadLeft,
    int PadTop,
    int PadRight,
    int PadBottom,
    int NearTexWidth,
    int NearTexHeight,
    int FarTexWidth,
    int FarTexHeight,
    double NearScaleX,
    double NearScaleY,
    double FarScaleX,
    double FarScaleY,
    double MaxU,
    double MaxV,
    double FarTap)
{
    /// <summary>是否与另一份布局在几何上一致（决定要不要重新编译着色器）。</summary>
    internal bool Matches(in GlassLayout other) =>
        Width == other.Width && Height == other.Height &&
        PadLeft == other.PadLeft && PadTop == other.PadTop &&
        PadRight == other.PadRight && PadBottom == other.PadBottom &&
        NearTexWidth == other.NearTexWidth && NearTexHeight == other.NearTexHeight &&
        FarTexWidth == other.FarTexWidth && FarTexHeight == other.FarTexHeight;
}

/// <summary>
/// 液态玻璃着色器效果。
///
/// 做三件事：按位移向量场折射窗口背后的画面；按位移长度在近景（略清晰）与
/// 远景（更糊）两层背景之间混合，做出景深；叠色散与轻微的色彩补偿。
///
/// 边缘高光不在这里——它独立成顶层贴图（<see cref="RimMap"/>），
/// 否则会被内容层上方的色罩压掉。
///
/// 三个采样器都走显式注册：WPF 的隐式输入在探测中返回全透明，不可用。
/// 抽头数是按 ps_2_0 的指令上限卡的（实测 11 次采样可编译），加抽头前先跑一遍自测。
/// </summary>
internal sealed class LiquidGlassEffect : ShaderEffect
{
    public static readonly DependencyProperty FarProperty =
        ShaderEffect.RegisterPixelShaderSamplerProperty("Far", typeof(LiquidGlassEffect), 0);

    public static readonly DependencyProperty NearProperty =
        ShaderEffect.RegisterPixelShaderSamplerProperty("Near", typeof(LiquidGlassEffect), 1);

    public static readonly DependencyProperty DisplacementProperty =
        ShaderEffect.RegisterPixelShaderSamplerProperty("Displacement", typeof(LiquidGlassEffect), 2);

    private LiquidGlassEffect(PixelShader shader)
    {
        PixelShader = shader;
        UpdateShaderValue(FarProperty);
        UpdateShaderValue(NearProperty);
        UpdateShaderValue(DisplacementProperty);
    }

    /// <summary>远景纹理：模糊得更狠的一层，边缘与斜面用。</summary>
    internal Brush? Far
    {
        get => (Brush?)GetValue(FarProperty);
        set => SetValue(FarProperty, value);
    }

    /// <summary>近景纹理：只轻微模糊的一层，中心区域用。</summary>
    internal Brush? Near
    {
        get => (Brush?)GetValue(NearProperty);
        set => SetValue(NearProperty, value);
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
    /// 源码里的注释只用 ASCII：编译器按 ASCII 读源码，非 ASCII 字符会被替换成问号。
    /// </summary>
    private static string BuildHlsl(LiquidGlassParameters p, in GlassLayout l)
    {
        static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

        // 像素 → 纹理 UV 的换算系数（纹理是抓屏区域缩小后的结果）
        var farScaleX = l.FarScaleX / Math.Max(1, l.FarTexWidth);
        var farScaleY = l.FarScaleY / Math.Max(1, l.FarTexHeight);
        var nearScaleX = l.NearScaleX / Math.Max(1, l.NearTexWidth);
        var nearScaleY = l.NearScaleY / Math.Max(1, l.NearTexHeight);
        var dispR = 1.0 + p.Dispersion;
        var dispB = 1.0 - p.Dispersion;
        // 远景抽头间距：单位是纹素，换算成 UV 要除以纹理边长
        var farTapX = l.FarTap / Math.Max(1, l.FarTexWidth);
        var farTapY = l.FarTap / Math.Max(1, l.FarTexHeight);

        return $@"
sampler2D farTex  : register(S0);   // far backdrop: heavier blur, used near the bevel
sampler2D nearTex : register(S1);   // near backdrop: light blur, used in the flat centre
sampler2D dispMap : register(S2);   // displacement field: R=U offset, G=V offset, B=displacement length

float4 main(float2 uv : TEXCOORD) : COLOR
{{
    float4 disp = tex2D(dispMap, uv);

    // two axes are normalised separately: the short side needs a much larger UV offset
    float2 offsetUV = float2((disp.x * 2.0 - 1.0) * {F(l.MaxU)}, (disp.y * 2.0 - 1.0) * {F(l.MaxV)});

    float2 win = float2({F(l.Width)}, {F(l.Height)});
    // element UV -> pixel coordinates inside the captured region (window + padding)
    float2 pixel = uv * win + float2({F(l.PadLeft)}, {F(l.PadTop)});

    float2 farScale = float2({F(farScaleX)}, {F(farScaleY)});
    float2 nearScale = float2({F(nearScaleX)}, {F(nearScaleY)});
    float2 farBase = pixel * farScale;
    float2 farOff = offsetUV * win * farScale;
    float2 nearBase = pixel * nearScale;
    float2 nearOff = offsetUV * win * nearScale;

    // three taps per channel, same tap set for R, G and B: a single-tap R/B against a blurred G
    // shows up as magenta fringes on thin bright features
    float2 fc = saturate(farBase + farOff);
    float2 rc = saturate(farBase + farOff * {F(dispR)});
    float2 bc = saturate(farBase + farOff * {F(dispB)});
    float2 fd = float2({F(farTapX)}, {F(farTapY)});

    float3 far = (tex2D(farTex, fc).rgb + tex2D(farTex, saturate(fc + fd)).rgb + tex2D(farTex, saturate(fc - fd)).rgb) * 0.33333;
    float r = (tex2D(farTex, rc).r + tex2D(farTex, saturate(rc + fd)).r + tex2D(farTex, saturate(rc - fd)).r) * 0.33333;
    float b = (tex2D(farTex, bc).b + tex2D(farTex, saturate(bc + fd)).b + tex2D(farTex, saturate(bc - fd)).b) * 0.33333;

    float3 near = tex2D(nearTex, saturate(nearBase + nearOff)).rgb;

    // depth of field: the flat centre keeps some of the near layer, the bevel goes fully far
    float depth = disp.b;
    float mixFar = saturate({F(p.DepthBias)} + depth * (1.0 - {F(p.DepthBias)}));
    float3 color = float3(lerp(near.r, r, mixFar), lerp(near.g, far.g, mixFar), lerp(near.b, b, mixFar));

    // saturation and brightness compensation: the tint layer above washes the refraction out
    float luma = dot(color, float3(0.299, 0.587, 0.114));
    color = saturate(lerp(float3(luma, luma, luma), color, {F(p.Saturation)}) * {F(p.Brightness)});

    return float4(color, 1.0);
}}";
    }
}
