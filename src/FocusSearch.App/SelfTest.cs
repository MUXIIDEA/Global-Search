using System.Diagnostics;
using System.Text;
using FocusSearch.Core.Models;

namespace FocusSearch.App;

/// <summary>
/// 自测：跑一遍六类能力的查询链路，输出文本报告，并把窗口渲染成 PNG 供离线核对版式。
/// 用法：FocusSearch.exe --selftest &lt;输出目录&gt;
/// </summary>
public static class SelfTest
{
    public static async Task RunAsync(AppHost host, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var report = new StringBuilder();

        try
        {
            report.AppendLine($"自测时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            report.AppendLine($"系统：{Environment.OSVersion}");
            report.AppendLine();

            // —— 准备一个小的索引目录，验证文件索引链路 ——
            var sampleDir = Path.Combine(outputDir, "sample");
            Directory.CreateDirectory(sampleDir);
            File.WriteAllText(Path.Combine(sampleDir, "季度报告.pdf"), "sample");
            File.WriteAllText(Path.Combine(sampleDir, "会议纪要.txt"), "sample");
            File.WriteAllText(Path.Combine(sampleDir, "readme.md"), "sample");
            Directory.CreateDirectory(Path.Combine(sampleDir, "子目录"));

            // 设置 FOCUSSEARCH_SELFTEST_ROOT 可以改为验证真实卷的 USN 索引
            var overrideRoot = Environment.GetEnvironmentVariable("FOCUSSEARCH_SELFTEST_ROOT");
            host.Index.IndexRoots = string.IsNullOrWhiteSpace(overrideRoot)
                ? new List<string> { sampleDir }
                : new List<string> { overrideRoot };

            host.Index.StartBuild();

            var sw = Stopwatch.StartNew();
            var waitLimit = string.IsNullOrWhiteSpace(overrideRoot)
                ? TimeSpan.FromSeconds(20)
                : TimeSpan.FromSeconds(240);

            while (!host.Index.IsReady && sw.Elapsed < waitLimit)
            {
                await Task.Delay(200);
            }

            report.AppendLine($"[索引] 状态={host.Index.Statistics.State} 模式={host.Index.Statistics.Mode} " +
                              $"文件={host.Index.Statistics.FileCount} 目录={host.Index.Statistics.DirectoryCount} " +
                              $"用时={sw.ElapsedMilliseconds}ms 消息={host.Index.Statistics.Message}");
            report.AppendLine();

            var queries = new (string Query, BrowseMode Mode)[]
            {
                ("word", BrowseMode.All),
                ("蓝牙", BrowseMode.All),
                ("12*3+4", BrowseMode.All),
                ("(100-20)/4", BrowseMode.All),
                ("10 英寸等于多少厘米", BrowseMode.All),
                ("5 kg to lb", BrowseMode.All),
                ("100 usd 等于多少 cny", BrowseMode.All),
                ("锁屏", BrowseMode.All),
                ("报告", BrowseMode.All),
                ("/pdf 报告", BrowseMode.All),
                ("会议", BrowseMode.Files),
                ("显示", BrowseMode.Apps)
            };

            foreach (var (query, mode) in queries)
            {
                var timer = Stopwatch.StartNew();
                var results = host.Engine.Search(query, mode);
                timer.Stop();

                report.AppendLine($"== 查询「{query}」 模式={mode} 用时={timer.Elapsed.TotalMilliseconds:F1}ms 结果={results.Count}");
                foreach (var r in results.Take(6))
                {
                    report.AppendLine($"   [{r.Kind}] {r.Title} | {r.Subtitle} | score={r.Score:F1}" +
                                      (r.IsBestMatch ? " | 最佳匹配" : string.Empty));
                }
                report.AppendLine();
            }

            // —— 窗口版式渲染 ——
            try
            {
                host.Window.ShowWindow();
                await Task.Delay(400);

                host.Window.SetQueryForTest("10 英寸等于多少厘米");
                await Task.Delay(1200);
                host.Window.RenderToPng(Path.Combine(outputDir, "window-conversion.png"));

                host.Window.SetQueryForTest("蓝牙");
                await Task.Delay(1200);
                host.Window.RenderToPng(Path.Combine(outputDir, "window-settings.png"));

                report.AppendLine("窗口渲染：window-conversion.png、window-settings.png");
            }
            catch (Exception ex)
            {
                report.AppendLine($"窗口渲染失败：{ex.Message}");
            }

            // —— 材质验证：必须抓屏幕，RenderTargetBitmap 拍不到 DWM 合成的亚克力 ——
            report.AppendLine();
            report.AppendLine($"[材质] 模式={host.Window.BackdropMode}" +
                              (host.Window.BackdropError is null ? string.Empty : $" 降级原因={host.Window.BackdropError}"));

            try
            {
                host.Window.ShowWindow();
                await Task.Delay(500);

                report.AppendLine($"[液态玻璃] 状态={host.Window.GlassMode}");

                host.Window.SetQueryForTest("word");
                await Task.Delay(1500);
                host.Window.CaptureScreen(Path.Combine(outputDir, "screen-acrylic-expanded.png"), padding: 24);

                // 空态也抓一张，材质在纯搜索框上最明显
                host.Window.SetQueryForTest(string.Empty);
                await Task.Delay(800);
                host.Window.CaptureScreen(Path.Combine(outputDir, "screen-acrylic-empty.png"), padding: 24);

                report.AppendLine($"屏幕抓图：screen-acrylic-expanded.png、screen-acrylic-empty.png");
                report.AppendLine($"[液态玻璃] 累计抓取帧数={host.Window.GlassFrames}");
                report.AppendLine($"[液态玻璃] 布局={host.Window.GlassSummary}");

                // 屏幕抓图会先把玻璃停掉（否则窗口被排除在抓屏之外），所以再离屏渲染一张带玻璃的：
                // RenderTargetBitmap 画的是 WPF 视觉树，着色器与顶层高光都在里面，可离线核对折射与边缘。
                // 尺寸用钩子固定成展开态：查询能不能命中设置项不稳定，样张的尺寸必须确定。
                host.Window.SetQueryForTest("蓝牙");
                await WaitForAsync(() => host.Window.Height > 200, TimeSpan.FromSeconds(2));
                host.Window.SetSizeForTest(740, 420);
                await Task.Delay(700);
                report.AppendLine($"[液态玻璃] 展开态布局={host.Window.GlassSummary}");
                host.Window.RenderToPng(Path.Combine(outputDir, "window-glass.png"));

                // 测试图案与桌面内容无关：网格能量模糊半径与景深，色带能看折射位移
                host.Window.RenderGlassPattern(
                    Path.Combine(outputDir, "window-glass-pattern.png"),
                    Path.Combine(outputDir, "pattern"));
                report.AppendLine("测试图案：window-glass-pattern.png（48px 网格 + 斜向色带），纹理在 pattern/");

                // 空态条只有 52 高，透镜与景深在矮窗口上最容易走形，单独渲染一张
                host.Window.SetQueryForTest(string.Empty);
                host.Window.SetSizeForTest(680, 52);
                await Task.Delay(700);
                host.Window.RenderToPng(Path.Combine(outputDir, "window-glass-empty.png"));

                report.AppendLine("玻璃渲染：window-glass.png、window-glass-empty.png（含折射、景深与顶层边缘高光）");

                // 背景纹理也导一份：窗口里看到的折射背景不对时，先看抓屏与降采样对不对
                host.Window.DumpGlassTextures(outputDir);
                report.AppendLine("背景纹理：backdrop-near.png、backdrop-far.png");

                report.AppendLine("[液态玻璃] 断言：");
                foreach (var line in host.Window.GlassChecks)
                {
                    report.AppendLine($"   {line}");
                }
            }
            catch (Exception ex)
            {
                report.AppendLine($"屏幕抓图失败：{ex.Message}");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine($"自测异常：{ex}");
        }

        try { host.Window.HideWindow(); } catch (Exception) { /* 忽略 */ }

        File.WriteAllText(Path.Combine(outputDir, "selftest.txt"), report.ToString(), Encoding.UTF8);
    }

    /// <summary>轮询等待条件成立，超时也不抛——自测要的是"尽量拍到"，不是硬失败。</summary>
    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
    }
}
