using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace FileTabs;

/// <summary>加载文件视图时显示的静态列表占位，所有行由一个元素直接画出。</summary>
public sealed class ListPlaceholder : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ListPlaceholder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private const double RowHeight = 28;
    private static readonly double[] NameWidths = [180, 132, 220, 156, 196, 120, 168, 144];

    protected override void OnRender(DrawingContext dc)
    {
        if (Fill is not { } fill) return;
        var width = ActualWidth;
        var rows = Math.Min(NameWidths.Length, (int)(ActualHeight / RowHeight));
        for (var i = 0; i < rows; i++)
        {
            var y = i * RowHeight;
            dc.DrawRoundedRectangle(fill, null, new Rect(0, y + 6, 16, 16), 4, 4);
            var name = Math.Min(NameWidths[i], Math.Max(0, width - 28));
            dc.DrawRoundedRectangle(fill, null, new Rect(28, y + 9, name, 10), 4, 4);
            if (width >= 520)
            {
                dc.DrawRoundedRectangle(fill, null, new Rect(320, y + 9, 96, 10), 4, 4);
                dc.DrawRoundedRectangle(fill, null, new Rect(448, y + 9, 64, 10), 4, 4);
            }
        }
    }
}
