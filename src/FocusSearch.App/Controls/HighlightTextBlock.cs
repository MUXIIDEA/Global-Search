using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FocusSearch.App.Controls;

/// <summary>
/// 支持匹配高亮的标题文本。按 Highlights 区间把命中的字符换成强调色。
/// </summary>
public sealed class HighlightTextBlock : TextBlock
{
    public static readonly DependencyProperty SourceTextProperty =
        DependencyProperty.Register(nameof(SourceText), typeof(string), typeof(HighlightTextBlock),
            new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty HighlightsProperty =
        DependencyProperty.Register(nameof(Highlights), typeof(IReadOnlyList<(int Start, int Length)>),
            typeof(HighlightTextBlock), new PropertyMetadata(null, OnChanged));

    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public IReadOnlyList<(int Start, int Length)>? Highlights
    {
        get => (IReadOnlyList<(int Start, int Length)>?)GetValue(HighlightsProperty);
        set => SetValue(HighlightsProperty, value);
    }

    /// <summary>高亮画笔，缺省用强调色。</summary>
    public System.Windows.Media.Brush? HighlightBrush
    {
        get => (System.Windows.Media.Brush?)GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    public static readonly DependencyProperty HighlightBrushProperty =
        DependencyProperty.Register(nameof(HighlightBrush), typeof(System.Windows.Media.Brush),
            typeof(HighlightTextBlock), new PropertyMetadata(null, OnChanged));

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HighlightTextBlock block) block.Rebuild();
    }

    private void Rebuild()
    {
        Inlines.Clear();

        var text = SourceText ?? string.Empty;
        if (text.Length == 0) return;

        var ranges = Highlights;
        if (ranges is null || ranges.Count == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var brush = HighlightBrush
                    ?? TryFindResource("FsAccentBrush") as System.Windows.Media.Brush
                    ?? System.Windows.Media.Brushes.DodgerBlue;

        var index = 0;
        foreach (var (start, length) in ranges.OrderBy(r => r.Start))
        {
            if (start < index || start >= text.Length) continue;

            if (start > index)
            {
                Inlines.Add(new Run(text[index..start]));
            }

            var end = Math.Min(start + length, text.Length);
            Inlines.Add(new Run(text[start..end])
            {
                Foreground = brush,
                FontWeight = FontWeights.SemiBold
            });

            index = end;
        }

        if (index < text.Length)
        {
            Inlines.Add(new Run(text[index..]));
        }
    }
}
