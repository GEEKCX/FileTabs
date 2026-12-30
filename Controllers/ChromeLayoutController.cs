using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Canvas = System.Windows.Controls.Canvas;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;

namespace FileTabs;

/// <summary>
/// 自由布局：按设置排列地址栏、书签栏、工具栏和扩展图标，并提供拖动编辑模式。
/// 编辑用的遮罩和操作条只在进入编辑时创建，平时没有额外开销。
/// </summary>
internal sealed class ChromeLayoutController
{
    private const double GripGutter = 28;

    private readonly MainWindow _window;
    private readonly Dictionary<string, FrameworkElement> _bars;
    // 放置区 → (所在面板, 紧跟其后的锚点；null 表示面板末尾)。
    private readonly Dictionary<string, (Panel Panel, UIElement? Anchor)> _zones = new(StringComparer.Ordinal);
    private readonly Dictionary<UIElement, string> _zoneByAnchor = new();

    private Canvas? _overlay;
    private Border? _editorBar;
    private TextBlock? _editorHint;
    private Button? _doneButton;
    private bool _refreshQueued;
    private bool _bookmarkBarWasVisible;

    private Point _pressPoint;
    private string? _pressedBar;
    private Button? _pressedExtension;
    private bool _dragging;
    private List<string>? _orderBeforeDrag;
    private Border? _ghost;
    private Border? _indicator;
    private DropTarget? _target;

    private readonly record struct DropTarget(string Zone, int Index, double X, double Y);

    internal ChromeLayoutController(MainWindow window)
    {
        _window = window;
        _bars = new(StringComparer.Ordinal)
        {
            [ChromeLayoutLogic.AddressBar] = window.AddressBar,
            [ChromeLayoutLogic.BookmarkBar] = window.BookmarkBar,
            [ChromeLayoutLogic.Toolbar] = window.CommandBar,
        };

        AddZone(ChromeLayoutLogic.AddressLeft, window.AddressLeftExtensions, null);
        AddZone(ChromeLayoutLogic.AddressRight, window.AddressRightExtensions, null);
        AddZone(ChromeLayoutLogic.Bookmarks, window.BookmarkExtensions, null);
        AddZone(ChromeLayoutLogic.DefaultZone, window.ExtensionToolbarPanel, null);

        UIElement?[] left =
        [
            window.NewFolderButton, window.CutButton, window.CopyButton, window.PasteButton,
            window.RenameButton, window.DeleteButton, window.TerminalButton, window.PropertiesButton, null,
        ];
        for (var i = 0; i < left.Length; i++)
            AddZone(ChromeLayoutLogic.ToolbarLeftZones[i], window.LeftCommandPanel, left[i]);

        UIElement[] right =
        [
            window.SecondPaneButton, window.SyncPaneButton, window.RecentLocationsButton,
            window.ExtensionsButton, window.ToolbarMenuButton,
        ];
        for (var i = 0; i < right.Length; i++)
            AddZone(ChromeLayoutLogic.ToolbarRightZones[i + 1], window.RightCommandPanel, right[i]);

        ApplyBarOrder(ChromeLayoutLogic.NormalizeBars(Settings.BarOrder));
        window.ChromeHost.MouseRightButtonUp += OnChromeRightClick;
    }

    private static ChromeLayoutSettings Settings => AppSettings.Current.Layout;
    private ExtensionToolbarCoordinator Extensions => _window.ExtensionToolbarCoordinator;
    internal bool IsEditing => _overlay is not null;

    private void AddZone(string zone, Panel panel, UIElement? anchor)
    {
        _zones[zone] = (panel, anchor);
        if (anchor is not null) _zoneByAnchor[anchor] = zone;
    }

    /// <summary>把图标追加到放置区末尾；调用方按区内顺序依次调用。</summary>
    internal void Place(Button button, string zone)
    {
        (button.Parent as Panel)?.Children.Remove(button);
        var (panel, anchor) = _zones[zone];
        if (anchor is null) panel.Children.Add(button);
        else panel.Children.Insert(panel.Children.IndexOf(anchor), button);
    }

    /// <summary>书签栏显隐的统一入口。编辑布局时书签栏保持可见，退出后再套用。</summary>
    internal void SetBookmarkBarVisible(bool visible)
    {
        if (IsEditing)
        {
            _bookmarkBarWasVisible = visible;
            return;
        }
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (_window.BookmarkBar.Visibility == visibility) return;
        _window.BookmarkBar.Visibility = visibility;
        if (Settings.ExtensionZones.ContainsKey(ChromeLayoutLogic.Bookmarks)) Extensions.PlaceExtensionButtons();
    }

    private void ApplyBarOrder(IReadOnlyList<string> order)
    {
        var children = _window.ChromeBars.Children;
        for (var i = 0; i < order.Count; i++)
        {
            var bar = _bars[order[i]];
            var current = children.IndexOf(bar);
            if (current == i) continue;
            children.RemoveAt(current);
            children.Insert(i, bar);
        }
    }

    private List<string> CurrentBarOrder()
        => _window.ChromeBars.Children.Cast<UIElement>()
            .Select(child => _bars.First(pair => ReferenceEquals(pair.Value, child)).Key).ToList();

    private static void Save() => AppStorage.SaveSettings(AppSettings.Current);

    private void OnChromeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (IsEditing || e.Handled) return;
        // 自带右键菜单的控件（地址框、书签、扩展图标等）照常用自己的菜单。
        for (var node = e.OriginalSource as DependencyObject; node is not null && node != _window.ChromeHost;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { ContextMenu: not null }
                or System.Windows.Controls.Primitives.TextBoxBase) return;
        }
        var item = new MenuItem { Header = "自由布局" };
        item.Click += (_, _) => _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, EnterEditMode);
        var menu = new ContextMenu { PlacementTarget = _window.ChromeHost };
        menu.Items.Add(item);
        menu.IsOpen = true;
        e.Handled = true;
    }

    // ---------- 编辑模式 ----------

    internal void EnterEditMode()
    {
        if (IsEditing || _window.IsClosing) return;
        _window.AddressOmniboxController.CancelBreadcrumbInteraction();
        if (_window.AddressBox.Visibility == Visibility.Visible)
            _window.AddressOmniboxController.ShowBreadcrumb(shouldEdit: false);

        _bookmarkBarWasVisible = _window.BookmarkBar.Visibility == Visibility.Visible;
        _overlay = new Canvas { Background = Brushes.Transparent, ClipToBounds = false };
        _overlay.MouseLeftButtonDown += OnOverlayDown;
        _overlay.MouseMove += OnOverlayMove;
        _overlay.MouseLeftButtonUp += OnOverlayUp;
        _overlay.LostMouseCapture += (_, _) => { if (_dragging || _pressedBar is not null || _pressedExtension is not null) CancelDrag(); };
        _window.ChromeBars.Margin = new Thickness(GripGutter, 0, 0, 0);
        _window.ChromeHostGrid.Children.Add(_overlay);
        Panel.SetZIndex(_window.ChromeHost, 1);
        _window.ChromeBars.SizeChanged += OnBarsSizeChanged;
        if (!_bookmarkBarWasVisible)
        {
            _window.BookmarkBar.Visibility = Visibility.Visible;
            if (Settings.ExtensionZones.ContainsKey(ChromeLayoutLogic.Bookmarks)) Extensions.PlaceExtensionButtons();
        }

        _editorBar = BuildEditorBar();
        var root = (DockPanel)_window.ChromeHost.Parent;
        DockPanel.SetDock(_editorBar, Dock.Top);
        root.Children.Insert(root.Children.IndexOf(_window.ChromeHost) + 1, _editorBar);

        _window.PreviewKeyDown += OnPreviewKeyDown;
        RefreshEditor();
        _window.UpdateLayout();
        _doneButton!.Focus();
    }

    internal void ExitEditMode()
    {
        if (!IsEditing) return;
        CancelDrag();
        _window.PreviewKeyDown -= OnPreviewKeyDown;
        _window.ChromeBars.SizeChanged -= OnBarsSizeChanged;
        _window.ChromeHostGrid.Children.Remove(_overlay!);
        _overlay = null;
        ((DockPanel)_window.ChromeHost.Parent).Children.Remove(_editorBar!);
        _editorBar = null;
        _editorHint = null;
        _doneButton = null;
        _window.ChromeBars.Margin = default;
        SetBookmarkBarVisible(_bookmarkBarWasVisible);
        _window.FileCommandCoordinator.FocusFocusedShellView();
    }

    internal void ResetLayout()
    {
        ChromeLayoutLogic.Reset(Settings);
        Save();
        ApplyBarOrder(ChromeLayoutLogic.NormalizeBars(null));
        Extensions.PlaceExtensionButtons();
    }

    private Border BuildEditorBar()
    {
        _doneButton = new Button
        {
            Content = "完成",
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)_window.FindResource("FileTabs.PrimaryButton"),
        };
        _doneButton.Click += (_, _) => ExitEditMode();
        var reset = new Button
        {
            Content = "恢复默认",
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            Style = (Style)_window.FindResource("FileTabs.InsetButton"),
            Width = double.NaN,
        };
        reset.Click += (_, _) => ResetLayout();

        var icon = new LucideIcon { Kind = LucideIconKind.GripVertical, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "FileTabs.AccentBrush");
        var title = new TextBlock { Text = "自由布局", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _editorHint = new TextBlock
        {
            Margin = new Thickness(12, 0, 12, 0),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _editorHint.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.ChromeMutedTextBrush");

        var row = new DockPanel { Margin = new Thickness(14, 0, 12, 0) };
        DockPanel.SetDock(_doneButton, Dock.Right);
        DockPanel.SetDock(reset, Dock.Right);
        row.Children.Add(_doneButton);
        row.Children.Add(reset);
        row.Children.Add(icon);
        row.Children.Add(title);
        row.Children.Add(_editorHint);

        var bar = new Border { Height = 40, Child = row };
        bar.SetResourceReference(Border.BackgroundProperty, "FileTabs.AccentSoftBrush");
        return bar;
    }

    private void OnBarsSizeChanged(object sender, SizeChangedEventArgs e) => RefreshEditor();

    internal void RefreshEditor()
    {
        if (!IsEditing || _refreshQueued) return;
        _refreshQueued = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _refreshQueued = false;
            DrawOverlay();
        });
    }

    private void DrawOverlay()
    {
        if (_overlay is null) return;
        _window.ChromeBars.UpdateLayout();
        _overlay.Children.Clear();

        var hasExtensions = Extensions.PlacedButtons.Count > 0;
        _editorHint!.Text = hasExtensions
            ? "拖动任意一栏调整上下顺序，拖动带框的扩展图标换位置。按 Esc 完成。"
            : "拖动任意一栏调整上下顺序。开启扩展后，还能拖动扩展图标。按 Esc 完成。";

        var width = _window.ChromeHostGrid.ActualWidth;
        foreach (var id in CurrentBarOrder())
        {
            var bounds = BoundsOf(_bars[id]);
            var active = _dragging && _pressedBar == id;
            var frame = new Rectangle
            {
                Width = Math.Max(0, width - 6),
                Height = Math.Max(0, bounds.Height - 2),
                RadiusX = 6,
                RadiusY = 6,
                StrokeThickness = active ? 2 : 1,
                IsHitTestVisible = false,
            };
            if (!active) frame.StrokeDashArray = [4, 3];
            frame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
                active ? "FileTabs.AccentBrush" : "FileTabs.StrongDividerBrush");
            Add(frame, 3, bounds.Top + 1);

            var grip = new LucideIcon { Kind = LucideIconKind.GripVertical, Width = 16, Height = 16 };
            grip.SetResourceReference(LucideIcon.ForegroundProperty,
                active ? "FileTabs.AccentBrush" : "FileTabs.ChromeMutedTextBrush");
            Add(grip, 10, bounds.Top + (bounds.Height - 16) / 2);
        }

        foreach (var (button, _) in Extensions.PlacedButtons)
        {
            if (button.Visibility != Visibility.Visible) continue;
            var bounds = BoundsOf(button);
            var ring = new Border
            {
                Width = bounds.Width,
                Height = bounds.Height,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            ring.SetResourceReference(Border.BorderBrushProperty, "FileTabs.AccentBrush");
            Add(ring, bounds.Left, bounds.Top);
        }

        if (_dragging && _pressedExtension is not null)
        {
            foreach (var zone in new[] { ChromeLayoutLogic.AddressLeft, ChromeLayoutLogic.AddressRight, ChromeLayoutLogic.Bookmarks })
            {
                if (ZoneButtons(zone).Count > 0 || !HasRoom(zone)) continue;
                var slot = EmptySlot(zone);
                var hint = new Rectangle
                {
                    Width = 26, Height = 26, RadiusX = 6, RadiusY = 6,
                    StrokeThickness = 1.5, StrokeDashArray = [3, 2], IsHitTestVisible = false,
                };
                hint.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "FileTabs.AccentBrush");
                hint.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "FileTabs.AccentSoftBrush");
                Add(hint, zone == ChromeLayoutLogic.AddressLeft ? slot.X + 4 : slot.X - 30, slot.Y - 13);
            }
            _overlay.Children.Add(_indicator!);
            _overlay.Children.Add(_ghost!);
        }
    }

    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _overlay!.Children.Add(element);
    }

    private Rect BoundsOf(FrameworkElement element)
        => new(element.TranslatePoint(default, _window.ChromeHostGrid), new Size(element.ActualWidth, element.ActualHeight));

    // ---------- 拖动 ----------

    private string? BarAt(double y)
    {
        foreach (var (id, bar) in _bars)
        {
            var bounds = BoundsOf(bar);
            if (y >= bounds.Top && y < bounds.Bottom) return id;
        }
        return null;
    }

    private Button? ExtensionAt(Point point)
    {
        foreach (var (button, _) in Extensions.PlacedButtons)
        {
            if (button.Visibility == Visibility.Visible && BoundsOf(button).Contains(point)) return button;
        }
        return null;
    }

    private void OnOverlayDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Press(e.GetPosition(_window.ChromeHostGrid))) _overlay!.CaptureMouse();
    }

    private void OnOverlayMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(_window.ChromeHostGrid);
        if (_pressedBar is null && _pressedExtension is null)
        {
            _overlay!.Cursor = ExtensionAt(point) is null ? Cursors.SizeNS : Cursors.SizeAll;
            return;
        }
        Move(point);
    }

    private void OnOverlayUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Release(e.GetPosition(_window.ChromeHostGrid));
    }

    internal bool Press(Point point)
    {
        _pressPoint = point;
        _dragging = false;
        _pressedExtension = ExtensionAt(point);
        _pressedBar = _pressedExtension is null ? BarAt(point.Y) : null;
        return _pressedExtension is not null || _pressedBar is not null;
    }

    internal void Move(Point point)
    {
        if (_pressedBar is null && _pressedExtension is null) return;
        if (!_dragging)
        {
            if (Math.Abs(point.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            BeginDrag();
        }

        if (_pressedBar is { } bar)
        {
            var order = CurrentBarOrder();
            var index = order.IndexOf(bar);
            var target = index;
            for (var i = 0; i < order.Count; i++)
            {
                var bounds = BoundsOf(_bars[order[i]]);
                var middle = bounds.Top + bounds.Height / 2;
                if (i < index && point.Y < middle) { target = i; break; }
                if (i > index && point.Y > middle) target = i;
            }
            if (target != index)
            {
                ApplyBarOrder(ChromeLayoutLogic.MoveBar(order, bar, target));
                DrawOverlay();
            }
            return;
        }

        // 影子偏到指针右下，不挡住插入线。
        Canvas.SetLeft(_ghost!, point.X + 6);
        Canvas.SetTop(_ghost!, point.Y - 6);
        _target = FindTarget(point);
        _indicator!.Visibility = _target is null ? Visibility.Collapsed : Visibility.Visible;
        if (_target is { } drop)
        {
            Canvas.SetLeft(_indicator, drop.X - 1.5);
            Canvas.SetTop(_indicator, drop.Y - 13);
        }
    }

    private void BeginDrag()
    {
        _dragging = true;
        if (_pressedBar is not null)
        {
            _orderBeforeDrag = CurrentBarOrder();
        }
        else
        {
            var feature = (ExtensionFeature)_pressedExtension!.Tag;
            _pressedExtension.Opacity = 0.35;
            var icon = new LucideIcon
            {
                Kind = feature.Icon, Width = 16, Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            icon.SetResourceReference(LucideIcon.ForegroundProperty, "FileTabs.AccentBrush");
            _ghost = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1.5), Child = icon, IsHitTestVisible = false, Opacity = 0.9,
            };
            _ghost.SetResourceReference(Border.BackgroundProperty, "FileTabs.AccentSoftBrush");
            _ghost.SetResourceReference(Border.BorderBrushProperty, "FileTabs.AccentBrush");
            _indicator = new Border { Width = 3, Height = 26, CornerRadius = new CornerRadius(1.5), IsHitTestVisible = false };
            _indicator.SetResourceReference(Border.BackgroundProperty, "FileTabs.AccentBrush");
        }
        DrawOverlay();
    }

    internal void Release(Point point)
    {
        var wasDragging = _dragging;
        var bar = _pressedBar;
        var extension = _pressedExtension;
        var target = wasDragging && extension is not null ? FindTarget(point) : null;
        ClearDrag();
        if (!wasDragging) return;

        if (bar is not null)
        {
            var order = CurrentBarOrder();
            Settings.BarOrder = ChromeLayoutLogic.IsDefaultBars(order) ? new() : order;
            Save();
            DrawOverlay();
        }
        else if (extension is not null && target is { } drop)
        {
            MoveExtension(((ExtensionFeature)extension.Tag).Id, drop.Zone, drop.Index);
        }
        else
        {
            DrawOverlay();
        }
    }

    internal void MoveExtension(string id, string zone, int index)
    {
        ChromeLayoutLogic.MoveExtension(Settings, Extensions.EnabledExtensionIds, id, zone, index);
        Save();
        Extensions.PlaceExtensionButtons();
    }

    private void CancelDrag()
    {
        if (_dragging && _orderBeforeDrag is not null) ApplyBarOrder(_orderBeforeDrag);
        ClearDrag();
        DrawOverlay();
    }

    private void ClearDrag()
    {
        if (_pressedExtension is not null) _pressedExtension.Opacity = 1;
        _pressedBar = null;
        _pressedExtension = null;
        _dragging = false;
        _orderBeforeDrag = null;
        _target = null;
        _ghost = null;
        _indicator = null;
        if (_overlay is { IsMouseCaptured: true }) _overlay.ReleaseMouseCapture();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_dragging) CancelDrag();
        else ExitEditMode();
    }

    // ---------- 落点计算 ----------

    /// <summary>某区内除被拖图标外的图标，含收进溢出菜单的，下标与保存顺序一致。</summary>
    private List<Button> ZoneButtons(string zone)
        => Extensions.PlacedButtons
            .Where(placed => placed.Zone == zone && !ReferenceEquals(placed.Button, _pressedExtension))
            .Select(placed => placed.Button).ToList();

    private DropTarget EmptySlot(string zone)
    {
        var bar = BoundsOf(_bars[ChromeLayoutLogic.BarOf(zone)]);
        var y = bar.Top + bar.Height / 2;
        var origin = BoundsOf((FrameworkElement)_zones[zone].Panel).Left;
        return new DropTarget(zone, 0, origin, y);
    }

    private DropTarget? FindTarget(Point point)
    {
        // 允许指针稍微越出上下边界。
        var height = _window.ChromeBars.ActualHeight;
        if (point.Y < -24 || point.Y > height + 24) return null;
        var bar = BarAt(Math.Clamp(point.Y, 0, Math.Max(0, height - 1)));
        if (bar is ChromeLayoutLogic.AddressBar or ChromeLayoutLogic.BookmarkBar
            && !HasRoom(bar == ChromeLayoutLogic.AddressBar ? ChromeLayoutLogic.AddressLeft : ChromeLayoutLogic.Bookmarks))
            return null;
        switch (bar)
        {
            case ChromeLayoutLogic.AddressBar:
            {
                var address = BoundsOf(_window.AddressArea);
                return TargetInZone(point.X < address.Left + address.Width / 2
                    ? ChromeLayoutLogic.AddressLeft : ChromeLayoutLogic.AddressRight, point.X);
            }
            case ChromeLayoutLogic.BookmarkBar:
                return TargetInZone(ChromeLayoutLogic.Bookmarks, point.X);
            case ChromeLayoutLogic.Toolbar:
            {
                var left = BoundsOf(_window.LeftCommandPanel);
                var right = BoundsOf(_window.RightCommandPanel);
                return point.X < (left.Right + right.Left) / 2
                    ? TargetInToolbar(_window.LeftCommandPanel, point.X)
                    : TargetInToolbar(_window.RightCommandPanel, point.X);
            }
            default:
                return null;
        }
    }

    /// <summary>地址栏和书签栏放不下时不接受新图标，免得一松手图标就消失。</summary>
    private bool HasRoom(string zone)
    {
        var bar = ChromeLayoutLogic.BarOf(zone);
        var width = _window.CommandBarGrid.ActualWidth;
        var capacity = bar == ChromeLayoutLogic.AddressBar
            ? ChromeLayoutLogic.AddressCapacity(width)
            : ChromeLayoutLogic.BookmarkCapacity(width);
        var used = Extensions.PlacedButtons.Count(placed =>
            !ReferenceEquals(placed.Button, _pressedExtension) && ChromeLayoutLogic.BarOf(placed.Zone) == bar);
        return used < capacity;
    }

    private DropTarget TargetInZone(string zone, double x)
    {
        var slot = EmptySlot(zone);
        var buttons = ZoneButtons(zone);
        var edge = slot.X;
        for (var i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].Visibility != Visibility.Visible) return slot with { Index = i, X = edge };
            var bounds = BoundsOf(buttons[i]);
            if (x < bounds.Left + bounds.Width / 2) return slot with { Index = i, X = bounds.Left - 1 };
            edge = bounds.Right + 1;
        }
        return slot with { Index = buttons.Count, X = edge };
    }

    private DropTarget TargetInToolbar(Panel panel, double x)
    {
        var bar = BoundsOf(_window.CommandBar);
        var y = bar.Top + bar.Height / 2;
        var items = new List<FrameworkElement>();
        foreach (FrameworkElement child in panel.Children)
        {
            if (ReferenceEquals(child, _window.ExtensionToolbarPanel))
                items.AddRange(_window.ExtensionToolbarPanel.Children.Cast<FrameworkElement>());
            else items.Add(child);
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Visibility != Visibility.Visible || ReferenceEquals(item, _pressedExtension)) continue;
            var bounds = BoundsOf(item);
            if (x >= bounds.Left + bounds.Width / 2) continue;
            return SlotBefore(items, i, bounds.Left - 1, y);
        }

        var end = BoundsOf(panel).Right;
        return new DropTarget(ChromeLayoutLogic.ToolbarLeftEnd, ZoneButtons(ChromeLayoutLogic.ToolbarLeftEnd).Count, end, y);
    }

    private DropTarget SlotBefore(List<FrameworkElement> items, int start, double x, double y)
    {
        for (var i = start; i < items.Count; i++)
        {
            var item = items[i];
            if (ReferenceEquals(item, _pressedExtension)) continue;
            if (item is Button { Tag: ExtensionFeature } button)
            {
                var zone = Extensions.PlacedButtons.First(placed => ReferenceEquals(placed.Button, button)).Zone;
                return new DropTarget(zone, ZoneButtons(zone).IndexOf(button), x, y);
            }
            if (ReferenceEquals(item, _window.ExtensionOverflowButton)
                || ReferenceEquals(item, _window.ExtensionToolbarSeparator)
                || ReferenceEquals(item, _window.ViewModeButton))
            {
                return new DropTarget(ChromeLayoutLogic.DefaultZone, ZoneButtons(ChromeLayoutLogic.DefaultZone).Count, x, y);
            }
            if (_zoneByAnchor.TryGetValue(item, out var anchored))
            {
                // 落在分隔线左边时，插入点挪到分隔线右边、紧挨下一个按钮。
                if (i != start && item.Visibility == Visibility.Visible) x = BoundsOf(item).Left - 1;
                return new DropTarget(anchored, ZoneButtons(anchored).Count, x, y);
            }
        }
        return new DropTarget(ChromeLayoutLogic.ToolbarLeftEnd, ZoneButtons(ChromeLayoutLogic.ToolbarLeftEnd).Count, x, y);
    }
}
