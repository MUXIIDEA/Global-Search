using System.Windows;

namespace FocusSearch.App;

/// <summary>
/// 应用入口。刻意不使用 StartupUri：主窗口是否显示由热键与托盘决定，
/// 启动后立即隐藏，只在托盘留图标。
/// </summary>
public partial class App : Application
{
    private AppHost? _host;
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 单实例：第二个实例直接退出，避免热键与托盘冲突。
        // 自测模式用独立互斥名，否则会与正在运行的正式实例互相挤掉。
        var isSelfTest = Array.IndexOf(e.Args, "--selftest") >= 0;
        var mutexName = isSelfTest
            ? @"Global\FocusSearch.SelfTest"
            : @"Global\FocusSearch.SingleInstance";

        _mutex = new Mutex(true, mutexName, out var created);
        if (!created)
        {
            Shutdown();
            return;
        }

        _host = new AppHost();

        var selfTestIndex = Array.IndexOf(e.Args, "--selftest");
        if (selfTestIndex >= 0)
        {
            var outputDir = selfTestIndex + 1 < e.Args.Length
                ? e.Args[selfTestIndex + 1]
                : Path.Combine(AppContext.BaseDirectory, "selftest");

            _ = SelfTest.RunAsync(_host, outputDir).ContinueWith(_ =>
            {
                // 回到 UI 线程再退出，否则窗口与托盘会让进程挂着
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { _host.Shutdown(); }
                    catch (Exception) { Shutdown(); }
                }));
            });
            return;
        }

        _host.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch (Exception) { /* 忽略 */ }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
