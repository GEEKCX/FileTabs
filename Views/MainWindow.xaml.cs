using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Diagnostics;
using Microsoft.WindowsAPICodePack.Controls;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define these names; WPF wins here.
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using StackPanel = System.Windows.Controls.StackPanel;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Wpf.Ui.Controls;

namespace FileTabs;

/// <summary>
/// 跨标签拖放的纯判定逻辑：effect 跟随修饰键、可落目标判定、标签矩形命中。
/// 与窗口和 OLE 细节解耦，单测直接覆盖。
/// </summary>
public static class TabDropLogic
{
    // 与 OLE 的 DROPEFFECT_* 同值；WPF 的 DragDropEffects 枚举也是同一组数值。
    public const uint DropEffectNone = 0;
    public const uint DropEffectCopy = 1;
    public const uint DropEffectMove = 2;

    /// <summary>
    /// 拖放语义跟随修饰键：无修饰键与 Shift 都是移动，Ctrl 是复制，
    /// 与资源管理器的默认口径一致。
    /// </summary>
    public static uint DropEffectFor(bool ctrl, bool shift)
        => ctrl ? DropEffectCopy : DropEffectMove;

    /// <summary>
    /// 虚拟文件夹（"此电脑"等，路径以 :: 开头）与空路径都不是真实目录，
    /// 文件没法落进去，一律拒绝。
    /// </summary>
    public static bool IsDroppableTarget(string? path)
        => !string.IsNullOrWhiteSpace(path) && !path.StartsWith("::", StringComparison.Ordinal);

    /// <summary>
    /// 标签矩形命中测试：返回命中的索引，全部未命中返回 -1。
    /// 相邻标签矩形有重叠时先声明的（左侧）标签胜出。
    /// </summary>
    public static int HitTestTabIndex(IReadOnlyList<Rect> tabRects, Point p)
    {
        for (var i = 0; i < tabRects.Count; i++)
        {
            if (tabRects[i].Contains(p)) return i;
        }
        return -1;
    }
}

public partial class MainWindow : FluentWindow
{
    /// <summary>窗口级快捷键映射；设置页修改 AppSettings 后由 RefreshShortcuts 同步。</summary>
    private Dictionary<ShortcutAction, ShortcutBinding> _shortcuts =
        AppSettings.Current.GetShortcutBindings();

    /// <summary>设置页确定后调用，立即让新绑定生效。</summary>
    internal void RefreshShortcuts()
        => _shortcuts = AppSettings.Current.GetShortcutBindings();
    private readonly ExplorerCaptureService _captureService = new();
    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private readonly ObservableCollection<Bookmark> _bookmarks = new();
    private readonly List<RecentLocation> _recentLocations = new();
    private BrowserTab? _active;
    // 双栏视图状态。副窗格是独立 BrowserTab，绝不进入 _tabs / 标签栏 /
    // BuildSessionData；_active 的语义保持"当前窗格 = 当前激活标签"不变，
    // 需要按焦点分发的地方（文件操作、状态栏、视图菜单）显式走 FocusedTab。
    private BrowserTab? _secondary;
    private bool _secondaryHasFocus;
    private bool _secondPaneVisible;
    private Bookmark? _renameTarget;
    private BrowserTab? _dragTab;
    private System.Windows.Point _dragStart;
    private bool _isDraggingTab;
    private System.Windows.Point _titleBarDragStart;
    private bool _isTitleBarDragArmed;
    private Bookmark? _dragBookmark;
    private bool _isDraggingBookmark;
    private bool _isClosing;
    // The crash handler and the "restore latest backup" action must not let
    // the normal close path write in-memory data over the files just saved or
    // restored. Set before the one allowed save/shutdown.
    private bool _skipDataSaveOnExit;
    // Keeps session.json small; only the most recent entries are reopenable.
    private const int RecentlyClosedLimit = 50;
    private List<string> _recentlyClosed = new();
    private bool _everythingAvailable = true;
    private DispatcherTimer? _sessionSaveTimer;
    private bool _statusBarUpdateQueued;
    private Rect _normalWindowBounds;
    // Size-move loop state: a border drag resizes the shell view on every
    // tick, so the body is hidden until the drag ends (see WndProcHook).
    private bool _inSizeMove;
    private bool _shellViewsSuppressed;
    private int _sizeMoveStartClientWidth;
    private int _sizeMoveStartClientHeight;
    private List<AddressSuggestion> _addressSuggestions = new();
    private CancellationTokenSource? _addressSuggestionsCts;
    private bool _addressSuggestionChosen;
    private bool _isAddressEditing;
    private bool _isApplyingAppearanceSettings;
    // 命令面板是非模态窗口：同一时间只留一个，重新打开时只是激活。
    private CommandPaletteWindow? _commandPalette;
    // 双栏联动的"预期导航"槽：联动发起导航前记下目标路径，那一侧的
    // NavigationCompleted 消费它并跳过反向同步，两个窗格因此不会互相弹回。
    private string? _expectedPrimarySyncPath;
    private string? _expectedSecondarySyncPath;
    // 副窗格从 SecondPanePath 建出来后的第一趟导航是恢复，不是用户切换。
    private bool _secondaryInitialNavigationDone;
    private readonly DispatcherTimer _syncHintTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    // 隐藏到托盘 60 秒后清缓存/GC/修剪工作集；重新显示立即取消。
    private readonly IdleMemoryTrimmer _idleMemoryTrimmer;
    private readonly DispatcherTimer _breadcrumbNavTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // History is rewritten on every navigation; throttle it so the UI thread
    // does not serialize the whole list for each folder change.
    private readonly DispatcherTimer _historySaveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _tabLoadingWatchdog = new() { Interval = TimeSpan.FromSeconds(3) };
    // Polls the left button while a size-move loop is running; some drags end
    // without WM_EXITSIZEMOVE and must not leave the body collapsed.
    private readonly DispatcherTimer _sizeMoveWatchdog = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private BrowserTab? _loadingTab;
    private bool _loadingFallbackApplied;
    private BreadcrumbSegment? _pendingBreadcrumbSegment;
    private BrowserTab? _pendingBreadcrumbTab;
    private BreadcrumbSegment? _lastBreadcrumbClickSegment;
    private DateTime _lastBreadcrumbClickAt;
    // 面包屑原始段列表（折叠不破坏它）；折叠计划缓存避免 resize 每 tick 重建。
    private List<BreadcrumbSegment> _breadcrumbSegments = new();
    private BreadcrumbCollapsePlan? _lastBreadcrumbPlan;
    private DateTime _addressEditEnteredAt;
    private bool _addressOpenedByBreadcrumbClick;
    private string _addressDisplayText = string.Empty;
    // Reading the OLE clipboard can stall while another process owns it;
    // only open it again after the clipboard sequence number changes.
    private static uint _lastClipboardSequence;
    private static bool _lastClipboardHasFiles;

    public MainWindow()
    {
        StartupTiming.Mark("mainwindow-ctor-begin");
        InitializeComponent();
        StartupTiming.Mark("mainwindow-xaml-loaded");
        TabStrip.ItemsSource = _tabs;
        BookmarkStrip.ItemsSource = _bookmarks;
        _bookmarks.CollectionChanged += (_, _) =>
            BookmarkEmptyHint.Visibility = _bookmarks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _tabs.CollectionChanged += (_, _) =>
        {
            UpdateTabCount();
            UpdateTabWidth();
        };
        _bookmarks.CollectionChanged += (_, _) => UpdatePasteButton();
        Activated += (_, _) => UpdatePasteButton();

        Loaded += (_, _) => Startup();
        ToolbarMenu.Opened += (_, _) => SyncToolbarMenuState();
        SizeChanged += (_, _) => UpdateSearchLayout();
        // 扩展图标只在开关变化时重建，窗口缩放这里只算可见数量。
        SizeChanged += (_, _) => UpdateExtensionToolbarLayout();
        InitializeExtensionUi();
        // 用 TitleBar 自己的 SizeChanged：窗口的 SizeChanged 里 ActualWidth
        // 还是上一次布局的值，拖窗口时会一直落后一步，右边按钮会被挤出去。
        MainTitleBar.SizeChanged += (_, _) => UpdateTitleBarLayout();
        TabBar.SizeChanged += (_, _) => UpdateTabWidth();
        // 宽度不够时把长路径折叠成「…」，窗口 resize 时重算（任务2）。
        BreadcrumbBar.SizeChanged += (_, _) => ApplyBreadcrumbDisplay();
        SizeChanged += (_, _) => TrackNormalWindowBounds();
        LocationChanged += (_, _) => TrackNormalWindowBounds();
        StateChanged += (_, _) => TrackNormalWindowBounds();
        Closing += (_, _) => FlushSessionBeforeClose();
        Closing += (_, _) => SaveWindowPlacement();
        Closed += (_, _) => _captureService.Dispose();
        Closed += (_, _) => _isClosing = true;
        Closed += (_, _) => CancelFolderSizeSummary();
        // 副窗格的 shell 子类化和 COM 对象不依赖窗口关闭流程，统一在这里释放。
        Closed += (_, _) => _secondary?.Dispose();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += MainWindow_PreviewMouseDown;
        Deactivated += (_, _) => CancelBreadcrumbInteraction();
        SourceInitialized += (_, _) => ((HwndSource?)PresentationSource.FromVisual(this))?.AddHook(WndProcHook);

        ProbeEverythingAvailability();
        _breadcrumbNavTimer.Tick += (_, _) => NavigatePendingBreadcrumb();
        _historySaveTimer.Tick += (_, _) => FlushRecentLocations();
        _tabLoadingWatchdog.Tick += (_, _) => HandleTabLoadingTimeout();
        _sizeMoveWatchdog.Tick += (_, _) => HandleSizeMoveWatchdog();
        _syncHintTimer.Tick += (_, _) =>
        {
            _syncHintTimer.Stop();
            SyncHintText.Visibility = Visibility.Collapsed;
        };
        // Coalesce rapid save triggers (navigation, tab switch, drag, close).
        _sessionSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _sessionSaveTimer.Tick += (_, _) => SaveCurrentSession();
        _captureService.NewExplorerWindow += OnExplorerWindowCaptured;
        _idleMemoryTrimmer = new IdleMemoryTrimmer(IdleMemoryTrimmer.TrimIdleMemory);
        IsVisibleChanged += (_, _) => _idleMemoryTrimmer.SetVisible(IsVisible);
        Closed += (_, _) => _idleMemoryTrimmer.Dispose();
        UpdatePasteButton();
        RestoreWindowPlacement();
        StartupTiming.Mark("mainwindow-ctor-end");
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        StartupTiming.Mark("first-render");
        StartupTiming.Flush();
    }

    private void UpdateTabCount() => TabCountText.Text = _tabs.Count.ToString();

    private void TabListButton_Click(object sender, RoutedEventArgs e)
    {
        TabListMenu.PlacementTarget = TabListButton;
        TabListMenu.IsOpen = true;
    }

    private void TabListMenu_Opened(object sender, RoutedEventArgs e)
    {
        TabListMenu.Items.Clear();
        foreach (var tab in _tabs)
        {
            var item = new MenuItem
            {
                Header = tab.Title,
                IsChecked = tab.IsActive,
                ToolTip = tab.CurrentPath,
            };
            item.Click += (_, _) => ActivateTab(tab);
            TabListMenu.Items.Add(item);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        // FluentWindow removes the caption (CaptionHeight=0) so Mica can bleed
        // through. Our ui:TitleBar now owns caption hit testing (drag,
        // double-click maximize, system menu) through its own WM_NCHITTEST
        // hook, so the chrome only keeps the resize border.
        base.OnSourceInitialized(e);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            // Must stay 0: the TitleBar decides which parts of its row act as
            // caption, and a WindowChrome caption band on top would swallow
            // clicks on the tabs.
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(4),
            // Must stay 0: -1 (or any non-zero value) extends the DWM glass
            // frame over the whole window, and the hosted shell view then
            // paints its item labels through the glass text path -- white text
            // on the white list background, i.e. an unreadable file list.
            GlassFrameThickness = new Thickness(0),
            CornerRadius = default,
            UseAeroCaptionButtons = false,
        });
    }

    private void ProbeEverythingAvailability()
    {
        Task.Run(() =>
        {
            var ok = EverythingClient.IsAvailable();
            Dispatcher.BeginInvoke(() =>
            {
                _everythingAvailable = ok;
                SearchBox.IsEnabled = ok;
                SearchBox.ToolTip = ok
                    ? "Everything search"
                    : "需要 Everything 正在运行才能搜索";
            });
        });
    }

    private void UpdateSearchLayout()
    {
        var collapsed = ActualWidth <= MinWidth + 20
            && !SearchBox.IsKeyboardFocusWithin
            && string.IsNullOrEmpty(SearchBox.Text);
        SearchBox.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SearchPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SearchToggleButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        // 窗口变窄时收缩/折叠已打开的搜索结果列，避免把双栏窗格挤出可视区。
        UpdateSearchColumnWidth();
    }

    private void FocusSearchBox()
    {
        // 窄窗口下搜索框被折叠；先展开再聚焦，否则对 Collapsed 元素 Focus 是空操作。
        if (SearchPanel.Visibility != Visibility.Visible || SearchBox.Visibility != Visibility.Visible)
        {
            SearchPanel.Visibility = Visibility.Visible;
            SearchBox.Visibility = Visibility.Visible;
            SearchToggleButton.Visibility = Visibility.Collapsed;
        }
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdateSearchLayout();
    }

    // Sizes of the pieces WPF-UI puts to the right of the TitleBar Header.
    // Keep these in sync with MainWindow.xaml.
    private const double CaptionButtonWidth = 44;   // minimise / maximise / close
    private const double TabListButtonWidth = 30;
    private const double TabListButtonMargin = 6;
    private const double TitleBarTrailingChromeWidth =
        TabListButtonWidth + TabListButtonMargin + 3 * CaptionButtonWidth;

    private const double TabScoopWidth = 8;
    private const double TabStripLeftInset = 8;
    private const double MenuButtonSlotWidth = 34;   // menu button 30 + right margin 4
    private const double NewTabButtonSlotWidth = 30; // new-tab button 28 + left margin 2
    // Keep a bare patch of title bar next to the new-tab button so the window
    // can still be dragged when the tab strip is full.
    private const double TitleBarDragZoneWidth = 96;
    private const double TabMinWidth = 64;
    private const double TabMaxWidth = 240;
    // 搜索结果面板理想宽度。窄窗口放不下时按 (可用宽 - 双栏最小需求) 收缩，
    // 下限 220：再窄列表就不可读了，此时双栏也得让位（见 UpdateSearchColumnWidth）。
    private const double DesiredSearchPanelWidth = 300;
    private const double MinSearchPanelWidth = 220;
    // 双栏左右两列各自 MinWidth=240 + 中缝 5；搜索面板开着时窗口必须给
    // 主体留出这个宽度，否则右窗格被挤到不可用。
    private const double DualPaneMinBodyWidth = 240 * 2 + 5;

    public static readonly DependencyProperty TabWidthProperty = DependencyProperty.Register(
        nameof(TabWidth), typeof(double), typeof(MainWindow),
        new PropertyMetadata(TabMaxWidth + 2 * TabScoopWidth));

    /// <summary>统一后的单块标签宽度，绑定在标签模板上。含左右各 8px 的反向外圆弧落位。</summary>
    public double TabWidth
    {
        get => (double)GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
    }

    private void UpdateTitleBarLayout()
    {
        double headerLeft;
        try
        {
            headerLeft = TabBar.TransformToAncestor(MainTitleBar).Transform(new System.Windows.Point()).X;
        }
        catch (InvalidOperationException)
        {
            return; // 还没挂进可视树
        }

        // Header 在 WPF-UI 模板里不定宽，内容多宽就撑多宽，会把右侧按钮挤出窗口，
        // 所以这里直接定死宽度。
        var available = MainTitleBar.ActualWidth - headerLeft - TitleBarTrailingChromeWidth;
        if (available <= 0) return;
        TabBar.Width = available;
    }

    /// <summary>
    /// 标签统一宽度：按标签区宽度均分，限制在 64~240。标签条宽度取实际内容
    /// 宽度，让 + 紧跟最后一块标签；内容放不下时收窄标签条，把 + 留在右端。
    /// </summary>
    private void UpdateTabWidth()
    {
        var tabBarWidth = TabBar.ActualWidth;
        if (tabBarWidth <= 0) return;
        var stripSpace =
            tabBarWidth - MenuButtonSlotWidth - NewTabButtonSlotWidth - TitleBarDragZoneWidth;
        if (stripSpace <= 0) return;

        var count = Math.Max(1, _tabs.Count);
        var bodyWidth = Math.Clamp(
            (stripSpace - TabStripLeftInset - TabScoopWidth) / count,
            TabMinWidth,
            TabMaxWidth);

        // TabWidth 是标签项目的宽度，比标签体左右各宽 8px 给反向外圆弧留位；
        // 标签体本身靠项目上的 Margin="8,0" 内缩，所以两块标签体依然紧挨着。
        TabWidth = bodyWidth + 2 * TabScoopWidth;

        var contentWidth = TabStripLeftInset + (_tabs.Count * bodyWidth) + TabScoopWidth;
        TabStrip.Width = Math.Min(contentWidth, stripSpace);
    }

    // ---------- size-move loop ----------

    // A border drag resizes the hosted shell view on every tick. Explorer's
    // DirectUI relayout costs tens of milliseconds and runs on the UI thread,
    // so WPF cannot repaint the frame underneath the HwndHost -- the airspace
    // hole then shows the desktop until the shell paints again. Collapsing the
    // body for the duration of the loop keeps the HwndHost out of layout (no
    // per-tick SetWindowPos reaches the shell), leaves the window background,
    // which WPF paints in a few hundred microseconds, and the shell relayouts
    // once when the drag ends.
    private void BeginSizeMove(IntPtr hwnd)
    {
        _inSizeMove = true;
        _shellViewsSuppressed = false;
        if (GetClientRect(hwnd, out var client))
        {
            _sizeMoveStartClientWidth = client.Right - client.Left;
            _sizeMoveStartClientHeight = client.Bottom - client.Top;
        }
        _sizeMoveWatchdog.Start();
    }

    private void SuppressShellViews()
    {
        if (_shellViewsSuppressed) return;
        _shellViewsSuppressed = true;
        // 双栏时宿主分布在 SplitPaneHost。两个容器互斥，这里统一都折叠，
        // EndSizeMove 再按当前模式恢复；漏掉任何一个，副窗格都会在拖动
        // 窗口时露出桌面底色（NOTES.md 的 airspace 教训同样适用于它）。
        ViewContainer.Visibility = Visibility.Collapsed;
        SplitPaneHost.Visibility = Visibility.Collapsed;
    }

    private void EndSizeMove()
    {
        _inSizeMove = false;
        _sizeMoveWatchdog.Stop();
        if (!_shellViewsSuppressed) return;
        _shellViewsSuppressed = false;
        // 恢复谁可见由当前模式决定，不能无脑把 ViewContainer 拉回来：
        // 双栏时它必须保持折叠，否则会盖在 SplitPaneHost 上。
        ViewContainer.Visibility = _secondPaneVisible
            ? Visibility.Collapsed
            : Visibility.Visible;
        SplitPaneHost.Visibility = _secondPaneVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // A drag that is interrupted (the shell swallowed the mouse-up, a modal
    // dialog stole the loop) never delivers WM_EXITSIZEMOVE. The left button
    // being up is the reliable signal that the loop is over.
    private void HandleSizeMoveWatchdog()
    {
        if (!_inSizeMove) return;
        if (IsLeftButtonDown()) return;
        EndSizeMove();
    }

    private static bool IsLeftButtonDown()
        => (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0;

    private const int VkLeftButton = 0x01;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_KEYDOWN = 0x0100;
        const int WM_SIZE = 0x0005;
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;

        if (_isClosing) return IntPtr.Zero;

        if (msg == IntegrationApi.WmCopyData)
        {
            // 外部工具集成协议：dwData = 0x46544150（"FTAP"），lpData 为
            // UTF-16 的 v1 JSON 请求。协议只读 + 导航，响应写回请求里的
            // reply 文件（WM_COPYDATA 本身不回传负载）。
            handled = true;
            if (!IntegrationApi.TryReadCopyData(lParam, out var apiJson)) return IntPtr.Zero;
            try
            {
                HandleApiJson(apiJson);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"WM_COPYDATA API request failed: {ex.Message}");
            }
            return IntPtr.Zero;
        }

        if (msg == WM_ENTERSIZEMOVE)
        {
            BeginSizeMove(hwnd);
            return IntPtr.Zero;
        }

        if (msg == WM_SIZE)
        {
            // lParam carries the new client size; a drag that only moves the
            // window keeps it unchanged, so the body is hidden on the first
            // real resize tick, before WPF lays out the shell host.
            if (_inSizeMove)
            {
                if (!_shellViewsSuppressed)
                {
                    var width = (int)(lParam.ToInt64() & 0xFFFF);
                    var height = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (width != _sizeMoveStartClientWidth || height != _sizeMoveStartClientHeight)
                    {
                        SuppressShellViews();
                    }
                }
            }
            else if (_shellViewsSuppressed)
            {
                // A size change outside the loop means the exit message was
                // lost (drag interrupted by the shell). Never leave the body
                // collapsed.
                EndSizeMove();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_EXITSIZEMOVE)
        {
            EndSizeMove();
            return IntPtr.Zero;
        }

        if (msg != WM_KEYDOWN) return IntPtr.Zero;

        // GetKeyState, not Keyboard.Modifiers: this runs before WPF's input
        // system has processed the key, so the WPF state can still be stale.
        var control = (GetKeyState(VkControlKey) & 0x8000) != 0;
        var alt = (GetKeyState(VkAltKey) & 0x8000) != 0;
        if (!control && !alt) return IntPtr.Zero;
        var shift = (GetKeyState(VkShiftKey) & 0x8000) != 0;
        var modifiers = ModifierKeys.None;
        if (control) modifiers |= ModifierKeys.Control;
        if (alt) modifiers |= ModifierKeys.Alt;
        if (shift) modifiers |= ModifierKeys.Shift;
        if (DispatchShortcut(modifiers, ToKey((int)wParam), shift)) handled = true;
        return IntPtr.Zero;
    }

    private static bool RefreshTab(BrowserTab tab, ShellObject? location = null)
    {
        if (tab.Browser is not { } browser) return false;
        var currentPath = tab.CurrentPath;
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            DirectoryListingCache.Invalidate(currentPath);
            FolderSizeCache.Invalidate(currentPath);
        }
        // 优先走原生 IShellView.Refresh()：真正强制重新枚举文件列表，
        // 保留滚动位置且不污染导航历史；视图尚未建好时再回退 Navigate。
        if (ShellViewQuery.TryRefreshView(browser)) return true;
        if (location is not null)
        {
            browser.Navigate(location);
            return true;
        }
        return false;
    }

    private void Startup()
    {
        StartupTiming.Mark("startup-begin");
        ApplyAppearanceSettings();
        LoadBookmarks();
        LoadRecentLocations();
        if (AppSettings.Current.RestoreLastSession)
        {
            RestoreSession();
        }
        else
        {
            AddTab(AppSettings.Current.NewTabPath);
        }
        StartupTiming.Mark("session-restored");
        // 双栏状态在会话恢复之后套用：副窗格路径独立于标签会话，
        // ShowSecondPane 才不会和 RestoreLastSession 互相干扰。
        if (AppSettings.Current.ShowSecondPane)
        {
            SetSecondPaneVisible(true);
        }
        // 单栏启动时也要把联动开关的可见性与选中态对齐设置（按钮在
        // XAML 里默认折叠，设置里真开着双栏时 SetSecondPaneVisible 已同步）。
        UpdateSyncPaneButton();
        ApplyCaptureExplorerSetting();
        UpdateTitleBarLayout();
        UpdateTabWidth();
        StartupTiming.Mark("startup-end");
    }

    private void RestoreWindowPlacement()
    {
        var settings = AppSettings.Current;
        var virtualBounds = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var width = double.IsFinite(settings.WindowWidth) && settings.WindowWidth >= MinWidth
            ? settings.WindowWidth
            : Width;
        var height = double.IsFinite(settings.WindowHeight) && settings.WindowHeight >= MinHeight
            ? settings.WindowHeight
            : Height;
        width = Math.Min(width, virtualBounds.Width);
        height = Math.Min(height, virtualBounds.Height);

        // Guard against monitor changes: an off-screen saved position falls
        // back to the centered default instead of being unreachable.
        double left;
        double top;
        var candidate = new Rect(
            double.IsFinite(settings.WindowLeft)
                ? settings.WindowLeft
                : virtualBounds.Left + ((virtualBounds.Width - width) / 2),
            double.IsFinite(settings.WindowTop)
                ? settings.WindowTop
                : virtualBounds.Top + ((virtualBounds.Height - height) / 2),
            width,
            height);
        if (virtualBounds.IntersectsWith(candidate))
        {
            left = candidate.Left;
            top = candidate.Top;
        }
        else
        {
            left = virtualBounds.Left + ((virtualBounds.Width - width) / 2);
            top = virtualBounds.Top + ((virtualBounds.Height - height) / 2);
        }

        // Intersecting is not enough: a saved offset with a full-width window
        // pushes the caption buttons past the screen edge, so clamp the whole
        // frame into the virtual screen.
        left = Math.Clamp(left, virtualBounds.Left, virtualBounds.Right - width);
        top = Math.Clamp(top, virtualBounds.Top, virtualBounds.Bottom - height);

        Left = left;
        Top = top;
        Width = width;
        Height = height;
        _normalWindowBounds = new Rect(left, top, width, height);
        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void TrackNormalWindowBounds()
    {
        if (WindowState != WindowState.Normal) return;
        _normalWindowBounds = new Rect(Left, Top, ActualWidth, Height);
    }

    private void SaveWindowPlacement()
    {
        if (_skipDataSaveOnExit) return;
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, Height)
            : _normalWindowBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var settings = AppSettings.Current;
        settings.WindowLeft = bounds.Left;
        settings.WindowTop = bounds.Top;
        settings.WindowWidth = bounds.Width;
        settings.WindowHeight = bounds.Height;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        AppStorage.SaveSettings(settings);
    }

    private void LoadRecentLocations()
    {
        // history.json 首帧不可见（仅历史面板与地址栏补全使用），放后台读取，
        // 避免阻塞首帧标签激活与导航。
        _ = Task.Run(() => AppStorage.LoadRecentLocations()
            .Where(item => !string.IsNullOrWhiteSpace(item.Path))
            .OrderByDescending(item => item.VisitedAt)
            .ToList())
            .ContinueWith(task =>
            {
                if (task.IsFaulted || _isClosing) return;
                var loaded = task.Result;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (_isClosing) return;
                    // 启动期间用户可能已经导航并记录了新的位置，保留较新的记录。
                    if (_recentLocations.Count == 0)
                    {
                        _recentLocations.AddRange(loaded);
                    }
                    else
                    {
                        var existing = new HashSet<string>(
                            _recentLocations.Select(r => r.Path),
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var item in loaded)
                        {
                            if (existing.Add(item.Path)) _recentLocations.Add(item);
                        }
                        _recentLocations.Sort((a, b) => b.VisitedAt.CompareTo(a.VisitedAt));
                    }
                    RefreshRecentLocationsDropdown();
                }));
            }, TaskScheduler.Default);
    }

    private IEnumerable<BrowserTab> AllTabs()
    {
        foreach (var tab in _tabs) yield return tab;
        if (_secondary is not null) yield return _secondary;
    }

    private void ApplyAppearanceSettings()
    {
        BookmarkBar.Visibility = AppSettings.Current.ShowBookmarkBar
            ? Visibility.Visible
            : Visibility.Collapsed;
        // IsChecked raises Checked/Unchecked synchronously. During startup those
        // handlers must not save settings or rebuild shell views; they only
        // mirror the persisted state.
        _isApplyingAppearanceSettings = true;
        try
        {
            ShowBookmarkBarMenuItem.IsChecked = AppSettings.Current.ShowBookmarkBar;
            ShowNativeSidebarMenuItem.IsChecked = AppSettings.Current.ShowNativeSidebar;
            ShowNativeCommandBarMenuItem.IsChecked = AppSettings.Current.ShowNativeCommandBar;
            ShowDetailsPaneMenuItem.IsChecked = AppSettings.Current.ShowDetailsPane;
            ShowPreviewPaneMenuItem.IsChecked = AppSettings.Current.ShowPreviewPane;
        }
        finally
        {
            _isApplyingAppearanceSettings = false;
        }
        if (!Enum.TryParse<AppTheme>(AppSettings.Current.Theme, out var parsedTheme))
        {
            parsedTheme = AppTheme.FollowSystem;
        }
        StartupTiming.Mark("theme-apply-begin");
        ThemeManager.Apply(parsedTheme);
        StartupTiming.Mark("theme-apply-end");
        foreach (var tab in AllTabs())
        {
            tab.ApplyShellTheme();
            // Pane visibility is only applied by the checkbox handlers, so a
            // persisted "off" would otherwise leave the pane visible at startup.
            tab.ApplyDetailsPaneVisibility(AppSettings.Current.ShowDetailsPane);
            tab.ApplyPreviewPaneVisibility(AppSettings.Current.ShowPreviewPane);
        }
        _searchSort = AppSettings.Current.SearchSortByName
            ? EverythingClient.SortMode.NameAscending
            : EverythingClient.SortMode.ModifiedDescending;
    }

    // ---------- tabs ----------

    private BrowserTab CreateTab(string path, string? title = null)
    {
        var tab = new BrowserTab(path, title);
        tab.SetShortcutResolver(IsShellWindowShortcut);
        tab.NavigationCompleted += (_, _) =>
        {
            if (ReferenceEquals(_active, tab))
            {
                // The host stayed hidden behind the loading overlay; reveal it
                // only once the shell has content to paint.
                if (tab.Host is { } host) host.Visibility = Visibility.Visible;
                SyncNavigationBar();
                HideTabLoadingOverlay(tab);
                RecordRecentLocation(tab.CurrentLocation);
            }
            ApplySavedFolderView(tab);
            // 双栏联动：主窗格导航落地后让副窗格跟随（带预期导航防回环）。
            FollowPaneNavigation(tab);
            StartupTiming.Mark($"navigation-complete {tab.CurrentPath}");
            StartupTiming.Flush();
            MarkSessionDirty();
        };
        tab.ViewModeChanged += (mode, size) => RememberFolderView(tab, mode, size);
        tab.NavigationStateChanged += (_, _) =>
        {
            if (ReferenceEquals(_active, tab)) SyncNavigationBar();
        };
        tab.SelectionStateChanged += (_, _) =>
        {
            if (!ReferenceEquals(_active, tab)) return;
            SyncSelectionButtonsAndStatusBar();
        };
        // Alt/Ctrl + 方向键在原生 shell 视图里按可配置映射分发。
        tab.ShortcutRequested += HandleShellDirectionShortcut;
        // Ctrl shortcuts have the same problem, one step worse: the shell also
        // binds most of the same chords, so BrowserTab reports and swallows.
        tab.ShellShortcutRequested += HandleShellShortcut;
        // 主窗格的 shell 视图拿到键盘焦点（WM_SETFOCUS）时清掉副窗格焦点
        // 标记；双栏下焦点来回移动靠这条路径保持 FocusedTab 正确。
        tab.ShellFocusEntered += (_, _) => OnPrimaryShellFocusEntered();
        _tabs.Add(tab);
        return tab;
    }

    private void AddTab(string path)
    {
        var tab = CreateTab(path);
        ActivateTab(tab);
    }

    private void EnsureTabMaterialized(BrowserTab tab)
    {
        if (tab.IsMaterialized || _isClosing) return;
        if (!ReferenceEquals(_active, tab)) return;

        try
        {
            tab.Materialize();
            StartupTiming.Mark($"tab-materialize {tab.Title}");
            if (tab.Host is { } host)
            {
                // 双栏时主窗格 host 必须落在 SplitLeftPane；单栏维持 ViewContainer。
                PrimaryHostContainer.Children.Add(host);
                host.Visibility = Visibility.Hidden;
            }
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(tab.StartInitialNavigation));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Tab materialization failed for {tab.CurrentPath}: {ex}");
            if (ReferenceEquals(_active, tab))
            {
                _tabLoadingWatchdog.Stop();
                _loadingTab = tab;
                TabLoadingTitle.Text = "无法打开此标签";
                TabLoadingHint.Text = ex.Message;
            }
        }
    }

    private void ShowTabLoadingOverlay(BrowserTab tab)
    {
        if (!ReferenceEquals(_loadingTab, tab))
        {
            _loadingTab = tab;
            _loadingFallbackApplied = false;
            TabLoadingTitle.Text = tab.Title;
            TabLoadingHint.Text = "正在加载文件视图…";
        }
        TabLoadingOverlay.Visibility = Visibility.Visible;
        StartupTiming.Mark($"overlay-show {tab.Title}");
        _tabLoadingWatchdog.Stop();
        _tabLoadingWatchdog.Start();
    }

    private void HideTabLoadingOverlay(BrowserTab? tab = null)
    {
        if (tab is not null && !ReferenceEquals(_loadingTab, tab)) return;
        _tabLoadingWatchdog.Stop();
        StartupTiming.Mark($"overlay-hide {_loadingTab?.Title} fallback={_loadingFallbackApplied}");
        _loadingTab = null;
        _loadingFallbackApplied = false;
        TabLoadingOverlay.Visibility = Visibility.Collapsed;
    }

    private void HandleTabLoadingTimeout()
    {
        _tabLoadingWatchdog.Stop();
        var tab = _loadingTab;
        if (tab is null || !ReferenceEquals(_active, tab))
        {
            HideTabLoadingOverlay();
            return;
        }
        if (tab.HasCompletedNavigation)
        {
            HideTabLoadingOverlay();
            return;
        }
        if (_loadingFallbackApplied)
        {
            // Even This PC did not finish; keep the overlay so the empty HWND
            // area is never mistaken for an empty folder.
            TabLoadingTitle.Text = "无法打开此位置";
            TabLoadingHint.Text = "保存的路径暂时不可用，可尝试切换标签或在地址栏输入其他位置。";
            return;
        }

        _loadingFallbackApplied = true;
        StartupTiming.Mark($"overlay-fallback {tab.Title}");
        TabLoadingHint.Text = "保存的路径暂时不可用，正在打开此电脑…";
        try
        {
            EnsureTabMaterialized(tab);
            tab.MarkUnavailable();
            tab.NavigateTo(BrowserTab.ThisPc);
            // If materialization had not reached the first navigation yet,
            // NavigateTo only updated the target; make sure it starts now.
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(tab.StartInitialNavigation));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Fallback navigation failed for {tab.CurrentPath}: {ex}");
            HideTabLoadingOverlay();
            return;
        }
        _tabLoadingWatchdog.Start();
    }

    /// <summary>
    /// Entry point for command-line / pipe handoff: open this path in a new
    /// tab (or activate an existing one), bring window to front. Safe to call
    /// from any thread via Dispatcher.BeginInvoke in the caller.
    /// </summary>
    public void OpenPathInNewTab(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OpenPathInNewTab(path));
            return;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // 正斜杠路径（JSON 客户端常见）也要与已开标签的规范路径比较，
        // 否则会对同一个目录重复开标签。
        var normalized = BrowserTab.NormalizeNavigationPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var existing = _tabs.FirstOrDefault(t =>
        {
            var parsing = t.CurrentPath;
            return !string.IsNullOrEmpty(parsing) && string.Equals(
                parsing.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                normalized, StringComparison.OrdinalIgnoreCase);
        });
        if (existing is not null)
        {
            ActivateTab(existing);
        }
        else
        {
            AddTab(normalized);
        }
    }

    /// <summary>
    /// The folder activation actually happened inside our own Explorer view:
    /// the registry redirect turns the shell's default action into a second
    /// FileTabs process, which forwards the path back here. A tab per
    /// double-click just duplicates the view the user is already in, so
    /// navigate the active tab instead.
    /// </summary>
    public void NavigateActiveTabInPlace(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => NavigateActiveTabInPlace(path));
            return;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (_active is null)
        {
            AddTab(path);
            return;
        }
        _active.NavigateTo(path);
    }

    private void ActivateTab(BrowserTab tab)
    {
        CancelBreadcrumbInteraction();
        BodyRow.Height = new GridLength(1, GridUnitType.Star);
        HistoryRow.Height = new GridLength(0);
        HistoryPanel.Visibility = Visibility.Collapsed;
        foreach (var t in _tabs)
        {
            t.IsActive = ReferenceEquals(t, tab);
            if (t.Host is { } host)
            {
                host.Visibility = t.IsActive && t.HasCompletedNavigation
                    ? Visibility.Visible
                    : Visibility.Hidden;
            }
        }
        _active = tab;
        // 双栏开关只搬当时激活那个标签的宿主；切到另一个标签时它的宿主
        // 可能还留在另一个（此刻折叠的）容器里，直接显示会得到一块空白。
        // 按当前模式归位，Contains 判断保证重复调用幂等。
        MoveActiveHost(intoSplit: _secondPaneVisible);
        UpdateTabCount();
        SyncNavigationBar();
        UpdateStatusBar();
        MarkSessionDirty();
        StartupTiming.Mark($"tab-activate {tab.Title} materialized={tab.IsMaterialized} completed={tab.HasCompletedNavigation}");

        if (!tab.HasCompletedNavigation)
        {
            ShowTabLoadingOverlay(tab);
            if (!tab.IsMaterialized)
            {
                // 解析（实测 431ms）和建视图（277ms）互不依赖，让解析立刻
                // 在后台起跑，别排在物化之后再串一遍。物化完成后的
                // StartInitialNavigation 会直接复用这次预热的结果。
                tab.PrewarmNavigation();
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => EnsureTabMaterialized(tab)));
            }
            else
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(tab.StartInitialNavigation));
            }
        }
        else
        {
            HideTabLoadingOverlay();
        }
        // 激活的标签若在标签条可视区外（标签多、窗口窄），把它滚进来。
        // 布局先刷新再取容器，否则 ItemContainerGenerator 还没生成对应项。
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() => BringTabIntoView(tab)));
    }

    /// <summary>
    /// 滚动标签条让指定标签进入可视区。TabStrip 在 ScrollViewer 内，
    /// 容器 BringIntoView 会驱动外层 ScrollViewer 水平滚动（无滚动条，
    /// Hidden 只是不显示条，滚动能力仍在）。
    /// </summary>
    private void BringTabIntoView(BrowserTab tab)
    {
        if (tab is null) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        try
        {
            if (TabStrip.ItemContainerGenerator.ContainerFromIndex(index)
                is not FrameworkElement container) return;
            container.BringIntoView();
        }
        catch (Exception)
        {
            // 生成器在布局中途可能抛出；滚动失败不影响激活本身。
        }
    }

    /// <summary>
    /// Alt+Left / Alt+Right step through the open tabs and wrap around.
    /// </summary>
    private void CycleTabBy(int direction)
    {
        if (_tabs.Count < 2 || _active is null) return;
        var index = _tabs.IndexOf(_active);
        if (index < 0) return;
        var next = (index + direction + _tabs.Count) % _tabs.Count;
        if (next == index) return;
        ActivateTab(_tabs[next]);
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab.IsPinned) return;

        var wasActive = ReferenceEquals(_active, tab);
        var closedPath = tab.SessionPath;
        _tabs.Remove(tab);
        DetachTabHost(tab);
        if (ReferenceEquals(_loadingTab, tab)) HideTabLoadingOverlay();
        tab.Dispose();

        if (_tabs.Count == 0)
        {
            if (!string.IsNullOrEmpty(closedPath)) RememberClosedPath(closedPath);
            MarkSessionDirty();
            Close();
            return;
        }
        if (wasActive) ActivateTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
        if (!string.IsNullOrEmpty(closedPath)) RememberClosedPath(closedPath);
        SaveCurrentSession();
    }

    // ---------- 双栏视图 ----------

    /// <summary>
    /// 焦点所在的窗格：副窗格 shell 视图持焦点时返回副窗格，否则返回当前
    /// 激活标签。文件操作、状态栏、视图菜单按它分发；导航栏同步、标签
    /// 切换、会话保存必须继续锚定 _active（语义不动，避免大面积重构）。
    /// 判定本体是 DualPaneLogic.ResolveFocusedTab，可脱离窗口单测。
    /// </summary>
    private BrowserTab? FocusedTab
        => DualPaneLogic.ResolveFocusedTab(_secondaryHasFocus, _active, _secondary);

    /// <summary>双栏时主窗格 host 的实际容器；单栏时仍是 ViewContainer。</summary>
    private System.Windows.Controls.Grid PrimaryHostContainer
        => _secondPaneVisible ? SplitLeftPane : ViewContainer;

    private void SecondPaneButton_Click(object sender, RoutedEventArgs e)
        => SetSecondPaneVisible(!_secondPaneVisible);

    // ---------- 双栏联动（同步浏览） ----------

    /// <summary>联动开关只在双栏时出现：单栏没有"另一窗格"可同步。</summary>
    private void UpdateSyncPaneButton()
    {
        if (SyncPaneButton is null) return;
        SyncPaneButton.Visibility = _secondPaneVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        SyncPaneButton.IsChecked = _secondPaneVisible && AppSettings.Current.SyncSecondPane;
    }

    private void SyncPaneButton_Click(object sender, RoutedEventArgs e)
    {
        // 启动期间控件的 Checked 事件可能先于 IsLoaded，不写设置。
        if (!IsLoaded) return;
        var enabled = SyncPaneButton.IsChecked == true && _secondPaneVisible;
        AppSettings.Current.SyncSecondPane = enabled;
        AppStorage.SaveSettings(AppSettings.Current);

        if (!enabled)
        {
            _expectedPrimarySyncPath = null;
            _expectedSecondarySyncPath = null;
            return;
        }

        ShowSyncHint("双栏联动已开启：切换文件夹会同步到另一窗格。");
        // 开启时立即以当前激活标签为准同步一次（不反向同步）。
        if (_active is { } active && _secondary is { } secondary
            && DualPaneSyncLogic.ShouldFollow(true, true,
                active.CurrentPath, secondary.CurrentPath))
        {
            _expectedSecondarySyncPath = DualPaneSyncLogic.NormalizePath(active.CurrentPath);
            secondary.NavigateTo(active.CurrentPath);
        }
    }

    /// <summary>
    /// 一侧导航完成后让另一侧跟随。预期导航槽命中时什么都不做：那次
    /// 导航正是联动引起的，再反向同步就会 A→B→A 无限来回。
    /// </summary>
    private void FollowPaneNavigation(BrowserTab navigated)
    {
        if (!AppSettings.Current.SyncSecondPane || !_secondPaneVisible) return;
        var path = navigated.CurrentPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        // 切换详细信息 / 预览窗格时 shell 会先跳到临时位置再回来；那一趟
        // 不是用户导航，跟随会把另一窗格也带过去。
        if (DualPaneSyncLogic.ShouldSkipFollowForPaneRebuild(
                _active?.IsPaneRebuildNavigation == true,
                _secondary?.IsPaneRebuildNavigation == true))
        {
            return;
        }

        if (ReferenceEquals(navigated, _secondary))
        {
            // 副窗格刚建出来时的那一趟导航只是回到持久化位置：既不能
            // 反向带动当前激活标签，也不弹跟随提示（防止启动/开双栏时
            // 主标签被莫名导航到 SecondPanePath）。
            var isInitialNavigation = !_secondaryInitialNavigationDone;
            _secondaryInitialNavigationDone = true;
            if (DualPaneSyncLogic.ConsumeExpectedNavigation(
                    ref _expectedSecondarySyncPath, path))
            {
                return;
            }
            if (_active is not { } primary) return;
            if (!DualPaneSyncLogic.ShouldFollowOnNavigation(
                    true, true, isInitialNavigation, path, primary.CurrentPath))
            {
                return;
            }
            _expectedPrimarySyncPath = DualPaneSyncLogic.NormalizePath(path);
            primary.NavigateTo(path);
            ShowSyncHint($"主窗格已跟随：{path}");
            return;
        }

        if (!ReferenceEquals(navigated, _active)) return;
        if (DualPaneSyncLogic.ConsumeExpectedNavigation(
                ref _expectedPrimarySyncPath, path))
        {
            return;
        }
        if (_secondary is not { } secondary) return;
        if (!DualPaneSyncLogic.ShouldFollow(true, true, path, secondary.CurrentPath)) return;
        _expectedSecondarySyncPath = DualPaneSyncLogic.NormalizePath(path);
        secondary.NavigateTo(path);
        ShowSyncHint($"副窗格已跟随：{path}");
    }

    /// <summary>状态栏温和提示：不抢焦点、不弹窗，2.5 秒后自动消失。</summary>
    private void ShowSyncHint(string message)
    {
        SyncHintText.Text = message;
        SyncHintText.Visibility = Visibility.Visible;
        _syncHintTimer.Stop();
        _syncHintTimer.Start();
    }

    /// <summary>
    /// 双栏开关。两个容器互斥显示，主窗格 host 在 ViewContainer 与
    /// SplitLeftPane 之间换父级（WindowsFormsHost 会重建子 HWND，shell
    /// 视图重绘一次，低频操作可接受）；副窗格走"关闭即销毁、开启即重建"
    /// ——ExplorerBrowser 的 HWND 复活路径不可靠（airspace 历史问题多），
    /// 重建比复用宿主安全，位置从 SecondPanePath 恢复。
    /// </summary>
    private void SetSecondPaneVisible(bool show)
    {
        if (show == _secondPaneVisible) return;
        _secondPaneVisible = show;
        // 同步开关选中态；启动路径在 XAML 连接前可能调用，判空。
        if (SecondPaneButton is { } btn) btn.IsChecked = show;
        if (show)
        {
            ApplySecondPaneWidth(AppSettings.Current.SecondPaneWidthRatio);
            EnsureSecondaryCreated();
            // 先让容器起来再搬宿主：搬的时候 host 的目标父级必须已处于
            // 可见状态，否则 WindowsFormsHost 会在折叠容器里建出 HWND，
            // 出现"切到双栏但左半边空白"。
            SplitPaneHost.Visibility = Visibility.Visible;
            ViewContainer.Visibility = Visibility.Collapsed;
            MoveActiveHost(intoSplit: true);
            SyncSecondaryNavigationBar();
        }
        else
        {
            _secondaryHasFocus = false;
            SaveSecondPanePath();
            if (_secondary is { } tab)
            {
                if (tab.Host is { } host) SplitRightPane.Children.Remove(host);
                tab.Dispose();
            }
            _secondary = null;
            _secondaryInitialNavigationDone = false;
            // 与开启时同理反着来：先把单栏容器恢复可见，再把宿主搬回来。
            ViewContainer.Visibility = Visibility.Visible;
            MoveActiveHost(intoSplit: false);
            SplitPaneHost.Visibility = Visibility.Collapsed;
        }
        AppSettings.Current.ShowSecondPane = show;
        AppStorage.SaveSettings(AppSettings.Current);
        UpdateSyncPaneButton();
        // 双栏的最小宽度需求变了：已打开的搜索面板按新宽度收缩或折叠。
        UpdateSearchColumnWidth();
        // 状态栏跟随焦点窗格；副窗格刚销毁时焦点标记已复位，立即同步一次。
        QueueStatusBarUpdate();
    }

    /// <summary>
    /// 创建副窗格。复用 BrowserTab 拿到导航、历史、子类化快捷键、主题等
    /// 全部能力，但绝不 _tabs.Add：不进标签栏、不进 ActivateTab 的
    /// IsActive 循环、不进 BuildSessionData。
    /// </summary>
    private void EnsureSecondaryCreated()
    {
        if (_secondary is not null) return;
        _secondaryInitialNavigationDone = false;
        var tab = new BrowserTab(AppSettings.Current.SecondPanePath);
        tab.SetShortcutResolver(IsShellWindowShortcut);
        _secondary = tab;
        tab.NavigationStateChanged += (_, _) => SyncSecondaryNavigationBar();
        tab.NavigationCompleted += (_, _) =>
        {
            ApplySavedFolderView(tab);
            SyncSecondaryNavigationBar();
            // 副窗格位置只在导航真正落地后记录，恢复时才不会拿半途路径。
            SaveSecondPanePath();
            // 反向同理：副窗格导航时主窗格跟随（仍是同一套回环保护）。
            FollowPaneNavigation(tab);
        };
        tab.ViewModeChanged += (mode, size) => RememberFolderView(tab, mode, size);
        tab.ShellFocusEntered += (_, _) => OnSecondaryShellFocusEntered();
        // Alt/Ctrl + 方向键作用于副窗格自己的历史或焦点窗格，由统一映射分发；
        // 绝不能走 CycleTabBy——副窗格不在标签体系里。
        tab.ShortcutRequested += HandleShellDirectionShortcut;
        // Ctrl+T/W/F/L… 是窗口级动作，与主窗格共用同一入口。
        tab.ShellShortcutRequested += HandleShellShortcut;
        // 副窗格的选中变化同样要刷状态栏与文件按钮（焦点在副窗格时）。
        tab.SelectionStateChanged += (_, _) =>
        {
            if (_secondaryHasFocus)
            {
                SyncSelectionButtonsAndStatusBar();
            }
        };
        try
        {
            tab.Materialize();
        }
        catch (Exception ex)
        {
            // 副窗格创建失败只影响辅助窗格本身：回退单栏，不拖垮主窗格。
            // Materialize 半途失败时可能已建出 COM 对象/宿主，统一走
            // Dispose 释放（内部对 null 成员安全）。
            AppStorage.Log($"Second pane materialization failed: {ex}");
            tab.Dispose();
            _secondary = null;
            return;
        }
        if (tab.Host is { } host)
        {
            // 副窗格不在 _tabs 里，ActivateTab 的显隐循环管不到它，直接可见。
            host.Visibility = Visibility.Visible;
            SplitRightPane.Children.Add(host);
        }
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(tab.StartInitialNavigation));
    }

    /// <summary>
    /// 主窗格 host 在 ViewContainer 与 SplitLeftPane 之间换父级。
    /// Contains 判断让重复调用幂等：未物化的标签没有 host，等
    /// EnsureTabMaterialized 时按 PrimaryHostContainer 落位即可。
    /// </summary>
    private void MoveActiveHost(bool intoSplit)
    {
        if (_active?.Host is not { } host) return;
        if (intoSplit)
        {
            if (SplitLeftPane.Children.Contains(host)) return;
            ViewContainer.Children.Remove(host);
            SplitLeftPane.Children.Add(host);
        }
        else
        {
            if (ViewContainer.Children.Contains(host)) return;
            SplitLeftPane.Children.Remove(host);
            ViewContainer.Children.Add(host);
        }
    }

    /// <summary>
    /// 把标签宿主从任何可能的容器里摘除。双栏切换只移动 _active 的宿主，
    /// 其余后台标签的宿主可能还留在 ViewContainer，关闭时两边都要清。
    /// </summary>
    private void DetachTabHost(BrowserTab tab)
    {
        if (tab.Host is not { } host) return;
        ViewContainer.Children.Remove(host);
        SplitLeftPane.Children.Remove(host);
    }

    private void ApplySecondPaneWidth(double ratio)
    {
        var clamped = DualPaneLogic.ClampWidthRatio(ratio);
        SplitLeftColumn.Width = new GridLength(1 - clamped, GridUnitType.Star);
        SplitRightColumn.Width = new GridLength(clamped, GridUnitType.Star);
    }

    private void SplitPaneSplitter_DragCompleted(
        object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var total = SplitLeftPane.ActualWidth + SplitRightPane.ActualWidth;
        if (total <= 0 || !double.IsFinite(total)) return;
        AppSettings.Current.SecondPaneWidthRatio =
            DualPaneLogic.ClampWidthRatio(SplitRightPane.ActualWidth / total);
        AppStorage.SaveSettings(AppSettings.Current);
    }

    private void SaveSecondPanePath()
    {
        if (_secondary is not { } tab) return;
        var path = tab.CurrentPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        AppSettings.Current.SecondPanePath = path;
        AppStorage.SaveSettings(AppSettings.Current);
    }

    // WM_SETFOCUS 信号（BrowserTab.ShellSubclassProc）：主窗格拿到焦点就
    // 清副窗格标记，反之亦然。两个方向都要先判当前状态再动作，避免
    // 互相触发时的无谓状态栏刷新。
    private void OnPrimaryShellFocusEntered()
    {
        if (!_secondaryHasFocus) return;
        _secondaryHasFocus = false;
        OnFocusedPaneChanged();
    }

    private void OnSecondaryShellFocusEntered()
    {
        if (_secondaryHasFocus) return;
        _secondaryHasFocus = true;
        OnFocusedPaneChanged();
    }

    private void OnFocusedPaneChanged()
    {
        NewFolderButton.IsEnabled = CanModifyFocusedFolder();
        UpdatePasteButton();
        SyncSelectionButtonsAndStatusBar();
    }

    private void SyncSecondaryNavigationBar()
    {
        if (_secondary is not { } tab) return;
        var log = tab.Browser?.NavigationLog;
        SecondaryPathText.Text = ShellDisplayName(
            tab.CurrentPath, tab.CurrentLocation?.Name ?? tab.Title);
        SecondaryBackButton.IsEnabled =
            tab.Browser is not null && (log?.CanNavigateBackward ?? false);
        SecondaryForwardButton.IsEnabled =
            tab.Browser is not null && (log?.CanNavigateForward ?? false);
        if (_secondaryHasFocus)
        {
            NewFolderButton.IsEnabled = CanModifyFocusedFolder();
            UpdatePasteButton();
            SyncSelectionButtons();
        }
    }

    private void SecondaryBack_Click(object sender, RoutedEventArgs e)
    {
        _secondary?.NavigateHistory(NavigationLogDirection.Backward);
        _secondary?.FocusShellView();
    }

    private void SecondaryForward_Click(object sender, RoutedEventArgs e)
    {
        _secondary?.NavigateHistory(NavigationLogDirection.Forward);
        _secondary?.FocusShellView();
    }

    private void SecondaryUp_Click(object sender, RoutedEventArgs e)
    {
        if (_secondary?.CurrentLocation?.Parent is { } parent)
        {
            _secondary.NavigateToObject(parent);
        }
        _secondary?.FocusShellView();
    }

    private void SecondaryRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_secondary is { } tab)
        {
            RefreshTab(tab, tab.CurrentLocation);
            tab.FocusShellView();
        }
    }

    // 窄栏不做面包屑：整条路径栏单击进入编辑，Enter 提交 / Escape 取消，
    // 不弹自动补全（主地址栏的能力，副窗格不接 Ctrl+L）。
    private void SecondaryPathText_Click(object sender, MouseButtonEventArgs e)
        => BeginSecondaryPathEdit();

    private void BeginSecondaryPathEdit()
    {
        if (_secondary is null) return;
        // 编辑框里放原始 parsing name（含 shell GUID），提交时原样导航。
        SecondaryPathBox.Text = _secondary.CurrentPath;
        SecondaryPathArea.Visibility = Visibility.Collapsed;
        SecondaryPathBox.Visibility = Visibility.Visible;
        SecondaryPathBox.Focus();
        SecondaryPathBox.SelectAll();
    }

    private void EndSecondaryPathEdit()
    {
        SecondaryPathBox.Visibility = Visibility.Collapsed;
        SecondaryPathArea.Visibility = Visibility.Visible;
    }

    private void SecondaryPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateSecondary(SecondaryPathBox.Text.Trim());
            EndSecondaryPathEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndSecondaryPathEdit();
            e.Handled = true;
        }
    }

    private void SecondaryPathBox_LostFocus(object sender, RoutedEventArgs e)
        => EndSecondaryPathEdit();

    private async void NavigateSecondary(string path)
    {
        if (_secondary is not { } tab || string.IsNullOrWhiteSpace(path)) return;
        try
        {
            await tab.NavigateToAsync(path);
        }
        catch (Exception ex)
        {
            if (!_isClosing)
            {
                MessageBox.Show(this, ex.Message, "Navigate failed");
            }
        }
    }

    private void SyncNavigationBar()
    {
        // A background navigation can finish while the address editor is open;
        // do not let that programmatic Text assignment re-open suggestions.
        CancelBreadcrumbInteraction();
        _isAddressEditing = false;
        var tab = _active;
        var log = tab?.Browser?.NavigationLog;
        var location = tab?.CurrentLocation;
        var parsing = tab?.CurrentPath ?? string.Empty;
        // Virtual shell folders (This PC, Network) have no file path; their
        // parsing name is a GUID. Show the friendly name instead, and keep the
        // GUID in Tag so Copy/Edit can still navigate to the real location.
        AddressBox.Text = ShellDisplayName(parsing, location?.Name ?? tab?.Title);
        _addressDisplayText = AddressBox.Text;
        AddressBox.Tag = parsing;
        UpdateBreadcrumbs(parsing, location?.Name ?? tab?.Title);
        BackButton.IsEnabled =
            tab?.Browser is not null &&
            (log?.CanNavigateBackward ?? false);
        ForwardButton.IsEnabled =
            tab?.Browser is not null &&
            (log?.CanNavigateForward ?? false);
        NewFolderButton.IsEnabled = CanModifyFocusedFolder();
        UpdatePasteButton();
        SyncSelectionButtons();
    }

    private ShellSelectionSnapshot CaptureFocusedSelectionSnapshot()
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser)
        {
            return ShellSelectionSnapshot.Empty;
        }
        try
        {
            return ShellViewQuery.GetSelectionSnapshot(browser);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return ShellSelectionSnapshot.Empty;
        }
    }

    private void SyncSelectionButtons()
    {
        var snapshot = CaptureFocusedSelectionSnapshot();
        ApplySelectionButtons(snapshot);
    }

    private void SyncSelectionButtonsAndStatusBar()
    {
        var snapshot = CaptureFocusedSelectionSnapshot();
        ApplySelectionButtons(snapshot);
        ApplyStatusBarSnapshot(snapshot);
    }

    private void ApplySelectionButtons(ShellSelectionSnapshot snapshot)
    {
        var hasCompleted = FocusedTab is { HasCompletedNavigation: true };
        RenameButton.IsEnabled = hasCompleted && snapshot.CanRenameSingleItem;
        var hasSelection = snapshot.HasAnyFileSystemItem;
        CutButton.IsEnabled = hasSelection;
        CopyButton.IsEnabled = hasSelection;
        DeleteButton.IsEnabled = hasSelection;
        var focusedFolder = FocusedFolderPath();
        // 属性按钮在没有选中项时要保留可用：PropertiesButton_Click 里有一条
        // "无选中项则显示当前文件夹属性" 的兜底分支，只按选中项禁用会把它
        // 从工具栏彻底切断。
        PropertiesButton.IsEnabled = hasSelection || focusedFolder is not null;
        // 终端按钮只取决于当前目录能否解析，与选中项无关。
        TerminalButton.IsEnabled = focusedFolder is not null;
    }

    /// <summary>
    /// Rename needs exactly one real file-system item selected; synced on
    /// navigation and selection changes.
    /// </summary>
    private void UpdateRenameButton()
    {
        var snapshot = CaptureFocusedSelectionSnapshot();
        RenameButton.IsEnabled = FocusedTab is { HasCompletedNavigation: true } && snapshot.CanRenameSingleItem;
    }

    private void UpdateBreadcrumbs(string parsingPath, string? shellName = null)
    {
        var displayText = ShellDisplayName(parsingPath, shellName);
        // 路径变化即重置折叠状态：新路径一律按当前可用宽度重算显示项。
        _breadcrumbSegments = BuildBreadcrumbs(parsingPath, displayText, shellName);
        _lastBreadcrumbPlan = null;
        ApplyBreadcrumbDisplay();
        ShowBreadcrumb(shouldEdit: false);
    }

    // Friendly label for a shell location. Drive paths pass through unchanged;
    // virtual folders fall back to the known Chinese names, then to the shell
    // item's own display name.
    private static string ShellDisplayName(string parsingPath, string? shellName)
    {
        if (string.IsNullOrEmpty(parsingPath)) return string.Empty;
        if (parsingPath.Length >= 2 && char.IsLetter(parsingPath[0]) && parsingPath[1] == ':')
            return parsingPath;
        if (ShellFallbackNames.TryGetValue(parsingPath, out var known)) return known;
        return string.IsNullOrWhiteSpace(shellName) ? parsingPath : shellName!;
    }

    // Shell GUIDs whose display name cannot be resolved through ShellObject.Name
    // reliably; show fixed Chinese labels so the breadcrumb never shows a raw GUID.
    private static readonly Dictionary<string, string> ShellFallbackNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"] = "此电脑",
            ["::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"] = "网络",
            ["::{031E4825-7B94-4DC3-B131-E946B44C8DD5}"] = "库",
            ["::{645FF040-5081-101B-9F08-00AA002F954E}"] = "回收站",
        };

    private static List<BreadcrumbSegment> BuildBreadcrumbs(
        string parsingPath,
        string displayText,
        string? shellName = null)
    {
        var result = new List<BreadcrumbSegment>();
        if (string.IsNullOrEmpty(parsingPath))
        {
            return result;
        }

        // Shell locations like "::{20D04FE0-...}" (This PC) are not drivable
        // paths; resolve their display name once and show them as a single
        // breadcrumb segment.
        // "::{20D04FE0-...}" also has ':' at index 1, so check for a real
        // drive prefix instead of testing that single character.
        var isDrivePath = parsingPath.Length >= 2
                          && char.IsLetter(parsingPath[0])
                          && parsingPath[1] == ':';
        // UNC shares are filesystem paths too, but resolving their display
        // name through the shell hits the network; build the segments from
        // the path text instead.
        var isUncPath = parsingPath.StartsWith(@"\\", StringComparison.Ordinal);
        if (!isDrivePath && !isUncPath)
        {
            var label = "Shell 位置";
            if (ShellFallbackNames.TryGetValue(parsingPath, out var known))
            {
                label = known;
            }
            else if (!string.IsNullOrWhiteSpace(shellName))
            {
                label = shellName!;
            }
            else if (ResolveCachedShellName(parsingPath) is { Length: > 0 } resolvedName)
            {
                label = resolvedName;
            }
            result.Add(new BreadcrumbSegment(parsingPath, label, 0, displayText.Length));
            return result;
        }

        var segments = parsingPath.Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var accumulated = isUncPath ? @"\\" : string.Empty;
        var searchStart = isUncPath ? 2 : 0;
        foreach (var segment in segments)
        {
            if (isUncPath)
            {
                accumulated = accumulated.EndsWith(@"\", StringComparison.Ordinal)
                    ? accumulated + segment
                    : accumulated + Path.DirectorySeparatorChar + segment;
                var start = Math.Min(searchStart, displayText.Length);
                var length = Math.Min(segment.Length, displayText.Length - start);
                result.Add(new BreadcrumbSegment(accumulated, segment, start, length));
                searchStart = start + length + 1;
                continue;
            }

            accumulated = accumulated.Length == 0
                ? segment
                : accumulated + Path.DirectorySeparatorChar + segment;
            var label = segment;
            int textStart;
            int textLength;
            if (accumulated.Length == 2)
            {
                // Root like "C:" -> show as "C:\"
                label = segment + Path.DirectorySeparatorChar;
                textStart = 0;
                // "C:" (no trailing separator) is shorter than the "C:\" label.
                textLength = Math.Min(label.Length, displayText.Length);
                searchStart = textStart + textLength;
            }
            else
            {
                textStart = Math.Min(searchStart, displayText.Length);
                textLength = Math.Min(segment.Length, displayText.Length - textStart);
                searchStart = textStart + textLength + 1;
            }
            result.Add(new BreadcrumbSegment(accumulated, label, textStart, textLength));
        }
        return result;
    }

    // ---------- 面包屑折叠显示 ----------

    // 按当前可用宽度重建面包屑显示项：宽度充足全显示，不足时从中间折叠成
    // 「…」（盘符与当前文件夹保留）。折叠算法在 BreadcrumbCollapse.Plan，
    // 这里只负责用 FormattedText 实测宽度并喂给纯函数。
    private void ApplyBreadcrumbDisplay()
    {
        var segments = _breadcrumbSegments;
        if (segments.Count == 0)
        {
            BreadcrumbItems.ItemsSource = null;
            _lastBreadcrumbPlan = null;
            return;
        }
        // BreadcrumbBar 的 Padding 已给 AddressTail 预留 70px（AddressBox 的
        // Padding.Right=72 与其总宽一致），再留 4px 余量。
        var available = BreadcrumbBar.ActualWidth
                        - BreadcrumbBar.Padding.Left - BreadcrumbBar.Padding.Right - 4;
        if (available <= 0 || segments.Count < 3)
        {
            BreadcrumbItems.ItemsSource = BreadcrumbCollapse.BuildDisplayItems(
                segments, BreadcrumbCollapsePlan.None);
            _lastBreadcrumbPlan = BreadcrumbCollapsePlan.None;
            return;
        }

        // 每项渲染宽度 = 段间 › + Margin(6,0,6,0) + 标签 + 段 Border 左右 Padding。
        var chevronWidth = MeasureBreadcrumbTextWidth("›", 13) + 12;
        var widths = new double[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            widths[i] = MeasureBreadcrumbTextWidth(segments[i].Label) + chevronWidth + 6;
        }
        var ellipsisWidth = MeasureBreadcrumbTextWidth("…") + chevronWidth + 6;
        var plan = BreadcrumbCollapse.Plan(widths, available, ellipsisWidth);
        if (_lastBreadcrumbPlan is not null && plan == _lastBreadcrumbPlan)
        {
            return; // resize 中跨过阈值才重建，避免每个 tick 都重新生成容器
        }
        _lastBreadcrumbPlan = plan;
        BreadcrumbItems.ItemsSource = BreadcrumbCollapse.BuildDisplayItems(segments, plan);
    }

    private double MeasureBreadcrumbTextWidth(string text, double? fontSize = null)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var typeface = new Typeface(
            BreadcrumbItems.FontFamily,
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fontSize ?? BreadcrumbItems.FontSize,
            System.Windows.Media.Brushes.Black, // 宽度测量与颜色无关，占位画刷即可
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return formatted.Width;
    }

    private void ShowBreadcrumb(bool shouldEdit)
    {
        if (shouldEdit)
        {
            EnterAddressEdit();
        }
        else
        {
            ExitAddressEdit();
        }
    }

    private void EnterAddressEdit(
        BreadcrumbSegment? segment = null,
        bool showSuggestions = true,
        bool preserveAllOnDoubleClick = false)
    {
        CancelBreadcrumbInteraction();
        // Escaping an edit leaves its text behind in the hidden TextBox; a new
        // edit must start from the location actually displayed in the bar.
        if (!_isAddressEditing && _addressDisplayText.Length > 0)
        {
            AddressBox.Text = _addressDisplayText;
        }
        _isAddressEditing = true;
        _addressEditEnteredAt = DateTime.UtcNow;
        _addressOpenedByBreadcrumbClick = preserveAllOnDoubleClick;
        BreadcrumbBar.Visibility = Visibility.Collapsed;
        AddressBox.Visibility = Visibility.Visible;

        // Focus and selection must wait for layout; doing it while the TextBox
        // is still becoming visible lets the click that opened it reset the
        // selection.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_isAddressEditing || !IsLoaded) return;
            AddressBox.Focus();
            if (segment is { TextLength: > 0 })
            {
                var start = Math.Clamp(segment.TextStart, 0, AddressBox.Text.Length);
                var length = Math.Clamp(segment.TextLength, 0, AddressBox.Text.Length - start);
                AddressBox.Select(start, length);
            }
            else
            {
                AddressBox.SelectAll();
            }
            if (showSuggestions) QueueAddressSuggestions(immediate: true);
        }));
    }

    private void ExitAddressEdit()
    {
        CancelBreadcrumbInteraction();
        _isAddressEditing = false;
        _addressOpenedByBreadcrumbClick = false;
        BreadcrumbBar.Visibility = Visibility.Visible;
        AddressBox.Visibility = Visibility.Collapsed;
        CloseAddressSuggestions();
    }

    private void BreadcrumbBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Single-click anywhere in the breadcrumb's empty area switches to the
        // editable text box; segment clicks stop propagation themselves.
        EnterAddressEdit(showSuggestions: true, preserveAllOnDoubleClick: true);
        e.Handled = true;
    }

    private void BreadcrumbPart_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BreadcrumbSegment segment }) return;

        var now = DateTime.UtcNow;
        var isDoubleClick = ReferenceEquals(segment, _lastBreadcrumbClickSegment)
                            && (now - _lastBreadcrumbClickAt).TotalMilliseconds <= 250;
        CancelBreadcrumbInteraction();

        if (isDoubleClick)
        {
            // The second click cancels the pending navigation and opens the
            // editor with only this path segment selected.
            EnterAddressEdit(segment, showSuggestions: false);
        }
        else
        {
            _lastBreadcrumbClickSegment = segment;
            _lastBreadcrumbClickAt = now;
            _pendingBreadcrumbSegment = segment;
            _pendingBreadcrumbTab = _active;
            _breadcrumbNavTimer.Start();
        }
        e.Handled = true;
    }

    private void NavigatePendingBreadcrumb()
    {
        _breadcrumbNavTimer.Stop();
        var segment = _pendingBreadcrumbSegment;
        var tab = _pendingBreadcrumbTab;
        _pendingBreadcrumbSegment = null;
        _pendingBreadcrumbTab = null;
        _lastBreadcrumbClickSegment = null;
        _lastBreadcrumbClickAt = default;

        if (segment is null || tab is null || !ReferenceEquals(tab, _active)) return;
        NavigateActive(segment.Path);
    }

    private void CancelBreadcrumbInteraction()
    {
        _breadcrumbNavTimer.Stop();
        _pendingBreadcrumbSegment = null;
        _pendingBreadcrumbTab = null;
        _lastBreadcrumbClickSegment = null;
        _lastBreadcrumbClickAt = default;
    }

    // ---------- 面包屑「…」与段间 › 菜单 ----------

    // 「…」段：左键弹出被隐藏层级的菜单；右键由 ContextMenu 默认行为打开。
    private void BreadcrumbEllipsis_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BreadcrumbEllipsis ellipsis } target)
        {
            return;
        }
        e.Handled = true;
        CancelBreadcrumbInteraction();
        if (ellipsis.HiddenSegments.Count == 0 || target.ContextMenu is not { } menu) return;
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // 「…」菜单项：跳到被隐藏的那一层。
    private void HiddenBreadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not MenuItem { DataContext: BreadcrumbSegment segment }) return;
        e.Handled = true;
        CancelBreadcrumbInteraction();
        NavigateActive(segment.Path);
    }

    // 段间 ›：点击才枚举左侧段的同级文件夹（懒加载，绝不在 BuildBreadcrumbs
    // 里枚举）。枚举在 Task.Run 后台线程（架构规则），无权限/慢盘时菜单显示
    // 「无法读取」，异常不落到 UI。
    private async void BreadcrumbChevron_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            e.Handled = true;
            return;
        }
        // 「…」段前的 › 同样吞掉事件，避免落到空白处的编辑态。
        if (target.DataContext is not BreadcrumbSegment segment)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        CancelBreadcrumbInteraction();
        var parent = BreadcrumbCollapse.SiblingMenuParent(segment.Path);
        if (parent is null) return; // 盘符段（首段）之前没有父层：› 保持装饰性

        SiblingFolderListing listing;
        try
        {
            listing = await Task.Run(() => BreadcrumbCollapse.EnumerateSiblingFolders(parent));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            listing = SiblingFolderListing.FailedListing;
        }
        // await 期间路径可能已变：段实例不再挂在面包屑上就丢弃结果。
        if (!ReferenceEquals(target.DataContext, segment) || !target.IsLoaded || _isClosing) return;
        OpenSiblingMenu(target, segment, listing);
    }

    private void OpenSiblingMenu(
        FrameworkElement target,
        BreadcrumbSegment segment,
        SiblingFolderListing listing)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontSize = 11, // 子项继承，正常项/加粗项/禁用提示项统一 11px
        };
        if (listing.Failed)
        {
            menu.Items.Add(new MenuItem { Header = "无法读取", IsEnabled = false });
        }
        else if (listing.Folders.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "（没有同级文件夹）", IsEnabled = false });
        }
        else
        {
            // 超大目录截断，菜单无界会把 UI 卡在布局上。
            const int MaxSiblingMenuItems = 200;
            var currentPath = segment.Path;
            var shown = 0;
            foreach (var folder in listing.Folders)
            {
                if (shown >= MaxSiblingMenuItems) break;
                shown++;
                var item = new MenuItem { Header = folder.Name, ToolTip = folder.Path, Tag = folder.Path };
                if (BreadcrumbCollapse.IsSameFolder(folder.Path, currentPath))
                {
                    item.FontWeight = FontWeights.Bold; // 当前段加粗（Arke 口径）
                }
                item.Click += SiblingFolderMenu_Click;
                menu.Items.Add(item);
            }
            if (listing.Folders.Count > shown)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = $"… 共 {listing.Folders.Count} 个文件夹",
                    IsEnabled = false,
                });
            }
        }
        menu.IsOpen = true;
    }

    private void SiblingFolderMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path }) return;
        e.Handled = true;
        CancelBreadcrumbInteraction();
        NavigateActive(path);
    }

    private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A new click anywhere invalidates a title-bar drag armed by a press
        // whose release we never saw (e.g. the pointer left the title bar).
        _isTitleBarDragArmed = false;

        // A click anywhere outside the address bar cancels a pending segment
        // navigation before its 250ms window expires.
        if (_pendingBreadcrumbSegment is not null && !BreadcrumbBar.IsMouseOver)
        {
            CancelBreadcrumbInteraction();
        }
    }

    private void AddressBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking the breadcrumb's empty area opens the editor with
        // everything selected; the second click lands in the TextBox and would
        // otherwise replace that selection with a single word.
        if (!_isAddressEditing || !_addressOpenedByBreadcrumbClick) return;
        if ((DateTime.UtcNow - _addressEditEnteredAt).TotalMilliseconds > 300) return;
        AddressBox.SelectAll();
        e.Handled = true;
    }

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        // Prefer the raw parsing name so pasting still resolves virtual folders.
        var path = AddressBox.Tag as string ?? _active?.CurrentPath;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            Clipboard.SetText(path);
            CopyPathButton.ToolTip = $"已复制：{path}";
            // Same confirmation pattern as the toolbar: restore after a beat so
            // hovering later does not keep claiming a copy just happened.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CopyPathButton.ToolTip = "复制当前路径";
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Copy failed");
        }
        // 复制路径之后焦点停在地址栏尾部的小按钮上，不归还的话视图里的
        // Ctrl+C/X/V 要再点一次文件列表才恢复。
        FocusActiveShellView();
    }

    private void EditAddress_Click(object sender, RoutedEventArgs e) => ShowBreadcrumb(shouldEdit: true);

    private async void NavigateActive(string path)
    {
        if (_active is not { } tab) return;
        CloseAddressSuggestions();
        try
        {
            if (!tab.IsMaterialized)
            {
                tab.NavigateTo(path);
                ShowTabLoadingOverlay(tab);
                _ = Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => EnsureTabMaterialized(tab)));
                return;
            }
            await tab.NavigateToAsync(path);
        }
        catch (Exception ex)
        {
            if (!_isClosing)
            {
                MessageBox.Show(this, ex.Message, "Navigate failed");
            }
        }
    }

    // ---------- session ----------

    private void RestoreSession()
    {
        var session = AppStorage.LoadSession();
        _recentlyClosed.Clear();
        if (session is { } loadedSession)
        {
            // The file is newest-first; keep that order so ReopenClosedTab
            // takes the most recently closed one after a restart.
            _recentlyClosed.AddRange(loadedSession.RecentlyClosed
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Take(RecentlyClosedLimit));
        }

        var paths = session?.Tabs ?? new List<string>();
        // First run: take the tab set from 360 Folder if it has one.
        if (paths.Count == 0) paths = Import360.ImportSessionPaths();

        if (paths.Count == 0)
        {
            AddTab(AppSettings.Current.NewTabPath);
            return;
        }

        // Tabs stay metadata-only until first activation, so the window can
        // render without building shell HWNDs for every restored tab.
        // Titles and pinned flags are parallel to paths; older session files
        // have neither, and empty/missing entries fall back to the path name.
        var titles = session?.Titles;
        var pinnedFlags = session?.Pinned;
        var created = new List<BrowserTab>(paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(paths[i])) continue;
            var title = titles is not null && i < titles.Count ? titles[i] : null;
            var tab = CreateTab(paths[i], title);
            if (pinnedFlags is not null && i < pinnedFlags.Count) tab.IsPinned = pinnedFlags[i];
            created.Add(tab);
        }

        if (created.Count == 0)
        {
            AddTab(AppSettings.Current.NewTabPath);
            return;
        }

        var savedActive = session?.ActiveIndex ?? -1;
        var active = savedActive >= 0 && savedActive < created.Count ? created[savedActive] : created[0];
        ActivateTab(active);
    }

    private SessionData BuildSessionData()
    {
        var paths = new List<string>();
        var titles = new List<string>();
        var pinned = new List<bool>();
        var activeIndex = 0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var path = _tabs[i].SessionPath;
            if (string.IsNullOrEmpty(path)) continue;
            if (ReferenceEquals(_tabs[i], _active)) activeIndex = paths.Count;
            paths.Add(path);
            titles.Add(_tabs[i].SessionTitle);
            pinned.Add(_tabs[i].IsPinned);
        }

        return new SessionData
        {
            Tabs = paths,
            ActiveIndex = activeIndex,
            Pinned = pinned,
            Titles = titles,
        };
    }

    private void RememberClosedPath(string path)
    {
        _recentlyClosed.RemoveAll(p =>
            string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentlyClosed.Insert(0, path);
        if (_recentlyClosed.Count > RecentlyClosedLimit)
        {
            _recentlyClosed.RemoveRange(
                RecentlyClosedLimit, _recentlyClosed.Count - RecentlyClosedLimit);
        }
        MarkSessionDirty();
    }

    private void MarkSessionDirty() => _sessionSaveTimer?.Start();

    private void StopSessionSaveTimer() => _sessionSaveTimer?.Stop();

    private void SaveCurrentSession(bool synchronous = false)
    {
        StopSessionSaveTimer();
        var data = BuildSessionData();
        data.RecentlyClosed = new List<string>(_recentlyClosed);
        if (synchronous)
        {
            // A queued write may still be in flight; let it land first so the
            // final payload is the newest one on disk.
            AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));
            AppStorage.SaveSession(data);
        }
        else
        {
            AppStorage.SaveSessionAsync(data);
        }
    }

    private void FlushSessionBeforeClose()
    {
        if (_skipDataSaveOnExit) return;
        SaveSessionBeforeExit();
    }

    private void SaveSessionBeforeExit()
    {
        StopSessionSaveTimer();
        if (_historySaveTimer.IsEnabled)
        {
            // SaveCurrentSession waits for every queued write, including this
            // one, so the last navigation still lands before the process exits.
            FlushRecentLocations();
        }
        FlushFolderViewSave();
        SaveCurrentSession(synchronous: true);
    }

    /// <summary>
    /// 退出/崩溃前把 600ms 防抖里挂着的最后一次视图变更落盘。否则切完视图
    /// 立刻关窗口时，这次选择永远写不进 settings.json。
    /// </summary>
    private void FlushFolderViewSave()
    {
        if (_folderViewSaveTimer is not { IsEnabled: true }) return;
        _folderViewSaveTimer.Stop();
        AppStorage.SaveSettings(AppSettings.Current);
    }

    /// <summary>
    /// Called from the global UI-exception handler before the recovery dialog.
    /// A crash may leave the tab collection half-updated, so failures here are
    /// logged and never allowed to replace the original exception.
    /// </summary>
    public void FlushSessionForCrash()
    {
        if (_skipDataSaveOnExit) return;
        _skipDataSaveOnExit = true;
        try
        {
            SaveSessionBeforeExit();
        }
        catch (Exception ex)
        {
            AppStorage.LogCrash("Failed to flush session before crash", ex);
        }
    }

    /// <summary>
    /// Called after restored data has been written and before the app restarts.
    /// The normal close path would otherwise overwrite session.json and
    /// settings.json with the pre-restore in-memory state.
    /// </summary>
    public void PrepareForDataRestore()
    {
        _skipDataSaveOnExit = true;
        StopSessionSaveTimer();
        _historySaveTimer.Stop();
        AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));
    }

    /// <summary>The user cancelled or the restore failed; resume normal saves.</summary>
    public void ResumeDataSavingAfterRestoreCancel()
    {
        _skipDataSaveOnExit = false;
        MarkSessionDirty();
    }

    private void ReopenClosedTab()
    {
        if (_recentlyClosed.Count == 0) return;

        var path = _recentlyClosed[0];
        _recentlyClosed.RemoveAt(0);
        AddTab(path);
        MarkSessionDirty();
    }

    // ---------- bookmarks ----------

    private void LoadBookmarks()
    {
        foreach (var b in AppStorage.LoadBookmarks()) _bookmarks.Add(b);

        if (_bookmarks.Count == 0 && Import360.Has360Data)
        {
            var imported = Import360.ImportBookmarks();
            if (imported.Count > 0)
            {
                foreach (var b in imported) _bookmarks.Add(b);
                AppStorage.SaveBookmarks(_bookmarks);
            }
        }
    }

    private void AddBookmarkFromPath(string path)
    {
        var normalized = path.TrimEnd(Path.DirectorySeparatorChar);
        if (_bookmarks.Any(b =>
                string.Equals(b.Path.TrimEnd(Path.DirectorySeparatorChar), normalized,
                    StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        var name = Path.GetFileName(normalized);
        if (string.IsNullOrEmpty(name)) name = path;
        _bookmarks.Add(new Bookmark { Name = name, Path = path, IsFolder = Directory.Exists(path) });
        AppStorage.SaveBookmarks(_bookmarks);
    }

    private void BookmarkBar_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Link
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void BookmarkBar_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files) AddBookmarkFromPath(f);
        }
    }

    private void Bookmark_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Bookmark bookmark }) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            _dragBookmark = bookmark;
            _dragStart = e.GetPosition(this);
            _isDraggingBookmark = false;
            Mouse.Capture(BookmarkStrip);
        }

        if (e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers == ModifierKeys.Control)
        {
            AddTab(bookmark.Path);
            e.Handled = true;
        }
    }

    private void BookmarkStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragBookmark is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this).X - _dragStart.X;
        if (!_isDraggingBookmark)
        {
            if (Math.Abs(delta) < SystemParameters.MinimumHorizontalDragDistance) return;
            _isDraggingBookmark = true;
        }

        var from = _bookmarks.IndexOf(_dragBookmark);
        if (from < 0) return;
        var bookmarkWidth = 100d;
        if (BookmarkStrip.ItemContainerGenerator.ContainerFromItem(_dragBookmark) is FrameworkElement container)
            bookmarkWidth = Math.Max(30, container.ActualWidth + 2);
        var target = from + (int)Math.Floor(delta / bookmarkWidth);
        target = Math.Max(0, Math.Min(_bookmarks.Count - 1, target));
        if (target == from) return;

        _bookmarks.Move(from, target);
        _dragStart = e.GetPosition(this);
    }

    private void BookmarkStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragBookmark is null) return;
        var wasDragging = _isDraggingBookmark;
        var bookmark = _dragBookmark;
        _dragBookmark = null;
        _isDraggingBookmark = false;
        BookmarkStrip.ReleaseMouseCapture();
        if (wasDragging)
        {
            AppStorage.SaveBookmarks(_bookmarks);
        }
        else
        {
            NavigateActive(bookmark.Path);
        }
    }

    private static Bookmark? MenuBookmark(object sender)
        => (sender as FrameworkElement)?.DataContext as Bookmark;

    private void BookmarkOpen_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is { } b) NavigateActive(b.Path);
    }

    private void BookmarkOpenNewTab_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is { } b) AddTab(b.Path);
    }

    private void BookmarkOpenContaining_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is not { } b) return;
        var directory = Directory.Exists(b.Path) ? b.Path : Path.GetDirectoryName(b.Path);
        if (!string.IsNullOrEmpty(directory)) NavigateActive(directory);
    }

    private void BookmarkRename_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is not { } b) return;
        _renameTarget = b;
        RenameBox.Text = b.Name;
        // The toolbar file rename switches the popup to Bottom placement on
        // the button; reset so the bookmark rename still follows the mouse.
        RenamePopup.PlacementTarget = null;
        RenamePopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse;
        RenamePopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            RenameBox.Focus();
            RenameBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void BookmarkDelete_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is not { } b) return;
        _bookmarks.Remove(b);
        AppStorage.SaveBookmarks(_bookmarks);
    }

    private void RenameOk_Click(object sender, RoutedEventArgs e) => CommitRename();

    private void RenameCancel_Click(object sender, RoutedEventArgs e)
    {
        RenamePopup.IsOpen = false;
        _renameTarget = null;
        _shellRenameTarget = null;
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitRename();
        else if (e.Key == Key.Escape)
        {
            RenamePopup.IsOpen = false;
            _renameTarget = null;
            _shellRenameTarget = null;
        }
    }

    private void CommitRename()
    {
        var name = RenameBox.Text.Trim();
        if (_shellRenameTarget is { } shellPath && name.Length > 0)
        {
            if (!string.Equals(name, Path.GetFileName(shellPath), StringComparison.Ordinal))
            {
                RunShellOperation(() => ShellFileOperations.Rename(shellPath, name),
                    "重命名失败");
                RefreshFocused();
            }
        }
        else if (_renameTarget is { } b && name.Length > 0)
        {
            b.Name = name;
            AppStorage.SaveBookmarks(_bookmarks);
            // Force the item template to re-read Name.
            var index = _bookmarks.IndexOf(b);
            _bookmarks[index] = b;
        }
        var wasShellRename = _shellRenameTarget is not null;
        RenamePopup.IsOpen = false;
        _renameTarget = null;
        _shellRenameTarget = null;
        if (wasShellRename) FocusFocusedShellView();
    }

    // ---------- command handlers ----------

    private void NewTab_Click(object sender, RoutedEventArgs e) => AddTab(AppSettings.Current.NewTabPath);

    // ---------- file commands ----------

    private string? CurrentFolderPath() => FolderPathOf(_active);

    /// <summary>
    /// 焦点窗格版的当前目录：粘贴/属性/终端等按焦点分发的入口用它；
    /// 新建文件夹、搜索范围等未列入焦点分发的入口继续走 CurrentFolderPath。
    /// </summary>
    private string? FocusedFolderPath() => FolderPathOf(FocusedTab);

    private static string? FolderPathOf(BrowserTab? tab)
    {
        // Directory.Exists on an offline UNC share or a disconnected mapped
        // drive blocks for the network timeout. Trust the loaded shell view
        // instead; if the folder vanished, the file command reports the error.
        if (tab is not { HasCompletedNavigation: true }) return null;
        var path = tab.CurrentPath;
        if (string.IsNullOrWhiteSpace(path) ||
            path.StartsWith("::", StringComparison.Ordinal))
        {
            return null;
        }
        return path;
    }

    private bool CanModifyFocusedFolder() => FocusedFolderPath() is not null;

    // 重名探测是同步 IO：网络盘或离线 UNC 上每次 Exists 都可能等网络超时，
    // 所以放进后台线程。守卫保证连点时只有一个探测在跑，不会并发建重名目录。
    private bool _newFolderInProgress;

    private async void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var targetTab = FocusedTab;
        var folder = FolderPathOf(targetTab);
        if (targetTab is null || folder is null || _newFolderInProgress) return;
        _newFolderInProgress = true;
        NewFolderButton.IsEnabled = false;
        try
        {
            await Task.Run(() => NewFolderProbe.CreateNewFolder(folder));
            // The folder now exists; autocomplete must not keep serving the
            // listing it cached a moment before the creation.
            DirectoryListingCache.Invalidate(folder);
            if (!_isClosing)
            {
                RefreshTab(targetTab, targetTab.CurrentLocation);
            }
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "无法新建文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "无法新建文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _newFolderInProgress = false;
            NewFolderButton.IsEnabled = CanModifyFocusedFolder();
            FocusFocusedShellView();
        }
    }

    /// <summary>
    /// 把键盘焦点还给当前标签的原生 shell 视图。工具栏按钮被点过之后焦点
    /// 落在 WPF 按钮上，Ctrl+C/X/V 等按键既进不了 shell 视图也没有 WPF
    /// 控件去处理，表现为"快捷键哑掉"；只做文件操作的按钮处理完必须归还。
    /// </summary>
    private void FocusActiveShellView() => _active?.FocusShellView();

    /// <summary>
    /// 焦点归还给操作目标窗格的 shell 视图。单栏时与 FocusActiveShellView
    /// 等价；双栏下文件操作按钮作用于 FocusedTab，焦点也必须还给它，
    /// 否则副窗格里点完工具栏，Ctrl+C/X/V 会落到主窗格上。
    /// </summary>
    private void FocusFocusedShellView() => FocusedTab?.FocusShellView();

    private void CutButton_Click(object sender, RoutedEventArgs e)
    {
        SetFileClipboard(cut: true);
        FocusFocusedShellView();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        SetFileClipboard(cut: false);
        FocusFocusedShellView();
    }

    private void SetFileClipboard(bool cut)
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser) return;
        var paths = new System.Collections.Specialized.StringCollection();
        try
        {
            foreach (var path in ShellViewQuery.GetSelectedFileSystemPaths(browser))
            {
                paths.Add(path);
            }
        }
        catch (COMException)
        {
            return;
        }
        if (paths.Count == 0) return;

        var data = new System.Windows.DataObject();
        data.SetFileDropList(paths);
        data.SetData("Preferred DropEffect", new MemoryStream(
            BitConverter.GetBytes(cut ? 2 : 5)));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            UpdatePasteButton();
        }
        catch (ExternalException)
        {
            // Another process owns the clipboard; no partial file operation happened.
        }
    }

    private void UpdatePasteButton()
    {
        // 粘贴目标是焦点窗格的目录；单栏时 FocusedTab 即 _active。
        PasteButton.IsEnabled = FocusedFolderPath() is not null && ClipboardHasFiles();
    }

    private static bool ClipboardHasFiles()
    {
        // GetClipboardSequenceNumber is a cheap query; it returns 0 when the
        // clipboard is unavailable, in which case the result must not be cached.
        var sequence = GetClipboardSequenceNumber();
        if (sequence != 0 && sequence == _lastClipboardSequence)
        {
            return _lastClipboardHasFiles;
        }
        try
        {
            var hasFiles = Clipboard.ContainsFileDropList();
            if (sequence != 0)
            {
                _lastClipboardSequence = sequence;
                _lastClipboardHasFiles = hasFiles;
            }
            return hasFiles;
        }
        catch (ExternalException)
        {
            // Clipboard is momentarily locked by another process; leave the
            // cache untouched so the next check retries.
            return false;
        }
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = FocusedFolderPath();
        if (folder is null || !ClipboardHasFiles()) return;
        var sources = ClipboardFilePaths();
        if (sources.Count == 0) return;
        var isCut = ClipboardIsCut();
        // 剪切状态下把文件"移动回它原本所在的目录"是无意义操作，资源管理器
        // 对此同样不做任何事。只剔除这一个，不能让它在多选粘贴里连带跳过
        // 其它文件——那种"粘贴后什么都没发生"正是本次要修的手感问题。
        if (isCut)
        {
            sources.RemoveAll(source =>
                ShellFileOperations.IsSamePath(Path.GetDirectoryName(source), folder));
            if (sources.Count == 0) return;
        }
        RunShellOperation(isCut
                ? () => ShellFileOperations.Move(sources, folder)
                : () => ShellFileOperations.Copy(sources, folder),
            "粘贴失败");
        RefreshFocused();
        FocusFocusedShellView();
    }

    /// <summary>
    /// 剪贴板里是否带着"剪切"标记。SetFileClipboard 写入 Preferred
    /// DropEffect 时区分了复制/剪切，粘贴端必须读回同一个值，否则剪切永远
    /// 退化成复制、源文件不会被删除。读不到或出错时按复制处理——这是保守
    /// 方向：宁可不删源文件，也不能误删。
    /// </summary>
    private static bool ClipboardIsCut()
    {
        try
        {
            var data = Clipboard.GetDataObject()?.GetData("Preferred DropEffect");
            if (data is MemoryStream stream)
            {
                stream.Seek(0, SeekOrigin.Begin);
                Span<byte> buffer = stackalloc byte[4];
                if (stream.Read(buffer) < buffer.Length) return false;
                return ShellFileOperations.IsCutDropEffect(BitConverter.ToInt32(buffer));
            }
            if (data is byte[] bytes && bytes.Length >= 4)
            {
                // OLE 反序列化可能把流还原成字节数组，语义相同。
                return ShellFileOperations.IsCutDropEffect(BitConverter.ToInt32(bytes, 0));
            }
            return false;
        }
        catch (Exception ex) when (ex is ExternalException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static List<string> ClipboardFilePaths()
    {
        var result = new List<string>();
        try
        {
            foreach (var entry in Clipboard.GetFileDropList())
            {
                if (entry is { Length: > 0 } path) result.Add(path);
            }
        }
        catch (ExternalException)
        {
            // Clipboard was taken by another process between the two reads.
        }
        return result;
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var sources = SelectedShellPaths();
        if (sources.Count == 0) return;
        RunShellOperation(() => ShellFileOperations.DeleteToRecycleBin(sources),
            "删除失败");
        RefreshFocused();
        FocusFocusedShellView();
    }

    private void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        // Multi-selection rename is ambiguous (pattern rename is a separate
        // feature); restrict the toolbar entry to exactly one item, matching
        // what the properties button does.
        var sources = SelectedShellPaths();
        if (sources.Count != 1) return;
        var target = sources[0];
        var originalName = Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar));
        _shellRenameTarget = target;
        RenameBox.Text = originalName;
        RenamePopup.PlacementTarget = RenameButton;
        RenamePopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        RenamePopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            RenameBox.Focus();
            // Select the stem without the extension, like Explorer does on F2.
            var withoutExtension = Path.GetFileNameWithoutExtension(originalName);
            RenameBox.Select(0, withoutExtension.Length);
        }), DispatcherPriority.Input);
    }

    /// <summary>
    /// Target path while the toolbar rename popup is open. Non-null also
    /// routes CommitRename to the shell item rename instead of the bookmark
    /// rename that shares the same popup.
    /// </summary>
    private string? _shellRenameTarget;

    /// <summary>
    /// 只判断"有没有至少一个可根路径的选中项"，命中即返回。比
    /// SelectedShellPaths 少一次完整遍历和 List 分配：这个判断挂在选择变化
    /// 的合并回调上，Ctrl+A 上万项时不能每次都构建完整 List（思路同
    /// NOTES.md 2026-10-31 的 Selection 性能修复）。
    /// </summary>
    private bool HasAnySelectedShellPath()
        => CaptureFocusedSelectionSnapshot().HasAnyFileSystemItem;

    /// <summary>
    /// 剪切/复制/删除/属性按钮的统一禁用态：没有选中项时点了也只会静默
    /// 无反应，不如直接禁用给用户可见反馈。刷新走导航同步和选择变化的
    /// 合并回调；导航中途 COM 查询可能抛 COMException，内部已处理。
    /// 选中项按焦点窗格判定（FocusedTab），双栏下文件操作跟着焦点走。
    /// </summary>
    private void UpdateFileCommandButtons() => SyncSelectionButtons();

    private List<string> SelectedShellPaths()
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser) return new List<string>();
        try
        {
            return ShellViewQuery.GetSelectedFileSystemPaths(browser);
        }
        catch (COMException)
        {
            // The shell view is between item collections during navigation.
            return new List<string>();
        }
    }

    private void RefreshActive()
    {
        if (_active is { } tab)
        {
            RefreshTab(tab, tab.CurrentLocation);
        }
    }

    /// <summary>焦点窗格版的刷新：粘贴/删除等按焦点分发的操作完成后刷它。</summary>
    private void RefreshFocused()
    {
        if (FocusedTab is { } tab)
        {
            RefreshTab(tab, tab.CurrentLocation);
        }
    }

    private void RunShellOperation(Action operation, string failureTitle)
    {
        try
        {
            operation();
            // 缓存失效已下沉到 ShellFileOperations 本体（写操作成功后统一做），
            // 这里不再重复调用——扩展中心那些直接调本类的路径也能覆盖到。
        }
        catch (OperationCanceledException)
        {
            // The user dismissed an overwrite prompt; nothing to report.
        }
        catch (Exception ex) when (ex is COMException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, failureTitle,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        // 操作完成后选中项可能已不存在（删除/移动走完），按钮可用性统一
        // 刷一次，保证不残留"可点但无反应"的状态。
        UpdateFileCommandButtons();
    }

    /// <summary>
    /// 双栏互拷：把焦点窗格选中的文件系统项复制/移动到另一窗格的当前目录。
    /// 只处理真实文件系统路径；虚拟位置（此电脑、控制面板）没有可写目标。
    /// </summary>
    private void TransferFocusedSelectionToOtherPane(bool move)
    {
        if (_secondary is not { } secondary || FocusedTab is not { } source) return;
        var target = ReferenceEquals(source, secondary) ? _active : secondary;
        if (target is null) return;
        var destination = FolderPathOf(target);
        if (destination is null) return;

        // 已经在目标目录里的项不参与：复制会多出"副本"，移动是空操作。
        var sources = PaneTransferLogic.SourcesOutside(destination, SelectedShellPaths());
        if (sources.Count == 0) return;

        RunShellOperation(
            () =>
            {
                if (move) ShellFileOperations.Move(sources, destination);
                else ShellFileOperations.Copy(sources, destination);
            },
            move ? "移动到另一窗格失败" : "复制到另一窗格失败");

        RefreshTab(target, target.CurrentLocation);
        if (move) RefreshFocused();
        FocusFocusedShellView();
    }

    private void QuickLookMenuItem_Click(object sender, RoutedEventArgs e)
        => ShowQuickLookForFocusedSelection();

    private void CopyToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e)
        => TransferFocusedSelectionToOtherPane(move: false);

    private void MoveToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e)
        => TransferFocusedSelectionToOtherPane(move: true);

    private QuickLookWindow? _quickLookWindow;

    /// <summary>
    /// 快速预览只处理单选的真实文件系统项；多选或虚拟项直接不响应，
    /// 避免预览了一个用户没预期的对象。
    /// </summary>
    private void ShowQuickLookForFocusedSelection(bool showHint = false)
    {
        if (!AppSettings.Current.IsExtensionEnabled("quick-look")) return;

        var paths = SelectedShellPaths();
        if (paths.Count != 1)
        {
            if (showHint) ShowStatusHint("请先在文件列表中选中单个文件再预览。");
            return;
        }

        if (_quickLookWindow is { IsVisible: true })
        {
            _quickLookWindow.Close();
            return;
        }

        var window = new QuickLookWindow(paths[0]) { Owner = this };
        _quickLookWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quickLookWindow, window)) _quickLookWindow = null;
            // 主窗口正在关闭时，shell 视图可能已经 Dispose；此时不要再归还焦点。
            if (!_isClosing) FocusFocusedShellView();
        };
        window.Show();
        window.Activate();
    }

    // ---------- 跨标签页拖放 ----------

    // 标签项左右各 8px 是负边距造型的重叠/留白区（见标签模板 TabRoot 的
    // Margin="-8,6,-8,0"），命中区按可见标签体计算：左右各收缩 8px。
    private const double TabHitInset = 8;

    // 拖放会话内只解析一次的源信息：DragOver 随每次鼠标移动回调，
    // 反复读 data object 是纯浪费。
    private bool _tabDropHasFiles;
    private string? _tabDropSourceDir;

    /// <summary>
    /// shell 视图自己发起的拖放 WPF 完全看不到，唯一接入点是窗口 HWND 上的
    /// OLE drop target。这个注册位被 WPF 自己占着（书签栏 AllowDrop 依赖它，
    /// 也不能抢），所以直接给 TabBar 开 AllowDrop：OLE 从光标下的窗口沿父链
    /// 向上找第一个注册目标——悬停在 shell 视图上时命中的是 shell 自己注册的
    /// 子窗口目标，只有悬停在标签栏这类纯 WPF 区域时才轮到 WPF 注册的窗口级
    /// 目标并路由到 TabBar，两边互不打架。
    /// </summary>
    private void TabBar_DragEnter(object sender, DragEventArgs e)
    {
        // 源目录取第一个拖拽文件的所在目录，用于"拖回自己"的早退判断。
        try
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            _tabDropHasFiles = files is { Length: > 0 };
            _tabDropSourceDir = _tabDropHasFiles ? Path.GetDirectoryName(files![0]) : null;
        }
        catch
        {
            // data object 读取失败按非文件拖放处理，不能把异常抛回 OLE 循环。
            _tabDropHasFiles = false;
            _tabDropSourceDir = null;
        }
        UpdateTabDropHover(e);
    }

    private void TabBar_DragOver(object sender, DragEventArgs e) => UpdateTabDropHover(e);

    private void TabBar_DragLeave(object sender, DragEventArgs e) => ClearTabDropHints();

    private void TabBar_Drop(object sender, DragEventArgs e)
    {
        var index = FindTabDropIndex(e.GetPosition(TabStrip));
        ClearTabDropHints();
        if (index < 0 || index >= _tabs.Count) return;
        var target = _tabs[index];
        if (!TabDropLogic.IsDroppableTarget(target.CurrentPath)) return;
        string[] paths;
        try
        {
            paths = e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
        }
        catch
        {
            return;
        }
        if (paths.Length == 0) return;
        var copy = TabDropLogic.DropEffectFor(
            e.KeyStates.HasFlag(DragDropKeyStates.ControlKey),
            e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) == TabDropLogic.DropEffectCopy;
        e.Effects = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Handled = true;
        var source = FocusedTab;
        var captured = paths.ToList();
        // Drop 回调仍在 OLE 拖放循环内：文件操作可能弹覆盖确认框、耗时较长，
        // 一律延后到 Dispatcher 执行，模态等待会把整个拖放流程卡死。
        Dispatcher.InvokeAsync(() => ExecuteTabDrop(captured, source, index, copy));
    }

    /// <summary>
    /// 拖放悬停：命中标签时设置提示文字并回送移动/复制效果；未命中、非文件
    /// 拖拽、拖回源目录或目标是虚拟文件夹时一律 None 且不高亮。悬停只高亮，
    /// 不切换标签。Ctrl 按下/松开时 OLE 持续回调 DragOver，提示随之实时切换。
    /// </summary>
    private void UpdateTabDropHover(DragEventArgs e)
    {
        if (!_tabDropHasFiles)
        {
            ClearTabDropHints();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var index = FindTabDropIndex(e.GetPosition(TabStrip));
        var tab = index >= 0 && index < _tabs.Count ? _tabs[index] : null;
        if (tab is null
            || !TabDropLogic.IsDroppableTarget(tab.CurrentPath)
            || ShellFileOperations.IsSamePath(tab.CurrentPath, _tabDropSourceDir))
        {
            ClearTabDropHints();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var ctrl = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        e.Effects = TabDropLogic.DropEffectFor(ctrl, e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey))
                == TabDropLogic.DropEffectCopy
            ? DragDropEffects.Copy
            : DragDropEffects.Move;
        e.Handled = true;
        SetTabDropHint(index, ctrl ? $"复制到 {tab.Title}" : $"移动到 {tab.Title}");
        ClearOtherTabHints(index);
    }

    /// <summary>
    /// 把拖放点换算成标签索引。矩形取自 ItemContainerGenerator 并收缩掉
    /// 负边距溢出的 8px，让命中区对齐可见标签体。
    /// </summary>
    private int FindTabDropIndex(Point p)
    {
        try
        {
            var rects = new List<Rect>(_tabs.Count);
            for (var i = 0; i < _tabs.Count; i++)
            {
                if (TabStrip.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container)
                {
                    var bounds = container.TransformToAncestor(TabStrip)
                        .TransformBounds(new Rect(container.RenderSize));
                    rects.Add(new Rect(
                        bounds.X + TabHitInset,
                        bounds.Y,
                        Math.Max(0, bounds.Width - 2 * TabHitInset),
                        bounds.Height));
                }
                else
                {
                    // 容器还没生成的标签（极端布局时机）当作不可命中。
                    rects.Add(Rect.Empty);
                }
            }
            return TabDropLogic.HitTestTabIndex(rects, p);
        }
        catch
        {
            // 布局未就绪时宁可视为未命中，也不能把异常抛回 OLE 拖放循环。
            return -1;
        }
    }

    private void SetTabDropHint(int index, string? hint)
    {
        if ((uint)index >= (uint)_tabs.Count) return;
        var tab = _tabs[index];
        if (tab.DropTargetHint == hint) return;
        tab.DropTargetHint = hint;
    }

    /// <summary>清掉指定标签以外的所有悬停提示：跨标签移动时旧提示要立刻熄灭。</summary>
    private void ClearOtherTabHints(int exceptIndex)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (i != exceptIndex) SetTabDropHint(i, null);
        }
    }

    private void ClearTabDropHints()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            SetTabDropHint(i, null);
        }
    }

    /// <summary>
    /// 执行跨标签拖放的实际文件操作（在 Dispatcher 上运行）。已在目标目录
    /// 里的文件剔除：把文件"移动回它所在目录"是无意义操作，资源管理器同样
    /// 忽略，但不能让这批文件连累同拖的其它文件。
    /// </summary>
    private void ExecuteTabDrop(List<string> paths, BrowserTab? sourceTab, int targetIndex, bool copy)
    {
        if ((uint)targetIndex >= (uint)_tabs.Count) return;
        var target = _tabs[targetIndex];
        var dest = target.CurrentPath;
        if (!TabDropLogic.IsDroppableTarget(dest)) return;
        var pending = paths
            .Where(p => !ShellFileOperations.IsSamePath(Path.GetDirectoryName(p), dest))
            .ToList();
        if (pending.Count == 0) return;
        RunShellOperation(
            copy ? () => ShellFileOperations.Copy(pending, dest)
                 : () => ShellFileOperations.Move(pending, dest),
            copy ? "复制失败" : "移动失败");
        // 刷新源与目标两个视图：源按拖起时的焦点窗格记录（副窗格不在 _tabs，
        // FocusedTab 照样拿得到），目标按命中的标签；沿用 RefreshActive 的
        // "重新导航当前位置"做法而不是 Navigate。
        if (sourceTab is { CurrentLocation: { } sourceLocation })
        {
            RefreshTab(sourceTab, sourceLocation);
        }
        if (target.CurrentLocation is { } targetLocation)
        {
            RefreshTab(target, targetLocation);
        }
    }

    private void PropertiesButton_Click(object sender, RoutedEventArgs e)
    {
        if (FocusedTab is not { } tab) return;
        try
        {
            if (tab.Browser is { } browser
                && ShellViewQuery.TryGetSingleSelectedParsingName(browser, out var singleParsing)
                && !string.IsNullOrWhiteSpace(singleParsing))
            {
                ShowShellProperties(singleParsing);
            }
            else if (FocusedFolderPath() is { } folder)
            {
                ShowShellProperties(folder);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, "无法打开属性",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        FocusFocusedShellView();
    }

    private void ShowShellProperties(string path)
    {
        // SEE_MASK_INVOKEIDLIST is required for shell verbs that need a PIDL,
        // and "properties" is one of them; without it ShellExecuteEx returns
        // success but no dialog appears.
        const int SEE_MASK_INVOKEIDLIST = 0x0000000C;
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf<ShellExecuteInfo>(),
            Mask = SEE_MASK_INVOKEIDLIST,
            Verb = "properties",
            File = path,
            Show = 5,
        };
        if (!ShellExecuteEx(ref info))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public int Mask;
        public IntPtr Hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Verb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Parameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Directory;
        public int Show;
        public IntPtr HInstApp;
        public IntPtr IdList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public IntPtr HkeyClass;
        public int HotKey;
        public IntPtr Icon;
        public IntPtr Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    // ---------- native Explorer takeover ----------

    private void OnExplorerWindowCaptured(int hwnd, string path)
    {
        if (!AppSettings.Current.CaptureExplorer || _isClosing) return;

        // The service already hid the external window; here we only need to
        // add/reuse a tab and close it. Marshalled to the UI thread.
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                OpenPathInNewTab(path);
                ExplorerCaptureService.CloseWindow(hwnd);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Capture {path} failed: {ex.Message}");
                // Give the window back if the tab could not be opened.
                _ = ShowWindow(new IntPtr(hwnd), 5 /* SW_SHOW */);
            }
        });
    }

    // Win32 helpers for the takeover flow: hide then close the external window.
    private const int SW_HIDE = 0;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

    private void ApplyCaptureExplorerSetting()
    {
        if (AppSettings.Current.CaptureExplorer)
        {
            _captureService.Start();
        }
        else
        {
            _captureService.Stop();
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var theme = AppSettings.Current.Theme;
        var nativeCommandBar = AppSettings.Current.ShowNativeCommandBar;
        var previewPane = AppSettings.Current.ShowPreviewPane;
        var window = new SettingsWindow { Owner = this };
        window.ShowDialog();
        ApplyCaptureExplorerSetting();
        if (!string.Equals(AppSettings.Current.Theme, theme, StringComparison.Ordinal))
        {
            foreach (var tab in AllTabs())
            {
                tab.ApplyShellTheme();
            }
        }
        if (AppSettings.Current.ShowNativeCommandBar != nativeCommandBar)
        {
            foreach (var tab in AllTabs())
            {
                tab.ApplyNativeCommandBarVisibility(AppSettings.Current.ShowNativeCommandBar);
            }
        }
        if (AppSettings.Current.ShowPreviewPane != previewPane)
        {
            _isApplyingAppearanceSettings = true;
            try
            {
                ShowPreviewPaneMenuItem.IsChecked = AppSettings.Current.ShowPreviewPane;
            }
            finally
            {
                _isApplyingAppearanceSettings = false;
            }
            foreach (var tab in AllTabs())
            {
                tab.ApplyPreviewPaneVisibility(AppSettings.Current.ShowPreviewPane);
            }
        }
    }

    private void ToolbarMenuButton_Click(object sender, RoutedEventArgs e)
    {
        SyncToolbarMenuState();
        ToolbarMenu.PlacementTarget = ToolbarMenuButton;
        ToolbarMenu.IsOpen = true;
    }

    // ---------- 扩展开关中心 / 动态工具栏 ----------

    private readonly Dictionary<string, ExtensionHostWindow> _extensionWindows =
        new(StringComparer.Ordinal);
    private readonly List<Button> _extensionToolbarButtons = new();
    private int _visibleExtensionCount;
    private bool _isSyncingExtensionRows;

    private void InitializeExtensionUi()
    {
        RebuildExtensionToolbar();
        RefreshExtensionSwitchRows();
        SyncToolbarMenuState();
        // 开关中心用 StaysOpen=False，点击外部（含 Win32 文件列表）由 WPF 自动收起。
        Loaded += (_, _) =>
        {
            RebuildExtensionToolbar();
            SyncToolbarMenuState();
        };
    }

    private void ExtensionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ExtensionSwitchPopup.IsOpen)
        {
            ExtensionSwitchPopup.IsOpen = false;
            return;
        }
        RefreshExtensionSwitchRows();
        ExtensionSwitchPopup.IsOpen = true;
    }

    private void RefreshExtensionSwitchRows()
    {
        _isSyncingExtensionRows = true;
        try
        {
            var features = ExtensionsRegistry.Snapshot();
            ExtensionSwitchList.ItemsSource = features
                .Select(feature => new ExtensionSwitchRow(
                    feature, AppSettings.Current.IsExtensionEnabled(feature.Id)))
                .ToList();
            ExtensionEnabledCountText.Text =
                $"已启用 {ExtensionSettingsLogic.EnabledCount(AppSettings.Current.Extensions)} / {features.Count}";
        }
        finally
        {
            _isSyncingExtensionRows = false;
        }
    }

    private void ExtensionToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingExtensionRows) return;
        if (sender is not Wpf.Ui.Controls.ToggleSwitch toggle
            || toggle.DataContext is not ExtensionSwitchRow row)
        {
            return;
        }
        SetExtensionEnabled(row.Feature, toggle.IsChecked == true);
    }

    private void ExtensionOpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ExtensionSwitchRow row }) return;
        ExtensionSwitchPopup.IsOpen = false;
        LaunchExtension(row.Feature);
    }

    /// <summary>拨动开关：先落盘，再跑生命周期，最后刷新工具栏与计数。</summary>
    private void SetExtensionEnabled(ExtensionFeature feature, bool enabled)
    {
        ExtensionSettingsLogic.SetEnabled(
            AppSettings.Current.Extensions, feature.Id, enabled);
        AppStorage.SaveSettings(AppSettings.Current);
        ApplyExtensionLifecycle(feature, enabled);
        RebuildExtensionToolbar();
        RefreshExtensionSwitchRows();
        SyncToolbarMenuState();
    }

    private void ApplyExtensionLifecycle(ExtensionFeature feature, bool enabled)
    {
        if (feature.Id == "droppoint")
        {
            var dropPoints = (System.Windows.Application.Current as App)?.DropPoints;
            if (enabled) dropPoints?.Start(this);
            else dropPoints?.ApplySettings();
            return;
        }

        if (feature.Id == "quick-look" && !enabled && _quickLookWindow is { } preview)
        {
            preview.Close();
        }

        if (!enabled && _extensionWindows.Remove(feature.Id, out var host))
        {
            host.Close();
        }
    }

    /// <summary>仅开关/排序变化时重建按钮；SizeChanged 只切 Visibility。</summary>
    private void RebuildExtensionToolbar()
    {
        var features = ExtensionSettingsLogic.VisibleFeatures(
            ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions);
        _extensionToolbarButtons.Clear();
        ExtensionToolbarPanel.Children.Clear();

        var style = (Style)FindResource("FileTabs.CommandButton");
        foreach (var feature in features)
        {
            var button = new Button
            {
                Style = style,
                ToolTip = feature.Title,
                Tag = feature,
                Content = new LucideIcon { Kind = feature.Icon, Width = 14, Height = 14 },
            };
            System.Windows.Automation.AutomationProperties.SetName(button, feature.Title);
            // 稳定的 AutomationId，便于 UI 自动化与辅助技术定位动态按钮。
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                button, "Extension_" + feature.Id);
            button.Click += ExtensionToolbarButton_Click;
            ExtensionToolbarPanel.Children.Add(button);
            _extensionToolbarButtons.Add(button);
        }

        UpdateExtensionToolbarLayout();
    }

    private void UpdateExtensionToolbarLayout()
    {
        var enabledCount = _extensionToolbarButtons.Count;
        if (enabledCount == 0)
        {
            _visibleExtensionCount = 0;
            ExtensionToolbarSeparator.Visibility = Visibility.Collapsed;
            ExtensionOverflowButton.Visibility = Visibility.Collapsed;
            return;
        }

        // 右侧固定按钮优先占用宽度；扩展区只能吃剩下的部分。
        double fixedRight = 0;
        foreach (var child in RightCommandPanel.Children)
        {
            if (ReferenceEquals(child, ExtensionToolbarPanel)
                || ReferenceEquals(child, ExtensionOverflowButton)
                || ReferenceEquals(child, ExtensionToolbarSeparator))
            {
                continue;
            }
            if (child is FrameworkElement element) fixedRight += element.ActualWidth;
        }

        var available = CommandBarGrid.ActualWidth
                        - LeftCommandPanel.ActualWidth
                        - fixedRight
                        - 24;
        var visible = ExtensionToolbarLayout.ComputeVisibleCount(available, enabledCount);
        _visibleExtensionCount = visible;

        for (var index = 0; index < _extensionToolbarButtons.Count; index++)
        {
            _extensionToolbarButtons[index].Visibility =
                index < visible ? Visibility.Visible : Visibility.Collapsed;
        }
        ExtensionOverflowButton.Visibility =
            ExtensionToolbarLayout.NeedsOverflow(visible, enabledCount)
                ? Visibility.Visible
                : Visibility.Collapsed;
        ExtensionToolbarSeparator.Visibility = Visibility.Visible;
    }

    private void ExtensionToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ExtensionFeature feature })
        {
            LaunchExtension(feature);
        }
    }

    private void ExtensionOverflowButton_Click(object sender, RoutedEventArgs e)
    {
        var features = ExtensionSettingsLogic.VisibleFeatures(
            ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions);
        var menu = new ContextMenu
        {
            PlacementTarget = ExtensionOverflowButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        for (var index = _visibleExtensionCount; index < features.Count; index++)
        {
            var feature = features[index];
            // 溢出菜单项带上与工具栏一致的矢量图标，窄窗口下也能一眼认出功能。
            var item = new MenuItem
            {
                Header = feature.Title,
                Tag = feature,
                Icon = new LucideIcon { Kind = feature.Icon, Width = 14, Height = 14 },
            };
            item.Click += (_, _) =>
            {
                if (item.Tag is ExtensionFeature target) LaunchExtension(target);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new System.Windows.Controls.Separator());
        var manage = new MenuItem { Header = "管理扩展…" };
        manage.Click += (_, _) =>
        {
            RefreshExtensionSwitchRows();
            ExtensionSwitchPopup.IsOpen = true;
        };
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    /// <summary>统一调度：Window 走单实例宿主，DropPoint / QuickLook 走专属窗口。</summary>
    private void LaunchExtension(ExtensionFeature feature)
    {
        if (!AppSettings.Current.IsExtensionEnabled(feature.Id)) return;

        switch (feature.Presentation)
        {
            case ExtensionPresentation.Window:
                OpenExtensionWindow(feature);
                break;
            case ExtensionPresentation.Custom when feature.Id == "droppoint":
                (System.Windows.Application.Current as App)?.DropPoints.ShowPadForMainWindow();
                break;
            case ExtensionPresentation.Custom when feature.Id == "quick-look":
                ShowQuickLookForFocusedSelection(showHint: true);
                break;
        }
    }

    private void OpenExtensionWindow(ExtensionFeature feature)
    {
        if (_extensionWindows.TryGetValue(feature.Id, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            return;
        }

        var host = new ExtensionHostWindow(feature, BuildExtensionsContext())
        {
            Owner = this,
        };
        host.OpenPathRequested += (_, path) => OpenPathInNewTab(path);
        host.RefreshRequested += (_, _) =>
        {
            if (FocusedTab is { } tab) RefreshTab(tab, tab.CurrentLocation);
        };
        host.Closed += (_, _) =>
        {
            if (_extensionWindows.TryGetValue(feature.Id, out var tracked)
                && ReferenceEquals(tracked, host))
            {
                _extensionWindows.Remove(feature.Id);
            }
        };
        _extensionWindows[feature.Id] = host;
        host.Show();
    }

    /// <summary>
    /// 扩展中心打开时的一次性快照。Selection COM 读取可能因视图销毁
    /// 抛异常；此时把选中项当作空，目录仍可用。
    /// </summary>
    private ExtensionsContext BuildExtensionsContext()
    {
        var selectedPaths = new List<string>();
        // 双栏时扩展必须作用于获得焦点的窗格，而不是“当前激活标签”。
        if (FocusedTab?.Browser is { } browser)
        {
            try
            {
                selectedPaths.AddRange(ShellViewQuery.GetSelectedFileSystemPaths(browser));
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                AppStorage.Log($"Extensions selection snapshot failed: {ex.Message}");
            }
        }

        return new ExtensionsContext
        {
            CurrentFolder = FocusedFolderPath(),
            SelectedPaths = selectedPaths,
        };
    }

    private void SyncToolbarMenuState()
    {
        ReopenClosedTabMenuItem.IsEnabled = _recentlyClosed.Count > 0;
        OpenTerminalMenuItem.IsEnabled = _active?.CurrentLocation is not null;
        QuickLookMenuItem.Visibility = AppSettings.Current.IsExtensionEnabled("quick-look")
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private DispatcherTimer? _statusHintTimer;

    /// <summary>2 秒后自动消失的轻提示，不打断操作也不弹模态框。</summary>
    private void ShowStatusHint(string message)
    {
        SyncHintText.Text = message;
        SyncHintText.Visibility = Visibility.Visible;
        _statusHintTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_statusHintTimer, timer)) SyncHintText.Visibility = Visibility.Collapsed;
        };
        _statusHintTimer = timer;
        timer.Start();
    }

    private void ReopenClosedTab_Click(object sender, RoutedEventArgs e) => ReopenClosedTab();

    private void ShowBookmarkBar_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isApplyingAppearanceSettings) return;
        var visible = ShowBookmarkBarMenuItem.IsChecked;
        BookmarkBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        AppSettings.Current.ShowBookmarkBar = visible;
        AppStorage.SaveSettings(AppSettings.Current);
    }

    private void ShowNativeSidebar_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isApplyingAppearanceSettings) return;
        var visible = ShowNativeSidebarMenuItem.IsChecked;
        AppSettings.Current.ShowNativeSidebar = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyNativeSidebarVisibility(visible);
    }

    private void ShowNativeCommandBar_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isApplyingAppearanceSettings) return;
        var visible = ShowNativeCommandBarMenuItem.IsChecked;
        AppSettings.Current.ShowNativeCommandBar = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyNativeCommandBarVisibility(visible);
    }

    // ---------- view mode / details pane ----------

    private void ViewModeButton_Click(object sender, RoutedEventArgs e)
    {
        SyncViewMenuChecks();
        ViewMenu.PlacementTarget = ViewModeButton;
        ViewMenu.IsOpen = true;
    }

    private void ViewMenu_Opened(object sender, RoutedEventArgs e) => SyncViewMenuChecks();

    private void ViewModeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        // 视图模式按焦点窗格分发：双栏下点菜单改的是焦点所在那一栏。
        if (FocusedTab is null || sender is not MenuItem { Tag: string tag }) return;
        var mode = tag switch
        {
            "Details" => ExplorerBrowserViewMode.Details,
            "List" => ExplorerBrowserViewMode.List,
            "SmallIcon" => ExplorerBrowserViewMode.SmallIcon,
            "Icon" => ExplorerBrowserViewMode.Icon,
            "LargeIcon" or "ExtraLargeIcon" => ExplorerBrowserViewMode.Thumbnail,
            "Tile" => ExplorerBrowserViewMode.Tile,
            "Content" => ExplorerBrowserViewMode.Content,
            _ => ExplorerBrowserViewMode.Auto,
        };
        var thumbnailSize = tag switch
        {
            "LargeIcon" => 96,
            "ExtraLargeIcon" => 256,
            _ => (int?)null,
        };
        FocusedTab.SetViewMode(mode, thumbnailSize);
        SyncViewMenuChecks();
        // 菜单项点击后焦点在 WPF 菜单上，文件视图收不到快捷键；归还焦点。
        FocusFocusedShellView();
    }

    // The shell owns the real view state and may cluster two modes under one
    // radio choice, so a best-effort match is all the check marks can show.
    private void SyncViewMenuChecks()
    {
        var current = FocusedTab?.Browser is { IsHandleCreated: true } browser
            ? browser.ContentOptions.ViewMode
            : ExplorerBrowserViewMode.Auto;
        var thumbnailSize = 0;
        if (FocusedTab?.Browser is { IsHandleCreated: true } activeBrowser)
        {
            try
            {
                thumbnailSize = activeBrowser.ContentOptions.ThumbnailSize;
            }
            catch (COMException)
            {
                // The shell can be between views while navigating.
            }
        }
        var isThumbnailView = current is ExplorerBrowserViewMode.Thumbnail
            or ExplorerBrowserViewMode.ThumbStrip;
        foreach (var item in ViewMenu.Items.OfType<MenuItem>())
        {
            if (item.Tag is not string tag) continue;
            item.IsChecked = tag switch
            {
                "Details" => current == ExplorerBrowserViewMode.Details,
                "List" => current == ExplorerBrowserViewMode.List,
                "SmallIcon" => current == ExplorerBrowserViewMode.SmallIcon,
                "Icon" => current == ExplorerBrowserViewMode.Icon,
                "LargeIcon" => isThumbnailView && thumbnailSize < 160,
                "ExtraLargeIcon" => isThumbnailView && thumbnailSize >= 160,
                "Tile" => current == ExplorerBrowserViewMode.Tile,
                "Content" => current == ExplorerBrowserViewMode.Content,
                _ => false,
            };
        }
    }

    // ---------- 按文件夹记住视图 ----------

    private bool _applyingFolderView;
    private DispatcherTimer? _folderViewSaveTimer;

    private void RememberFolderView(BrowserTab tab, ExplorerBrowserViewMode mode, int? thumbnailSize)
    {
        if (_applyingFolderView) return;
        var path = tab.CurrentPath;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("::", StringComparison.Ordinal)) return;
        var tag = FolderViewMemory.TagFor(mode, thumbnailSize);
        if (tag is null) return;

        FolderViewMemory.Upsert(
            AppSettings.Current.FolderViews, path, tag, DateTime.Now);
        ScheduleFolderViewSave();
    }

    private void ScheduleFolderViewSave()
    {
        _folderViewSaveTimer ??= CreateFolderViewSaveTimer();
        _folderViewSaveTimer.Stop();
        _folderViewSaveTimer.Start();
    }

    private DispatcherTimer CreateFolderViewSaveTimer()
    {
        // Ctrl+滚轮会连续切视图，逐次写 settings.json 是浪费；600ms 合并成一次。
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            AppStorage.SaveSettings(AppSettings.Current);
        };
        return timer;
    }

    private void ApplySavedFolderView(BrowserTab tab)
    {
        _applyingFolderView = true;
        try
        {
            var path = tab.CurrentPath;
            var entry = AppSettings.Current.FolderViews.FirstOrDefault(item =>
                string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
            if (entry is null || FolderViewMemory.ModeFor(entry.Tag) is not { } mode)
            {
                // 没有记忆就让 shell 用自己的文件夹模板，别把上一个文件夹的
                // 视图强制搬过来。
                tab.ClearForcedViewMode();
                return;
            }
            tab.SetViewMode(mode, FolderViewMemory.ThumbnailSizeFor(entry.Tag));
        }
        finally
        {
            _applyingFolderView = false;
        }
    }

    private void ShowDetailsPane_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isApplyingAppearanceSettings) return;
        var visible = ShowDetailsPaneMenuItem.IsChecked;
        AppSettings.Current.ShowDetailsPane = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyDetailsPaneVisibility(visible);
        UpdateStatusBar();
    }

    private void ShowPreviewPane_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _isApplyingAppearanceSettings) return;
        var visible = ShowPreviewPaneMenuItem.IsChecked;
        AppSettings.Current.ShowPreviewPane = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyPreviewPaneVisibility(visible);
    }

    // ---------- status bar ----------

    /// <summary>
    /// Show the shell-selection summary bar. Returns the folder's total item
    /// count when the all-folder branch displayed the bar (Items.Count was
    /// enumerated anyway), otherwise null — the caller can reuse the count
    /// for the inline item counter without a second enumeration.
    /// </summary>
    private int? UpdateStatusBar()
        => ApplyStatusBarSnapshot(CaptureFocusedSelectionSnapshot());

    private int? ApplyStatusBarSnapshot(ShellSelectionSnapshot snapshot)
    {
        // 状态栏跟随焦点窗格：双栏下选中摘要显示的是焦点所在那一栏的选中项。
        if (snapshot.SelectedCount == 0 || !snapshot.AllFolders)
        {
            HideStatusBar();
            return null;
        }
        StatusBarContent.Opacity = 1;
        StatusBarContent.IsHitTestVisible = true;
        StatusText.Text = $"已选择 {snapshot.SelectedCount} 个项目";
        StatusHintText.Text = $"{snapshot.TotalItemCount} 个项目 · 含 {snapshot.SelectedCount} 个文件夹";
        if (snapshot.SelectedFolderPaths is { Count: > 0 } paths)
        {
            BeginFolderSizeSummary(paths);
        }
        return snapshot.TotalItemCount;
    }

    private void HideStatusBar()
    {
        CancelFolderSizeSummary();
        // 状态栏是常驻占位（高度固定），显隐只切内容的 Opacity，
        // 不触发布局重排——否则文件列表会因选中状态跳动 26px。
        StatusBarContent.Opacity = 0;
        StatusBarContent.IsHitTestVisible = false;
        StatusText.Text = string.Empty;
        StatusHintText.Text = string.Empty;
    }

    // Rubber-band selection raises one event per item; coalesce them into a
    // single pass after the shell has settled.
    private void QueueStatusBarUpdate()
    {
        if (_statusBarUpdateQueued) return;
        _statusBarUpdateQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _statusBarUpdateQueued = false;
            UpdateStatusBar();
        }));
    }

    private static string FormatByteSize(ulong size)
    {
        if (size < 1024) return $"{size} B";
        if (size < 1024 * 1024) return $"{size / 1024.0:F1} KB";
        if (size < 1024UL * 1024 * 1024) return $"{size / 1024.0 / 1024:F1} MB";
        return $"{size / 1024.0 / 1024 / 1024:F2} GB";
    }

    // Guard so a completed computation re-enters UpdateStatusBar exactly once
    // per selection change; the token changes whenever the selection does.
    private string _folderSizeRequestKey = string.Empty;
    private CancellationTokenSource? _folderSizeCts;

    private void CancelFolderSizeSummary()
    {
        _folderSizeRequestKey = string.Empty;
        if (_folderSizeCts is { } cts)
        {
            _folderSizeCts = null;
            cts.Cancel();
            cts.Dispose();
        }
    }

    /// <summary>
    /// Show the recursive size of the selected folders in the status bar.
    /// Cached sizes appear immediately; unknown ones kick off cancellable
    /// background computation and refresh the bar when done.
    /// </summary>
    private void BeginFolderSizeSummary(List<string> folderPaths)
    {
        if (folderPaths.Count == 0) return;
        var key = string.Join("|", folderPaths);
        if (_folderSizeRequestKey == key && _folderSizeCts is not null) return;

        CancelFolderSizeSummary();
        _folderSizeRequestKey = key;

        long total = 0;
        var anyAccessible = false;
        List<string>? missing = null;
        foreach (var folder in folderPaths)
        {
            var size = FolderSizeCache.TryGet(folder);
            if (size is null)
            {
                missing ??= new List<string>();
                missing.Add(folder);
            }
            else if (size >= 0)
            {
                total += size.Value;
                anyAccessible = true;
            }
        }

        if (missing is null)
        {
            if (anyAccessible)
            {
                StatusText.Text = $"已选择 {folderPaths.Count} 个文件夹 · {FormatByteSize((ulong)total)}";
            }
            return;
        }

        StatusText.Text = $"已选择 {folderPaths.Count} 个文件夹 · 计算大小中…";
        var cts = new CancellationTokenSource();
        _folderSizeCts = cts;
        var token = cts.Token;

        _ = ComputeFolderSizesAndRefreshAsync(folderPaths, missing, key, cts, token);
    }

    private async Task ComputeFolderSizesAndRefreshAsync(
        List<string> allFolders,
        List<string> missingFolders,
        string key,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            var tasks = new Task<long>[missingFolders.Count];
            for (var i = 0; i < missingFolders.Count; i++)
            {
                tasks[i] = FolderSizeCache.GetOrComputeAsync(missingFolders[i], token);
            }
            await Task.WhenAll(tasks);

            if (token.IsCancellationRequested || _isClosing || _folderSizeRequestKey != key) return;

            long total = 0;
            var anyAccessible = false;
            foreach (var folder in allFolders)
            {
                if (FolderSizeCache.TryGet(folder) is { } size && size >= 0)
                {
                    total += size;
                    anyAccessible = true;
                }
            }
            StatusText.Text = anyAccessible
                ? $"已选择 {allFolders.Count} 个文件夹 · {FormatByteSize((ulong)total)}"
                : $"已选择 {allFolders.Count} 个文件夹";
        }
        catch (OperationCanceledException)
        {
            // 选中项已切换或窗口关闭。
        }
        finally
        {
            if (ReferenceEquals(_folderSizeCts, cts))
            {
                _folderSizeCts = null;
            }
            cts.Dispose();
        }
    }

    private void OpenTerminal_Click(object sender, RoutedEventArgs e)
    {
        var path = FocusedTab?.CurrentPath;
        if (string.IsNullOrWhiteSpace(path)) return;

        var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) return;

        var terminal = Enum.TryParse<TerminalKind>(AppSettings.Current.Terminal, out var parsed)
            ? parsed
            : TerminalKind.WindowsTerminal;
        switch (terminal)
        {
            case TerminalKind.PowerShell:
                StartProcess("powershell.exe", "-NoExit", directory);
                break;
            case TerminalKind.CommandPrompt:
                StartProcess("cmd.exe", "/K cd /d \"" + directory + "\"", directory);
                break;
            case TerminalKind.Warp:
                if (!TryStartWarp(directory))
                {
                    StartWindowsTerminalOrCommandPrompt(directory);
                }
                break;
            default:
                StartWindowsTerminalOrCommandPrompt(directory);
                break;
        }
        FocusFocusedShellView();
    }

    private static bool TryStartWarp(string directory)
    {
        try
        {
            var warp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Warp", "warp.exe");
            var target = "Warp://action/new_tab?path=" + Uri.EscapeDataString(directory);
            if (File.Exists(warp))
            {
                Process.Start(new ProcessStartInfo(warp, $"\"{target}\"")
                {
                    UseShellExecute = true,
                    WorkingDirectory = directory,
                });
                return true;
            }
            StartProcess("warp.exe", $"\"{target}\"", directory);
            return true;
        }
        catch (Exception)
        {
            // Warp is optional; let the caller fall back like Windows Terminal.
            return false;
        }
    }

    private static void StartWindowsTerminalOrCommandPrompt(string directory)
    {
        try
        {
            StartProcess("wt.exe", $"-d \"{directory}\"", directory);
        }
        catch (Exception)
        {
            // Windows Terminal is optional; fall back to the system console.
            StartProcess("cmd.exe", "/K cd /d \"" + directory + "\"", directory);
        }
    }

    private static void StartProcess(string fileName, string arguments, string workingDirectory)
    {
        Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = workingDirectory,
        });
    }

    private void DropPointButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppSettings.Current.IsExtensionEnabled("droppoint"))
        {
            ShowStatusHint("请先在“扩展”开关中心开启 DropPoint 拖放中转。");
            return;
        }
        (System.Windows.Application.Current as App)?.DropPoints.ShowPadForMainWindow();
    }

    // ---------- workspaces ----------

    private void SaveWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var popup = new Window
        {
            Title = "保存工作区",
            Owner = this,
            Width = 320,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
        };
        var input = new System.Windows.Controls.TextBox
        {
            Margin = new Thickness(12),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var ok = new Button { Content = "保存", Width = 72, Height = 28, IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 72, Height = 28, IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                MessageBox.Show(popup, "请输入工作区名称。", "FileTabs",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            popup.DialogResult = true;
        };
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Children = { ok, cancel },
        };
        popup.Content = new StackPanel { Children = { input, buttons } };
        input.Focus();

        if (popup.ShowDialog() != true) return;
        var name = input.Text.Trim();

        var session = BuildSessionData();
        if (session.Tabs.Count == 0)
        {
            MessageBox.Show(this, "当前没有可保存的标签页。", "FileTabs",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var workspaces = AppStorage.LoadWorkspaces();
        var existing = workspaces.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.Ordinal));
        if (existing != null)
        {
            var overwrite = MessageBox.Show(this, $"工作区「{name}」已存在，覆盖？", "FileTabs",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (overwrite != MessageBoxResult.Yes) return;
            existing.Tabs = session.Tabs;
            existing.ActiveIndex = session.ActiveIndex;
            existing.LastUsedAt = DateTime.Now;
        }
        else
        {
            workspaces.Add(new Workspace
            {
                Name = name,
                Tabs = session.Tabs,
                ActiveIndex = session.ActiveIndex,
                LastUsedAt = DateTime.Now,
            });
        }

        AppStorage.SaveWorkspaces(workspaces);
    }

    private void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WorkspaceWindow(this);
        if (dialog.ShowDialog() != true) return;

        var match = AppStorage.LoadWorkspaces()
            .FirstOrDefault(w => string.Equals(w.Name, dialog.SelectedWorkspaceName, StringComparison.Ordinal));
        if (match is null)
        {
            MessageBox.Show(this, "工作区不存在，可能已被删除。", "FileTabs",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyWorkspace(match);
    }

    /// <summary>命令面板按名称切换工作区；工作区已被删除时静默忽略。</summary>
    private void OpenNamedWorkspace(string name)
    {
        var match = AppStorage.LoadWorkspaces()
            .FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.Ordinal));
        if (match is not null) ApplyWorkspace(match);
    }

    /// <summary>
    /// 把当前打开的标签整体替换成工作区的标签组。对话框入口与命令面板
    /// 入口共用这一份实现，避免两套"切换工作区"行为逐渐漂移。
    /// </summary>
    private void ApplyWorkspace(Workspace match)
    {
        // Close all current tabs manually instead of via CloseTab: the last
        // CloseTab call would close the window, and we must not push closed
        // paths into "recently closed" during a workspace switch.
        _recentlyClosed.Clear();
        _tabLoadingWatchdog.Stop();
        _loadingTab = null;
        foreach (var tab in _tabs.Reverse())
        {
            _tabs.Remove(tab);
            DetachTabHost(tab);
            tab.Dispose();
        }

        foreach (var path in match.Tabs.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            CreateTab(path);
        }
        if (_tabs.Count == 0)
        {
            AddTab(AppSettings.Current.NewTabPath);
        }
        else
        {
            var active = Math.Min(Math.Max(match.ActiveIndex, 0), _tabs.Count - 1);
            ActivateTab(_tabs[active]);
        }
        match.LastUsedAt = DateTime.Now;
        var workspaces = AppStorage.LoadWorkspaces();
        var stored = workspaces.FirstOrDefault(w => string.Equals(w.Name, match.Name, StringComparison.Ordinal));
        if (stored != null) stored.LastUsedAt = DateTime.Now;
        AppStorage.SaveWorkspaces(workspaces);
    }

    private void TabStripBackground_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // Only the bare strip background belongs to this handler; tabs, the
        // menu and the new-tab button bubble their own visuals.
        if (!ReferenceEquals(e.OriginalSource, TabBar)) return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        // TabBar now spans the whole title bar so the caption buttons stay on
        // screen, which leaves WPF-UI's TitleBar with no HTCAPTION area to drag
        // (it treats the entire Header as content). Arm a drag on the bare
        // background only; tabs, the menu and the new-tab button keep theirs.
        _titleBarDragStart = e.GetPosition(this);
        _isTitleBarDragArmed = true;
    }

    private bool TryStartTitleBarDrag(System.Windows.Input.MouseEventArgs e)
    {
        if (!_isTitleBarDragArmed) return false;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _isTitleBarDragArmed = false;
            return false;
        }

        var position = e.GetPosition(this);
        var moved =
            Math.Abs(position.X - _titleBarDragStart.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(position.Y - _titleBarDragStart.Y) >= SystemParameters.MinimumVerticalDragDistance;
        if (!moved) return true;

        _isTitleBarDragArmed = false;
        DragTitleBarWindow();
        return true;
    }

    private void DragTitleBarWindow()
    {
        if (WindowState == WindowState.Maximized)
        {
            // DragMove keeps a maximized window in place; restore it under the
            // cursor first, the way a native caption drag does.
            var cursor = Mouse.GetPosition(this);
            var horizontalRatio = ActualWidth > 0 ? cursor.X / ActualWidth : 0.5;
            var screen = PointToScreen(cursor);
            var dpi = VisualTreeHelper.GetDpi(this);
            WindowState = WindowState.Normal;
            Left = (screen.X / dpi.DpiScaleX) - (Width * horizontalRatio);
            Top = (screen.Y / dpi.DpiScaleY) - 16;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was released between the move and the drag call.
        }
    }

    // ui:TitleBar shows the window system menu on every right click bubbling up
    // to it, which swallows the per-tab context menu declared in the tab
    // template. Stop the event at the tab strip so the menu wins.
    private void TabStrip_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void TabStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (TryStartTitleBarDrag(e)) return;

        if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed) return;
        // Pinned tabs keep their slot, so they are not draggable.
        if (_dragTab.IsPinned) return;
        var delta = e.GetPosition(this).X - _dragStart.X;
        if (!_isDraggingTab)
        {
            if (Math.Abs(delta) < SystemParameters.MinimumHorizontalDragDistance) return;
            _isDraggingTab = true;
        }

        var from = _tabs.IndexOf(_dragTab);
        if (from < 0) return;
        var tabWidth = 164d;
        if (TabStrip.ItemContainerGenerator.ContainerFromItem(_dragTab) is FrameworkElement container)
            tabWidth = Math.Max(40, container.ActualWidth - 2 * TabScoopWidth - 12);
        var target = from + (int)Math.Floor(delta / tabWidth);
        // Never drag an unpinned tab into the pinned block.
        target = Math.Max(_tabs.Count(t => t.IsPinned), Math.Min(_tabs.Count - 1, target));
        if (target == from) return;

        _tabs.Move(from, target);
        _dragStart = e.GetPosition(this);
    }

    private void TabStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isTitleBarDragArmed = false;
        if (_dragTab is null) return;
        var tab = _dragTab;
        _dragTab = null;
        _isDraggingTab = false;
        MarkSessionDirty();
    }

    private void TabItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            ActivateTab(tab);
            _dragTab = tab;
            _dragStart = e.GetPosition(this);
            _isDraggingTab = false;
        }
        if (e.ChangedButton == MouseButton.Middle)
        {
            CloseTab(tab);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            ActivateTab(tab);
        }
    }

    // The tab strip lives inside ui:TitleBar, whose own right-click handling
    // wins over the implicit ContextMenu channel, so open the menu explicitly.
    private void TabItem_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } element) return;
        menu.PlacementTarget = element;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab }) CloseTab(tab);
    }

    // Pinned tabs form a block at the front: pinning appends to that block,
    // unpinning drops the tab right after it.
    private void TabPin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        var from = _tabs.IndexOf(tab);
        if (from < 0) return;

        var pinnedCount = _tabs.Count(t => t.IsPinned);
        var target = tab.IsPinned ? pinnedCount - 1 : pinnedCount;
        if (target != from) _tabs.Move(from, target);
        MarkSessionDirty();
    }

    private void TabCloseOthers_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        foreach (var other in _tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
        {
            CloseTab(other);
        }
    }

    private void TabCloseRight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        var index = _tabs.IndexOf(tab);
        for (var i = _tabs.Count - 1; i > index; i--)
        {
            CloseTab(_tabs[i]);
        }
    }

    private void TabDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        AddTab(tab.CurrentPath);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        _active?.NavigateHistory(NavigationLogDirection.Backward);
        FocusActiveShellView();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        _active?.NavigateHistory(NavigationLogDirection.Forward);
        FocusActiveShellView();
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.CurrentLocation?.Parent is { } parent)
        {
            CloseAddressSuggestions();
            _active.NavigateToObject(parent);
        }
        FocusActiveShellView();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_active is { } tab)
        {
            RefreshTab(tab, tab.CurrentLocation);
        }
        // 工具栏刷新按钮点完后焦点在 WPF 按钮上，不归还的话视图里的
        // Ctrl+C/X/V 要再点一次文件列表才恢复。
        FocusActiveShellView();
    }

    private void SearchToggleButton_Click(object sender, RoutedEventArgs e)
        => FocusSearchBox();

    private void Go_Click(object sender, RoutedEventArgs e) => NavigateAddressBox();

    // The box shows friendly names ("此电脑"), so map them back to the shell
    // GUID before navigating; real paths pass through untouched.
    private void NavigateAddressBox()
    {
        var typed = AddressBox.Text.Trim();
        if (typed.Length == 0) return;
        var target = ShellFallbackNames.FirstOrDefault(
            pair => string.Equals(pair.Value, typed, StringComparison.OrdinalIgnoreCase)).Key ?? typed;
        NavigateActive(target);
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (TryAcceptAddressSuggestion())
            {
                e.Handled = true;
                return;
            }
            NavigateAddressBox();
            ShowBreadcrumb(shouldEdit: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseAddressSuggestions();
            ShowBreadcrumb(shouldEdit: false);
            e.Handled = true;
        }
    }

    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // TextBox handles arrow keys before KeyDown reaches instance handlers.
        if (!AddressSuggestPopup.IsOpen) return;
        if (e.Key == Key.Down)
        {
            MoveAddressSuggestionSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveAddressSuggestionSelection(-1);
            e.Handled = true;
        }
    }

    private void AddressBox_LostKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        // StaysOpen is true so arrow keys do not dismiss the popup before
        // KeyDown runs. Close it explicitly unless focus moved into the list.
        if (e.NewFocus is DependencyObject focused
            && AddressSuggestPopup.Child is UIElement popupContent
            && (ReferenceEquals(focused, popupContent) || popupContent.IsAncestorOf(focused)))
        {
            return;
        }
        CloseAddressSuggestions();
        // 失焦时退出编辑态，恢复面包屑（否则 › 只有导航/切标签才会回来）。
        ShowBreadcrumb(shouldEdit: false);
    }

    private void AddressBox_TextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_isAddressEditing) return;
        _addressOpenedByBreadcrumbClick = false;
        // Editing invalidates a keyboard-selected item immediately; the
        // replacement list may not have arrived yet.
        _addressSuggestionChosen = false;
        AddressSuggestList.SelectedIndex = -1;
        QueueAddressSuggestions();
    }

    /// <summary>
    /// 解析一次组合键并调用对应动作。WPF 按键路径、native shell 子类、
    /// 顶层窗口钩子三处共用这一入口，保证设置页改完后所有焦点位置一致。
    /// </summary>
    private bool DispatchShortcut(ModifierKeys modifiers, Key key, bool shift)
    {
        var action = ShortcutDescriber.Resolve(_shortcuts, modifiers, key);
        if (action is null) return false;
        return action switch
        {
            ShortcutAction.NewTab => AddTabAndClaim(AppSettings.Current.NewTabPath),
            ShortcutAction.CloseTab when _active is not null => CloseTabAndClaim(_active),
            ShortcutAction.ReopenClosedTab => Claim(ReopenClosedTab),
            ShortcutAction.History => Claim(ShowHistoryPage),
            ShortcutAction.Search => Claim(FocusSearchBox),
            ShortcutAction.AddressBar => Claim(() => ShowBreadcrumb(shouldEdit: true)),
            ShortcutAction.SaveWorkspace => Claim(() =>
                SaveWorkspace_Click(this, new RoutedEventArgs())),
            ShortcutAction.OpenWorkspace => Claim(() =>
                OpenWorkspace_Click(this, new RoutedEventArgs())),
            ShortcutAction.Refresh => Claim(RefreshFocused),
            ShortcutAction.Back => Claim(() => NavigateFocusedHistory(NavigationLogDirection.Backward)),
            ShortcutAction.Forward => Claim(() => NavigateFocusedHistory(NavigationLogDirection.Forward)),
            ShortcutAction.PreviousTab => Claim(() => CycleTabBy(-1)),
            ShortcutAction.NextTab => Claim(() => CycleTabBy(1)),
            ShortcutAction.CopyToOtherPane => Claim(() => TransferFocusedSelectionToOtherPane(move: false)),
            ShortcutAction.MoveToOtherPane => Claim(() => TransferFocusedSelectionToOtherPane(move: true)),
            ShortcutAction.QuickLook => Claim(() => ShowQuickLookForFocusedSelection()),
            ShortcutAction.CommandPalette => Claim(ShowCommandPalette),
            _ => false,
        };

        bool Claim(Action run) { run(); return true; }
        bool AddTabAndClaim(string path) { AddTab(path); return true; }
        bool CloseTabAndClaim(BrowserTab tab) { CloseTab(tab); return true; }
    }

    private void NavigateFocusedHistory(NavigationLogDirection direction)
    {
        var tab = FocusedTab;
        if (tab is null) return;
        tab.NavigateHistory(direction);
        tab.FocusShellView();
    }

    // shell 子类只上报"是否按住 Shift"，Ctrl 一定按着才进来；这里必须
    // 还原成 Ctrl(+Shift)，否则 Ctrl+Shift+T 这类组合在 shell 焦点下解析不到。
    private bool DispatchShortcut(Key key, bool shift)
        => DispatchShortcut(
            ModifierKeys.Control | (shift ? ModifierKeys.Shift : ModifierKeys.None),
            key,
            shift);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Alt / Ctrl + 方向键由统一映射处理；原生 shell 视图里同样组合会走
        // BrowserTab 的子类钩子并转发到 DispatchShortcut。
        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Left or Key.Right
            && (modifiers.HasFlag(ModifierKeys.Alt) || modifiers.HasFlag(ModifierKeys.Control)))
        {
            if (DispatchShortcut(modifiers, key,
                modifiers.HasFlag(ModifierKeys.Shift)))
            {
                e.Handled = true;
                return;
            }
        }

        // 无修饰键的 F5 单独保留：工具栏 ToolTip 承诺了"刷新 (F5)"，但焦点
        // 落在 WPF 控件上时既进不了 Ctrl 分支，也到不了 shell 视图。只有
        // 用户没把 Refresh 改绑走时才由这里接住。
        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None
            && ShortcutDescriber.Resolve(_shortcuts, ModifierKeys.Control, Key.F5)
                == ShortcutAction.Refresh)
        {
            RefreshFocused();
            e.Handled = true;
            return;
        }

        var shift = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
        if (ShellShortcutRouting.IsRoutableToWindow((int)Keyboard.Modifiers)
            && DispatchShortcut(e.Key, shift))
        {
            e.Handled = true;
            return;
        }
        // 兜底：焦点还落在 WPF 控件上时，文件类 Ctrl 快捷键进不了 shell
        // 视图（窗口自己的快捷键上面已处理完）。文本框/列表控件有自己的
        // 复制与全选语义，绝不能转发，否则"复制文本、全选列表"会被抢成
        // "复制文件、全选文件"。
        if (WpfFocusClaimsFileShortcuts(Keyboard.FocusedElement)) return;
        if (e.Key is not (Key.C or Key.X or Key.V or Key.A or Key.Z or Key.Y)) return;
        ForwardKeyToShellView(e.Key);
        e.Handled = true;
    }

    /// <summary>
    /// 焦点控件是否自己声明了这些 Ctrl 快捷键的语义。命中的按键必须留在
    /// WPF 里处理，不能转发给 shell 视图。
    /// </summary>
    private static bool WpfFocusClaimsFileShortcuts(object? focused)
        => focused is System.Windows.Controls.Primitives.TextBoxBase
            || focused is System.Windows.Controls.PasswordBox
            || focused is System.Windows.Controls.Primitives.Selector
            || focused is System.Windows.Controls.Primitives.MultiSelector;

    private void ForwardKeyToShellView(Key key)
    {
        if (FocusedTab is not { } tab) return;
        // 先把焦点还给 shell 视图，再补发一次按下/抬起。WM_KEYDOWN 的
        // lParam 必须带扫描码和 down 位（位 0），否则部分 shell 窗口会
        // 忽略这条消息；抬起消息还需要"前次按下"(位 30)与"释放"(位 31)。
        tab.FocusShellView();
        var hwnd = tab.LastFocusedShellHandle;
        if (hwnd == IntPtr.Zero) return;
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        var scanCode = MapVirtualKey(virtualKey, MapVirtualKeyVkToVsc);
        var down = 0x00000001 | (scanCode << 16);
        var up = (int)((uint)down | 0xC0000000u);
        PostMessage(hwnd, WmKeyDown, (IntPtr)virtualKey, (IntPtr)down);
        PostMessage(hwnd, WmKeyUp, (IntPtr)virtualKey, (IntPtr)up);
    }

    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    // MAPVK_VK_TO_VSC
    private const int MapVirtualKeyVkToVsc = 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int MapVirtualKey(int virtualKey, int mapType);

    private void HandleShellDirectionShortcut(int virtualKey, ModifierKeys modifiers)
        => DispatchShortcut(modifiers, ToKey(virtualKey),
            modifiers.HasFlag(ModifierKeys.Shift));

    /// <summary>
    /// Entry point for shortcuts typed inside the native shell view. Only the
    /// chords BrowserTab decided the window owns get here, so no extra
    /// filtering is needed.
    /// </summary>
    private void HandleShellShortcut(int virtualKey, bool shift)
        => DispatchShortcut(ToKey(virtualKey), shift);

    /// <summary>
    /// 注入给 BrowserTab 的 shell 子类钩子：按当前绑定表判断按键是否属于窗口快捷键。
    /// 这样设置页改绑到默认白名单之外的键（例如 Ctrl+X）也能在原生 shell 视图
    /// 持焦点时触发；裸 Ctrl+C/V/X/A/Z 由 ShellShortcutRouting 硬性排除。
    /// </summary>
    private bool IsShellWindowShortcut(int virtualKey, bool shift)
        => ShellShortcutRouting.HasBindingFor(_shortcuts, virtualKey, shift);

    /// <summary>
    /// Maps the virtual keys the shortcuts use onto WPF's Key enum. Only the
    /// keys listed here can arrive from the shell subclass or the window hook,
    /// so the letter range plus F5 covers every case.
    /// </summary>
    private static Key ToKey(int virtualKey) => virtualKey switch
    {
        VkF5 => Key.F5,
        0x25 => Key.Left,
        0x27 => Key.Right,
        >= 'A' and <= 'Z' => (Key)((int)Key.A + (virtualKey - 'A')),
        _ => Key.None,
    };

    private const int VkF5 = 0x74;
    private const int VkControlKey = 0x11;
    private const int VkAltKey = 0x12;
    private const int VkShiftKey = 0x10;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    // Chrome-style access history: navigation events are coalesced so fast
    // programmatic navigation and duplicate refreshes do not flood the list.
    private void RecordRecentLocation(ShellObject? location)
    {
        var path = location?.ParsingName;
        if (string.IsNullOrWhiteSpace(path)) return;

        if (_recentLocations.Count > 0 &&
            string.Equals(_recentLocations[0].Path, path, StringComparison.OrdinalIgnoreCase) &&
            DateTime.Now - _recentLocations[0].VisitedAt < TimeSpan.FromSeconds(2))
        {
            _recentLocations[0] = new RecentLocation { Path = path, VisitedAt = DateTime.Now };
            return;
        }

        _recentLocations.RemoveAll(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        _recentLocations.Insert(0, new RecentLocation { Path = path, VisitedAt = DateTime.Now });
        if (_recentLocations.Count > 500) _recentLocations.RemoveRange(500, _recentLocations.Count - 500);
        // At most one write per second; the popup rebuilds on open instead of
        // on every navigation.
        if (!_historySaveTimer.IsEnabled) _historySaveTimer.Start();
        if (RecentLocationsPopup.IsOpen) RefreshRecentLocationsDropdown();
        if (HistoryPanel.Visibility == Visibility.Visible) RefreshHistoryPage();
    }

    private void FlushRecentLocations()
    {
        _historySaveTimer.Stop();
        AppStorage.SaveRecentLocationsAsync(_recentLocations);
    }

    // ---------- Everything search ----------

    private CancellationTokenSource? _searchCts;

    // The SDK has one global query state behind a lock and its native query
    // cannot be canceled. A single worker owns that state and only ever runs
    // the newest request; one Task.Run per keystroke let superseded queries
    // pile up behind a slow one and delay the query the user is waiting for.
    private readonly object _searchGate = new();
    private readonly SemaphoreSlim _searchWake = new(0, 1);
    private string? _pendingSearchQuery;
    private EverythingClient.SortMode _pendingSearchSort;
    private int _searchVersion;
    private bool _searchSignaled;
    private Task? _searchWorker;

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => StartSearch(delayMilliseconds: 150);

    private const string SearchScopeCurrent = "current";

    private string _searchTypeFilter = "all";
    private string? _searchScopePath;
    private bool _updatingTypeFilters;

    private void SearchTypeFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _updatingTypeFilters) return;
        if (sender is not System.Windows.Controls.Primitives.ToggleButton clicked) return;

        if (clicked.IsChecked != true)
        {
            // 单选行为：点中的一类保持选中，再点一次不会退化成“没有筛选”。
            _updatingTypeFilters = true;
            clicked.IsChecked = true;
            _updatingTypeFilters = false;
            return;
        }

        _searchTypeFilter = clicked.Tag as string ?? "all";
        _updatingTypeFilters = true;
        try
        {
            foreach (var chip in SearchTypePanel.Children
                         .OfType<System.Windows.Controls.Primitives.ToggleButton>())
            {
                chip.IsChecked = ReferenceEquals(chip, clicked);
            }
        }
        finally
        {
            _updatingTypeFilters = false;
        }

        StartSearch(delayMilliseconds: 0);
    }

    private void SearchScopeButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = SearchScopeButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth = SearchScopeButton.ActualWidth,
        };

        AddScopeItem(menu, "此电脑", null);
        AddScopeItem(menu, "当前文件夹", SearchScopeCurrent,
            CurrentFolderPath() is not null);

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                AddScopeItem(menu, drive.Name.TrimEnd('\\'), drive.RootDirectory.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 盘符枚举失败时仍然可以选“此电脑/当前文件夹”。
        }

        menu.IsOpen = true;
    }

    private void AddScopeItem(ContextMenu menu, string label, string? path,
        bool isEnabled = true)
    {
        var item = new MenuItem
        {
            Header = label,
            IsCheckable = true,
            IsChecked = string.Equals(path, _searchScopePath, StringComparison.OrdinalIgnoreCase),
            IsEnabled = isEnabled,
        };
        item.Click += (_, _) =>
        {
            _searchScopePath = path;
            SearchScopeText.Text = label;
            StartSearch(delayMilliseconds: 0);
        };
        menu.Items.Add(item);
    }

    private string ComposeSearchQuery(string text)
        => SearchQueryBuilder.Build(text, _searchTypeFilter, SelectedSearchScopePath());

    /// <summary>null 表示不限制范围（此电脑）。</summary>
    private string? SelectedSearchScopePath()
        => _searchScopePath == SearchScopeCurrent ? CurrentFolderPath() : _searchScopePath;

    /// <summary>
    /// 输入变化和筛选切换共用同一条搜索路径；筛选点击不等待去抖，
    /// 让结果立刻跟着按钮走。
    /// </summary>
    private void StartSearch(int delayMilliseconds)
    {
        _searchCts?.Cancel();
        var text = SearchBox.Text.Trim();

        if (text.Length == 0)
        {
            _searchCts = null;
            CancelPendingSearch();
            SearchResults.ItemsSource = null;
            CloseSearchPanel();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var query = ComposeSearchQuery(text);
        var sort = _searchSort;
        _ = QueueSearchAsync(query, sort, cts, delayMilliseconds);
    }

    private async Task QueueSearchAsync(
        string query, EverythingClient.SortMode sort, CancellationTokenSource cts,
        int delayMilliseconds)
    {
        try
        {
            if (delayMilliseconds > 0)
            {
                await Task.Delay(delayMilliseconds, cts.Token);
            }
            else
            {
                cts.Token.ThrowIfCancellationRequested();
            }
            RequestSearch(query, sort);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
            cts.Dispose();
        }
    }

    private void RequestSearch(string query, EverythingClient.SortMode sort)
    {
        lock (_searchGate)
        {
            _pendingSearchQuery = query;
            _pendingSearchSort = sort;
            _searchVersion++;
            var version = _searchVersion;
            if (!_searchSignaled)
            {
                _searchSignaled = true;
                _searchWake.Release();
            }
            _searchWorker ??= Task.Run(SearchWorkerLoopAsync);
            // 立即给「搜索中」反馈：面板打开 + 计数文字变化，否则从输入到
            // 结果返回（最长 2s+）屏幕完全静止，看起来像没收到输入或卡死。
            // 结果/超时分支会用最新 version 的内容覆盖；旧请求被 version
            // 检查挡在各自的 UI 回写处，不会回写这里的状态。
            _ = Dispatcher.InvokeAsync(() =>
            {
                lock (_searchGate)
                {
                    if (version != _searchVersion) return;
                }
                if (!string.Equals(ComposeSearchQuery(SearchBox.Text.Trim()), query,
                        StringComparison.Ordinal)) return;
                SearchResultCount.Text = "搜索中…";
                SearchResults.ItemsSource = null;
                OpenSearchPanel();
            });
        }
    }

    private void CancelPendingSearch()
    {
        lock (_searchGate)
        {
            _pendingSearchQuery = null;
            _searchVersion++;
        }
    }

    private async Task SearchWorkerLoopAsync()
    {
        while (true)
        {
            await _searchWake.WaitAsync().ConfigureAwait(false);

            string query;
            EverythingClient.SortMode sort;
            int version;
            lock (_searchGate)
            {
                _searchSignaled = false;
                if (_pendingSearchQuery is null) continue;
                query = _pendingSearchQuery;
                sort = _pendingSearchSort;
                version = _searchVersion;
                _pendingSearchQuery = null;
            }

            List<EverythingSearchResult>? results = null;
            string? error = null;
            var timedOut = false;
            // Two-second ceiling for the display; the native query cannot be
            // canceled, so let it finish to release the SDK gate, then just
            // report the timeout.
            var searchTask = Task.Run(() => EverythingClient.Search(query, 100, sort: sort));
            if (await Task.WhenAny(searchTask, Task.Delay(2000)).ConfigureAwait(false) == searchTask)
            {
                try
                {
                    results = await searchTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            else
            {
                timedOut = true;
                // Show the timeout now; the native query cannot be canceled and
                // may run for a long time. Waiting for it before painting the
                // hint left the previous query's results on screen.
                try
                {
                    await ShowSearchTimeoutAsync(query, version).ConfigureAwait(false);
                }
                catch (TaskCanceledException)
                {
                    return; // The dispatcher is shutting down.
                }
                try
                {
                    await searchTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The timeout is the user-visible outcome.
                }
            }

            int currentVersion;
            lock (_searchGate) currentVersion = _searchVersion;
            if (version != currentVersion) continue;
            if (timedOut) continue; // already shown before awaiting the native query

            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    lock (_searchGate)
                    {
                        if (version != _searchVersion) return;
                    }
                    if (!string.Equals(ComposeSearchQuery(SearchBox.Text.Trim()), query,
                            StringComparison.Ordinal)) return;
                    if (error is not null)
                    {
                        SearchHintText.Text = error;
                        SearchHintPopup.IsOpen = true;
                        SearchResults.ItemsSource = null;
                        OpenSearchPanel();
                    }
                    else
                    {
                        SearchResults.ItemsSource = results;
                        SearchResultCount.Text = $"{results!.Count} 个结果";
                        OpenSearchPanel();
                        if (SearchResults.Items.Count > 0) SearchResults.SelectedIndex = 0;
                    }
                });
            }
            catch (TaskCanceledException)
            {
                return; // The dispatcher is shutting down.
            }
        }
    }

    /// <summary>
    /// Paint the timeout for the newest request only. The worker may still be
    /// waiting on an older native query, so this must not be tied to that
    /// query finishing.
    /// </summary>
    private async Task ShowSearchTimeoutAsync(string query, int version)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            lock (_searchGate)
            {
                if (version != _searchVersion) return;
            }
            if (!string.Equals(ComposeSearchQuery(SearchBox.Text.Trim()), query,
                    StringComparison.Ordinal)) return;
            SearchResultCount.Text = "0 个结果";
            SearchHintText.Text = "Everything 搜索超时";
            SearchHintPopup.IsOpen = true;
            SearchResults.ItemsSource = null;
            OpenSearchPanel();
        });
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when SearchResultsPanel.Visibility == Visibility.Visible && SearchResults.Items.Count > 0:
                SearchResults.Focus();
                SearchResults.SelectedIndex = Math.Max(0, SearchResults.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSelectedSearchResult();
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSearchPanel();
                e.Handled = true;
                break;
        }
    }

    private void SearchResults_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up when SearchResults.SelectedIndex <= 0:
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSelectedSearchResult();
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSearchPanel();
                e.Handled = true;
                break;
        }
    }

    private void SearchResults_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        OpenSelectedSearchResult();
        e.Handled = true;
    }

    private void OpenSelectedSearchResult()
    {
        if (SearchResults.SelectedItem is not EverythingSearchResult result) return;
        try
        {
            if (result.IsFolder)
            {
                OpenFolderTab(result.FullPath);
            }
            else
            {
                Process.Start(new ProcessStartInfo(result.FullPath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Open search result failed");
        }
    }

    // Chrome-style access-history window: matches the recent-items dropdown,
    // but exposes the whole local list with a simple path filter.
    private void RefreshRecentLocationsDropdown()
    {
        RecentLocationsList.ItemsSource = _recentLocations
            .Take(10)
            .Select(item => new RecentLocationDisplay(item))
            .ToList();
    }

    private void RecentLocationsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRecentLocationsDropdown();
        RecentLocationsPopup.IsOpen = true;
    }

    private void OpenSelectedRecentLocation()
    {
        if (RecentLocationsList.SelectedItem is not RecentLocationDisplay item) return;
        RecentLocationsPopup.IsOpen = false;
        OpenFolderTab(item.Path);
        // 弹层关闭后焦点还留在列表/按钮上，文件视图收不到快捷键；归还。
        FocusActiveShellView();
    }

    private void RecentLocationsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        OpenSelectedRecentLocation();
    }

    private void RecentLocationsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelectedRecentLocation();
                e.Handled = true;
                break;
            case Key.Escape:
                RecentLocationsPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void RecentLocationsOpenFullPage_Click(object sender, RoutedEventArgs e)
    {
        RecentLocationsPopup.IsOpen = false;
        ShowHistoryPage();
    }

    private void ShowHistoryPage()
    {
        RecentLocationsPopup.IsOpen = false;
        // Keep the file view mounted; the drawer takes the bottom 45%.
        HistoryRow.Height = new GridLength(45, GridUnitType.Star);
        BodyRow.Height = new GridLength(55, GridUnitType.Star);
        HistoryPanel.Visibility = Visibility.Visible;
        RefreshHistoryPage();
        HistorySearchBox.Focus();
    }

    private void CloseHistoryPage()
    {
        BodyRow.Height = new GridLength(1, GridUnitType.Star);
        HistoryRow.Height = new GridLength(0);
        HistoryPanel.Visibility = Visibility.Collapsed;
        HistorySearchBox.Clear();
        HistoryItems.ItemsSource = null;
        if (_active is null && _tabs.Count > 0) ActivateTab(_tabs[0]);
    }

    private void HistoryPageClose_Click(object sender, RoutedEventArgs e) => CloseHistoryPage();

    private static string RecentLocationTimeText(DateTime visitedAt)
    {
        var today = DateTime.Today;
        if (visitedAt.Date == today) return visitedAt.ToString("HH:mm");
        if (visitedAt.Date == today.AddDays(-1)) return $"昨天 {visitedAt:HH:mm}";
        return visitedAt.ToString("yyyy-MM-dd HH:mm");
    }

    private void RefreshHistoryPage()
    {
        var query = HistorySearchBox.Text.Trim();
        var matches = string.IsNullOrEmpty(query)
            ? _recentLocations.ToList()
            : _recentLocations.Where(item =>
                item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        HistoryItems.ItemsSource = matches.Select(item => new RecentLocationDisplay(item)).ToList();
        HistoryEmptyHint.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HistorySearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        RefreshHistoryPage();
    }

    private void HistorySearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when HistoryItems.Items.Count > 0:
                HistoryItems.Focus();
                HistoryItems.SelectedIndex = 0;
                e.Handled = true;
                break;
            case Key.Enter when HistoryItems.Items.Count > 0:
                HistoryItems.SelectedIndex = 0;
                OpenSelectedHistoryItem();
                e.Handled = true;
                break;
            case Key.Escape:
                CloseHistoryPage();
                e.Handled = true;
                break;
        }
    }

    private void OpenSelectedHistoryItem()
    {
        if (HistoryItems.SelectedItem is not RecentLocationDisplay item) return;
        CloseHistoryPage();
        OpenFolderTab(item.Path);
    }

    private void HistoryItems_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        OpenSelectedHistoryItem();
    }

    private void HistoryItems_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelectedHistoryItem();
                e.Handled = true;
                break;
            case Key.Escape:
                CloseHistoryPage();
                e.Handled = true;
                break;
        }
    }

    private sealed record RecentLocationDisplay
    {
        public RecentLocationDisplay(RecentLocation location)
        {
            Path = location.Path;
            VisitedAt = location.VisitedAt;
        }

        public string Path { get; }
        public DateTime VisitedAt { get; }
        public string DisplayTitle => ShellDisplayName(Path, TryShellName(Path));
        public string VisitedAtText => RecentLocationTimeText(VisitedAt);

        private static string? TryShellName(string path)
        {
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return null;
            return ResolveCachedShellName(path);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> ShellNameCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static string? ResolveCachedShellName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (ShellFallbackNames.TryGetValue(path, out var known)) return known;
        return ShellNameCache.GetOrAdd(path, static p =>
        {
            try
            {
                using var shell = ShellObject.FromParsingName(p);
                return string.IsNullOrWhiteSpace(shell.Name) ? null : shell.Name;
            }
            catch (Exception)
            {
                return null;
            }
        });
    }

    private EverythingClient.SortMode _searchSort = EverythingClient.SortMode.ModifiedDescending;

    private void OpenSearchPanel()
    {
        SearchResultsPanel.Visibility = Visibility.Visible;
        SearchPanelSplitter.Visibility = Visibility.Visible;
        // The panel lives in its own column; giving the panel a Width while the
        // column stays 0 leaves it clipped to nothing, so size the column.
        UpdateSearchColumnWidth();
        // Deliberately keep focus in the search box: moving it to the list here
        // would swallow the next keystrokes while the user is still typing.
        // The Down key already hands focus to the list on demand.
    }

    /// <summary>
    /// 按当前窗口宽度计算搜索面板列宽：理想 300；窄窗口收缩到 220 下限；
    /// 连 220 都放不下（窗口宽 - 双栏最小需求 &lt; 220）时把列压到 0 并折叠
    /// 面板——此时优先保住双栏的两个窗格，用户关掉双栏再搜索即可恢复。
    /// 窗口尺寸变化时（SizeChanged）也走这里重算。
    /// </summary>
    private void UpdateSearchColumnWidth()
    {
        if (SearchResultsPanel.Visibility != Visibility.Visible) return;
        var available = BodyGrid.ActualWidth;
        if (available <= 0) return;
        var bodyNeed = _secondPaneVisible ? DualPaneMinBodyWidth : 0;
        var room = available - bodyNeed;
        if (room < MinSearchPanelWidth)
        {
            // 宽度不够：搜索面板让位折叠。下次 OpenSearchPanel（重新搜索/
            // 重新打开）会按新宽度再算。
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            SearchPanelSplitter.Visibility = Visibility.Collapsed;
            SearchResultsColumn.Width = new GridLength(0);
            return;
        }
        var width = Math.Min(DesiredSearchPanelWidth, room);
        SearchResultsPanel.Visibility = Visibility.Visible;
        SearchPanelSplitter.Visibility = Visibility.Visible;
        SearchResultsColumn.Width = new GridLength(width);
    }

    private void CloseSearchPanel()
    {
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        SearchPanelSplitter.Visibility = Visibility.Collapsed;
        SearchResultsColumn.Width = new GridLength(0);
        SearchResults.ItemsSource = null;
    }

    private void SearchPanelClose_Click(object sender, RoutedEventArgs e) => CloseSearchPanel();

    private void SearchResultOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedSearchResult();

    private void SearchResultOpenContaining_Click(object sender, RoutedEventArgs e)
    {
        if (SearchResults.SelectedItem is not EverythingSearchResult result) return;
        OpenFolderTab(result.IsFolder ? result.FullPath : result.Path);
    }

    private void SearchResultCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (SearchResults.SelectedItem is not EverythingSearchResult result) return;
        try
        {
            Clipboard.SetText(result.FullPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "复制路径失败");
        }
    }

    private void OpenEverything_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var query = ComposeSearchQuery(SearchBox.Text.Trim());
        if (string.IsNullOrWhiteSpace(query)) return;
        try
        {
            Process.Start(new ProcessStartInfo(
                $"everything://{Uri.EscapeDataString(query)}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打开 Everything 失败");
        }
    }

    // Open a folder as a tab, reusing an existing tab that already shows it.
    private void OpenFolderTab(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        var normalized = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var existing = _tabs.FirstOrDefault(t =>
        {
            var parsing = t.CurrentPath;
            if (string.IsNullOrEmpty(parsing)) return false;
            parsing = parsing.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(parsing, normalized, StringComparison.OrdinalIgnoreCase);
        });
        if (existing is { })
        {
            ActivateTab(existing);
            return;
        }
        AddTab(folderPath);
    }

    // ---------- address bar autocomplete ----------

    private sealed record AddressSuggestion(string Name, string Path, bool IsFolder);

    private const int MaxAddressSuggestions = 14;
    // Suggestions are best-effort: stop scanning unusually large folders
    // instead of stalling the background task on every keystroke.
    private const int MaxAddressDirectoryScan = 5000;
    private const long MaxAddressScanMilliseconds = 150;
    // Listings are reused across keystrokes by DirectoryListingCache, which
    // expires them after a few seconds. Oversized scans are reported as
    // incomplete so a capped listing is never cached as the whole folder.

    private void QueueAddressSuggestions(bool immediate = false)
    {
        _addressSuggestionsCts?.Cancel();

        var cts = new CancellationTokenSource();
        _addressSuggestionsCts = cts;
        var query = AddressBox.Text;
        var recentPaths = _recentLocations.Select(item => item.Path).ToList();
        var currentPath = _active?.CurrentPath;
        _ = RefreshAddressSuggestionsAsync(query, recentPaths, currentPath, cts, immediate);
    }

    private async Task RefreshAddressSuggestionsAsync(
        string query,
        IReadOnlyList<string> recentPaths,
        string? currentPath,
        CancellationTokenSource cts,
        bool immediate)
    {
        var token = cts.Token;
        try
        {
            // A short debounce keeps typing responsive while still making the
            // list update feel immediate. Directory enumeration runs off the UI
            // thread because network folders can block for seconds.
            if (!immediate) await Task.Delay(120, token);
            var suggestions = await Task.Run(
                () => BuildAddressSuggestions(query, recentPaths, currentPath, token),
                token);
            if (token.IsCancellationRequested
                || !_isAddressEditing
                || !string.Equals(AddressBox.Text, query, StringComparison.Ordinal))
            {
                return;
            }
            ApplyAddressSuggestions(suggestions);
        }
        catch (OperationCanceledException)
        {
            // Superseded by the next keystroke or by closing the editor.
        }
        finally
        {
            if (ReferenceEquals(_addressSuggestionsCts, cts))
            {
                _addressSuggestionsCts = null;
            }
            cts.Dispose();
        }
    }

    private static readonly object DriveRootsGate = new();
    private static string[] _cachedDriveRoots = Array.Empty<string>();
    private static long _cachedDriveRootsTick;

    private static string[] GetReadyDriveRoots()
    {
        var now = Environment.TickCount64;
        lock (DriveRootsGate)
        {
            if (_cachedDriveRoots.Length > 0 && now - _cachedDriveRootsTick < 10_000)
            {
                return _cachedDriveRoots;
            }
        }

        var roots = new List<string>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                roots.Add(drive.RootDirectory.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Drive enumeration is optional; keep the rest of the list.
        }

        var snapshot = roots.ToArray();
        lock (DriveRootsGate)
        {
            _cachedDriveRoots = snapshot;
            _cachedDriveRootsTick = now;
        }
        return snapshot;
    }

    private static List<AddressSuggestion> BuildAddressSuggestions(
        string rawQuery,
        IReadOnlyList<string> recentPaths,
        string? currentPath,
        CancellationToken token)
    {
        var results = new List<AddressSuggestion>();
        var query = rawQuery.Trim();
        var expandedQuery = Environment.ExpandEnvironmentVariables(query);

        token.ThrowIfCancellationRequested();
        if (expandedQuery.Length > 0
            && Path.IsPathFullyQualified(expandedQuery))
        {
            AddSuggestion(results, expandedQuery);
        }

        AddDirectoryMatches(results, expandedQuery, token);

        foreach (var recent in recentPaths)
        {
            if (results.Count >= MaxAddressSuggestions) break;
            if (!IsAddressPathMatch(recent, expandedQuery)) continue;
            AddSuggestion(results, recent);
        }

        var current = currentPath;
        while (!string.IsNullOrEmpty(current) && results.Count < MaxAddressSuggestions)
        {
            if (IsAddressPathMatch(current, expandedQuery))
            {
                AddSuggestion(results, current);
            }
            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }

        foreach (var root in GetReadyDriveRoots())
        {
            if (results.Count >= MaxAddressSuggestions) break;
            if (!IsAddressPathMatch(root, expandedQuery)) continue;
            AddSuggestion(results, root);
        }

        if (expandedQuery.Length > 0)
        {
            foreach (var pair in ShellFallbackNames)
            {
                if (results.Count >= MaxAddressSuggestions) break;
                if (!pair.Value.Contains(expandedQuery, StringComparison.OrdinalIgnoreCase)) continue;
                AddShellSuggestion(results, pair.Key, pair.Value);
            }
        }

        return results;
    }

    private static void AddDirectoryMatches(
        List<AddressSuggestion> results,
        string query,
        CancellationToken token)
    {
        if (query.Length == 0) return;
        if (query.Length == 2 && char.IsLetter(query[0]) && query[1] == ':')
        {
            query += Path.DirectorySeparatorChar;
        }

        string? directory;
        string prefix;
        // A trailing separator means the user is picking a folder; files can
        // never match, so skip them entirely.
        var directoriesOnly = EndsWithDirectorySeparator(query);
        if (directoriesOnly)
        {
            directory = query;
            prefix = string.Empty;
        }
        else
        {
            directory = Path.GetDirectoryName(query);
            prefix = Path.GetFileName(query);
        }
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;

        var entries = GetAddressDirectoryEntries(directory, token);
        var directories = new List<string>();
        var files = new List<string>();
        // One pass over the listing: prefix filtering is cheap, and the
        // entries came from a single directory scan that already proved they
        // exist.
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (directoriesOnly && !entry.IsFolder) continue;
            if (!entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.IsFolder)
            {
                if (directories.Count < MaxAddressSuggestions) directories.Add(entry.FullName);
            }
            else if (files.Count < MaxAddressSuggestions)
            {
                files.Add(entry.FullName);
            }
            if (directories.Count >= MaxAddressSuggestions
                && (directoriesOnly || files.Count >= MaxAddressSuggestions))
            {
                break;
            }
        }

        foreach (var path in directories.OrderBy(
                     path => Path.GetFileName(path),
                     StringComparer.OrdinalIgnoreCase))
        {
            if (results.Count >= MaxAddressSuggestions) return;
            AddExistingSuggestion(results, path, isFolder: true);
        }
        foreach (var path in files.OrderBy(
                     path => Path.GetFileName(path),
                     StringComparer.OrdinalIgnoreCase))
        {
            if (results.Count >= MaxAddressSuggestions) return;
            AddExistingSuggestion(results, path, isFolder: false);
        }
    }

    private static IReadOnlyList<DirectoryListingEntry> GetAddressDirectoryEntries(
        string directory, CancellationToken token)
    {
        string key;
        try
        {
            key = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            key = directory;
        }

        // GetOrScan reuses a fresh listing across keystrokes and coalesces
        // concurrent scans of the same parent; incomplete scans are returned
        // to this caller but never stored for the next one.
        return DirectoryListingCache.GetOrScan(
            key, () => ScanAddressDirectory(directory, token)).Entries;
    }

    private static DirectoryListingScan ScanAddressDirectory(
        string directory, CancellationToken token)
    {
        ThreadGuard.AssertBackground(nameof(ScanAddressDirectory));

        var entries = new List<DirectoryListingEntry>();
        // A capped scan must not be cached as if it were the full listing:
        // an entry past the cutoff would then stay invisible for the cache
        // lifetime, and every rescan would stop at the same place.
        var truncated = false;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var scanned = 0;
            // 直接用 FileSystemEnumerable 避免每项分配 FileInfo / DirectoryInfo 对象。
            var enumerable = new FileSystemEnumerable<DirectoryListingEntry>(
                directory,
                static (ref FileSystemEntry entry) => new DirectoryListingEntry(
                    entry.ToFullPath(),
                    entry.FileName.ToString(),
                    entry.IsDirectory));

            foreach (var item in enumerable)
            {
                token.ThrowIfCancellationRequested();
                if (scanned >= MaxAddressDirectoryScan)
                {
                    truncated = true;
                    break;
                }
                scanned++;
                if ((scanned & 0x7F) == 0
                    && stopwatch.ElapsedMilliseconds >= MaxAddressScanMilliseconds)
                {
                    truncated = true;
                    break;
                }
                entries.Add(item);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            // A protected or disconnected directory should never break typing.
            // A partial listing is still useful for this keystroke, but must
            // not be cached as complete.
            truncated = true;
        }

        return new DirectoryListingScan(entries, Complete: !truncated);
    }

    private static bool EndsWithDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            || path.EndsWith(Path.AltDirectorySeparatorChar);
    }

    private static bool IsAddressPathMatch(string path, string query)
    {
        if (query.Length == 0) return true;
        if (path.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        var name = Path.GetFileName(path.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        return name.StartsWith(query, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddSuggestion(List<AddressSuggestion> results, string path)
    {
        if (results.Count >= MaxAddressSuggestions || string.IsNullOrWhiteSpace(path)) return;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }
        if (results.Any(s => string.Equals(s.Path, normalized, StringComparison.OrdinalIgnoreCase))) return;
        var isFolder = Directory.Exists(normalized);
        if (!isFolder && !File.Exists(normalized)) return;

        var trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        results.Add(new AddressSuggestion(
            string.IsNullOrEmpty(name) ? normalized : name,
            normalized,
            isFolder));
    }

    // Path came from a directory listing, so it is known to exist; the extra
    // Exists calls AddSuggestion makes would be redundant filesystem hits.
    private static void AddExistingSuggestion(
        List<AddressSuggestion> results,
        string path,
        bool isFolder)
    {
        if (results.Count >= MaxAddressSuggestions || string.IsNullOrEmpty(path)) return;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }
        if (results.Any(s => string.Equals(s.Path, normalized, StringComparison.OrdinalIgnoreCase))) return;

        var trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        results.Add(new AddressSuggestion(
            string.IsNullOrEmpty(name) ? normalized : name,
            normalized,
            isFolder));
    }

    private static void AddShellSuggestion(
        List<AddressSuggestion> results,
        string path,
        string name)
    {
        if (results.Count >= MaxAddressSuggestions) return;
        if (results.Any(item =>
                string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        results.Add(new AddressSuggestion(name, path, true));
    }

    private void ApplyAddressSuggestions(List<AddressSuggestion> suggestions)
    {
        _addressSuggestions = suggestions;
        _addressSuggestionChosen = false;
        AddressSuggestList.SelectedIndex = -1;
        if (suggestions.Count == 0)
        {
            AddressSuggestPopup.IsOpen = false;
            AddressSuggestList.ItemsSource = null;
            return;
        }
        AddressSuggestList.ItemsSource = suggestions;
        AddressSuggestPopup.IsOpen = true;
    }

    private void CloseAddressSuggestions()
    {
        _addressSuggestionsCts?.Cancel();
        _addressSuggestionsCts = null;
        AddressSuggestPopup.IsOpen = false;
        AddressSuggestList.ItemsSource = null;
        _addressSuggestions = new List<AddressSuggestion>();
        _addressSuggestionChosen = false;
    }

    private void MoveAddressSuggestionSelection(int delta)
    {
        if (_addressSuggestions.Count == 0) return;

        var current = AddressSuggestList.SelectedIndex;
        var next = current < 0
            ? (delta > 0 ? 0 : _addressSuggestions.Count - 1)
            : Math.Clamp(current + delta, 0, _addressSuggestions.Count - 1);
        AddressSuggestList.SelectedIndex = next;
        _addressSuggestionChosen = true;
        AddressSuggestList.ScrollIntoView(AddressSuggestList.SelectedItem);
    }

    /// <summary>
    /// Enter in the address box: keep the typed navigation for as long as it
    /// does not exactly match a suggestion, because pressing Enter anywhere in
    /// the list would otherwise silently override hand-typed paths.
    /// </summary>
    private bool TryAcceptAddressSuggestion()
    {
        if (!AddressSuggestPopup.IsOpen || !_addressSuggestionChosen) return false;
        return TryOpenAddressSuggestion(AddressSuggestList.SelectedItem as AddressSuggestion);
    }

    private void AddressSuggestList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (TryOpenAddressSuggestion(AddressSuggestList.SelectedItem as AddressSuggestion)) e.Handled = true;
    }

    private bool TryOpenAddressSuggestion(AddressSuggestion? suggestion)
    {
        if (suggestion is null) return false;
        CloseAddressSuggestions();
        ShowBreadcrumb(shouldEdit: false);
        if (suggestion.IsFolder)
        {
            NavigateActive(suggestion.Path);
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo(suggestion.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "打开失败");
            }
        }
        return true;
    }

    // ---------- 命令面板 ----------

    private void CommandPalette_Click(object sender, RoutedEventArgs e) => ShowCommandPalette();

    /// <summary>
    /// 打开统一命令面板。非模态：重复触发只激活已开的面板，不会叠出
    /// 第二个。执行动作由 ActivateCommandPaletteItem 分发，面板本身
    /// 不直接操作标签或 shell 视图。
    /// </summary>
    private void ShowCommandPalette()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowCommandPalette());
            return;
        }
        // 判定本身在 CommandPaletteLogic.DecideOpen 里，有单测钉住；这里只负责
        // 执行：只有 Create 才继续往下新建，其余一律复用已有面板。
        var action = CommandPaletteLogic.DecideOpen(
            _commandPalette is not null, _commandPalette?.IsLoaded == true);
        if (action != CommandPaletteOpenAction.Create && _commandPalette is { } existing)
        {
            if (action == CommandPaletteOpenAction.ActivateNow) existing.Activate();
            else existing.Loaded += (_, _) => existing.Activate();
            return;
        }

        var palette = new CommandPaletteWindow(
            BuildCommandPaletteItems(), ActivateCommandPaletteItem)
        {
            Owner = this,
        };
        _commandPalette = palette;
        palette.Closed += (_, _) =>
        {
            if (ReferenceEquals(_commandPalette, palette)) _commandPalette = null;
        };
        palette.Show();
    }

    /// <summary>
    /// 聚合五类入口：窗口命令（含各自当前绑定的展示文本）、扩展功能
    /// （ExtensionsRegistry 注册表）、命名工作区、已开标签与最近访问。
    /// 全部是读快照，不访问 ExplorerBrowser.Items。
    /// </summary>
    private List<CommandPaletteItem> BuildCommandPaletteItems()
    {
        var items = new List<CommandPaletteItem>(16);

        void AddCommand(string title, ShortcutAction action, string command)
        {
            var shortcut = _shortcuts.TryGetValue(action, out var binding)
                ? ShortcutDescriber.Format(binding)
                : string.Empty;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.WindowCommand, title, shortcut, command));
        }

        AddCommand("新建标签页", ShortcutAction.NewTab, "new-tab");
        AddCommand("关闭当前标签页", ShortcutAction.CloseTab, "close-tab");
        AddCommand("刷新当前文件夹", ShortcutAction.Refresh, "refresh");
        if (AppSettings.Current.IsExtensionEnabled("quick-look"))
        {
            AddCommand("快速预览选中项", ShortcutAction.QuickLook, "quick-look");
        }
        AddCommand("编辑地址栏", ShortcutAction.AddressBar, "address-bar");
        AddCommand("打开历史记录", ShortcutAction.History, "history");
        AddCommand("保存当前标签组为工作区", ShortcutAction.SaveWorkspace, "save-workspace");
        AddCommand("打开 / 切换工作区", ShortcutAction.OpenWorkspace, "open-workspace");

        // 命令面板只列已启用的扩展；关闭后立即从检索结果消失。
        foreach (var feature in ExtensionSettingsLogic.VisibleFeatures(
                     ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions))
        {
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Extension, feature.Title, feature.Description, feature.Id));
        }
        items.Add(new CommandPaletteItem(
            CommandPaletteKind.WindowCommand, "管理扩展…", "打开扩展开关中心",
            "manage-extensions"));

        foreach (var workspace in AppStorage.LoadWorkspaces()
                     .OrderByDescending(w => w.LastUsedAt))
        {
            if (string.IsNullOrWhiteSpace(workspace.Name)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Workspace, workspace.Name,
                $"工作区 · {workspace.Tabs.Count} 个标签", workspace.Name));
        }

        foreach (var tab in _tabs)
        {
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Tab, tab.Title, tab.CurrentPath, tab.CurrentPath));
        }

        foreach (var location in _recentLocations)
        {
            if (string.IsNullOrWhiteSpace(location.Path)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Recent, location.Path, "最近访问", location.Path));
            if (items.Count >= CommandPaletteLogic.MaxResults + 16) break;
        }

        return items;
    }

    private void ActivateCommandPaletteItem(CommandPaletteItem item)
    {
        switch (item.Kind)
        {
            case CommandPaletteKind.WindowCommand:
                RunCommandPaletteCommand(item.Target);
                break;
            case CommandPaletteKind.Extension:
                if (ExtensionsRegistry.Find(item.Target) is { } feature) LaunchExtension(feature);
                break;
            case CommandPaletteKind.Workspace:
                OpenNamedWorkspace(item.Target);
                break;
            case CommandPaletteKind.Tab:
                ActivateTabByPath(item.Target);
                break;
            case CommandPaletteKind.Recent:
                if (FocusedTab is { } tab) tab.NavigateTo(item.Target);
                else AddTab(item.Target);
                break;
        }
    }

    /// <summary>
    /// 面板命令与菜单/快捷键走同一段实现，不另写一套文件操作。
    /// 未知命令静默忽略（面板数据可能来自旧快照）。
    /// </summary>
    private void RunCommandPaletteCommand(string command)
    {
        switch (command)
        {
            case "new-tab":
                AddTab(AppSettings.Current.NewTabPath);
                break;
            case "close-tab":
                if (_active is { } active) CloseTab(active);
                break;
            case "manage-extensions":
                RefreshExtensionSwitchRows();
                ExtensionSwitchPopup.IsOpen = true;
                break;
            case "refresh":
                RefreshFocused();
                break;
            case "quick-look":
                ShowQuickLookForFocusedSelection();
                break;
            case "address-bar":
                ShowBreadcrumb(shouldEdit: true);
                break;
            case "history":
                ShowHistoryPage();
                break;
            case "save-workspace":
                SaveWorkspace_Click(this, new RoutedEventArgs());
                break;
            case "open-workspace":
                OpenWorkspace_Click(this, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>按路径激活已开标签；找不到（已关闭）时回到新建标签。</summary>
    private void ActivateTabByPath(string path)
    {
        var normalized = TrimTrailingSeparators(path);
        foreach (var tab in _tabs)
        {
            if (string.Equals(TrimTrailingSeparators(tab.CurrentPath), normalized,
                    StringComparison.OrdinalIgnoreCase))
            {
                ActivateTab(tab);
                return;
            }
        }
        AddTab(path);
    }

    private static string TrimTrailingSeparators(string? path)
        => (path ?? string.Empty).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // ---------- 外部集成协议（只读 + 导航，v1） ----------

    /// <summary>
    /// 处理一次 v1 协议请求（CLI 管道与 WM_COPYDATA 共用）：解析、执行、
    /// 有 reply 路径时写回响应，并把响应 JSON 返回给调用方。
    /// 协议白名单之外的文件系统写操作（删除/移动/重命名/粘贴）不会出现
    /// 在任何分支里。
    /// </summary>
    internal string HandleApiJson(string json)
    {
        if (!IntegrationApi.TryParseRequest(json, out var request, out var error))
        {
            return IntegrationApi.BuildErrorResponse("unknown", error);
        }

        var response = HandleApiRequest(request);
        IntegrationApi.WriteReplyIfRequested(request, response);
        return response;
    }

    private string HandleApiRequest(ApiRequest request)
    {
        switch (request.Command)
        {
            case "state":
                return IntegrationApi.BuildStateResponse(CaptureApiState());
            case "commands":
                return IntegrationApi.BuildCommandsResponse();
            case "open":
                if (string.IsNullOrWhiteSpace(request.Path)
                    || !Directory.Exists(request.Path))
                {
                    return IntegrationApi.BuildErrorResponse(
                        "open", "path must be an existing directory");
                }
                OpenPathInNewTab(request.Path);
                return IntegrationApi.BuildOkResponse("open");
            case "run":
                if (string.IsNullOrWhiteSpace(request.Id)
                    || !IntegrationApi.IsRunnableCommand(request.Id))
                {
                    return IntegrationApi.BuildErrorResponse(
                        "run", $"unknown or unsafe command {request.Id}");
                }
                RunApiCommand(request.Id);
                return IntegrationApi.BuildOkResponse("run");
            default:
                return IntegrationApi.BuildErrorResponse(request.Command, "unsupported cmd");
        }
    }

    /// <summary>与 IntegrationApi.Commands 一一对应；全是只读或纯导航。</summary>
    private void RunApiCommand(string id)
    {
        switch (id)
        {
            case "refresh":
                RefreshFocused();
                break;
            case "new-tab":
                AddTab(AppSettings.Current.NewTabPath);
                break;
            case "quick-look":
                ShowQuickLookForFocusedSelection();
                break;
        }
    }

    /// <summary>当前标签、工作区名、最近访问与双栏状态；不枚举 ExplorerBrowser 列表。</summary>
    internal ApiState CaptureApiState()
    {
        var tabs = new List<ApiTab>(_tabs.Count);
        var activeIndex = -1;
        for (var index = 0; index < _tabs.Count; index++)
        {
            var tab = _tabs[index];
            var active = ReferenceEquals(tab, _active);
            if (active) activeIndex = index;
            tabs.Add(new ApiTab(tab.CurrentPath, tab.Title, active));
        }

        var workspaces = AppStorage.LoadWorkspaces()
            .Select(workspace => workspace.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        var recent = _recentLocations
            .Take(20)
            .Select(location => location.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToList();

        return new ApiState(activeIndex, tabs, workspaces, recent, _secondPaneVisible);
    }
}

