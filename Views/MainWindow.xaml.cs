using System.Collections.ObjectModel;
using System.ComponentModel;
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
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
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

public partial class MainWindow : FluentWindow
{
    // ---------- 领域对象装配 ----------
    // 窗口自身只保留 XAML 事件胶水、WndProc 钩子、启动与窗口放置、外观/视图
    // 菜单的套用；标签、双栏、地址栏、导航历史、跨标签拖放、书签、快捷键、
    // 会话、搜索、文件命令与扩展工具栏的状态和决策都在各自的
    // Controller / Coordinator 里。
    // 显式构造函数注入，不引入 DI 容器。
    internal TabStripController TabStripController { get; }
    internal DualPaneController DualPaneController { get; }
    internal AddressOmniboxController AddressOmniboxController { get; }
    internal NavigationHistory NavigationHistory { get; }
    internal TabDropCoordinator TabDropCoordinator { get; }
    internal BookmarkController BookmarkController { get; }
    internal ShortcutRouter ShortcutRouter { get; }
    internal SessionCoordinator SessionCoordinator { get; }
    internal OmniboxSearchCoordinator OmniboxSearchCoordinator { get; }
    internal FileCommandCoordinator FileCommandCoordinator { get; }
    internal ExtensionToolbarCoordinator ExtensionToolbarCoordinator { get; }
    internal FavoritesMenuController FavoritesMenuController { get; }

    /// <summary>窗口已关闭：各领域据此停止向 UI 回写。</summary>
    internal bool IsClosing { get; private set; }

    // The crash handler and the "restore latest backup" action must not let
    // the normal close path write in-memory data over the files just saved or
    // restored. Set before the one allowed save/shutdown.
    internal bool SkipDataSaveOnExit { get; set; }

    private bool _forceExit;
    private bool _isSessionEnding;

    /// <summary>正在把持久化的外观设置镜像到控件：此时勾选处理器不得回写设置或重建 shell 视图。</summary>
    internal bool IsApplyingAppearanceSettings { get; private set; }

    private readonly ExplorerCaptureService _captureService = new();
    private Rect _normalWindowBounds;
    // Size-move loop state: a border drag resizes the shell view on every
    // tick, so the body is hidden until the drag ends (see WndProcHook).
    private bool _inSizeMove;
    private bool _shellViewsSuppressed;
    private int _sizeMoveStartClientWidth;
    private int _sizeMoveStartClientHeight;
    // Polls the left button while a size-move loop is running; some drags end
    // without WM_EXITSIZEMOVE and must not leave the body collapsed.
    private readonly DispatcherTimer _sizeMoveWatchdog = new() { Interval = TimeSpan.FromMilliseconds(150) };
    // 隐藏到托盘 60 秒后清缓存/GC/修剪工作集；重新显示立即取消。
    private readonly IdleMemoryTrimmer _idleMemoryTrimmer;

    public MainWindow()
    {
        StartupTiming.Mark("mainwindow-ctor-begin");
        // 领域对象必须先于 XAML 构造：加载 XAML 本身就会触发事件处理器
        // （例如 IsChecked="True" 立刻 raise Checked），胶水在那个时刻就要能
        // 找到它们。所以各领域的构造函数只订阅自己的计时器与集合事件，
        // 绝不碰控件；与控件相关的接线统一放在 InitializeComponent 之后。
        TabStripController = new TabStripController(this);
        DualPaneController = new DualPaneController(this);
        AddressOmniboxController = new AddressOmniboxController(this);
        NavigationHistory = new NavigationHistory(this);
        TabDropCoordinator = new TabDropCoordinator(this);
        BookmarkController = new BookmarkController(this);
        ShortcutRouter = new ShortcutRouter(this);
        SessionCoordinator = new SessionCoordinator(this);
        OmniboxSearchCoordinator = new OmniboxSearchCoordinator(this);
        FileCommandCoordinator = new FileCommandCoordinator(this);
        ExtensionToolbarCoordinator = new ExtensionToolbarCoordinator(this);
        FavoritesMenuController = new FavoritesMenuController(this);
        InitializeComponent();
        ApplyPerformanceVisualSettings();
        // Popup 点空白处自动关闭时不经过取消按钮，需要在这里统一清掉重命名目标。
        RenamePopup.Closed += (_, _) => BookmarkController.OnRenamePopupClosed();
        StartupTiming.Mark("mainwindow-xaml-loaded");
        TabStrip.ItemsSource = TabStripController.Tabs;
        BookmarkStrip.ItemsSource = BookmarkController.Items;
        BookmarkController.Items.CollectionChanged += (_, _) => FileCommandCoordinator.UpdatePasteButton();

        Activated += (_, _) => FileCommandCoordinator.UpdatePasteButton();

        Loaded += (_, _) => Startup();
        ThemeManager.ThemeApplied += RefreshSearchBoxThemeBrushes;
        Closed += (_, _) => ThemeManager.ThemeApplied -= RefreshSearchBoxThemeBrushes;
        ToolbarMenu.Opened += (_, _) => SyncToolbarMenuState();
        SizeChanged += (_, _) => OmniboxSearchCoordinator.UpdateSearchLayout();
        // 双栏随窗口宽度折叠/展开：只有阈值比较，没跨过滞回阈值时立即返回。
        SizeChanged += (_, _) => DualPaneController.OnWindowWidthChanged(ActualWidth);
        // 扩展图标只在开关变化时重建，窗口缩放这里只算可见数量。
        SizeChanged += (_, _) => ExtensionToolbarCoordinator.UpdateExtensionToolbarLayout();
        ExtensionToolbarCoordinator.InitializeExtensionUi();
        // 用 TitleBar 自己的 SizeChanged：窗口的 SizeChanged 里 ActualWidth
        // 还是上一次布局的值，拖窗口时会一直落后一步，右边按钮会被挤出去。
        MainTitleBar.SizeChanged += (_, _) => TabStripController.UpdateTitleBarLayout();
        TabBar.SizeChanged += (_, _) => TabStripController.UpdateTabWidth();
        // 宽度不够时把长路径折叠成「…」，窗口 resize 时重算（任务2）。
        BreadcrumbBar.SizeChanged += (_, _) => AddressOmniboxController.ApplyBreadcrumbDisplay();
        SizeChanged += (_, _) => TrackNormalWindowBounds();
        LocationChanged += (_, _) => TrackNormalWindowBounds();
        StateChanged += (_, _) => TrackNormalWindowBounds();
        Closing += OnMainWindowClosing;
        Closed += (_, _) => _captureService.Dispose();
        Closed += (_, _) => IsClosing = true;
        Closed += (_, _) => FileCommandCoordinator.CancelFolderSizeSummary();
        // 副窗格的 shell 子类化和 COM 对象不依赖窗口关闭流程，统一在这里释放。
        Closed += (_, _) => DualPaneController.DisposeSecondary();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += MainWindow_PreviewMouseDown;
        Deactivated += (_, _) => AddressOmniboxController.CancelBreadcrumbInteraction();
        SourceInitialized += (_, _) => ((HwndSource?)PresentationSource.FromVisual(this))?.AddHook(WndProcHook);

        if (!AppSettings.Current.DeferEverythingProbe)
        {
            OmniboxSearchCoordinator.ProbeEverythingAvailability();
        }
        _ = CheckForUpdatesOnStartupAsync();
        _sizeMoveWatchdog.Tick += (_, _) => HandleSizeMoveWatchdog();
        _captureService.NewExplorerWindow += OnExplorerWindowCaptured;
        _idleMemoryTrimmer = new IdleMemoryTrimmer(IdleMemoryTrimmer.TrimIdleMemory);
        // WPF keeps IsVisible true while minimized, so IsVisibleChanged alone
        // never schedules the trim. Low-memory machines often leave the window
        // minimized for a long time, which is exactly when the shell view's
        // pages can be handed back to the system.
        IsVisibleChanged += (_, _) => UpdateIdleTrimmerVisibility();
        StateChanged += (_, _) => UpdateIdleTrimmerVisibility();
        Closed += (_, _) => _idleMemoryTrimmer.Dispose();
        FileCommandCoordinator.UpdatePasteButton();
        RestoreWindowPlacement();
        StartupTiming.Mark("mainwindow-ctor-end");
    }

    /// <summary>是否只隐藏到托盘：托盘退出与系统关机/注销必须放行。</summary>
    internal static bool ShouldHideToTray(bool closeToTray, bool forceExit, bool isSessionEnding)
        => closeToTray && !forceExit && !isSessionEnding;

    private bool _shutdownFlushed;
    private bool _maximizedBeforeMinimize;

    /// <summary>
    /// 退出前落盘。窗口正常关闭会走 OnMainWindowClosing；系统注销和
    /// Application.Shutdown()（安装更新）不会触发 Closing，由这里补上。
    /// 幂等，重复调用只写一次。
    /// </summary>
    internal void FlushForShutdown()
    {
        if (SkipDataSaveOnExit || _shutdownFlushed) return;
        _shutdownFlushed = true;
        SessionCoordinator.FlushSessionBeforeClose();
        SaveWindowPlacement();
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        // 缩托盘期间进程仍存活，但断电/强杀同样会丢数据，所以两条路径都先落盘。
        FlushForShutdown();
        if (!ShouldHideToTray(AppSettings.Current.CloseToTray, _forceExit, _isSessionEnding))
        {
            return;
        }
        e.Cancel = true;
        (System.Windows.Application.Current as App)?.DropPoints.EnsurePersistentTray();
        Hide();
    }

    /// <summary>托盘「退出 FileTabs」等主动退出路径调用：绕过缩托盘，真正关闭窗口。</summary>
    internal void ForceClose()
    {
        _forceExit = true;
        Close();
    }

    /// <summary>系统关机/注销时调用：放行关闭，避免 CloseToTray 阻断关机。</summary>
    internal void AllowExit() => _isSessionEnding = true;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        StartupTiming.Mark("first-render");
        StartupTiming.Flush();
    }

    // 最小化时 WPF 仍报告 IsVisible=true；对空闲瘦身来说它等同于隐藏。
    private void UpdateIdleTrimmerVisibility()
        => _idleMemoryTrimmer?.SetVisible(IsVisible && WindowState != WindowState.Minimized);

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

    public static readonly DependencyProperty TabWidthProperty = DependencyProperty.Register(
        nameof(TabWidth), typeof(double), typeof(MainWindow),
        new PropertyMetadata(TabStripController.TabMaxWidth + 2 * TabStripController.TabScoopWidth));

    /// <summary>统一后的单块标签宽度，绑定在标签模板上。含左右各 8px 的反向外圆弧落位。</summary>
    public double TabWidth
    {
        get => (double)GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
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
        ViewContainer.Visibility = DualPaneController.IsSecondPaneVisible
            ? Visibility.Collapsed
            : Visibility.Visible;
        SplitPaneHost.Visibility = DualPaneController.IsSecondPaneVisible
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

    // ---------- WndProc 钩子 ----------
    // 调整大小的防闪烁时序与快捷键/集成协议的分发都在这一个钩子里，刻意
    // 留在窗口类中，不随领域迁走。

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_KEYDOWN = 0x0100;
        const int WM_SIZE = 0x0005;
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;

        if (IsClosing) return IntPtr.Zero;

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

        // 按住不放的重复键（lParam bit 30）不重复触发快捷键。
        if (((long)lParam & (1L << 30)) != 0) return IntPtr.Zero;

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
        var key = ShortcutRouter.ToKey((int)wParam);
        var textEditingFocus = Keyboard.FocusedElement
            is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox;
        if (ShellShortcutRouting.TextEditingClaimsArrow(textEditingFocus, key, modifiers))
        {
            return IntPtr.Zero;
        }
        if (ShortcutRouter.DispatchShortcut(modifiers, key, shift)) handled = true;
        return IntPtr.Zero;
    }

    private const int VkControlKey = 0x11;
    private const int VkAltKey = 0x12;
    private const int VkShiftKey = 0x10;

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    internal static bool RefreshTab(BrowserTab tab, ShellObject? location = null)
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
        BookmarkController.LoadBookmarks();
        NavigationHistory.LoadRecentLocations();
        if (AppSettings.Current.RestoreLastSession)
        {
            SessionCoordinator.RestoreSession();
        }
        else
        {
            TabStripController.AddTab(AppSettings.Current.NewTabPath);
        }
        StartupTiming.Mark("session-restored");
        // 双栏状态在会话恢复之后套用：副窗格路径独立于标签会话，
        // ShowSecondPane 才不会和 RestoreLastSession 互相干扰。
        if (AppSettings.Current.ShowSecondPane)
        {
            DualPaneController.SetSecondPaneVisible(true);
        }
        // 单栏启动时也要把联动开关的可见性与选中态对齐设置（按钮在
        // XAML 里默认折叠，设置里真开着双栏时 SetSecondPaneVisible 已同步）。
        DualPaneController.UpdateSyncPaneButton();
        ApplyCaptureExplorerSetting();
        TabStripController.UpdateTitleBarLayout();
        TabStripController.UpdateTabWidth();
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
        var hasSavedPosition = WindowPlacementLogic.HasSavedPosition(
            settings.WindowLeft, settings.WindowTop);
        var candidate = new Rect(
            hasSavedPosition
                ? settings.WindowLeft
                : virtualBounds.Left + ((virtualBounds.Width - width) / 2),
            hasSavedPosition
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
        _maximizedBeforeMinimize = settings.WindowMaximized;
        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void TrackNormalWindowBounds()
    {
        if (WindowState == WindowState.Minimized) return;
        _maximizedBeforeMinimize = WindowState == WindowState.Maximized;
        if (WindowState != WindowState.Normal) return;
        // 静默启动会把最大化窗口临时降为 Normal 再 Show，此时尚未布局，
        // ActualWidth 为 0；别用它覆盖已经恢复好的正常窗口宽度。
        if (ActualWidth <= 0) return;
        _normalWindowBounds = new Rect(Left, Top, ActualWidth, Height);
    }

    private void SaveWindowPlacement()
    {
        if (SkipDataSaveOnExit) return;
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, Height)
            : _normalWindowBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var settings = AppSettings.Current;
        settings.WindowLeft = bounds.Left;
        settings.WindowTop = bounds.Top;
        settings.WindowWidth = bounds.Width;
        settings.WindowHeight = bounds.Height;
        // 最小化时 WindowState 不是 Maximized，用最小化前的状态，避免
        // "最大化 → 最小化 → 关闭"把最大化偏好丢掉。
        settings.WindowMaximized = _maximizedBeforeMinimize;
        AppStorage.SaveSettings(settings);
    }

    /// <summary>主标签栏的全部标签，外加副窗格（若已开启）：外观/视图广播用。</summary>
    private IEnumerable<BrowserTab> AllTabs()
    {
        foreach (var tab in TabStripController.Tabs) yield return tab;
        if (DualPaneController.Secondary is { } secondary) yield return secondary;
    }

    private void ApplyAppearanceSettings()
    {
        BookmarkController.ApplyBookmarkBarVisibility(AppSettings.Current.ShowBookmarkBar);
        SyncAppearanceMenuChecks();
        if (!Enum.TryParse<AppTheme>(AppSettings.Current.Theme, out var parsedTheme))
        {
            parsedTheme = AppTheme.FollowSystem;
        }
        StartupTiming.Mark("theme-apply-begin");
        ThemeManager.Apply(parsedTheme);
        RefreshSearchBoxThemeBrushes();
        StartupTiming.Mark("theme-apply-end");
        foreach (var tab in AllTabs())
        {
            tab.ApplyShellTheme();
            // Pane visibility is only applied by the checkbox handlers, so a
            // persisted "off" would otherwise leave the pane visible at startup.
            tab.ApplyDetailsPaneVisibility(AppSettings.Current.ShowDetailsPane);
            tab.ApplyPreviewPaneVisibility(AppSettings.Current.ShowPreviewPane);
        }
        OmniboxSearchCoordinator.ApplySearchSort();
    }

    /// <summary>
    /// 把外观相关的菜单勾选同步为当前设置。IsChecked 会同步触发 Checked/Unchecked
    /// 处理器，所以用 IsApplyingAppearanceSettings 屏蔽副作用，实际可见性由调用方显式套用。
    /// </summary>
    private void SyncAppearanceMenuChecks()
    {
        IsApplyingAppearanceSettings = true;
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
            IsApplyingAppearanceSettings = false;
        }
    }

    /// <summary>
    /// Wpf.Ui 4.3.0 的 TextBox 模板在内部用 DynamicResource 读取
    /// TextControl* 画刷；主题切换时把 FileTabs 蓝灰调色板的颜色写进
    /// SearchBox 的局部资源，使搜索栏与地址栏保持同一色系。
    /// </summary>
    private void RefreshSearchBoxThemeBrushes()
    {
        var res = SearchBox.Resources;
        var appResources = System.Windows.Application.Current.Resources;
        var field = (SolidColorBrush)appResources["FileTabs.FieldFillBrush"];
        var hover = (SolidColorBrush)appResources["FileTabs.FieldHoverBrush"];
        var divider = (SolidColorBrush)appResources["FileTabs.DividerBrush"];
        var muted = (SolidColorBrush)appResources["FileTabs.ChromeMutedTextBrush"];
        SetLocalBrush(res, "TextControlBackground", field.Color);
        SetLocalBrush(res, "TextControlBackgroundPointerOver", hover.Color);
        SetLocalBrush(res, "TextControlBackgroundFocused", field.Color);
        SetLocalBrush(res, "TextControlElevationBorderBrush", divider.Color);
        SetLocalBrush(res, "ControlStrokeColorDefaultBrush", divider.Color);
        SetLocalBrush(res, "TextControlPlaceholderForeground", muted.Color);
    }

    private static void SetLocalBrush(ResourceDictionary resources, string key, System.Windows.Media.Color color)
    {
        if (resources[key] is SolidColorBrush brush && !brush.IsFrozen)
        {
            brush.Color = color;
        }
    }

    private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A new click anywhere invalidates a title-bar drag armed by a press
        // whose release we never saw (e.g. the pointer left the title bar).
        TabStripController.CancelTitleBarDrag();

        // A click anywhere outside the address bar cancels a pending segment
        // navigation before its 250ms window expires.
        AddressOmniboxController.CancelPendingBreadcrumbUnless(BreadcrumbBar.IsMouseOver);
    }

    /// <summary>
    /// 退出/崩溃前把 600ms 防抖里挂着的最后一次视图变更落盘。否则切完视图
    /// 立刻关窗口时，这次选择永远写不进 settings.json。
    /// </summary>
    internal void FlushFolderViewSave()
    {
        if (_folderViewSaveTimer is not { IsEnabled: true }) return;
        _folderViewSaveTimer.Stop();
        AppStorage.SaveSettings(AppSettings.Current);
    }

    // ---------- 对外入口 ----------
    // App、设置页与集成 API 调用的稳定门面：签名与拆分前一致，实现随领域
    // 迁走，调用方不需要知道内部分工。

    /// <summary>崩溃恢复前同步落盘会话。</summary>
    public void FlushSessionForCrash() => SessionCoordinator.FlushSessionForCrash();

    /// <summary>恢复备份已写回、即将重启：抑制常规的关闭时保存。</summary>
    public void PrepareForDataRestore() => SessionCoordinator.PrepareForDataRestore();

    /// <summary>用户取消或恢复失败：恢复常规保存。</summary>
    public void ResumeDataSavingAfterRestoreCancel()
        => SessionCoordinator.ResumeDataSavingAfterRestoreCancel();

    /// <summary>设置页确定后调用，立即让新快捷键绑定生效。</summary>
    internal void RefreshShortcuts() => ShortcutRouter.RefreshShortcuts();

    /// <summary>命令行 / 管道交来的路径：在新标签打开，或激活已有的同路径标签。</summary>
    public void OpenPathInNewTab(string path) => TabStripController.OpenPathInNewTab(path);

    /// <summary>文件夹 + 要在其中选中的文件（/select、原生资源管理器接管）。</summary>
    public void OpenPathInNewTab(string path, string? revealPath)
        => TabStripController.OpenPathInNewTab(path, revealPath, prioritizeActivation: true);

    /// <summary>
    /// 后台接管（捕获外部 Explorer、CLI/管道）时把窗口真正带到前台。
    /// 静默启动的实例从未显示过，只 Activate 会激活一个不可见的窗口；
    /// 最小化时 Activate 也不会还原。
    /// </summary>
    internal void EnsureWindowVisibleAndForeground(bool ensureTab = false)
    {
        if (IsClosing) return;
        if (ensureTab && TabStripController.Tabs.Count == 0)
        {
            TabStripController.AddTab(AppSettings.Current.NewTabPath);
        }
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (ForegroundActivation.IsForeground(hwnd)) return;
        Activate();
        if (ForegroundActivation.IsForeground(hwnd)) return;
        // 发起打开动作的软件通常正持有前台锁，Activate 会被拒绝；交给
        // ForegroundActivation 逐级解锁，最后用短暂 Topmost 翻转兜底 z-order。
        if (ForegroundActivation.BringToForeground(hwnd)) return;
        Topmost = true;
        Topmost = false;
        Activate();
        if (!ForegroundActivation.IsForeground(hwnd))
        {
            AppStorage.Log(
                $"Foreground handoff failed: target=0x{hwnd.ToInt64():X} " +
                $"foreground=0x{ForegroundActivation.GetForegroundWindowHandle().ToInt64():X}");
        }
    }

    /// <summary>来自本程序自己 shell 视图的文件夹激活：当前标签原地导航。</summary>
    public void NavigateActiveTabInPlace(string path) => TabStripController.NavigateActiveTabInPlace(path);

    /// <summary>DragMove 是 protected 的；标签条领域经此发起标题栏拖动。</summary>
    internal void DragWindow() => DragMove();

    // ---------- native Explorer takeover ----------

    private void OnExplorerWindowCaptured(int hwnd, ExplorerCaptureTarget target)
    {
        // The service already hid and closed the external window. Marshalled
        // to the UI thread; Send priority so the tab starts before idle work.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            if (!AppSettings.Current.CaptureExplorer || IsClosing) return;
            try
            {
                TabStripController.OpenPathInNewTab(
                    target.FolderPath, target.RevealPath, prioritizeActivation: true);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Capture {target.FolderPath} (hwnd={hwnd}) failed: {ex.Message}");
            }
        }));
    }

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

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>打开设置窗口（工具栏菜单与收藏夹菜单「选项」共用）。</summary>
    internal void OpenSettings()
    {
        var wasDark = ThemeManager.IsDarkActive();
        var nativeCommandBar = AppSettings.Current.ShowNativeCommandBar;
        var previewPane = AppSettings.Current.ShowPreviewPane;
        var detailsPane = AppSettings.Current.ShowDetailsPane;
        var bookmarkBar = AppSettings.Current.ShowBookmarkBar;
        var nativeSidebar = AppSettings.Current.ShowNativeSidebar;
        var extensionsBefore = ExtensionsRegistry.Snapshot().ToDictionary(
            feature => feature.Id,
            feature => AppSettings.Current.IsExtensionEnabled(feature.Id));
        var performanceBefore = CapturePerformanceSnapshot();
        var window = new SettingsWindow { Owner = this };
        window.ShowDialog();
        if (window.DialogResult == true)
        {
            ExtensionToolbarCoordinator.ApplyExtensionsFromSettings(extensionsBefore);
        }
        ApplyCaptureExplorerSetting();
        if (window.DialogResult == true)
        {
            ApplyPerformanceSettingsAfterDialog(performanceBefore);
        }
        // 搜索排序开关改动后立即生效，不必等重启。
        OmniboxSearchCoordinator.ApplySearchSort();
        // 比有效深浅而不是主题字符串：深色 → 跟随系统（系统也是深色）无需重建视图。
        // 进程级 preferred app mode 只在 shell 新建视图时读取，旧 ExplorerBrowser
        // 实例缓存主题，重新导航仍会停在旧配色；有效深浅变化时整只拆掉重建。
        var themeChanged = ThemeManager.IsDarkActive() != wasDark;
        if (themeChanged)
        {
            foreach (var tab in TabStripController.Tabs)
            {
                if (!tab.IsMaterialized) continue;
                DualPaneController.DetachTabHost(tab);
                tab.Hibernate();
                if (ReferenceEquals(tab, TabStripController.Active))
                {
                    TabStripController.ShowTabLoadingOverlay(tab);
                    TabStripController.EnsureTabMaterialized(tab);
                }
            }
            DualPaneController.RebuildSecondaryForTheme();
        }
        SyncAppearanceMenuChecks();
        if (!themeChanged && AppSettings.Current.ShowNativeCommandBar != nativeCommandBar)
        {
            foreach (var tab in AllTabs())
            {
                tab.ApplyNativeCommandBarVisibility(AppSettings.Current.ShowNativeCommandBar);
            }
        }
        if (!themeChanged && AppSettings.Current.ShowNativeSidebar != nativeSidebar)
        {
            foreach (var tab in AllTabs())
            {
                tab.ApplyNativeSidebarVisibility(AppSettings.Current.ShowNativeSidebar);
            }
        }
        if (!themeChanged && AppSettings.Current.ShowPreviewPane != previewPane)
        {
            foreach (var tab in AllTabs())
            {
                tab.ApplyPreviewPaneVisibility(AppSettings.Current.ShowPreviewPane);
            }
        }
        if (AppSettings.Current.ShowDetailsPane != detailsPane)
        {
            if (!themeChanged)
            {
                foreach (var tab in AllTabs())
                {
                    tab.ApplyDetailsPaneVisibility(AppSettings.Current.ShowDetailsPane);
                }
            }
            FileCommandCoordinator.UpdateStatusBar();
        }
        // 设置窗口里改的双栏覆盖开关（双栏时隐藏书签栏等）立即套到本窗口；
        // 预览/详细信息/书签栏在双栏显示期间也在这里收敛回「隐藏」或按设置显示。
        DualPaneController.SyncWindowOverrides();
    }

    private void ToolbarMenuButton_Click(object sender, RoutedEventArgs e)
    {
        SyncToolbarMenuState();
        ToolbarMenu.PlacementTarget = ToolbarMenuButton;
        ToolbarMenu.IsOpen = true;
    }
    internal void SyncToolbarMenuState()
    {
        ReopenClosedTabMenuItem.IsEnabled = SessionCoordinator.RecentlyClosed.Count > 0;
        OpenTerminalMenuItem.IsEnabled = TabStripController.Active?.CurrentLocation is not null;
        QuickLookMenuItem.Visibility = AppSettings.Current.IsExtensionEnabled("quick-look")
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private DispatcherTimer? _statusHintTimer;

    /// <summary>2 秒后自动消失的轻提示，不打断操作也不弹模态框。</summary>
    /// <summary>
    /// 启动后 10 秒的静默更新检查（PRD 3.3）：距上次检查不足 24 小时就跳过；
    /// 任何失败只写 app.log，不弹窗。发现新版本只在状态栏提示，不打断用户。
    /// </summary>
    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (!AppSettings.Current.AutoCheckUpdates) return;
        if (AppSettings.Current.LastUpdateCheckUtc is { } checkedAt
            && DateTime.UtcNow - checkedAt < TimeSpan.FromHours(24))
        {
            return;
        }
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            if (IsClosing || SkipDataSaveOnExit) return;
            var result = await UpdateService.CheckAsync(
                UpdateService.DefaultFeedUrl,
                UpdateService.CurrentVersion,
                AppSettings.Current.SkippedUpdateVersion,
                CancellationToken.None);
            if (IsClosing || SkipDataSaveOnExit) return;
            switch (result.Outcome)
            {
                case UpdateCheckOutcome.Available:
                    RememberUpdateCheck();
                    ShowStatusHint($"发现新版本 v{result.Manifest!.Version}（在设置 → 更新中安装）");
                    break;
                case UpdateCheckOutcome.UpToDate:
                case UpdateCheckOutcome.Skipped:
                    RememberUpdateCheck();
                    break;
                default:
                    AppStorage.Log($"update check failed: {result.Error}");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppStorage.Log($"update check failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void RememberUpdateCheck()
    {
        AppSettings.Current.LastUpdateCheckUtc = DateTime.UtcNow;
        AppStorage.SaveSettings(AppSettings.Current);
    }

    internal void ShowStatusHint(string message)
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

    private void ShowNativeSidebar_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || IsApplyingAppearanceSettings) return;
        var visible = ShowNativeSidebarMenuItem.IsChecked;
        AppSettings.Current.ShowNativeSidebar = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyNativeSidebarVisibility(visible);
    }

    private void ShowNativeCommandBar_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || IsApplyingAppearanceSettings) return;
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
        if (DualPaneController.FocusedTab is null || sender is not MenuItem { Tag: string tag }) return;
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
        if (AppSettings.Current.DisableThumbnailViews
            && PerformanceSettingsLogic.IsThumbnailViewTag(tag))
        {
            mode = ExplorerBrowserViewMode.Details;
            thumbnailSize = null;
        }
        DualPaneController.FocusedTab.SetViewMode(mode, thumbnailSize);
        SyncViewMenuChecks();
        // 菜单项点击后焦点在 WPF 菜单上，文件视图收不到快捷键；归还焦点。
        FileCommandCoordinator.FocusFocusedShellView();
    }

    // The shell owns the real view state and may cluster two modes under one
    // radio choice, so a best-effort match is all the check marks can show.
    private void SyncViewMenuChecks()
    {
        var current = DualPaneController.FocusedTab?.Browser is { IsHandleCreated: true } browser
            ? browser.ContentOptions.ViewMode
            : ExplorerBrowserViewMode.Auto;
        var thumbnailSize = 0;
        if (DualPaneController.FocusedTab?.Browser is { IsHandleCreated: true } activeBrowser)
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
        var disableThumbnails = AppSettings.Current.DisableThumbnailViews;
        foreach (var item in ViewMenu.Items.OfType<MenuItem>())
        {
            if (item.Tag is not string tag) continue;
            if (PerformanceSettingsLogic.IsThumbnailViewTag(tag))
            {
                item.IsEnabled = !disableThumbnails;
            }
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

    internal void RememberFolderView(BrowserTab tab, ExplorerBrowserViewMode mode, int? thumbnailSize)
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

    internal void StopFolderViewSaveTimer() => _folderViewSaveTimer?.Stop();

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

    internal void ApplySavedFolderView(BrowserTab tab)
    {
        _applyingFolderView = true;
        try
        {
            if (AppSettings.Current.DisableThumbnailViews)
            {
                // 禁用缩略图视图时连 shell 文件夹模板的大图标也一起覆盖掉，
                // 导航落地后强制详细信息，避免记住的/模板的缩略图模式偷偷生效。
                tab.SetViewMode(ExplorerBrowserViewMode.Details, null);
                return;
            }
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
        if (!IsLoaded || IsApplyingAppearanceSettings) return;
        var visible = ShowDetailsPaneMenuItem.IsChecked;
        AppSettings.Current.ShowDetailsPane = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyDetailsPaneVisibility(visible);
        // 双栏两栏都在显示时详细信息窗格被临时强制隐藏：菜单只更新设置，
        // 实际可见性按覆盖规则收敛（退出双栏时才真正显示出来）。
        DualPaneController.SyncWindowOverrides();
        FileCommandCoordinator.UpdateStatusBar();
    }

    private void ShowPreviewPane_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || IsApplyingAppearanceSettings) return;
        var visible = ShowPreviewPaneMenuItem.IsChecked;
        AppSettings.Current.ShowPreviewPane = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        foreach (var tab in AllTabs()) tab.ApplyPreviewPaneVisibility(visible);
        // 同详细信息窗格：双栏两栏显示时仍被临时强制隐藏。
        DualPaneController.SyncWindowOverrides();
    }

    // ---------- DropPoint ----------

    private void DropPointButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppSettings.Current.IsExtensionEnabled("droppoint"))
        {
            ShowStatusHint("请先在“扩展”开关中心开启 DropPoint 拖放中转。");
            return;
        }
        (System.Windows.Application.Current as App)?.DropPoints.ShowPadForMainWindow();
    }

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
                TabStripController.OpenPathInNewTab(request.Path);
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
                FileCommandCoordinator.RefreshFocused();
                break;
            case "new-tab":
                TabStripController.AddTab(AppSettings.Current.NewTabPath);
                break;
            case "quick-look":
                FileCommandCoordinator.ShowQuickLookForFocusedSelection();
                break;
        }
    }

    /// <summary>
    /// 当前标签、工作区名、最近访问与双栏状态；不枚举 ExplorerBrowser 列表。
    /// 另附搜索面板快照，同样是只读的状态文字。
    /// </summary>
    internal ApiState CaptureApiState()
    {
        var tabs = new List<ApiTab>(TabStripController.Tabs.Count);
        var activeIndex = -1;
        for (var index = 0; index < TabStripController.Tabs.Count; index++)
        {
            var tab = TabStripController.Tabs[index];
            var active = ReferenceEquals(tab, TabStripController.Active);
            if (active) activeIndex = index;
            tabs.Add(new ApiTab(tab.CurrentPath, tab.Title, active));
        }

        var workspaces = AppStorage.LoadWorkspaces()
            .Select(workspace => workspace.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        var recent = NavigationHistory.RecentLocations
            .Take(20)
            .Select(location => location.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToList();

        var search = OmniboxSearchCoordinator.Snapshot();
        return new ApiState(activeIndex, tabs, workspaces, recent, DualPaneController.IsSecondPaneVisible)
        {
            Search = new ApiSearchState(
                search.Backend == SearchBackend.None ? null : search.Backend.ToString().ToLowerInvariant(),
                search.Query, search.Count, search.Status),
        };
    }

    // ---------- XAML 事件胶水 ----------
    // XAML 里的声明式绑定与拆分前逐字一致；窗口侧每个处理器只有一行转发，
    // 实现都在注释标出的领域对象里。

    // TabStripController
    private void TabStripBackground_MouseDown(object sender, MouseButtonEventArgs e) => TabStripController.TabStripBackground_MouseDown(sender, e);
    private void TabStrip_RightButtonUp(object sender, MouseButtonEventArgs e) => TabStripController.TabStrip_RightButtonUp(sender, e);
    private void TabStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e) => TabStripController.TabStrip_PreviewMouseMove(sender, e);
    private void TabStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => TabStripController.TabStrip_MouseLeftButtonUp(sender, e);
    // TabDropCoordinator：跨标签文件拖放
    private void TabBar_DragEnter(object sender, DragEventArgs e) => TabDropCoordinator.TabBar_DragEnter(sender, e);
    private void TabBar_DragOver(object sender, DragEventArgs e) => TabDropCoordinator.TabBar_DragOver(sender, e);
    private void TabBar_DragLeave(object sender, DragEventArgs e) => TabDropCoordinator.TabBar_DragLeave(sender, e);
    private void TabBar_Drop(object sender, DragEventArgs e) => TabDropCoordinator.TabBar_Drop(sender, e);
    private void TabItem_MouseDown(object sender, MouseButtonEventArgs e) => TabStripController.TabItem_MouseDown(sender, e);
    private void TabItem_MouseEnter(object sender, MouseEventArgs e) => TabStripController.TabItem_MouseEnter(sender, e);
    private void TabItem_MouseLeave(object sender, MouseEventArgs e) => TabStripController.TabItem_MouseLeave(sender, e);
    private void TabItem_RightButtonUp(object sender, MouseButtonEventArgs e) => TabStripController.TabItem_RightButtonUp(sender, e);
    private void TabClose_Click(object sender, RoutedEventArgs e) => TabStripController.TabClose_Click(sender, e);
    private void TabPin_Click(object sender, RoutedEventArgs e) => TabStripController.TabPin_Click(sender, e);
    private void TabCloseOthers_Click(object sender, RoutedEventArgs e) => TabStripController.TabCloseOthers_Click(sender, e);
    private void TabCloseRight_Click(object sender, RoutedEventArgs e) => TabStripController.TabCloseRight_Click(sender, e);
    private void TabDuplicate_Click(object sender, RoutedEventArgs e) => TabStripController.TabDuplicate_Click(sender, e);
    private void NewTab_Click(object sender, RoutedEventArgs e) => TabStripController.NewTab_Click(sender, e);
    private void TabListButton_Click(object sender, RoutedEventArgs e) => TabStripController.TabListButton_Click(sender, e);
    private void TabListMenu_Opened(object sender, RoutedEventArgs e) => TabStripController.TabListMenu_Opened(sender, e);

    // DualPaneController
    private void SecondPaneButton_Click(object sender, RoutedEventArgs e) => DualPaneController.SecondPaneButton_Click(sender, e);
    private void SyncPaneButton_Click(object sender, RoutedEventArgs e) => DualPaneController.SyncPaneButton_Click(sender, e);
    private void SplitPaneSplitter_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => DualPaneController.SplitPaneSplitter_DragStarted(sender, e);
    private void SplitPaneSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => DualPaneController.SplitPaneSplitter_DragCompleted(sender, e);
    private void SecondaryBack_Click(object sender, RoutedEventArgs e) => DualPaneController.SecondaryBack_Click(sender, e);
    private void SecondaryForward_Click(object sender, RoutedEventArgs e) => DualPaneController.SecondaryForward_Click(sender, e);
    private void SecondaryUp_Click(object sender, RoutedEventArgs e) => DualPaneController.SecondaryUp_Click(sender, e);
    private void SecondaryRefresh_Click(object sender, RoutedEventArgs e) => DualPaneController.SecondaryRefresh_Click(sender, e);
    private void SecondaryPathText_Click(object sender, MouseButtonEventArgs e) => DualPaneController.SecondaryPathText_Click(sender, e);
    private void SecondaryPathBox_KeyDown(object sender, KeyEventArgs e) => DualPaneController.SecondaryPathBox_KeyDown(sender, e);
    private void SecondaryPathBox_LostFocus(object sender, RoutedEventArgs e) => DualPaneController.SecondaryPathBox_LostFocus(sender, e);

    // AddressOmniboxController：地址栏、面包屑与导航按钮
    private void Back_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.Back_Click(sender, e);
    private void Forward_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.Forward_Click(sender, e);
    private void Up_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.Up_Click(sender, e);
    private void Refresh_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.Refresh_Click(sender, e);
    private void CopyAddress_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.CopyAddress_Click(sender, e);
    private void EditAddress_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.EditAddress_Click(sender, e);
    private void Go_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.Go_Click(sender, e);
    private void AddressBox_KeyDown(object sender, KeyEventArgs e) => AddressOmniboxController.AddressBox_KeyDown(sender, e);
    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e) => AddressOmniboxController.AddressBox_PreviewKeyDown(sender, e);
    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressOmniboxController.AddressBox_LostKeyboardFocus(sender, e);
    private void AddressBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => AddressOmniboxController.AddressBox_TextChanged(sender, e);
    private void AddressBox_MouseDoubleClick(object sender, MouseButtonEventArgs e) => AddressOmniboxController.AddressBox_MouseDoubleClick(sender, e);
    private void AddressSuggestList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => AddressOmniboxController.AddressSuggestList_PreviewMouseLeftButtonUp(sender, e);
    private void BreadcrumbBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => AddressOmniboxController.BreadcrumbBar_MouseLeftButtonDown(sender, e);
    private void BreadcrumbPart_Click(object sender, MouseButtonEventArgs e) => AddressOmniboxController.BreadcrumbPart_Click(sender, e);
    private void BreadcrumbEllipsis_Click(object sender, MouseButtonEventArgs e) => AddressOmniboxController.BreadcrumbEllipsis_Click(sender, e);
    private void BreadcrumbChevron_Click(object sender, MouseButtonEventArgs e) => AddressOmniboxController.BreadcrumbChevron_Click(sender, e);
    private void HiddenBreadcrumb_Click(object sender, RoutedEventArgs e) => AddressOmniboxController.HiddenBreadcrumb_Click(sender, e);

    // NavigationHistory：最近访问与历史记录抽屉
    private void RecentLocationsButton_Click(object sender, RoutedEventArgs e) => NavigationHistory.RecentLocationsButton_Click(sender, e);
    private void RecentLocationsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => NavigationHistory.RecentLocationsList_PreviewMouseLeftButtonUp(sender, e);
    private void RecentLocationsList_PreviewKeyDown(object sender, KeyEventArgs e) => NavigationHistory.RecentLocationsList_PreviewKeyDown(sender, e);
    private void RecentLocationsOpenFullPage_Click(object sender, RoutedEventArgs e) => NavigationHistory.RecentLocationsOpenFullPage_Click(sender, e);
    private void HistoryPageClose_Click(object sender, RoutedEventArgs e) => NavigationHistory.HistoryPageClose_Click(sender, e);
    private void HistorySearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => NavigationHistory.HistorySearchBox_TextChanged(sender, e);
    private void HistorySearchBox_KeyDown(object sender, KeyEventArgs e) => NavigationHistory.HistorySearchBox_KeyDown(sender, e);
    private void HistoryItems_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => NavigationHistory.HistoryItems_PreviewMouseLeftButtonUp(sender, e);
    private void HistoryItems_PreviewKeyDown(object sender, KeyEventArgs e) => NavigationHistory.HistoryItems_PreviewKeyDown(sender, e);

    // OmniboxSearchCoordinator
    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => OmniboxSearchCoordinator.SearchBox_TextChanged(sender, e);
    private void SearchBox_KeyDown(object sender, KeyEventArgs e) => OmniboxSearchCoordinator.SearchBox_KeyDown(sender, e);
    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => OmniboxSearchCoordinator.SearchBox_LostKeyboardFocus(sender, e);
    private void SearchToggleButton_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchToggleButton_Click(sender, e);
    private void SearchPanelClose_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchPanelClose_Click(sender, e);
    private void SearchTypeFilter_Changed(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchTypeFilter_Changed(sender, e);
    private void SearchScopeButton_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchScopeButton_Click(sender, e);
    private void SearchResults_PreviewMouseDown(object sender, MouseButtonEventArgs e) => OmniboxSearchCoordinator.SearchResults_PreviewMouseDown(sender, e);
    private void SearchResults_PreviewKeyDown(object sender, KeyEventArgs e) => OmniboxSearchCoordinator.SearchResults_PreviewKeyDown(sender, e);
    private void SearchResultOpen_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchResultOpen_Click(sender, e);
    private void SearchResultOpenContaining_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchResultOpenContaining_Click(sender, e);
    private void SearchResultCopyPath_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.SearchResultCopyPath_Click(sender, e);
    private void OpenEverything_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => OmniboxSearchCoordinator.OpenEverything_Click(sender, e);
    private void LearnEverything_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => OmniboxSearchCoordinator.LearnEverything_Click(sender, e);
    private void LocalSearchDismiss_Changed(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.LocalSearchDismiss_Changed(sender, e);
    private void LocalSearchStop_Click(object sender, RoutedEventArgs e) => OmniboxSearchCoordinator.LocalSearchStop_Click(sender, e);

    // BookmarkController
    private void BookmarkBar_DragOver(object sender, DragEventArgs e) => BookmarkController.BookmarkBar_DragOver(sender, e);
    private void BookmarkBar_Drop(object sender, DragEventArgs e) => BookmarkController.BookmarkBar_Drop(sender, e);
    private void Bookmark_MouseDown(object sender, MouseButtonEventArgs e) => BookmarkController.Bookmark_MouseDown(sender, e);
    private void BookmarkStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e) => BookmarkController.BookmarkStrip_PreviewMouseMove(sender, e);
    private void BookmarkStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => BookmarkController.BookmarkStrip_MouseLeftButtonUp(sender, e);
    private void BookmarkOpen_Click(object sender, RoutedEventArgs e) => BookmarkController.BookmarkOpen_Click(sender, e);
    private void BookmarkOpenNewTab_Click(object sender, RoutedEventArgs e) => BookmarkController.BookmarkOpenNewTab_Click(sender, e);
    private void BookmarkOpenContaining_Click(object sender, RoutedEventArgs e) => BookmarkController.BookmarkOpenContaining_Click(sender, e);
    private void BookmarkRename_Click(object sender, RoutedEventArgs e) => BookmarkController.BookmarkRename_Click(sender, e);
    private void BookmarkDelete_Click(object sender, RoutedEventArgs e) => BookmarkController.BookmarkDelete_Click(sender, e);
    private void RenameBox_KeyDown(object sender, KeyEventArgs e) => BookmarkController.RenameBox_KeyDown(sender, e);
    private void RenameOk_Click(object sender, RoutedEventArgs e) => BookmarkController.RenameOk_Click(sender, e);
    private void RenameCancel_Click(object sender, RoutedEventArgs e) => BookmarkController.RenameCancel_Click(sender, e);
    private void ShowBookmarkBar_Changed(object sender, RoutedEventArgs e) => BookmarkController.ShowBookmarkBar_Changed(sender, e);

    // FileCommandCoordinator
    private void NewFolderButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.NewFolderButton_Click(sender, e);
    private void CutButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.CutButton_Click(sender, e);
    private void CopyButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.CopyButton_Click(sender, e);
    private void PasteButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.PasteButton_Click(sender, e);
    private void DeleteButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.DeleteButton_Click(sender, e);
    private void RenameButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.RenameButton_Click(sender, e);
    private void OpenTerminal_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.OpenTerminal_Click(sender, e);
    private void PropertiesButton_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.PropertiesButton_Click(sender, e);
    private void QuickLookMenuItem_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.QuickLookMenuItem_Click(sender, e);
    private void CopyToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.CopyToOtherPaneMenuItem_Click(sender, e);
    private void MoveToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e) => FileCommandCoordinator.MoveToOtherPaneMenuItem_Click(sender, e);

    // ShortcutRouter（PreviewKeyDown 在构造函数里挂接）
    private void OnPreviewKeyDown(object sender, KeyEventArgs e) => ShortcutRouter.OnPreviewKeyDown(sender, e);
    private void CommandPalette_Click(object sender, RoutedEventArgs e) => ShortcutRouter.CommandPalette_Click(sender, e);

    // SessionCoordinator
    private void ReopenClosedTab_Click(object sender, RoutedEventArgs e) => SessionCoordinator.ReopenClosedTab_Click(sender, e);
    private void SaveWorkspace_Click(object sender, RoutedEventArgs e) => SessionCoordinator.SaveWorkspace_Click(sender, e);
    private void OpenWorkspace_Click(object sender, RoutedEventArgs e) => SessionCoordinator.OpenWorkspace_Click(sender, e);

    // ExtensionToolbarCoordinator
    private void ExtensionsButton_Click(object sender, RoutedEventArgs e) => ExtensionToolbarCoordinator.ExtensionsButton_Click(sender, e);
    private void ExtensionToggle_Changed(object sender, RoutedEventArgs e) => ExtensionToolbarCoordinator.ExtensionToggle_Changed(sender, e);
    private void ExtensionOpenButton_Click(object sender, RoutedEventArgs e) => ExtensionToolbarCoordinator.ExtensionOpenButton_Click(sender, e);
    private void ExtensionOverflowButton_Click(object sender, RoutedEventArgs e) => ExtensionToolbarCoordinator.ExtensionOverflowButton_Click(sender, e);

    // FavoritesMenuController（文件列表空白处双击弹出的收藏夹菜单）
    private void FavoritesMenuItem_Click(object sender, RoutedEventArgs e) => FavoritesMenuController.Item_Click(sender, e);
    private void FavoritesMenuRow_MouseEnter(object sender, MouseEventArgs e) => FavoritesMenuController.RowMouseEnter(sender, e);
    private void FavoritesMenuRow_MouseLeave(object sender, MouseEventArgs e) => FavoritesMenuController.RowMouseLeave(sender, e);
    private void FavoritesSubmenuItem_Click(object sender, RoutedEventArgs e) => FavoritesMenuController.SubmenuItem_Click(sender, e);
    private void FavoritesMenu_PreviewKeyDown(object sender, KeyEventArgs e) => FavoritesMenuController.PreviewKeyDown(sender, e);
    private void FavoritesMenuPopup_Closed(object? sender, EventArgs e) => FavoritesMenuController.OnPrimaryPopupClosed();
}

