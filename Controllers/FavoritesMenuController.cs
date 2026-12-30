using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace FileTabs;

/// <summary>
/// 书签面板：在文件列表空白处双击或按快捷键打开，直接列出书签、最近访问和
/// 常用位置。所有操作都作用于打开面板的那个窗格。
/// 主面板和子菜单各用一个 StaysOpen 的 Popup，位置在打开时一次算好，
/// 打开期间主面板尺寸不变。键盘焦点留在文件列表里，按键由消息过滤器转来。
/// </summary>
internal sealed partial class FavoritesMenuController
{
    private const double CardWidth = 300;
    private const double CardChrome = 10; // 边框 1 + 内边距 4，两侧
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan AimDelay = TimeSpan.FromMilliseconds(350);

    private readonly MainWindow _window;
    private readonly DispatcherTimer _hoverTimer = new(DispatcherPriority.Input);
    private StackPanel _submenuList = new();
    private readonly ScrollViewer _submenuScroll;

    private BrowserTab? _tab;
    private bool _secondary;
    private bool _open;
    private bool _hooked;

    // 键盘按行上下移动，同一行里左右移动。
    private readonly List<List<FavoriteItem>> _rows = new();
    private readonly List<FavoriteItem> _numbered = new();
    private readonly List<FavoriteItem> _submenuItems = new();
    private FavoriteItem? _first;
    private FavoriteItem? _active;
    private FavoriteItem? _submenuActive;
    private FavoriteItem? _submenuOwner;
    private FavoriteItem? _pending;
    private FavoriteItem? _pressed;
    private bool _inSubmenu;
    private bool _submenuIsContext;
    private bool _submenuOnLeft;

    private Rect _cardRect;
    private Rect _submenuRect;
    private Rect _work;
    private Point _lastPoint;
    private Point _aimFrom;
    private Point? _lastScreen;
    private bool _ignoreStillMouse;

    internal FavoritesMenuController(MainWindow window)
    {
        _window = window;
        _submenuScroll = new ScrollViewer
        {
            Content = _submenuList,
            Focusable = false,
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _hoverTimer.Tick += (_, _) => OnHoverElapsed();

        _window.PreviewMouseDown += (_, e) =>
        {
            // Popup 里的按下也会沿逻辑树传到主窗口。
            if (_open && !IsInside(e.OriginalSource as DependencyObject)) Close();
        };
        _window.Deactivated += (_, _) => CloseIfOpen();
        _window.LocationChanged += (_, _) => CloseIfOpen();
        _window.StateChanged += (_, _) => CloseIfOpen();
        _window.SizeChanged += (_, _) => CloseIfOpen();
        _window.ContentRendered += (_, _) => RefreshPlaces();
    }

    /// <summary>控制器先于 InitializeComponent 创建，卡片上的事件到第一次打开时再挂。</summary>
    private void HookCardsOnce()
    {
        if (_hooked) return;
        _hooked = true;
        Hook(Card, submenu: false);
        Hook(SubmenuCard, submenu: true);
        Popup.Closed += (_, _) => { if (_open && !Popup.IsOpen) Close(); };
    }

    private Popup Popup => _window.FavoritesMenuPopup;
    private Border Card => _window.FavoritesMenuCard;
    private Popup SubmenuPopup => _window.FavoritesSubmenuPopup;
    private Border SubmenuCard => _window.FavoritesSubmenuCard;

    internal bool IsOpen => _open;

    internal void CloseIfOpen()
    {
        if (_open) Close();
    }

    // ---------- 打开与关闭 ----------

    internal void OnBlankDoubleClick(BrowserTab tab)
    {
        switch (FavoriteMenuLogic.ResolveDoubleClick(
                    AppSettings.Current.EnableFavoritesMenu, AppSettings.Current.BlankDoubleClickGoesUp))
        {
            case BlankDoubleClickAction.ShowPanel:
                ShowFor(tab);
                break;
            case BlankDoubleClickAction.GoUp:
                if (_window.IsClosing || tab.Browser is null) return;
                _window.DualPaneController.NoteShellKeySource(tab);
                _window.ShortcutRouter.Run(ShortcutAction.Up);
                break;
        }
    }

    /// <summary>在鼠标位置打开。</summary>
    internal void ShowFor(BrowserTab tab)
    {
        GetCursorPos(out var cursor);
        Show(tab, new Point(cursor.X, cursor.Y), keyboard: false);
    }

    /// <summary>快捷键打开时放在窗格左上方，并选中第一项。</summary>
    internal void ShowFromKeyboard(BrowserTab tab)
    {
        if (tab.Host is not { IsVisible: true } host) return;
        Show(tab, host.PointToScreen(new Point(Math.Min(24, host.ActualWidth / 2), Math.Min(16, host.ActualHeight / 2))), keyboard: true);
    }

    private void Show(BrowserTab tab, Point devicePoint, bool keyboard)
    {
        if (_window.IsClosing || tab.Browser is null || string.IsNullOrWhiteSpace(tab.CurrentPath)) return;
        if (PresentationSource.FromVisual(_window) is null) return;
        CloseIfOpen();
        HookCardsOnce();

        _tab = tab;
        _secondary = ReferenceEquals(tab, _window.DualPaneController.Secondary);
        _window.DualPaneController.NoteShellKeySource(tab);

        // 坐标统一用主窗口内的 DIP：多显示器缩放不同时，绝对坐标会算偏。
        var area = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point((int)devicePoint.X, (int)devicePoint.Y)).WorkingArea;
        _work = new Rect(_window.PointFromScreen(new Point(area.Left, area.Top)),
            _window.PointFromScreen(new Point(area.Right, area.Bottom)));

        Card.Width = CardWidth;
        var panel = BuildPanel(tab, _work.Height - 24 - CardChrome);
        var size = MeasureContent(Card, panel);
        Card.Child = panel;
        var anchor = _window.PointFromScreen(devicePoint);
        var (x, y) = FavoriteMenuLogic.PlaceCard((anchor.X, anchor.Y), (size.Width, size.Height), Bounds(_work));
        _cardRect = new Rect(x, y, size.Width, size.Height);

        _open = true;
        _lastScreen = null;
        _ignoreStillMouse = keyboard;
        Place(Popup, x, y);
        Popup.IsOpen = true;
        if (keyboard) Activate(FirstItem());
        RefreshPlaces();
    }

    internal void Close()
    {
        CloseSubmenu();
        CancelHover();
        _open = false;
        _active = null;
        _first = null;
        _pressed = null;
        _tab = null;
        _rows.Clear();
        _numbered.Clear();
        ReleasePanel();
        if (Popup.IsOpen) Popup.IsOpen = false;
        Card.Child = null;
    }

    private static (double, double, double, double) Bounds(Rect r) => (r.Left, r.Top, r.Right, r.Bottom);

    /// <summary>
    /// 内容装进卡片后的尺寸。关着的 Popup 里量不出高度，
    /// 所以要在内容挂进卡片之前调用。
    /// </summary>
    private static Size MeasureContent(Border card, FrameworkElement content, double maxHeight = double.PositiveInfinity)
    {
        System.Windows.Documents.TextElement.SetFontFamily(content, System.Windows.Documents.TextElement.GetFontFamily(card));
        content.UseLayoutRounding = card.UseLayoutRounding;
        var limit = double.IsNaN(card.Width) ? card.MaxWidth : card.Width;
        content.Measure(new Size(Math.Max(0, limit - CardChrome), double.PositiveInfinity));
        var inner = content.DesiredSize;
        var width = double.IsNaN(card.Width)
            ? Math.Min(card.MaxWidth, Math.Max(card.MinWidth, Math.Ceiling(inner.Width) + CardChrome))
            : card.Width;
        return new Size(width, Math.Min(inner.Height, maxHeight) + CardChrome);
    }

    /// <summary>WPF 定位 Popup 时已经扣掉了内容的 Margin，这里直接给卡片的位置。</summary>
    private void Place(Popup popup, double x, double y)
    {
        popup.PlacementTarget = _window;
        popup.Placement = PlacementMode.Relative;
        popup.HorizontalOffset = x;
        popup.VerticalOffset = y;
    }

    private static DependencyObject? ParentOf(DependencyObject node)
        => node is Visual ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    private bool IsInside(DependencyObject? source)
    {
        for (var node = source; node is not null; node = ParentOf(node))
        {
            if (ReferenceEquals(node, Card) || ReferenceEquals(node, SubmenuCard)) return true;
        }
        return false;
    }

    /// <summary>先收起面板，再执行操作。</summary>
    private void Finish(Action action, bool restoreFocus = true)
    {
        var tab = _tab;
        Close();
        if (_window.IsClosing || tab is null || !IsAlive(tab)) return;
        _window.DualPaneController.NoteShellKeySource(tab);
        if (restoreFocus) tab.FocusShellView();
        action();
    }

    private void FinishLater(Action action)
        => Finish(() => _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_window.IsClosing) action();
        })), restoreFocus: false);

    private bool IsAlive(BrowserTab tab)
        => ReferenceEquals(tab, _window.DualPaneController.Secondary)
            || ReferenceEquals(tab, _window.TabStripController.Active);

    private void Dismiss()
    {
        var tab = _tab;
        Close();
        tab?.FocusShellView();
    }

    // ---------- 子菜单 ----------

    private void OpenSubmenu(FavoriteItem owner, Action<StackPanel> fill, bool keyboard, bool context = false, double width = 0)
    {
        CancelHover();
        Activate(owner);
        if (!ReferenceEquals(_submenuOwner, owner) || context || _submenuIsContext)
        {
            CloseSubmenu();
            _submenuOwner = owner;
            _submenuIsContext = context;
            owner.Pinned = true;
            _submenuList = new StackPanel();
            fill(_submenuList);
            _submenuItems.AddRange(_submenuList.Children.OfType<FavoriteItem>().Where(item => item.Available));
            SubmenuCard.MinWidth = 200;
            SubmenuCard.MaxWidth = 320;
            SubmenuCard.Width = width > 0 ? width : double.NaN;
            _submenuScroll.MaxHeight = Math.Min(460, _work.Height - 40);
            var size = MeasureContent(SubmenuCard, _submenuList, _submenuScroll.MaxHeight);
            SubmenuCard.Width = size.Width;
            _submenuScroll.Content = _submenuList;
            SubmenuCard.Child = _submenuScroll;
            _submenuScroll.ScrollToTop();
            var rowTop = owner.TranslatePoint(new Point(), Card).Y;
            var (dx, dy) = FavoriteMenuLogic.PlaceSubmenu(
                (_cardRect.X, _cardRect.Y, _cardRect.Width, _cardRect.Height), rowTop,
                (size.Width, size.Height), Bounds(_work));
            _submenuRect = new Rect(_cardRect.X + dx, _cardRect.Y + dy, size.Width, size.Height);
            _submenuOnLeft = dx < 0;
            Place(SubmenuPopup, _submenuRect.X, _submenuRect.Y);
            SubmenuPopup.IsOpen = true;
        }
        _aimFrom = _lastPoint;
        if (keyboard && _submenuItems.Count > 0)
        {
            _inSubmenu = true;
            Activate(owner);
            ActivateInSubmenu(_submenuItems[0]);
        }
    }

    private void CloseSubmenu()
    {
        if (_submenuOwner is not null) _submenuOwner.Pinned = false;
        _submenuOwner = null;
        _submenuActive = null;
        _submenuIsContext = false;
        _inSubmenu = false;
        if (SubmenuPopup.IsOpen) SubmenuPopup.IsOpen = false;
        _submenuItems.Clear();
        _submenuList.Children.Clear();
    }

    // ---------- 鼠标 ----------

    private void Hook(Border card, bool submenu)
    {
        card.MouseMove += (_, e) => OnMouseMove(card, e, submenu);
        card.MouseLeave += (_, _) =>
        {
            CancelHover();
            if (submenu) { if (!_inSubmenu) ActivateInSubmenu(null); }
            else if (!_inSubmenu) Activate(null);
        };
        card.MouseDown += (_, e) =>
        {
            _pressed = ItemAt(e.OriginalSource as DependencyObject);
            if (_pressed is not null) e.Handled = true;
        };
        card.MouseUp += (_, e) =>
        {
            var item = ItemAt(e.OriginalSource as DependencyObject);
            var pressed = _pressed;
            _pressed = null;
            if (item is null || !ReferenceEquals(item, pressed) || !item.Available) return;
            e.Handled = true;
            switch (e.ChangedButton)
            {
                case MouseButton.Left:
                    item.Invoke(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? FavoriteOpenMode.NewTab : FavoriteOpenMode.Here);
                    break;
                case MouseButton.Middle:
                    if (item.CanOpenElsewhere) item.Invoke(FavoriteOpenMode.NewTab);
                    break;
                case MouseButton.Right:
                    (item.OpenContext ?? Outer(item)?.OpenContext)?.Invoke();
                    break;
            }
        };
    }

    private static FavoriteItem? ItemAt(DependencyObject? source)
    {
        for (var node = source; node is not null; node = ParentOf(node))
        {
            if (node is FavoriteItem item) return item;
        }
        return null;
    }

    private static FavoriteItem? Outer(FavoriteItem item) => ItemAt(ParentOf(item));

    private void OnMouseMove(Border card, MouseEventArgs e, bool submenu)
    {
        if (PresentationSource.FromVisual(card) is null) return;
        var screen = card.PointToScreen(e.GetPosition(card));
        // 面板出现在静止的鼠标下时也会收到移动消息，不抢键盘选中的项。
        var still = _lastScreen is { } last ? last == screen : _ignoreStillMouse;
        _lastScreen = screen;
        if (still) return;

        var item = ItemAt(e.OriginalSource as DependencyObject);
        if (item is not null && Outer(item) is { } outer) item = outer;
        if (item is { Available: false }) item = null;

        if (submenu)
        {
            CancelHover();
            _inSubmenu = true;
            Activate(_submenuOwner);
            ActivateInSubmenu(item);
            return;
        }

        var point = e.GetPosition(Card);
        var previous = _lastPoint;
        _lastPoint = point;
        if (ReferenceEquals(item, _active) && !_inSubmenu && _pending is null)
        {
            if (ReferenceEquals(item, _submenuOwner)) _aimFrom = point;
            return;
        }

        if (_submenuOwner is not null && !ReferenceEquals(item, _submenuOwner))
        {
            var edge = (_submenuOnLeft ? _submenuRect.Right : _submenuRect.Left) - _cardRect.X;
            var top = _submenuRect.Top - _cardRect.Y;
            var aiming = (point.X - previous.X) * (_submenuOnLeft ? -1 : 1) >= 0
                && FavoriteMenuLogic.IsHeadingToSubmenu((_aimFrom.X, _aimFrom.Y), (point.X, point.Y), edge, top, top + _submenuRect.Height);
            if (aiming)
            {
                Schedule(item, AimDelay);
                return;
            }
        }

        _inSubmenu = false;
        ActivateInSubmenu(null);
        Activate(item);
        if (item is null || ReferenceEquals(item, _submenuOwner))
        {
            if (item is not null) _aimFrom = point;
            CancelHover();
        }
        else if (item.OpenSubmenu is not null || _submenuOwner is not null) Schedule(item, HoverDelay);
        else CancelHover();
    }

    private void Schedule(FavoriteItem? item, TimeSpan delay)
    {
        if (ReferenceEquals(item, _pending) && _hoverTimer.IsEnabled) return;
        _hoverTimer.Stop();
        _pending = item;
        if (item is null) return;
        _hoverTimer.Interval = delay;
        _hoverTimer.Start();
    }

    private void CancelHover()
    {
        _hoverTimer.Stop();
        _pending = null;
    }

    private void OnHoverElapsed()
    {
        var item = _pending;
        CancelHover();
        if (!_open || item is null) return;
        _inSubmenu = false;
        Activate(item);
        if (item.OpenSubmenu is { } open) open(false);
        else CloseSubmenu();
    }

    // ---------- 键盘 ----------

    private void Activate(FavoriteItem? item)
    {
        if (ReferenceEquals(_active, item)) return;
        if (_active is not null) _active.Active = false;
        _active = item;
        if (item is not null) item.Active = true;
    }

    private void ActivateInSubmenu(FavoriteItem? item)
    {
        if (ReferenceEquals(_submenuActive, item)) return;
        if (_submenuActive is not null) _submenuActive.Active = false;
        _submenuActive = item;
        if (item is null) return;
        item.Active = true;
        item.BringIntoView();
    }

    private FavoriteItem? FirstItem() => _first ?? _rows.FirstOrDefault()?[0];

    /// <summary>面板开着时接管按键。返回 false 的组合键照常交给窗口。</summary>
    internal bool HandleKey(ModifierKeys modifiers, Key key, bool isRepeat)
    {
        if (!_open) return false;
        var router = _window.ShortcutRouter;
        if (router.IsShortcut(ShortcutAction.OpenFavoritesMenu, modifiers, key))
        {
            if (!isRepeat) Later(Dismiss);
            return true;
        }
        if (router.IsShortcut(ShortcutAction.AddBookmark, modifiers, key))
        {
            if (!isRepeat) Later(ToggleCurrent);
            return true;
        }

        var current = _inSubmenu ? _submenuActive : _active;
        if (key == Key.Enter && modifiers is ModifierKeys.None or ModifierKeys.Control or ModifierKeys.Shift)
        {
            var mode = modifiers switch
            {
                ModifierKeys.Control => FavoriteOpenMode.NewTab,
                ModifierKeys.Shift => FavoriteOpenMode.OtherPane,
                _ => FavoriteOpenMode.Here,
            };
            if (!isRepeat && current is not null) Later(() => current.Invoke(mode, keyboard: true));
            return true;
        }
        if ((key == Key.Apps && modifiers == ModifierKeys.None) || (key == Key.F10 && modifiers == ModifierKeys.Shift))
        {
            if (!isRepeat && !_inSubmenu && current?.OpenContext is { } context)
            {
                Later(() =>
                {
                    context();
                    _inSubmenu = _submenuItems.Count > 0;
                    ActivateInSubmenu(_submenuItems.FirstOrDefault());
                });
            }
            return true;
        }
        if (modifiers == ModifierKeys.Shift && key == Key.Tab)
        {
            Move(-1);
            return true;
        }
        // Shift+Delete 这类组合键也不能落进背后的文件列表。
        if (modifiers == ModifierKeys.Shift) return key is not (>= Key.F1 and <= Key.F24);
        if (modifiers != ModifierKeys.None) return false;

        var digit = key switch
        {
            >= Key.D1 and <= Key.D9 => key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1,
            _ => -1,
        };
        if (digit >= 0)
        {
            if (!isRepeat && digit < _numbered.Count)
            {
                var chosen = _numbered[digit];
                Later(() => chosen.Invoke(keyboard: true));
            }
            return true;
        }

        switch (key)
        {
            case Key.Escape:
                if (isRepeat) break;
                if (_submenuOwner is not null && _inSubmenu) LeaveSubmenu();
                else Later(Dismiss);
                break;
            case Key.Down or Key.Tab: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.Home: MoveTo(last: false); break;
            case Key.End: MoveTo(last: true); break;
            case Key.Right: MoveSideways(1); break;
            case Key.Left: MoveSideways(-1); break;
            case Key.Space:
                if (!isRepeat && current is not null) Later(() => current.Invoke(keyboard: true));
                break;
            case >= Key.F1 and <= Key.F24:
            case >= Key.VolumeMute and <= Key.LaunchApplication2:
                return false;
        }
        // 其余普通按键不落进背后的文件列表。
        return true;
    }

    /// <summary>会打开窗口或对话框的操作，等这次按键消息处理完再执行。</summary>
    private void Later(Action action)
        => _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_open) action();
        }));

    private int RowIndex() => _active is null ? -1 : _rows.FindIndex(row => row.Contains(_active));

    private void Move(int delta)
    {
        CancelHover();
        if (_inSubmenu)
        {
            var index = FavoriteMenuLogic.Step(_submenuActive is null ? -1 : _submenuItems.IndexOf(_submenuActive), delta, _submenuItems.Count);
            if (index >= 0) ActivateInSubmenu(_submenuItems[index]);
            return;
        }
        CloseSubmenu();
        var row = RowIndex();
        if (row < 0 && delta > 0)
        {
            Select(FirstItem());
            return;
        }
        var next = FavoriteMenuLogic.Step(row, delta, _rows.Count);
        if (next >= 0) Select(_rows[next][0]);
    }

    private void MoveTo(bool last)
    {
        CancelHover();
        if (_inSubmenu)
        {
            if (_submenuItems.Count > 0) ActivateInSubmenu(last ? _submenuItems[^1] : _submenuItems[0]);
            return;
        }
        CloseSubmenu();
        if (_rows.Count > 0) Select((last ? _rows[^1] : _rows[0])[0]);
    }

    private void Select(FavoriteItem? item)
    {
        Activate(item);
        item?.BringIntoView();
    }

    private void MoveSideways(int delta)
    {
        CancelHover();
        if (_inSubmenu)
        {
            if (delta != (_submenuOnLeft ? -1 : 1)) LeaveSubmenu();
            return;
        }
        var rowIndex = RowIndex();
        if (rowIndex < 0 || _active is not { } item)
        {
            if (delta > 0) Select(FirstItem());
            return;
        }
        var row = _rows[rowIndex];
        var next = row.IndexOf(item) + delta;
        if (next >= 0 && next < row.Count)
        {
            CloseSubmenu();
            Select(row[next]);
        }
        else if (delta > 0) item.OpenSubmenu?.Invoke(true);
    }

    private void LeaveSubmenu()
    {
        var owner = _submenuOwner;
        CloseSubmenu();
        Activate(owner);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}
