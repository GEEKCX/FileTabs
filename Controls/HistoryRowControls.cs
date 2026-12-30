using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace FileTabs;

/// <summary>文件夹名在前、上级路径紧随其后；名字最多占六成，路径用剩下的宽度。</summary>
public sealed class HistoryTitlePanel : Panel
{
    private const double Gap = 10;

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 2) return default;
        var name = InternalChildren[0];
        var path = InternalChildren[1];
        var width = double.IsInfinity(available.Width) ? 400 : available.Width;
        path.Measure(new Size(double.PositiveInfinity, available.Height));
        var nameLimit = path.DesiredSize.Width > 0 ? width * 0.6 : width;
        name.Measure(new Size(nameLimit, available.Height));
        var rest = Math.Max(0, width - name.DesiredSize.Width - Gap);
        path.Measure(new Size(rest, available.Height));
        return new Size(0, Math.Max(name.DesiredSize.Height, path.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count < 2) return final;
        var name = InternalChildren[0];
        var path = InternalChildren[1];
        var nameWidth = Math.Min(name.DesiredSize.Width, final.Width);
        name.Arrange(new Rect(0, 0, nameWidth, final.Height));
        var left = Math.Min(final.Width, nameWidth + Gap);
        path.Arrange(new Rect(left, 0, final.Width - left, final.Height));
        return final;
    }
}

/// <summary>把搜索命中的部分标上底色。</summary>
public static class HistoryHighlight
{
    private static readonly Brush LightMark = Freeze(Color.FromRgb(0xFF, 0xE7, 0xA3));
    private static readonly Brush DarkMark = Freeze(Color.FromRgb(0x5C, 0x48, 0x12));

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<RenameSegment>), typeof(HistoryHighlight),
        new PropertyMetadata(null, OnChanged));

    public static IReadOnlyList<RenameSegment>? GetSegments(DependencyObject element)
        => (IReadOnlyList<RenameSegment>?)element.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject element, IReadOnlyList<RenameSegment>? value)
        => element.SetValue(SegmentsProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        if (e.NewValue is not IReadOnlyList<RenameSegment> segments || segments.Count == 0)
        {
            block.Text = string.Empty;
            return;
        }
        if (segments.Count == 1 && !segments[0].Changed)
        {
            block.Text = segments[0].Text;
            return;
        }
        block.Inlines.Clear();
        var mark = ThemeManager.IsDarkActive() ? DarkMark : LightMark;
        foreach (var segment in segments)
        {
            var run = new Run(segment.Text);
            if (segment.Changed)
            {
                run.Background = mark;
                run.SetResourceReference(TextElement.ForegroundProperty, "FileTabs.ChromeTextBrush");
            }
            block.Inlines.Add(run);
        }
    }

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
