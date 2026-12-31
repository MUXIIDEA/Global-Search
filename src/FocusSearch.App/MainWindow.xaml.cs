using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FocusSearch.App.Controls;
using FocusSearch.App.Interop;
using FocusSearch.App.Services;
using FocusSearch.App.ViewModels;
using FocusSearch.Core.Clipboard;
using FocusSearch.Core.Config;
using FocusSearch.Core.Models;
using FocusSearch.Core.Search;

namespace FocusSearch.App;

/// <summary>
/// 聚焦搜索主窗口。
/// 布局、尺寸、动效按需求报告第五章的规范实现；交互按第六章的快捷键映射实现。
/// </summary>
public partial class MainWindow : Window
{
    private readonly SearchEngine _engine;
    private readonly SettingsService _settingsService;
    private readonly IconCache _icons;
    private readonly ActionExecutor _executor;
    private readonly ThemeManager _theme;
    private readonly ClipboardHistory _clipboard;

    private BrowseMode _mode = BrowseMode.All;
    private ResultKind? _categoryFilter;
    private int _searchVersion;
    private bool _selectionLocked; // 用户用方向键选过结果后，空格才用于快速预览
    private bool _hiding;          // 正在跑淡出动画，用于取消被"重新呼出"打断的隐藏
    private SearchResult? _pendingConfirm;
    private string _lastQuery = string.Empty;
    private bool _ctrlHeld;
    private bool _suppressTextChanged;
    private int _historyIndex = -1;

    /// <summary>最近一次检索的完整结果，主题切换时用来重建类别 chip。</summary>
    private List<ResultViewModel> _lastResults = new();

    private readonly System.Windows.Threading.DispatcherTimer _toastTimer;

    /// <summary>液态玻璃层；未启用或初始化失败时为 null，窗口退回 DWM 亚克力。</summary>
    private LiquidGlassLayer? _glass;

    /// <summary>窗口句柄，材质与玻璃层都按它操作。</summary>
    private IntPtr _hwnd;

    private const double EmptyWidth = 680;
    private const double EmptyHeight = 52;
    private const double ExpandedWidth = 740;
    private const double ExpandedHeight = 420;

    public MainWindow(SearchEngine engine, SettingsService settingsService, IconCache icons,
        ActionExecutor executor, ThemeManager theme, ClipboardHistory clipboard)
    {
        _engine = engine;
        _settingsService = settingsService;
        _icons = icons;
        _executor = executor;
        _theme = theme;
        _clipboard = clipboard;

        InitializeComponent();

        _executor.Toast = ShowToast;

        _toastTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1600)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };

        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewKeyUp += Window_PreviewKeyUp;
        Deactivated += (_, _) => HideWindow();
        SourceInitialized += MainWindow_SourceInitialized;
        Closed += (_, _) =>
        {
            _glass?.Dispose();
            _glass = null;
        };
    }

    // ———————————————————————————— 窗口显示与隐藏 ————————————————————————————

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        var hwnd = helper.Handle;
        _hwnd = hwnd;

        Win32.HideFromTaskbar(hwnd);
        Win32.ApplyRoundedCorners(hwnd);
        Win32.ApplyDarkMode(hwnd, _theme.IsDark);

        // 关键：让 WPF 的渲染目标以透明清屏，否则窗口背景不透明，材质透不出来
        if (System.Windows.Interop.HwndSource.FromHwnd(hwnd) is { } source)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        // 把整块客户区交给 DWM 合成，材质才能画在内容下面
        var margin = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Win32.DwmExtendFrameIntoClientArea(hwnd, ref margin);

        BackdropMode = Win32.ApplyBackdrop(hwnd);
        BackdropError = Win32.LastBackdropError;
        ApplyMaterial();

        _theme.ThemeChanged += dark =>
        {
            Win32.ApplyDarkMode(hwnd, dark);
            ApplyMaterial();
            _glass?.SetDark(dark);
            // 模式按钮与类别 chip 的底色是查出来的 Brush 实例，不跟着主题字典走，要重取一次
            UpdateModeButtons();
            BuildCategoryChips(_lastResults);
        };

        // 换了 DPI：透镜、斜面、圆角都要按新缩放重算，否则透镜变薄、高光错位
        DpiChanged += (_, _) =>
        {
            if (_hwnd == IntPtr.Zero) return;

            var wasRunning = _glass?.IsRunning ?? false;
            InitGlass(_hwnd);
            if (wasRunning && _glass is not null && IsVisible)
            {
                StartGlass();
            }
        };

        // 拖动窗口走的是嵌套消息循环，30fps 定时器会掉拍；移动后立即补一帧，折射背景才跟得上
        LocationChanged += (_, _) => _glass?.RequestPump();

        InitGlass(hwnd);
    }

    /// <summary>
    /// 按当前材质模式与玻璃状态决定窗口底色、描边与 DWM 材质。
    /// 主题切换、玻璃开关、初始化失败时都要重新走一遍：
    /// 画刷是查出来的实例，不会跟着主题字典自动换。
    /// </summary>
    private void ApplyMaterial()
    {
        var glassOn = _glass is not null;

        if (BackdropMode == "solid")
        {
            // 材质不可用：纯色兜底，保证文字可读
            var solid = (Brush)FindResource("FsWindowSolidBrush");
            RootBorder.Background = solid;
            RootBorder.BorderThickness = new Thickness(1);
            ResultsFog.Background = null;
            Background = solid;
            return;
        }

        // 玻璃层是不透明的：DWM 材质只会被白盖一层，还会在四角留下一圈材质拼贴的月牙
        if (_hwnd != IntPtr.Zero)
        {
            if (glassOn) Win32.ClearBackdrop(_hwnd);
            else Win32.ApplyBackdrop(_hwnd);
        }

        // 材质可用：只叠一层淡色罩，保留背后的实时模糊。
        // 玻璃的模糊是自己抓屏缩放出来的，比 DWM 弱，色罩略厚一点保可读。
        RootBorder.Background = (Brush)FindResource(glassOn ? "FsWindowGlassTintBrush" : "FsWindowTintBrush");

        // 材质分三层：搜索栏是薄罩（RootBorder），结果区再压一层雾让列表文字站得住，
        // 浮层保持实色。玻璃关闭时结果区不需要额外的雾。
        ResultsFog.Background = glassOn ? (Brush)FindResource("FsWindowGlassFogBrush") : null;

        // 玻璃的边缘由顶层高光贴图负责，1px 描边会和它打架
        RootBorder.BorderThickness = glassOn ? new Thickness(0) : new Thickness(1);
        Background = Brushes.Transparent;
    }

    /// <summary>当前生效的材质模式：acrylic-win11 / mica-win11 / acrylic-win10 / solid。</summary>
    public string BackdropMode { get; private set; } = "unknown";

    /// <summary>材质降级到纯色时的原因，成功时为 null。</summary>
    public string? BackdropError { get; private set; }

    /// <summary>液态玻璃状态：已关闭 / 未启用（原因）/ 已挂载 / 运行中 / 失败（原因）。</summary>
    public string GlassMode { get; private set; } = "已关闭";

    /// <summary>液态玻璃累计抓取帧数，用于自测统计。</summary>
    public long GlassFrames => _glass?.FrameCount ?? 0;

    /// <summary>玻璃层当前几何布局（窗口尺寸、外扩量、纹理与折射上限），自测与日志用。</summary>
    public string GlassSummary => _glass?.Describe() ?? "未启用";

    /// <summary>玻璃自测断言，每行一条 PASS / FAIL / WARN / INFO。</summary>
    public IReadOnlyList<string> GlassChecks =>
        _glass?.Verify() ?? new List<string> { "INFO 液态玻璃未启用" };

    /// <summary>自测用：导出玻璃的两层背景纹理，核对抓屏范围与降采样。</summary>
    public void DumpGlassTextures(string directory) => _glass?.DumpTextures(directory);

    /// <summary>
    /// 自测用：停掉抓屏、往背景纹理写测试图案再渲染。
    /// 得到的图与桌面内容无关，可以离线量模糊半径、景深与折射位移。
    /// </summary>
    public void RenderGlassPattern(string path, string? textureDirectory = null)
    {
        if (_glass is null) return;

        _glass.Stop();
        _glass.InjectTestPattern();

        if (textureDirectory is not null)
        {
            _glass.DumpTextures(textureDirectory);
        }

        RenderToPng(path);

        if (_glass.Start())
        {
            GlassMode = "运行中";
        }
    }

    /// <summary>
    /// 按当前配置初始化液态玻璃。失败时窗口保持 DWM 材质，不影响可用性。
    /// </summary>
    private void InitGlass(IntPtr hwnd)
    {
        _glass?.Dispose();
        _glass = null;
        RimLayer.Background = null;

        if (!_settingsService.Current.LiquidGlass)
        {
            GlassMode = "已关闭";
            ApplyMaterial();
            return;
        }

        if (BackdropMode == "solid")
        {
            // 系统关掉了透明效果（透明效果开关 / 高对比度 / 远程桌面），尊重系统设置
            GlassMode = $"未启用（系统材质不可用：{BackdropError}）";
            ApplyMaterial();
            return;
        }

        // 所有长度参数都以 DIP 为基准，透镜与圆角都要按当前显示器的缩放换算
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var layer = new LiquidGlassLayer(ExpandedWidth, ExpandedHeight, dpi, new LiquidGlassParameters())
        {
            IsDark = _theme.IsDark
        };

        if (!layer.TryAttach(GlassLayer, RimLayer, hwnd, out var error))
        {
            layer.Dispose();
            GlassMode = $"初始化失败（{error}）";
            ApplyMaterial();
            return;
        }

        _glass = layer;
        layer.Failed += OnGlassFailed;
        GlassMode = "已挂载";
        ApplyMaterial();
    }

    /// <summary>
    /// 玻璃运行中背景不可用（连续抓屏失败）：退回 DWM 亚克力，
    /// 否则窗口会一直冻在最后一帧旧背景上，看着像卡死。
    /// </summary>
    private void OnGlassFailed(string reason)
    {
        _glass?.Dispose();
        _glass = null;
        RimLayer.Background = null;
        GlassMode = $"已回退（{reason}）";
        ApplyMaterial();
    }

    private void StartGlass()
    {
        if (_glass is null) return;

        if (_glass.Start())
        {
            GlassMode = "运行中";
            return;
        }

        GlassMode = $"启动失败（{_glass.Error}）";
        _glass.Dispose();
        _glass = null;
        RimLayer.Background = null;
        ApplyMaterial();
    }

    private void StopGlass() => _glass?.Stop();

    /// <summary>设置变更后重新初始化玻璃层。</summary>
    public void ApplyGlassSetting()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var wasRunning = _glass is not null;
        InitGlass(hwnd);
        if (wasRunning && _glass is not null && IsVisible)
        {
            StartGlass();
        }
    }


    /// <summary>呼出窗口并聚焦输入框。</summary>
    public void ShowWindow()
    {
        if (IsVisible)
        {
            // 可能正处在 90ms 的淡出动画里：取消这次隐藏，否则动画结束会把窗口收起来
            if (_hiding) CancelPendingHide();
            QueryBox.Focus();
            return;
        }

        _hiding = false;
        ContentRoot.BeginAnimation(OpacityProperty, null);
        ContentRoot.Opacity = 1;

        ResetState();
        PositionWindow();

        Show();
        Activate();
        QueryBox.Focus();

        StartGlass();
        AnimateIn();
    }

    /// <summary>隐藏窗口，位置写入配置。</summary>
    public void HideWindow()
    {
        if (!IsVisible || _hiding) return;

        SavePosition();

        if (_settingsService.Current.ReduceMotion)
        {
            StopGlass();
            Hide();
            return;
        }

        // 注意：不能用 Window.Opacity 做淡出——非 AllowsTransparency 窗口一旦改透明度，
        // WPF 会把它变成分层窗口，DWM 材质（亚克力）会立刻被抑制。
        // 淡出只作用在内容容器：玻璃层保持满强度到最后一帧，材质不会中途跳变。
        _hiding = true;
        var fade = new DoubleAnimation(ContentRoot.Opacity, 0, TimeSpan.FromMilliseconds(90))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Completed += (_, _) =>
        {
            if (!_hiding) return; // 期间已经被重新呼出，放弃这次隐藏
            _hiding = false;
            // 淡出结束后再停玻璃：先停的话，最后 90ms 材质会从玻璃跳回亚克力
            StopGlass();
            Hide();
            ContentRoot.Opacity = 1;
        };
        ContentRoot.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>取消尚未完成的隐藏动画，把窗口恢复成完全可见。</summary>
    private void CancelPendingHide()
    {
        _hiding = false;
        ContentRoot.BeginAnimation(OpacityProperty, null);
        ContentRoot.Opacity = 1;
    }

    /// <summary>热键：显示或隐藏。</summary>
    public void ToggleWindow()
    {
        // 正在淡出时再按一次，语义是"别关了"，直接回到完全显示状态
        if (IsVisible && !_hiding) HideWindow();
        else ShowWindow();
    }

    /// <summary>创建窗口句柄而不显示，用于启动时应用材质与圆角。</summary>
    public void EnsureHandle()
    {
        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        helper.EnsureHandle();
    }

    /// <summary>自测用：直接把窗口设成指定尺寸（跳过动画），用于渲染固定尺寸的玻璃样张。</summary>
    public void SetSizeForTest(double width, double height)
    {
        BeginAnimation(WidthProperty, null);
        BeginAnimation(HeightProperty, null);
        Width = width;
        Height = height;
    }

    /// <summary>自测用：直接设置查询文本并触发检索。</summary>
    public void SetQueryForTest(string text)
    {
        _suppressTextChanged = true;
        QueryBox.Text = text;
        _suppressTextChanged = false;
        RunSearch();
    }

    /// <summary>自测用：把当前窗口内容渲染成 PNG，用于离线核对版式。</summary>
    public void RenderToPng(string path)
    {
        var width = (int)Math.Max(ActualWidth, 1);
        var height = (int)Math.Max(ActualHeight, 1);

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(RootGrid);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));

        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>
    /// 自测用：抓取窗口在屏幕上的真实合成结果（含 DWM 材质）。
    /// RenderToPng 只画 WPF 视觉树，拍不到系统合成的亚克力，所以验证材质必须用这个。
    /// 液态玻璃运行时窗口被排除在抓屏之外，这里会临时恢复可见性再抓。
    /// </summary>
    public void CaptureScreen(string path, int padding = 0)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var rect)) return;

        var glassRunning = _glass is not null && _glass.IsRunning;
        if (glassRunning) StopGlass();

        var left = rect.Left - padding;
        var top = rect.Top - padding;
        var width = rect.Width + padding * 2;
        var height = rect.Height + padding * 2;
        if (width <= 0 || height <= 0) return;

        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height),
                System.Drawing.CopyPixelOperation.SourceCopy);
        }

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);

        if (glassRunning) StartGlass();
    }

    private void ResetState()
    {
        _suppressTextChanged = true;
        QueryBox.Text = string.Empty;
        _suppressTextChanged = false;

        _mode = BrowseMode.All;
        _categoryFilter = null;
        _selectionLocked = false;
        _historyIndex = -1;

        ResultList.ItemsSource = null;
        PreviewContent.Children.Clear();
        CategoryBar.Visibility = Visibility.Collapsed;
        CloseAllOverlays();
        UpdateModeButtons();
        UpdateWindowSize(animated: false);
    }

    private void PositionWindow()
    {
        var settings = _settingsService.Current;

        if (settings.LastLeft is double left && settings.LastTop is double top)
        {
            Left = left;
            Top = top;
            return;
        }

        // 首次出现：屏幕水平居中、距顶部约 22% 屏高
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - EmptyWidth) / 2;
        Top = workArea.Top + workArea.Height * 0.22;
    }

    private void SavePosition()
    {
        var settings = _settingsService.Current;
        settings.LastLeft = Left;
        settings.LastTop = Top;
        _settingsService.Save();
    }

    private void AnimateIn()
    {
        if (_settingsService.Current.ReduceMotion)
        {
            ContentRoot.Opacity = 1;
            WindowScale.ScaleX = 1;
            WindowScale.ScaleY = 1;
            return;
        }

        // 120ms 淡入 + 98% 到 100% 缩放，缓出。
        // 淡入与缩放都作用在内容容器上：改 Window.Opacity 会让窗口变成分层窗口，
        // 分层窗口上 DWM 不再合成亚克力；缩放玻璃层则会让折射背景和真实屏幕错位。
        ContentRoot.Opacity = 0;
        WindowScale.ScaleX = 0.98;
        WindowScale.ScaleY = 0.98;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(120);

        ContentRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        WindowScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.98, 1, duration) { EasingFunction = ease });
        WindowScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.98, 1, duration) { EasingFunction = ease });
    }

    // ———————————————————————————— 查询与结果 ————————————————————————————

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;

        _selectionLocked = false;
        _historyIndex = -1;
        _categoryFilter = null; // 换了关键词，上一次点的类别筛选不该继续生效
        RunSearch();
    }

    private void RunSearch()
    {
        var version = ++_searchVersion;
        var raw = QueryBox.Text;
        _lastQuery = raw;
        var mode = _mode;

        UpdateModeButtons();
        UpdateWindowSize(animated: true);

        var task = Task.Run(() =>
        {
            var results = _engine.Search(raw, mode);
            var vms = new List<ResultViewModel>(results.Count);
            foreach (var r in results)
            {
                // 只有文件类结果才回落到 Path 取图标；设置 URI、网页链接不该显示成通用文档图标
                var iconPath = r.IconPath;
                if (iconPath is null && r.Kind is ResultKind.File or ResultKind.Folder or ResultKind.App)
                {
                    iconPath = r.Path;
                }

                vms.Add(new ResultViewModel(r, _icons.GetIcon(iconPath), ResolveFallback(r.Kind)));
            }
            return vms;
        });

        _ = task.ContinueWith(t =>
        {
            if (t.IsFaulted || t.Result is null) return;

            Dispatcher.BeginInvoke(() =>
            {
                if (version != _searchVersion) return;
                ApplyResults(t.Result);
            });
        }, TaskScheduler.Default);
    }

    private void ApplyResults(List<ResultViewModel> all)
    {
        _lastResults = all;

        IEnumerable<ResultViewModel> shown = all;

        if (_categoryFilter is ResultKind kind)
        {
            shown = all.Where(v => v.Result.Kind == kind);
        }

        var list = shown.ToList();
        ResultList.ItemsSource = list;
        ResultList.SelectedIndex = list.Count > 0 ? 0 : -1;

        BuildCategoryChips(all);
        UpdatePreview();
        AnimateResults();
        UpdateWindowSize(animated: true);
    }

    private void AnimateResults()
    {
        if (_settingsService.Current.ReduceMotion) return;

        // 结果区 90ms 淡入，不做逐条错峰
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(90))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ResultsArea.BeginAnimation(OpacityProperty, fade);
    }

    private static Geometry? ResolveFallback(ResultKind kind)
    {
        var key = kind switch
        {
            ResultKind.App => "IconApp",
            ResultKind.File => "IconFile",
            ResultKind.Folder => "IconFolder",
            ResultKind.Setting => "IconSetting",
            ResultKind.Calculation => "IconCalc",
            ResultKind.Conversion => "IconCalc",
            ResultKind.Currency => "IconCalc",
            ResultKind.Clipboard => "IconClipboard",
            ResultKind.Action => "IconAction",
            ResultKind.Web => "IconWeb",
            _ => "IconFile"
        };

        return Application.Current?.TryFindResource(key) as Geometry;
    }

    private void BuildCategoryChips(List<ResultViewModel> all)
    {
        CategoryChips.Children.Clear();

        if (all.Count == 0 || _lastQuery.Trim().Length == 0)
        {
            CategoryBar.Visibility = Visibility.Collapsed;
            return;
        }

        var kinds = all.Select(v => v.Result.Kind).Distinct().ToList();
        if (kinds.Count <= 1)
        {
            CategoryBar.Visibility = Visibility.Collapsed;
            return;
        }

        CategoryBar.Visibility = Visibility.Visible;
        AddChip("全部", null);

        foreach (var kind in kinds.OrderBy(k => k))
        {
            AddChip(KindLabel(kind), kind);
        }
    }

    private void AddChip(string label, ResultKind? kind)
    {
        var active = _categoryFilter == kind;

        var button = new Button
        {
            Content = label,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(10, 3, 10, 3),
            Cursor = Cursors.Hand,
            Tag = kind,
            Background = active
                ? (Brush)FindResource("FsSelectedRowBrush")
                : (Brush)FindResource("FsHoverRowBrush"),
            Foreground = active
                ? (Brush)FindResource("FsAccentBrush")
                : (Brush)FindResource("FsTextSecondaryBrush"),
            BorderThickness = new Thickness(0),
            FocusVisualStyle = null
        };

        button.Click += (_, _) =>
        {
            _categoryFilter = kind;
            RunSearch();
        };

        CategoryChips.Children.Add(button);
    }

    private static string KindLabel(ResultKind kind) => kind switch
    {
        ResultKind.App => "应用",
        ResultKind.File => "文件",
        ResultKind.Folder => "文件夹",
        ResultKind.Setting => "设置",
        ResultKind.Calculation => "计算",
        ResultKind.Conversion => "换算",
        ResultKind.Currency => "货币",
        ResultKind.Clipboard => "剪贴板",
        ResultKind.Action => "动作",
        ResultKind.Web => "网页",
        _ => "其他"
    };

    // ———————————————————————————— 浏览模式 ————————————————————————————

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var n))
        {
            SetMode((BrowseMode)n);
        }
    }

    private void SetMode(BrowseMode mode)
    {
        // 再按一次同一个模式回到全部
        _mode = _mode == mode ? BrowseMode.All : mode;
        _categoryFilter = null;
        UpdateModeButtons();
        BounceModeButtons();
        RunSearch();
    }

    private void UpdateModeButtons()
    {
        // 有输入，或已经处在某个浏览模式里（例如 Ctrl+4 空输入翻剪贴板），都要能看到按钮
        var showModes = QueryBox.Text.Trim().Length > 0 || _mode != BrowseMode.All;

        // 浏览模式按钮自动淡入
        ModeButtons.Opacity = showModes ? 1 : 0;
        ModeButtons.IsHitTestVisible = showModes;

        SetActive(ModeApps, _mode == BrowseMode.Apps);
        SetActive(ModeFiles, _mode == BrowseMode.Files);
        SetActive(ModeActions, _mode == BrowseMode.Actions);
        SetActive(ModeClipboard, _mode == BrowseMode.Clipboard);
    }

    private void SetActive(Button button, bool active)
    {
        button.Background = active
            ? (Brush)FindResource("FsSelectedRowBrush")
            : Brushes.Transparent;
    }

    private void BounceModeButtons()
    {
        if (_settingsService.Current.ReduceMotion) return;

        // 160ms 轻微回弹，过冲约 6%
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(160)
        };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1.06, KeyTime.FromPercent(0.45)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(1)));

        var transform = new ScaleTransform(1, 1);
        ModeButtons.RenderTransform = transform;
        ModeButtons.RenderTransformOrigin = new Point(0.5, 0.5);
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    // ———————————————————————————— 尺寸 ————————————————————————————

    private void UpdateWindowSize(bool animated)
    {
        var hasInput = QueryBox.Text.Trim().Length > 0;
        var hasResults = ResultList.Items.Count > 0;

        // 剪贴板浏览模式的用途就是空输入时翻历史，这种情况也要展开结果区
        var expanded = hasResults && (hasInput || _mode == BrowseMode.Clipboard);

        var targetWidth = expanded ? ExpandedWidth : EmptyWidth;
        var targetHeight = expanded ? ExpandedHeight : EmptyHeight;

        ResultsArea.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        if (!animated || _settingsService.Current.ReduceMotion)
        {
            Width = targetWidth;
            Height = targetHeight;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(120);

        BeginAnimation(WidthProperty, new DoubleAnimation(Width, targetWidth, duration) { EasingFunction = ease });
        BeginAnimation(HeightProperty, new DoubleAnimation(Height, targetHeight, duration) { EasingFunction = ease });
    }

    // ———————————————————————————— 预览 ————————————————————————————

    private void ResultList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        PreviewContent.Children.Clear();

        if (ResultList.SelectedItem is not ResultViewModel vm)
        {
            PreviewPathBar.Visibility = Visibility.Collapsed;
            return;
        }

        var r = vm.Result;

        PreviewContent.Children.Add(new HighlightTextBlock
        {
            SourceText = r.Title,
            Highlights = r.Highlights,
            Style = (Style)FindResource("ResultTitleStyle"),
            FontSize = 16,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });

        PreviewContent.Children.Add(new TextBlock
        {
            Text = r.Subtitle,
            Style = (Style)FindResource("ResultSubtitleStyle"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        if (!string.IsNullOrEmpty(r.PreviewImagePath) && File.Exists(r.PreviewImagePath))
        {
            try
            {
                var image = new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(r.PreviewImagePath)),
                    MaxHeight = 160,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                PreviewContent.Children.Add(image);
            }
            catch (Exception)
            {
                // 图片损坏时跳过
            }
        }

        if (!string.IsNullOrEmpty(r.PreviewText))
        {
            PreviewContent.Children.Add(new TextBlock
            {
                Text = r.PreviewText.Length > 600 ? r.PreviewText[..600] + "…" : r.PreviewText,
                Style = (Style)FindResource("ResultSubtitleStyle"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
        }

        foreach (var (key, value) in r.Metadata)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyText = new TextBlock
            {
                Text = key,
                Style = (Style)FindResource("ResultSubtitleStyle")
            };
            Grid.SetColumn(keyText, 0);
            row.Children.Add(keyText);

            var valueText = new TextBlock
            {
                Text = value,
                Style = (Style)FindResource("ResultSubtitleStyle"),
                Foreground = (Brush)FindResource("FsTextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(valueText, 1);
            row.Children.Add(valueText);

            PreviewContent.Children.Add(row);
        }

        // 按住 Ctrl 时在预览面板底部显示完整路径（FR-09）
        PreviewPath.Text = r.Path ?? string.Empty;
        PreviewPathBar.Visibility = _ctrlHeld && !string.IsNullOrEmpty(r.Path)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ———————————————————————————— 键盘 ————————————————————————————

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl != _ctrlHeld)
        {
            _ctrlHeld = ctrl;
            UpdatePreview();
        }

        // —— 高风险确认浮层优先 ——
        if (ConfirmOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ConfirmOk_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseAllOverlays();
            }
            return;
        }

        // —— 快速预览浮层 ——
        if (QuickPreviewOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.Space or Key.Escape)
            {
                e.Handled = true;
                QuickPreviewOverlay.Visibility = Visibility.Collapsed;
            }
            return;
        }

        // —— 快速操作浮层 ——
        if (QuickActionOverlay.Visibility == Visibility.Visible)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    QuickActionOverlay.Visibility = Visibility.Collapsed;
                    break;
                case Key.Tab:
                    e.Handled = true;
                    CycleQuickAction(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                    break;
                case Key.Enter:
                    e.Handled = true;
                    ExecuteQuickAction();
                    break;
                case Key.Up:
                    e.Handled = true;
                    CycleQuickAction(-1);
                    break;
                case Key.Down:
                    e.Handled = true;
                    CycleQuickAction(1);
                    break;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                HideWindow();
                break;

            case Key.Enter:
                e.Handled = true;
                ExecuteSelected();
                break;

            case Key.Up:
                e.Handled = true;
                // 输入框为空（或已经在翻历史）时用于回溯搜索历史（FR-26），否则移动选中项
                if (QueryBox.Text.Length == 0 || _historyIndex >= 0) RecallHistory(-1);
                else MoveSelection(-1);
                break;

            case Key.Down:
                e.Handled = true;
                if (_historyIndex >= 0) RecallHistory(1);
                else MoveSelection(1);
                break;

            case Key.Tab:
                e.Handled = true;
                HandleTab();
                break;

            case Key.Space:
                // 空格：选中结果后弹出快速预览；未锁定选择时仍作为普通输入
                if (_selectionLocked && ResultList.SelectedItem is ResultViewModel vm)
                {
                    e.Handled = true;
                    OpenQuickPreview(vm);
                }
                break;

            case Key.D1 when ctrl:
                e.Handled = true;
                SetMode(BrowseMode.Apps);
                break;
            case Key.D2 when ctrl:
                e.Handled = true;
                SetMode(BrowseMode.Files);
                break;
            case Key.D3 when ctrl:
                e.Handled = true;
                SetMode(BrowseMode.Actions);
                break;
            case Key.D4 when ctrl:
                e.Handled = true;
                SetMode(BrowseMode.Clipboard);
                break;

            case Key.R when ctrl:
                e.Handled = true;
                RevealSelected();
                break;
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl != _ctrlHeld)
        {
            _ctrlHeld = ctrl;
            UpdatePreview();
        }
    }

    /// <summary>
    /// 回溯搜索历史（FR-26）。delta 为 -1 表示更早、+1 表示更新；
    /// 越界时清空输入框并退出历史浏览状态。
    /// 实现放在窗口级的 PreviewKeyDown 里：隧道事件在 Window 上先于输入框触发，
    /// 早先挂在 QueryBox.PreviewKeyDown 上的实现对按键永远收不到。
    /// </summary>
    private void RecallHistory(int delta)
    {
        var history = _settingsService.Current.SearchHistory;
        if (history.Count == 0) return;

        var index = _historyIndex < 0
            ? (delta < 0 ? history.Count - 1 : -1)
            : _historyIndex + delta;

        if (index < 0 || index >= history.Count)
        {
            _historyIndex = -1;
            _selectionLocked = false;
            SetQueryText(string.Empty);
            RunSearch();
            return;
        }

        _historyIndex = index;
        _selectionLocked = false;
        SetQueryText(history[index]);
        RunSearch();
    }

    /// <summary>写入输入框内容但不触发一次多余的检索。</summary>
    private void SetQueryText(string text)
    {
        _suppressTextChanged = true;
        QueryBox.Text = text;
        QueryBox.SelectionStart = text.Length;
        _suppressTextChanged = false;
    }

    private void MoveSelection(int delta)
    {
        var count = ResultList.Items.Count;
        if (count == 0) return;

        var index = ResultList.SelectedIndex + delta;
        if (index < 0) index = count - 1;
        if (index >= count) index = 0;

        ResultList.SelectedIndex = index;
        ResultList.ScrollIntoView(ResultList.SelectedItem);
        _selectionLocked = true;
    }

    private void HandleTab()
    {
        // 「位置名/应用名 + Tab」：把当前命中的文件夹或应用目录设为限定范围
        if (ResultList.SelectedItem is ResultViewModel vm &&
            QueryBox.Text.Length > 0 &&
            !QueryBox.Text.Contains('\t'))
        {
            var r = vm.Result;
            string? scope = null;

            if (r.Kind == ResultKind.Folder) scope = r.Path;
            else if (r.Kind == ResultKind.App && !string.IsNullOrEmpty(r.Path))
            {
                scope = Path.GetDirectoryName(r.Path);
            }

            if (!string.IsNullOrEmpty(scope))
            {
                var keyword = QueryBox.Text;
                _suppressTextChanged = true;
                QueryBox.Text = scope + "\t" + keyword;
                QueryBox.SelectionStart = QueryBox.Text.Length;
                _suppressTextChanged = false;
                RunSearch();
                return;
            }
        }

        // 否则给出当前结果的快速操作
        if (ResultList.SelectedItem is ResultViewModel selected && selected.Result.QuickActions.Count > 0)
        {
            OpenQuickActions(selected);
        }
    }

    // ———————————————————————————— 快速预览与快速操作 ————————————————————————————

    private void OpenQuickPreview(ResultViewModel vm)
    {
        QuickPreviewTitle.Text = vm.Title;
        QuickPreviewBody.Children.Clear();

        var r = vm.Result;

        if (!string.IsNullOrEmpty(r.PreviewImagePath) && File.Exists(r.PreviewImagePath))
        {
            try
            {
                QuickPreviewBody.Children.Add(new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(r.PreviewImagePath)),
                    MaxHeight = 260,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(0, 0, 0, 12)
                });
            }
            catch (Exception)
            {
                // 跳过损坏图片
            }
        }

        if (!string.IsNullOrEmpty(r.PreviewText))
        {
            QuickPreviewBody.Children.Add(new TextBlock
            {
                Text = r.PreviewText,
                Style = (Style)FindResource("ResultSubtitleStyle"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
        }

        foreach (var (key, value) in r.Metadata)
        {
            QuickPreviewBody.Children.Add(new TextBlock
            {
                Text = $"{key}：{value}",
                Style = (Style)FindResource("ResultSubtitleStyle"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        if (!string.IsNullOrEmpty(r.Path))
        {
            QuickPreviewBody.Children.Add(new TextBlock
            {
                Text = r.Path,
                Style = (Style)FindResource("MonoTextStyle"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });
        }

        QuickPreviewOverlay.Visibility = Visibility.Visible;
    }

    private void OpenQuickActions(ResultViewModel vm)
    {
        QuickActionTitle.Text = $"「{vm.Title}」的可用操作";
        QuickActionList.ItemsSource = vm.Result.QuickActions;
        QuickActionList.SelectedIndex = 0;
        QuickActionOverlay.Visibility = Visibility.Visible;
    }

    private void CycleQuickAction(int delta)
    {
        var count = QuickActionList.Items.Count;
        if (count == 0) return;

        var index = QuickActionList.SelectedIndex + delta;
        if (index < 0) index = count - 1;
        if (index >= count) index = 0;
        QuickActionList.SelectedIndex = index;
    }

    private void ExecuteQuickAction()
    {
        if (QuickActionList.SelectedItem is not QuickAction action) return;
        QuickActionOverlay.Visibility = Visibility.Collapsed;

        var result = new SearchResult
        {
            Kind = ResultKind.Action,
            Title = action.Label,
            ActionId = action.ActionId,
            ActionArg = action.ActionArg
        };

        RunResult(result);
    }

    // ———————————————————————————— 执行 ————————————————————————————

    private void ExecuteSelected()
    {
        if (ResultList.SelectedItem is not ResultViewModel vm) return;
        RunResult(vm.Result);
    }

    private void RunResult(SearchResult result)
    {
        // 高风险动作执行前确认（FR-19）
        if (result.RequiresConfirm)
        {
            _pendingConfirm = result;
            ConfirmTitle.Text = result.Title;
            ConfirmMessage.Text = result.ConfirmMessage ?? "确认执行该动作？";
            ConfirmOverlay.Visibility = Visibility.Visible;
            return;
        }

        ExecuteCore(result);
    }

    private void ExecuteCore(SearchResult result)
    {
        var ok = _executor.Execute(result, _lastQuery, out var error);
        if (!ok && !string.IsNullOrEmpty(error))
        {
            ShowToast(error);
            return;
        }

        // 记录使用频次，用于排序上浮（FR-21）
        _engine.RecordUsage(_lastQuery, result);

        // 记入搜索历史（FR-26）
        if (!string.IsNullOrWhiteSpace(_lastQuery))
        {
            var history = _settingsService.Current.SearchHistory;
            history.Remove(_lastQuery);
            history.Add(_lastQuery);
            while (history.Count > 30) history.RemoveAt(0);
        }

        _engine.SaveUsage();
        _settingsService.Save();
        HideWindow();
    }

    private void ConfirmOk_Click(object sender, RoutedEventArgs e)
    {
        var result = _pendingConfirm;
        _pendingConfirm = null;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        if (result is null) return;
        ExecuteCore(result);
    }

    private void ConfirmCancel_Click(object sender, RoutedEventArgs e)
    {
        _pendingConfirm = null;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void RevealSelected()
    {
        if (ResultList.SelectedItem is not ResultViewModel vm) return;
        if (string.IsNullOrEmpty(vm.Result.Path)) return;

        var reveal = new SearchResult
        {
            Kind = ResultKind.Action,
            Title = "在资源管理器中显示",
            ActionId = "file.reveal",
            ActionArg = vm.Result.Path
        };
        RunResult(reveal);
    }

    private void ResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultList.SelectedItem is not ResultViewModel vm) return;

        // Ctrl+双击：在资源管理器中查看
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            RevealSelected();
            return;
        }

        ExecuteSelected();
    }

    private void CloseAllOverlays()
    {
        QuickPreviewOverlay.Visibility = Visibility.Collapsed;
        QuickActionOverlay.Visibility = Visibility.Collapsed;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        _pendingConfirm = null;
    }

    // ———————————————————————————— 其他 ————————————————————————————

    private void SearchBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 只有点在输入框以外的位置才允许拖动，避免破坏文本选择
        if (e.OriginalSource is TextBox) return;
        if (e.ClickCount == 1)
        {
            try { DragMove(); } catch (Exception) { /* 拖动失败忽略 */ }
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
