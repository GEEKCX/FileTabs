using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;
using Size = System.Windows.Size;

namespace FileTabs;

internal enum FavoriteOpenMode { Here, NewTab, OtherPane }

/// <summary>书签面板里可以点、也可以用键盘选中的一项。</summary>
internal sealed class FavoriteItem : Border
{
    internal Action<FavoriteOpenMode>? Run;
    /// <summary>打开子菜单；参数表示是否由键盘触发。</summary>
    internal Action<bool>? OpenSubmenu;
    internal Action? OpenContext;
    /// <summary>悬停时才出现在行尾的小按钮。</summary>
    internal FrameworkElement? HoverAction;
    internal FrameworkElement? Trailing;
    internal string? RestBrush;
    internal string ActiveBrush = "FileTabs.AccentSoftBrush";
    internal bool CanOpenElsewhere;
    internal bool Available = true;

    private bool _active;
    private bool _pinned;

    internal FavoriteItem()
    {
        CornerRadius = new CornerRadius(6);
        Cursor = Cursors.Hand;
        ToolTipService.SetInitialShowDelay(this, 700);
        Paint();
    }

    internal bool Active
    {
        get => _active;
        set { if (_active != value) { _active = value; Paint(); } }
    }

    /// <summary>子菜单开着时，触发行保持高亮。</summary>
    internal bool Pinned
    {
        get => _pinned;
        set { if (_pinned != value) { _pinned = value; Paint(); } }
    }

    internal void Paint()
    {
        if (!Available) Background = Brushes.Transparent;
        else if (_active || _pinned) SetResourceReference(BackgroundProperty, ActiveBrush);
        else if (RestBrush is { } rest) SetResourceReference(BackgroundProperty, rest);
        else Background = Brushes.Transparent;
        if (HoverAction is null) return;
        HoverAction.Visibility = _active ? Visibility.Visible : Visibility.Collapsed;
        if (Trailing is not null) Trailing.Visibility = _active ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Disable()
    {
        Available = false;
        Cursor = null;
        Paint();
    }

    internal void Invoke(FavoriteOpenMode mode = FavoriteOpenMode.Here, bool keyboard = false)
    {
        if (!Available) return;
        if (OpenSubmenu is { } open) open(keyboard);
        else Run?.Invoke(CanOpenElsewhere ? mode : FavoriteOpenMode.Here);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(FavoriteItem owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.MenuItem;
        protected override string GetClassNameCore() => nameof(FavoriteItem);
        protected override bool IsEnabledCore() => owner.Available;
        public override object? GetPattern(PatternInterface pattern)
            => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);
        public void Invoke() => owner.Invoke(keyboard: true);
    }
}

/// <summary>名字在前、上级路径在后。路径放得下时尽量给足，名字至少保留六成。</summary>
internal sealed class FavoriteTitlePanel : Panel
{
    private const double Gap = 8;
    private string? _fullPath;

    protected override Size MeasureOverride(Size available)
    {
        var name = InternalChildren[0];
        var path = (TextBlock)InternalChildren[1];
        _fullPath ??= path.Text;
        var free = new Size(double.PositiveInfinity, available.Height);
        name.Measure(free);
        path.Text = _fullPath;
        path.Measure(free);
        var gap = path.DesiredSize.Width > 0 ? Gap : 0;
        var wanted = name.DesiredSize.Width + gap + path.DesiredSize.Width;
        var width = Math.Min(wanted, available.Width);
        if (wanted > width)
        {
            var nameWidth = Math.Min(name.DesiredSize.Width,
                Math.Max(width * 0.6, width - gap - path.DesiredSize.Width));
            name.Measure(new Size(nameWidth, available.Height));
            var room = Math.Max(0, width - name.DesiredSize.Width - gap);
            // 放不下时从前面逐级去掉，保住紧挨着的那一级。
            for (var shorter = FavoriteMenuLogic.ShorterParent(path.Text);
                 path.DesiredSize.Width > room && shorter is not null;
                 shorter = FavoriteMenuLogic.ShorterParent(shorter))
            {
                path.Text = shorter;
                path.Measure(free);
            }
            path.Measure(new Size(room, available.Height));
        }
        return new Size(width, Math.Max(name.DesiredSize.Height, path.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var name = InternalChildren[0];
        var path = InternalChildren[1];
        var nameWidth = Math.Min(name.DesiredSize.Width, final.Width);
        name.Arrange(new Rect(0, 0, nameWidth, final.Height));
        var left = Math.Min(final.Width, nameWidth + Gap);
        path.Arrange(new Rect(left, 0, final.Width - left, final.Height));
        return final;
    }
}

/// <summary>书签面板的行、小按钮和分隔线。</summary>
internal static class FavoriteUi
{
    internal const string Text = "FileTabs.FavoritesMenuTextBrush";
    internal const string Muted = "FileTabs.FavoritesMenuMutedBrush";
    internal const string IconBrush = "FileTabs.FavoritesMenuIconBrush";
    internal const string Disabled = "FileTabs.DisabledTextBrush";
    internal const string Accent = "FileTabs.AccentBrush";
    internal const string Fill = "FileTabs.FavoritesMenuHoverBrush";

    internal static readonly Geometry StarShape = Freeze(Geometry.Parse(
        "M11.525 2.295a.53.53 0 0 1 .95 0l2.31 4.679a2.123 2.123 0 0 0 1.595 1.16l5.166.756a.53.53 0 0 1 .294.904l-3.736 3.638a2.123 2.123 0 0 0-.611 1.878l.882 5.14a.53.53 0 0 1-.771.56l-4.618-2.428a2.122 2.122 0 0 0-1.973 0L6.396 21.01a.53.53 0 0 1-.77-.56l.881-5.139a2.122 2.122 0 0 0-.611-1.879L2.16 9.795a.53.53 0 0 1 .294-.906l5.165-.755a2.122 2.122 0 0 0 1.597-1.16z"));

    private static Geometry Freeze(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }

    internal static LucideIcon Icon(LucideIconKind kind, double size = 16, string brush = IconBrush)
    {
        var icon = new LucideIcon { Kind = kind, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, brush);
        return icon;
    }

    internal static TextBlock Label(string text, double size = 13, string brush = Text)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }

    internal static FrameworkElement Title(string name, string? detail, string brush = Text)
    {
        if (string.IsNullOrEmpty(detail)) return Label(name, 13, brush);
        var panel = new FavoriteTitlePanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(Label(name, 13, brush));
        panel.Children.Add(Label(detail, 12, Muted));
        return panel;
    }

    internal static T Dock<T>(T element, Dock side) where T : UIElement
    {
        DockPanel.SetDock(element, side);
        return element;
    }

    internal static FavoriteItem Row(LucideIconKind icon, string name, string? detail = null, string? hint = null)
    {
        var item = new FavoriteItem { Height = 32, Padding = new Thickness(10, 0, 8, 0) };
        var dock = new DockPanel();
        if (icon != LucideIconKind.None)
        {
            var glyph = Icon(icon);
            glyph.Margin = new Thickness(0, 0, 10, 0);
            dock.Children.Add(Dock(glyph, System.Windows.Controls.Dock.Left));
        }
        if (!string.IsNullOrEmpty(hint))
        {
            var trailing = Label(hint, 11.5, Muted);
            trailing.Margin = new Thickness(10, 0, 2, 0);
            item.Trailing = trailing;
            dock.Children.Add(Dock(trailing, System.Windows.Controls.Dock.Right));
        }
        dock.Children.Add(Title(name, detail));
        item.Child = dock;
        AutomationProperties.SetName(item, name);
        return item;
    }

    internal static FavoriteItem SubmenuRow(LucideIconKind icon, string name, string? hint = null)
    {
        var item = Row(icon, name, null, hint);
        var arrow = Icon(LucideIconKind.ChevronRight, 14, Muted);
        ((DockPanel)item.Child).Children.Insert(1, Dock(arrow, System.Windows.Controls.Dock.Right));
        return item;
    }

    internal static void AddHoverAction(FavoriteItem row, FavoriteItem action)
    {
        action.Width = 26;
        action.Height = 26;
        action.Margin = new Thickness(6, 0, -4, 0);
        action.ActiveBrush = "FileTabs.FavoritesMenuSurfaceBrush";
        row.HoverAction = action;
        ((DockPanel)row.Child).Children.Insert(0, Dock(action, System.Windows.Controls.Dock.Right));
        row.Paint();
    }

    internal static FavoriteItem IconButton(LucideIconKind icon, string name, string? tip = null, double size = 16)
    {
        var glyph = Icon(icon, size);
        glyph.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        return Named(new FavoriteItem { Height = 32, Child = glyph }, name, tip ?? name);
    }

    internal static FavoriteItem Chip(string text, string? tip)
    {
        var item = new FavoriteItem
        {
            Height = 28,
            Padding = new Thickness(9, 0, 9, 0),
            RestBrush = Fill,
            ActiveBrush = "FileTabs.AccentSoftHoverBrush",
            Child = Label(text, 12),
        };
        item.Paint();
        return Named(item, text, tip);
    }

    internal static FavoriteItem Link(string text, string tip)
    {
        var item = new FavoriteItem
        {
            Height = 22,
            Padding = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Label(text, 12, Accent),
        };
        return Named(item, tip, tip);
    }

    internal static FavoriteItem Named(FavoriteItem item, string name, string? tip)
    {
        AutomationProperties.SetName(item, name);
        if (!string.IsNullOrEmpty(tip)) item.ToolTip = tip;
        if (item.Child is LucideIcon) ToolTipService.SetInitialShowDelay(item, 300);
        return item;
    }

    internal static (FavoriteItem Item, Action<bool> SetFilled) StarButton()
    {
        var outline = Icon(LucideIconKind.Star);
        var shape = new Path { Data = StarShape, StrokeThickness = 1.9, StrokeLineJoin = PenLineJoin.Round };
        shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, Accent);
        shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, Accent);
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(shape);
        var filled = new Viewbox { Width = 16, Height = 16, Child = canvas, IsHitTestVisible = false };
        var grid = new Grid { Width = 16, Height = 16 };
        grid.Children.Add(outline);
        grid.Children.Add(filled);
        var item = new FavoriteItem { Width = 30, Height = 30, Child = grid };
        ToolTipService.SetInitialShowDelay(item, 300);
        return (item, on =>
        {
            filled.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            outline.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            var label = on ? "移除书签" : "将当前文件夹加入书签";
            item.ToolTip = label;
            AutomationProperties.SetName(item, label);
        });
    }

    internal static DockPanel Section(string title, FavoriteItem? link = null)
    {
        var dock = new DockPanel { Height = 24, Margin = new Thickness(10, 4, 2, 0) };
        if (link is not null) dock.Children.Add(Dock(link, System.Windows.Controls.Dock.Right));
        dock.Children.Add(Label(title, 12, Muted));
        return dock;
    }

    internal static Border Note(string text) => new()
    {
        Height = 32,
        Padding = new Thickness(10, 0, 10, 0),
        Child = Label(text, 12, Muted),
    };

    internal static Border Separator()
    {
        var line = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "FileTabs.FavoritesMenuSeparatorBrush");
        return line;
    }

    internal static StackPanel Strip() => new() { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };

    internal static LucideIconKind IconFor(string path, bool isFolder = true)
    {
        if (!isFolder) return LucideIconKind.File;
        if (BackgroundPathProbe.IsUncPath(path)) return LucideIconKind.Globe;
        if (!path.StartsWith("::", StringComparison.Ordinal)) return LucideIconKind.FolderFilled;
        bool Has(string guid) => path.Contains(guid, StringComparison.OrdinalIgnoreCase);
        if (Has("20D04FE0-3AEA-1069-A2D8-08002B30309D")) return LucideIconKind.Monitor;
        if (Has("F02C1A0D-BE21-4350-88B0-7367FC96EF3C")) return LucideIconKind.Globe;
        if (Has("645FF040-5081-101B-9F08-00AA002F954E")) return LucideIconKind.Trash2;
        if (Has("031E4825-7B94-4DC3-B131-E946B44C8DD5")) return LucideIconKind.Library;
        return LucideIconKind.FolderFilled;
    }
}
