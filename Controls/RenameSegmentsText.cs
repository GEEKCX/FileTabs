using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace FileTabs;

/// <summary>把新名称的分段画进 TextBlock，改动部分加底色。</summary>
public static class RenameSegmentsText
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<RenameSegment>), typeof(RenameSegmentsText),
        new PropertyMetadata(null, OnChanged));

    public static IReadOnlyList<RenameSegment>? GetSegments(DependencyObject element)
        => (IReadOnlyList<RenameSegment>?)element.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject element, IReadOnlyList<RenameSegment>? value)
        => element.SetValue(SegmentsProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<RenameSegment> segments) return;
        foreach (var segment in segments)
        {
            var run = new Run(segment.Text);
            if (segment.Changed)
            {
                run.SetResourceReference(TextElement.ForegroundProperty, "FileTabs.AccentBrush");
                run.SetResourceReference(TextElement.BackgroundProperty, "FileTabs.AccentSoftHoverBrush");
            }
            block.Inlines.Add(run);
        }
    }
}
