using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using FocusSearch.App.Interop;

namespace FocusSearch.App.Services;

/// <summary>
/// 液态玻璃效果的可调参数。着色器以源码形式分发、运行时编译，
/// 所以参数直接内联进 HLSL，改动后需要重新编译（1~5ms）。
/// </summary>
internal sealed record LiquidGlassParameters
{
    /// <summary>折射强度：边缘处背景被拉向中心的最大像素位移。</summary>
    internal double RefractionPx { get; init; } = 26;

    /// <summary>斜面宽度：距边缘多少像素内产生折射。中心区域不折射。</summary>
    internal double BevelPx { get; init; } = 30;

    /// <summary>色散强度：R、B 通道相对主偏移的额外错位比例。0 表示关闭色散。</summary>
    internal double Dispersion { get; init; } = 0.45;

    /// <summary>轮廓高光强度。0 表示关闭高光。</summary>
    internal double Highlight { get; init; } = 0.85;

    /// <summary>轮廓高光起始阈值：位移矢量长度超过它才开始出现高光。</summary>
    internal double RimStart { get; init; } = 0.5;

    /// <summary>窗口圆角半径，与视觉规范一致。</summary>
    internal double CornerRadius { get; init; } = 12;

    /// <summary>位移贴图的编码上限（UV 单位）。越小精度越高，但会截断更大的位移。</summary>
    internal double MaxUv { get; init; } = 0.08;
}

/// <summary>
/// 液态玻璃着色器效果。
///
/// 原理（对应参考实现的三步）：
/// 1) 折射：位移向量场贴图存的是「该处背景该往哪边偏」，着色器据此偏移采样 UV；
/// 2) 色散：R、B 通道按偏移量反向错位，模拟不同波长折射率不同；
/// 3) 轮廓高光：位移矢量越长越靠近边缘，超阈值后按朝向叠加白色高光。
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

    /// <summary>背景纹理：抓屏得到的窗口背后画面。</summary>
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
    internal static bool TryCreate(LiquidGlassParameters parameters,
        out LiquidGlassEffect? effect, out string? error)
    {
        effect = null;

        if (!HlslCompiler.TryCompile(BuildHlsl(parameters), out var bytecode, out error))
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
    /// 生成 HLSL 源码。参数内联成字面量——WPF 的 ShaderEffect 不提供设置常量缓冲区的入口。
    /// 位移贴图已在生成阶段按宽高比校正成 UV 偏移，所以着色器不需要知道窗口尺寸，
    /// 窗口缩放时不必重新编译。
    /// </summary>
    private static string BuildHlsl(LiquidGlassParameters p)
    {
        static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

        return $@"
sampler2D backdrop : register(S0);   // 窗口背后的画面
sampler2D dispMap  : register(S1);   // 位移向量场：RG=UV 偏移，B=位移长度

float4 main(float2 uv : TEXCOORD) : COLOR
{{
    float4 disp = tex2D(dispMap, uv);

    // 贴图色值 [0,1] 逆向为 [-1,1]，即已按宽高比校正过的 UV 偏移
    float2 offsetUV = (disp.xy * 2.0 - 1.0) * {F(p.MaxUv)};
    float mag = disp.b;

    // saturate 兜底：色散的外侧采样可能越出 [0,1]，钳回边缘免得采到透明
    float2 baseUV = saturate(uv + offsetUV);

    // 色散：R、B 通道按偏移量反向错位
    float4 gC = tex2D(backdrop, baseUV);
    float4 rC = tex2D(backdrop, saturate(baseUV + offsetUV * {F(p.Dispersion)}));
    float4 bC = tex2D(backdrop, saturate(baseUV - offsetUV * {F(p.Dispersion)}));

    float3 color = float3(rC.r, gC.g, bC.b);

    // 轮廓高光：位移越长越靠近边缘；朝向中心的方向决定受光面（光源在左上）
    float rim = saturate((mag - {F(p.RimStart)}) / (1.0 - {F(p.RimStart)}));
    float2 dir = offsetUV / max(length(offsetUV), 0.00001);
    float lit = saturate(0.5 + 0.5 * (dir.x * 0.6 + dir.y * 0.8));

    float highlight = rim * rim * lit * {F(p.Highlight)};
    color = color + (float3(1.0, 1.0, 1.0) - color) * highlight;

    return float4(color, 1.0);
}}";
    }
}
