using System.Windows;
using System.Windows.Media;
using FocusSearch.Core.Models;

namespace FocusSearch.App.ViewModels;

/// <summary>
/// 结果列表项的展示模型。图标优先取 shell 图标，取不到时回落到线性图标。
/// </summary>
public sealed class ResultViewModel
{
    public ResultViewModel(SearchResult result, ImageSource? icon, Geometry? fallbackIcon)
    {
        Result = result;
        Icon = icon;
        FallbackIcon = fallbackIcon;
    }

    public SearchResult Result { get; }

    public string Title => Result.Title;
    public string Subtitle => Result.Subtitle;
    public ImageSource? Icon { get; }
    public Geometry? FallbackIcon { get; }

    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FallbackVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<(int Start, int Length)> Highlights => Result.Highlights;

    /// <summary>最佳匹配标记。</summary>
    public Visibility BestMatchVisibility => Result.IsBestMatch ? Visibility.Visible : Visibility.Collapsed;
}
