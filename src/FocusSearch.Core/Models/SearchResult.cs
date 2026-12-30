namespace FocusSearch.Core.Models;

/// <summary>
/// 一条搜索结果。图标由 UI 层按 <see cref="IconPath"/> / <see cref="IconKind"/> 解析，
/// 核心层不做任何 WPF 依赖之外的渲染。
/// </summary>
public sealed class SearchResult
{
    public required ResultKind Kind { get; init; }

    /// <summary>主标题。</summary>
    public required string Title { get; init; }

    /// <summary>副标题：文件类型、大小、时间、路径摘要等。</summary>
    public string Subtitle { get; set; } = string.Empty;

    /// <summary>完整路径（文件、文件夹、应用、设置 URI）。</summary>
    public string? Path { get; init; }

    /// <summary>图标来源：可执行文件或文件路径；为空时由 UI 按 Kind 画线性图标。</summary>
    public string? IconPath { get; init; }

    /// <summary>图标索引（exe/dll 内资源序号）。</summary>
    public int IconIndex { get; init; }

    /// <summary>预览文本片段。</summary>
    public string? PreviewText { get; init; }

    /// <summary>预览图片路径（剪贴板图片落地文件）。</summary>
    public string? PreviewImagePath { get; init; }

    /// <summary>元信息行，键值对，右侧预览面板使用。</summary>
    public IReadOnlyList<(string Key, string Value)> Metadata { get; init; } =
        Array.Empty<(string, string)>();

    /// <summary>回车时执行的动作标识，由执行器解析。</summary>
    public required string ActionId { get; init; }

    /// <summary>动作参数。</summary>
    public string? ActionArg { get; init; }

    /// <summary>
    /// 启动应用时使用的命令行参数（来自快捷方式）。为 null 表示不带参数启动。
    /// 不能把 <see cref="Path"/> 当参数用——那会让程序把自己的可执行文件路径当成文档打开。
    /// </summary>
    public string? ActionArguments { get; init; }

    /// <summary>Tab 快速操作列表。</summary>
    public IReadOnlyList<QuickAction> QuickActions { get; init; } = Array.Empty<QuickAction>();

    /// <summary>相关性得分，越高越靠前。</summary>
    public double Score { get; set; }

    /// <summary>匹配高亮区间（主标题内），UI 用。</summary>
    public IReadOnlyList<(int Start, int Length)> Highlights { get; init; } =
        Array.Empty<(int, int)>();

    /// <summary>是否为「最佳匹配」，置顶显示。</summary>
    public bool IsBestMatch { get; set; }

    /// <summary>执行前是否需要用户确认（高风险动作）。</summary>
    public bool RequiresConfirm { get; init; }

    /// <summary>确认提示文案。</summary>
    public string? ConfirmMessage { get; init; }

    /// <summary>来源提供器名称，用于设置里的来源开关与调试。</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>剪贴板条目 ID（仅 Clipboard 结果）。</summary>
    public long ClipboardId { get; init; }
}

/// <summary>Tab 快速操作。</summary>
public sealed class QuickAction
{
    public required string Label { get; init; }
    public required string ActionId { get; init; }
    public string? ActionArg { get; init; }
}
