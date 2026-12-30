using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Rect = System.Windows.Rect;

namespace FileTabs;

public enum LucideIconKind
{
    None = 0,
    ArrowLeft,
    ArrowRight,
    ArrowUp,
    Blocks,
    BrushCleaning,
    ChevronDown,
    ChevronRight,
    ClipboardPaste,
    Code,
    Columns2,
    Copy,
    Ellipsis,
    Folder,
    FolderPlus,
    Globe,
    Grip,
    History,
    Info,
    Library,
    Menu,
    Monitor,
    PanelRight,
    Pencil,
    Plus,
    RefreshCw,
    Scissors,
    Search,
    Settings,
    Star,
    Send,
    Table2,
    Eye,
    FolderTree,
    ReplaceAll,
    Terminal,
    Trash2,
    Wrench,
    X,
    // 新增图标只能追加在末尾。
    Link,
    ArrowLeftRight,
    Pin,
    File,
    List,
    LayoutGrid,
    Check,
    ChevronsRight,
    TriangleAlert,
    /// <summary>双色实心文件夹，颜色固定，不跟随 Foreground。</summary>
    FolderFilled,
    GripVertical,
    Undo2,
    ExternalLink,
    PinOff,
    FolderOpen,
    Zap,
}

/// <summary>
/// 轻量内联 Lucide 矢量图标控件，替代 7.87 MB 的 MahApps.Metro.IconPacks.Lucide。
/// 直接在 OnRender 中绘制冻结 Geometry，无 ControlTemplate / Viewbox / Path 视觉子树开销。
/// 所有图标共用 24×24 画布，同一尺寸下笔画粗细一致。
/// </summary>
public sealed class LucideIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(LucideIconKind),
        typeof(LucideIcon),
        new FrameworkPropertyMetadata(LucideIconKind.None, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(
            typeof(LucideIcon),
            new FrameworkPropertyMetadata(
                Brushes.Black,
                FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public LucideIconKind Kind
    {
        get => (LucideIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private const double Canvas = 24;
    private const double StrokeWidth = 1.9;
    // 圆点类图标用极短线段加粗描边画出。
    private const double DotStrokeWidth = 3.0;

    private static readonly ConcurrentDictionary<LucideIconKind, Geometry?> GeometryCache = new();
    private static readonly ConcurrentDictionary<(double W, double H), Transform> TransformCache = new();
    private static readonly ConcurrentDictionary<(Color Color, bool Dots), Pen> PenCache = new();

    private static readonly Drawing FolderDrawing = CreateFolderDrawing();

    static LucideIcon()
    {
        FocusableProperty.OverrideMetadata(typeof(LucideIcon), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(LucideIcon), new FrameworkPropertyMetadata(false));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var kind = Kind;
        if (kind == LucideIconKind.FolderFilled)
        {
            dc.PushTransform(GetTransform(w, h));
            dc.DrawDrawing(FolderDrawing);
            dc.Pop();
            return;
        }

        if (GetGeometry(kind) is not { } geometry || Foreground is not { } brush) return;

        dc.PushTransform(GetTransform(w, h));
        dc.DrawGeometry(null, GetPen(brush, kind is LucideIconKind.Ellipsis or LucideIconKind.Grip or LucideIconKind.GripVertical), geometry);
        dc.Pop();
    }

    internal static bool TryGetBounds(LucideIconKind kind, out Rect bounds)
    {
        bounds = kind == LucideIconKind.FolderFilled
            ? FolderDrawing.Bounds
            : GetGeometry(kind)?.Bounds ?? Rect.Empty;
        return !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
    }

    private static Transform GetTransform(double w, double h)
        => TransformCache.GetOrAdd((w, h), static size =>
        {
            var scale = Math.Min(size.W, size.H) / Canvas;
            var transform = new MatrixTransform(
                scale, 0, 0, scale,
                (size.W - Canvas * scale) / 2,
                (size.H - Canvas * scale) / 2);
            transform.Freeze();
            return transform;
        });

    private static Pen GetPen(Brush brush, bool dots)
    {
        if (brush is SolidColorBrush { Opacity: 1.0 } solid)
        {
            return PenCache.GetOrAdd((solid.Color, dots), static key =>
            {
                var frozen = new SolidColorBrush(key.Color);
                frozen.Freeze();
                var pen = CreatePen(frozen, key.Dots);
                pen.Freeze();
                return pen;
            });
        }
        return CreatePen(brush, dots);
    }

    private static Pen CreatePen(Brush brush, bool dots) => new(brush, dots ? DotStrokeWidth : StrokeWidth)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round,
    };

    private static Drawing CreateFolderDrawing()
    {
        var back = new SolidColorBrush(Color.FromRgb(0xE8, 0xA3, 0x17));
        var front = new SolidColorBrush(Color.FromRgb(0xF7, 0xC5, 0x48));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(back, null, Geometry.Parse(
            "M1.5 6a2.25 2.25 0 0 1 2.25-2.25h4.95c.6 0 1.2.3 1.65.75L12 6.3h8.25A2.25 2.25 0 0 1 22.5 8.55V18a2.25 2.25 0 0 1-2.25 2.25H3.75A2.25 2.25 0 0 1 1.5 18z")));
        group.Children.Add(new GeometryDrawing(front, null,
            new RectangleGeometry(new Rect(1.5, 9, 21, 11.25), 2.25, 2.25)));
        group.Freeze();
        return group;
    }

    private static Geometry? GetGeometry(LucideIconKind kind)
    {
        if (kind == LucideIconKind.None) return null;
        return GeometryCache.GetOrAdd(kind, static k =>
        {
            if (GetPathData(k) is not { Length: > 0 } data) return null;
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        });
    }

    private const string FolderOutline =
        "M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z";
    private const string RoundedSquare =
        "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z";
    private const string Circle10 = "M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0Z";

    /// <summary>标准 24×24、Y 轴向下的 Lucide 描边路径。</summary>
    private static string? GetPathData(LucideIconKind kind) => kind switch
    {
        LucideIconKind.ArrowLeft => "m12 19-7-7 7-7 M19 12H5",
        LucideIconKind.ArrowRight => "M5 12h14 M12 5l7 7-7 7",
        LucideIconKind.ArrowUp => "m5 12 7-7 7 7 M12 19V5",
        LucideIconKind.Blocks => "M10 22V7a1 1 0 0 0-1-1H4a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-5a1 1 0 0 0-1-1H2 M15 2h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-6a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1Z",
        LucideIconKind.BrushCleaning => "m16 22-1-4 M19 14a1 1 0 0 0 1-1v-1a2 2 0 0 0-2-2h-3a1 1 0 0 1-1-1V4a2 2 0 0 0-4 0v5a1 1 0 0 1-1 1H6a2 2 0 0 0-2 2v1a1 1 0 0 0 1 1 M19 14H5l-1.973 6.767A1 1 0 0 0 4 22h16a1 1 0 0 0 .973-1.233z M8 22l1-4",
        LucideIconKind.ChevronDown => "m6 9 6 6 6-6",
        LucideIconKind.ChevronRight => "m9 18 6-6-6-6",
        LucideIconKind.ChevronsRight => "m6 17 5-5-5-5 M13 17l5-5-5-5",
        LucideIconKind.ClipboardPaste => "M15 2H9a1 1 0 0 0-1 1v2c0 .6.4 1 1 1h6c.6 0 1-.4 1-1V3c0-.6-.4-1-1-1Z M8 4H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2 M16 4h2a2 2 0 0 1 2 2v2 M11 14h10 M17 10l4 4-4 4",
        LucideIconKind.Code => "m16 18 6-6-6-6 M8 6l-6 6 6 6",
        LucideIconKind.Columns2 => RoundedSquare + " M12 3v18",
        LucideIconKind.Copy => "M10 8h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H10a2 2 0 0 1-2-2V10a2 2 0 0 1 2-2Z M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2",
        LucideIconKind.Ellipsis => "M5 12l.01.01 M12 12l.01.01 M19 12l.01.01",
        LucideIconKind.Folder => FolderOutline,
        LucideIconKind.FolderPlus => "M12 10v6 M9 13h6 " + FolderOutline,
        LucideIconKind.Globe => Circle10 + " M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20 M2 12h20",
        LucideIconKind.Grip => "M5 5h.01 M12 5h.01 M19 5h.01 M5 12h.01 M12 12h.01 M19 12h.01 M5 19h.01 M12 19h.01 M19 19h.01",
        LucideIconKind.GripVertical => "M9 5h.01 M9 12h.01 M9 19h.01 M15 5h.01 M15 12h.01 M15 19h.01",
        LucideIconKind.History => "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5 M12 7v5l4 2",
        LucideIconKind.Info => Circle10 + " M12 16v-4 M12 8h.01",
        LucideIconKind.Library => "m16 6 4 14 M12 6v14 M8 8v12 M4 4v16",
        LucideIconKind.Menu => "M4 5h16 M4 12h16 M4 19h16",
        LucideIconKind.Monitor => "M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z M8 21h8 M12 17v4",
        LucideIconKind.PanelRight => RoundedSquare + " M15 3v18",
        LucideIconKind.Pencil => "M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497z M15 5l4 4",
        LucideIconKind.Plus => "M5 12h14 M12 5v14",
        LucideIconKind.RefreshCw => "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5",
        LucideIconKind.Scissors => "M9 6a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z M9 18a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z M8.12 8.12 12 12 M20 4 8.12 15.88 M14.8 14.8 20 20",
        LucideIconKind.Search => "M19 11a8 8 0 1 1-16 0 8 8 0 0 1 16 0Z M21 21l-4.34-4.34",
        LucideIconKind.Settings => "M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z M15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
        LucideIconKind.Star => "M11.525 2.295a.53.53 0 0 1 .95 0l2.31 4.679a2.123 2.123 0 0 0 1.595 1.16l5.166.756a.53.53 0 0 1 .294.904l-3.736 3.638a2.123 2.123 0 0 0-.611 1.878l.882 5.14a.53.53 0 0 1-.771.56l-4.618-2.428a2.122 2.122 0 0 0-1.973 0L6.396 21.01a.53.53 0 0 1-.77-.56l.881-5.139a2.122 2.122 0 0 0-.611-1.879L2.16 9.795a.53.53 0 0 1 .294-.906l5.165-.755a2.122 2.122 0 0 0 1.597-1.16z",
        LucideIconKind.Send => "M14.536 21.686a.5.5 0 0 0 .937-.024l6.5-19a.496.496 0 0 0-.635-.635l-19 6.5a.496.496 0 0 0-.024.937l7.93 3.18a2 2 0 0 1 1.112 1.11z M21.854 2.147l-10.94 10.939",
        LucideIconKind.Table2 => "M9 3H5a2 2 0 0 0-2 2v4m6-6h10a2 2 0 0 1 2 2v4M9 3v18m0 0h10a2 2 0 0 0 2-2V9M9 21H5a2 2 0 0 1-2-2V9m0 0h18",
        LucideIconKind.Eye => "M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0Z M15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
        LucideIconKind.FolderTree => "M20 10a1 1 0 0 0 1-1V6a1 1 0 0 0-1-1h-2.5a1 1 0 0 1-.8-.4l-.9-1.2A1 1 0 0 0 15 3h-2a1 1 0 0 0-1 1v5a1 1 0 0 0 1 1Z M20 21a1 1 0 0 0 1-1v-3a1 1 0 0 0-1-1h-2.5a1 1 0 0 1-.8-.4l-.9-1.2A1 1 0 0 0 15 14h-2a1 1 0 0 0-1 1v5a1 1 0 0 0 1 1Z M3 5a2 2 0 0 0 2 2h3 M3 3v13a2 2 0 0 0 2 2h3",
        LucideIconKind.ReplaceAll => "M4 14h4a2 2 0 0 1 2 2v4a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-4a2 2 0 0 1 2-2Z M14 14a2 2 0 0 1 2 2v4a2 2 0 0 1-2 2 M20 14a2 2 0 0 1 2 2v4a2 2 0 0 1-2 2 M14 4a2 2 0 0 1 2-2 M16 10a2 2 0 0 1-2-2 M20 2a2 2 0 0 1 2 2 M22 8a2 2 0 0 1-2 2 M6 10V5a3 3 0 0 1 3-3h1 M3 7l3 3 3-3",
        LucideIconKind.Terminal => "M12 19h8 M4 17l6-6-6-6",
        LucideIconKind.Trash2 => "M10 11v6 M14 11v6 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6 M3 6h18 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2",
        LucideIconKind.Wrench => "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z",
        LucideIconKind.X => "M18 6 6 18 M6 6l12 12",
        LucideIconKind.Link => "M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71 M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71",
        LucideIconKind.ArrowLeftRight => "M8 3 4 7l4 4 M4 7h16 M16 21l4-4-4-4 M20 17H4",
        LucideIconKind.Pin => "M12 17v5 M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z",
        LucideIconKind.File => "M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z M14 2v4a2 2 0 0 0 2 2h4",
        LucideIconKind.List => "M3 5h.5 M3 12h.5 M3 19h.5 M8 5h13 M8 12h13 M8 19h13",
        LucideIconKind.LayoutGrid => "M4 3h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1Z M15 3h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-5a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1Z M4 14h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-5a1 1 0 0 1 1-1Z M15 14h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-5a1 1 0 0 1-1-1v-5a1 1 0 0 1 1-1Z",
        LucideIconKind.Check => "M20 6 9 17l-5-5",
        LucideIconKind.TriangleAlert => "m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3 M12 9v4 M12 17h.01",
        LucideIconKind.Undo2 => "M9 14 4 9l5-5 M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5a5.5 5.5 0 0 1-5.5 5.5H11",
        LucideIconKind.ExternalLink => "M15 3h6v6 M10 14 21 3 M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6",
        LucideIconKind.PinOff => "M12 17v5 M15 9.34V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H7.89 M2 2l20 20 M9 9v1.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h11",
        LucideIconKind.FolderOpen => "m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2",
        LucideIconKind.Zap => "M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z",
        _ => null,
    };
}
