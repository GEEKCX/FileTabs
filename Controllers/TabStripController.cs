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
/// 标签条领域：标签集合的创建/激活/关闭、惰性物化与加载浮层、统一宽度与
/// 标题栏布局、拖动排序、标题栏拖动窗口，以及按路径开标签。
/// 标签集合与"当前激活标签"是其余领域（双栏、地址栏、搜索、会话）的只读
/// 状态源，都从这里取。跨标签文件拖放在 TabDropCoordinator。
/// </summary>
internal sealed class TabStripController
{
    private readonly MainWindow _window;
    private bool _isClosing => _window.IsClosing;

    // 构造函数运行在窗口的 InitializeComponent 之前（XAML 加载期间就可能
    // 触发事件胶水），所以这里只订阅自己的集合与计时器，不碰任何控件。
    internal TabStripController(MainWindow window)
    {
        _window = window;
        _tabs.CollectionChanged += (_, _) =>
        {
            UpdateTabCount();
            UpdateTabWidth();
            UpdateTabSeparators();
        };
        _tabLoadingWatchdog.Tick += (_, _) => HandleTabLoadingTimeout();
        _tabHibernationTimer.Tick += (_, _) => HibernateIdleTabs();
        _tabHibernationTimer.Start();
        _tabHoverPrefetchTimer.Tick += (_, _) => CommitHoverPrefetch();
    }

    /// <summary>主标签栏的运行时集合；其它领域只读它，增删与激活一律走这里。</summary>
    internal ObservableCollection<BrowserTab> Tabs => _tabs;

    /// <summary>当前激活的标签。</summary>
    internal BrowserTab? Active => _active;

    /// <summary>窗口任意处的新按下让未触发的标题栏拖动失效。</summary>
    internal void CancelTitleBarDrag() => _isTitleBarDragArmed = false;

    /// <summary>整批替换标签（套用工作区）之前调用：停掉加载看门狗并清掉加载态。</summary>
    internal void ResetLoadingOverlay()
    {
        _tabLoadingWatchdog.Stop();
        _loadingTab = null;
    }

    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private BrowserTab? _active;
    private BrowserTab? _dragTab;
    private System.Windows.Point _dragStart;
    private bool _isDraggingTab;
    private System.Windows.Point _titleBarDragStart;
    private bool _isTitleBarDragArmed;
    private static readonly TimeSpan TabLoadingTimeout = TimeSpan.FromSeconds(3);
    private readonly DispatcherTimer _tabLoadingWatchdog = new() { Interval = TabLoadingTimeout };
    // 后台标签休眠：每 30 秒扫一次，活跃视图超过配额（最近使用的 8 个之外）
    // 且空闲满 2 分钟的标签才释放原生 shell 视图（每个标签数 MB），下次激活时
    // 重建。配额以内的标签永远不拆视图，切回零等待。
    private readonly DispatcherTimer _tabHibernationTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    // 休眠标签悬停预取：指针在休眠标签上停留约 0.2 秒才动手重建视图，
    // 只是划过标签条不会把一串标签全部重新物化。
    private readonly DispatcherTimer _tabHoverPrefetchTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(180),
    };
    private BrowserTab? _hoverPrefetchTarget;
    private BrowserTab? _loadingTab;
    private bool _loadingFallbackApplied;

    private void UpdateTabCount() => _window.TabCountText.Text = _tabs.Count.ToString();

    private void UpdateTabSeparators()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            _tabs[i].ShowSeparator = i > 0 && !_tabs[i].IsActive && !_tabs[i - 1].IsActive;
        }
    }

    internal void TabListButton_Click(object sender, RoutedEventArgs e)
    {
        _window.TabListMenu.PlacementTarget = _window.TabListButton;
        _window.TabListMenu.IsOpen = true;
    }

    internal void TabListMenu_Opened(object sender, RoutedEventArgs e)
    {
        _window.TabListMenu.Items.Clear();
        foreach (var tab in _tabs)
        {
            var item = new MenuItem
            {
                Header = tab.Title,
                IsChecked = tab.IsActive,
                ToolTip = tab.CurrentPath,
            };
            item.Click += (_, _) => ActivateTab(tab);
            _window.TabListMenu.Items.Add(item);
        }
    }

    // Sizes of the pieces WPF-UI puts to the right of the TitleBar Header.
    // Keep these in sync with MainWindow.xaml.
    private const double CaptionButtonWidth = 44;   // minimise / maximise / close
    private const double TabListButtonWidth = 44;
    private const double TabListButtonMargin = 6;
    private const double TitleBarTrailingChromeWidth =
        TabListButtonWidth + TabListButtonMargin + 3 * CaptionButtonWidth;

    internal const double TabScoopWidth = 8;
    private const double TabStripLeftInset = 8;
    private const double MenuButtonSlotWidth = 34;   // menu button 30 + right margin 4
    private const double NewTabButtonSlotWidth = 30; // new-tab button 30
    // Keep a bare patch of title bar next to the new-tab button so the window
    // can still be dragged when the tab strip is full.
    private const double TitleBarDragZoneWidth = 96;
    private const double TabMinWidth = 64;
    internal const double TabMaxWidth = 240;

    internal void UpdateTitleBarLayout()
    {
        double headerLeft;
        try
        {
            headerLeft = _window.TabBar.TransformToAncestor(_window.MainTitleBar).Transform(new System.Windows.Point()).X;
        }
        catch (InvalidOperationException)
        {
            return; // 还没挂进可视树
        }

        // Header 在 WPF-UI 模板里不定宽，内容多宽就撑多宽，会把右侧按钮挤出窗口，
        // 所以这里直接定死宽度。
        var available = _window.MainTitleBar.ActualWidth - headerLeft - TitleBarTrailingChromeWidth;
        if (available <= 0) return;
        _window.TabBar.Width = available;
    }

    /// <summary>
    /// 标签统一宽度：按标签区宽度均分，限制在 64~240。标签条宽度取实际内容
    /// 宽度，让 + 紧跟最后一块标签；内容放不下时收窄标签条，把 + 留在右端。
    /// </summary>
    internal void UpdateTabWidth()
    {
        var tabBarWidth = _window.TabBar.ActualWidth;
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
        _window.TabWidth = bodyWidth + 2 * TabScoopWidth;
        _window.IsTabCompact = bodyWidth < 112;

        var contentWidth = TabStripLeftInset + (_tabs.Count * bodyWidth) + TabScoopWidth;
        _window.TabStrip.Width = Math.Min(contentWidth, stripSpace);
    }

    // ---------- tabs ----------

    internal BrowserTab CreateTab(string path, string? title = null)
    {
        var tab = new BrowserTab(path, title);
        tab.ShellShortcutHandler = _window.ShortcutRouter.HandleShellKey;
        tab.NavigationCompleted += (_, _) =>
        {
            if (ReferenceEquals(_active, tab))
            {
                // NavigationComplete 只表示地址切换完成。宿主继续藏着，
                // 等列表出现内容或确认空目录后再揭开，避免空白列表露出来。
                _window.AddressOmniboxController.SyncNavigationBar();
                TryRevealLoadedTab(tab);
                if (!tab.IsPaneRebuildNavigation)
                    _window.NavigationHistory.RecordRecentLocation(tab.CurrentLocation);
            }
            _window.ApplySavedFolderView(tab);
            // 双栏联动：主窗格导航落地后让副窗格跟随（带预期导航防回环）。
            _window.DualPaneController.FollowPaneNavigation(tab);
            StartupTiming.Mark($"navigation-complete {tab.CurrentPath}");
            StartupTiming.Flush();
            _window.SessionCoordinator.MarkSessionDirty();
        };
        tab.ItemsPresented += (_, _) =>
        {
            if (ReferenceEquals(_active, tab)) TryRevealLoadedTab(tab);
        };
        tab.ViewEnumerationCompleted += (_, _) =>
        {
            if (ReferenceEquals(_active, tab)) TryRevealLoadedTab(tab);
        };
        tab.NavigationFailed += (_, _) =>
        {
            if (!ReferenceEquals(_active, tab)) return;
            if (tab.HasCompletedNavigation) tab.StopWaitingForViewContent();
            if (tab.Host is { } host) host.Visibility = Visibility.Visible;
            HideTabLoadingOverlay(tab);
        };
        tab.UnavailableFallbackApplied += (_, _) =>
        {
            if (ReferenceEquals(_active, tab)) _window.FileCommandCoordinator.UpdateStatusBar();
        };
        tab.ViewModeChanged += (mode, size) => _window.RememberFolderView(tab, mode, size);
        tab.NavigationStateChanged += (_, _) =>
        {
            if (ReferenceEquals(_active, tab)) _window.AddressOmniboxController.SyncNavigationBar();
        };
        tab.SelectionStateChanged += (_, _) =>
        {
            if (!ReferenceEquals(_active, tab)) return;
            _window.FileCommandCoordinator.SyncSelectionButtonsAndStatusBar();
        };
        _window.FileCommandCoordinator.AttachQuickLookKeys(tab);
        // 主窗格的 shell 视图拿到键盘焦点（WM_SETFOCUS）时清掉副窗格焦点
        // 标记；双栏下焦点来回移动靠这条路径保持 FocusedTab 正确。
        tab.ShellFocusEntered += (_, _) => _window.DualPaneController.OnPrimaryShellFocusEntered();
        // 文件列表空白处双击：按触发窗格（本标签）弹书签面板或返回上一级。
        tab.BlankAreaDoubleClicked += (_, _) => _window.FavoritesMenuController.OnBlankDoubleClick(tab);
        tab.ShellPointerPressed += (_, _) => _window.FavoritesMenuController.CloseIfOpen();
        _tabs.Add(tab);
        return tab;
    }

    internal void AddTab(string path)
    {
        var tab = CreateTab(path);
        ActivateTab(tab);
    }

    internal void EnsureTabMaterialized(
        BrowserTab tab,
        DispatcherPriority navigationPriority = DispatcherPriority.Background)
    {
        if (tab.IsMaterialized || _isClosing) return;
        if (!ReferenceEquals(_active, tab)) return;

        try
        {
            tab.Materialize();
            // 双栏时新物化的主窗格要立刻套上窗口级覆盖（预览/详细信息窗格、
            // 书签栏）；赶在首次导航之前设置，shell 建视图时直接按 Hide 建，
            // 不用再重建一次。单栏时这一步只是按用户设置重复设值。
            _window.DualPaneController.SyncWindowOverrides();
            StartupTiming.Mark($"tab-materialize {tab.Title}");
            if (tab.Host is { } host)
            {
                // 双栏时主窗格 host 必须落在 SplitLeftPane；单栏维持 ViewContainer。
                _window.DualPaneController.PrimaryHostContainer.Children.Add(host);
                host.Visibility = Visibility.Hidden;
            }
            _window.Dispatcher.BeginInvoke(
                navigationPriority,
                new Action(tab.StartInitialNavigation));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Tab materialization failed for {tab.CurrentPath}: {ex}");
            if (ReferenceEquals(_active, tab))
            {
                _tabLoadingWatchdog.Stop();
                _loadingTab = tab;
                _window.ShowTabError("无法打开此标签", ex.Message);
            }
        }
    }

    /// <summary>
    /// 悬停预取：指针在休眠标签上停留片刻后，把它的原生视图在后台重建出来
    /// （仍不可见、不改变激活标签）。随后点击时 <see cref="ActivateTab"/> 命中的
    /// 已经是物化（通常已导航完成）的标签，省掉切回时重建 shell 视图的等待。
    /// 未休眠的标签调用是空操作。
    /// </summary>
    internal void PrefetchTab(BrowserTab tab)
    {
        if (!AppSettings.Current.EnableHoverPrefetch) return;
        if (_isClosing || tab.IsMaterialized || ReferenceEquals(tab, _active)) return;
        if (!_tabs.Contains(tab)) return;

        try
        {
            tab.Materialize();
            // 休眠标签不在激活态，SyncWindowOverrides 管不到它；单独套上窗口级
            // 覆盖（双栏隐藏预览/详细信息窗格），赶在首次导航前设置，shell 建
            // 视图时直接按最终状态建，免得预取出来的视图再重建一次。
            _window.DualPaneController.ApplyWindowOverridesTo(tab);
            StartupTiming.Mark($"tab-prefetch {tab.Title}");
            if (tab.Host is { } host)
            {
                // 不能像普通后台标签那样把宿主设成 Hidden 塞进 ViewContainer：
                // WindowsFormsHost 只有可见时才会建出子 HWND，隐藏的宿主永远
                // 不物化 shell 视图（实测 handle 一直是 false）。放到窗口可视区
                // 之外的 PrefetchStage 并保持可见，视图才能真的建出来；激活该
                // 标签时 MoveActiveHost 会把它移回正常容器。
                _window.PrefetchStage.Children.Add(host);
                host.Visibility = Visibility.Visible;
            }
            // 预取视同一次“最近使用”：休眠计时器不能马上把刚预热的视图又拆掉
            // （用户很可能下一秒就点它）。
            tab.LastActivatedUtc = DateTime.UtcNow;
            _window.Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(tab.StartInitialNavigation));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Tab prefetch failed for {tab.CurrentPath}: {ex}");
            // 半成品视图不能留着：清干净，下次激活走正常的物化流程重建。
            _window.DualPaneController.DetachTabHost(tab);
            tab.Dispose();
        }
    }

    internal void ShowTabLoadingOverlay(BrowserTab tab)
    {
        if (!ReferenceEquals(_loadingTab, tab))
        {
            _loadingTab = tab;
            _loadingFallbackApplied = false;
            _window.ShowTabLoading($"正在加载 {tab.Title}…");
        }
        _window.TabLoadingOverlay.Visibility = Visibility.Visible;
        StartupTiming.Mark($"overlay-show {tab.Title}");
        RestartTabLoadingWatchdog(TabLoadingTimeout);
    }

    private void RestartTabLoadingWatchdog(TimeSpan interval)
    {
        _tabLoadingWatchdog.Stop();
        _tabLoadingWatchdog.Interval = interval;
        _tabLoadingWatchdog.Start();
    }

    private void HideTabLoadingOverlay(BrowserTab? tab = null)
    {
        if (tab is not null && !ReferenceEquals(_loadingTab, tab)) return;
        _tabLoadingWatchdog.Stop();
        StartupTiming.Mark($"overlay-hide {_loadingTab?.Title} fallback={_loadingFallbackApplied}");
        _loadingTab = null;
        _loadingFallbackApplied = false;
        _window.TabLoadingOverlay.Visibility = Visibility.Collapsed;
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
            // 地址已经切过去，但列表可能还在枚举。内容就绪才收遮罩；
            // 否则继续等，避免大目录在 3 秒时露出空白列表。等待有上限：
            // 有些位置不会报告枚举完成，超时后直接显示。
            var remaining = tab.RemainingViewContentWait;
            if (remaining > TimeSpan.Zero)
            {
                RestartTabLoadingWatchdog(remaining);
                return;
            }
            if (!tab.HasViewContentReady)
            {
                AppStorage.Log($"View enumeration wait timed out for {tab.CurrentPath}");
                tab.StopWaitingForViewContent();
            }
            TryRevealLoadedTab(tab);
            return;
        }
        if (_loadingFallbackApplied)
        {
            // Even This PC did not finish; keep the overlay so the empty HWND
            // area is never mistaken for an empty folder.
            _window.ShowTabError("无法打开此位置", "保存的路径暂时不可用，可尝试切换标签或在地址栏输入其他位置。");
            return;
        }

        _loadingFallbackApplied = true;
        StartupTiming.Mark($"overlay-fallback {tab.Title}");
        _window.ShowTabLoading("保存的路径暂时不可用，正在打开此电脑…");
        try
        {
            EnsureTabMaterialized(tab);
            tab.MarkUnavailable();
            tab.NavigateTo(BrowserTab.ThisPc);
            // If materialization had not reached the first navigation yet,
            // NavigateTo only updated the target; make sure it starts now.
            _window.Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(tab.StartInitialNavigation));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Fallback navigation failed for {tab.CurrentPath}: {ex}");
            HideTabLoadingOverlay();
            return;
        }
        RestartTabLoadingWatchdog(TabLoadingTimeout);
    }

    /// <summary>
    /// Entry point for command-line / pipe handoff and native Explorer
    /// takeover: open this folder in a new tab (or activate an existing one),
    /// optionally selecting <paramref name="revealPath"/> once the view is
    /// ready. <paramref name="prioritizeActivation"/> lifts the initial
    /// materialization/navigation off the Background queue so a takeover is
    /// not stuck behind idle work. Safe to call from any thread via
    /// Dispatcher.BeginInvoke in the caller.
    /// </summary>
    public void OpenPathInNewTab(
        string path, string? revealPath = null, bool prioritizeActivation = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!_window.Dispatcher.CheckAccess())
        {
            _ = _window.Dispatcher.BeginInvoke(
                () => OpenPathInNewTab(path, revealPath, prioritizeActivation));
            return;
        }
        _window.EnsureWindowVisibleAndForeground();
        // 正斜杠路径（JSON 客户端常见）也要与已开标签的规范路径比较，
        // 否则会对同一个目录重复开标签。
        var normalized = BrowserTab.NormalizeNavigationPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // TrimEnd turns "C:\" into "C:", which shell parsing treats as the
        // drive-relative current directory. Keep the root separator when the
        // tab is actually created; comparisons still use the trimmed form.
        var targetPath = normalized.Length == 2 && normalized[1] == ':'
            ? normalized + Path.DirectorySeparatorChar
            : normalized;
        var priority = prioritizeActivation
            ? DispatcherPriority.Loaded
            : DispatcherPriority.Background;
        var existing = _tabs.FirstOrDefault(t =>
        {
            var parsing = t.CurrentPath;
            return !string.IsNullOrEmpty(parsing) && string.Equals(
                parsing.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                normalized, StringComparison.OrdinalIgnoreCase);
        });
        if (existing is not null)
        {
            ActivateTab(existing, priority);
            existing.QueueReveal(normalized, revealPath);
        }
        else
        {
            // 待选目标必须在激活前挂上：激活会立刻调度物化与首导航，
            // 等到之后再挂就会错过 ViewEnumerationComplete。
            var tab = CreateTab(targetPath);
            tab.QueueReveal(normalized, revealPath);
            ActivateTab(tab, priority);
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
        if (!_window.Dispatcher.CheckAccess())
        {
            _ = _window.Dispatcher.BeginInvoke(() => NavigateActiveTabInPlace(path));
            return;
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        // 双栏时从哪个窗格打开就回到哪个窗格：副窗格里的双击/回车同样经
        // 系统重定向回到这里，不能一律改左栏（原来会改掉主窗格的位置）。
        if (_window.DualPaneController.IsSecondaryFocused
            && _window.DualPaneController.Secondary is not null)
        {
            _window.DualPaneController.NavigateSecondaryTo(path);
            return;
        }
        if (_active is null)
        {
            AddTab(path);
            return;
        }
        _active.NavigateTo(path);
    }

    internal void ActivateTab(
        BrowserTab tab,
        DispatcherPriority navigationPriority = DispatcherPriority.Background)
    {
        _window.AddressOmniboxController.CancelBreadcrumbInteraction();
        _window.NavigationHistory.CloseHistoryPage();
        foreach (var t in _tabs)
        {
            t.IsActive = ReferenceEquals(t, tab);
            // 悬停预取的宿主暂存在窗口外、必须保持可见（隐藏就不建 HWND，
            // 视图也就物化不出来）；它不在可视区，没必要跟着显隐。
            if (t.Host is { } host && !_window.DualPaneController.IsHostStaged(host))
            {
                host.Visibility = t.IsActive && t.HasCompletedNavigation && t.HasViewContentReady
                    ? Visibility.Visible
                    : Visibility.Hidden;
            }
        }
        _active = tab;
        UpdateTabSeparators();
        tab.LastActivatedUtc = DateTime.UtcNow;
        // 双栏开关只搬当时激活那个标签的宿主；切到另一个标签时它的宿主
        // 可能还留在另一个（此刻折叠的）容器里，直接显示会得到一块空白。
        // 按当前模式归位，Contains 判断保证重复调用幂等。
        _window.DualPaneController.MoveActiveHost(intoSplit: _window.DualPaneController.IsSecondPaneVisible);
        // 从悬停预取区搬回来的宿主还没被上面的循环动过可见性，按导航状态补一次：
        // 已导航完的立即可见，还在导航的先藏（外层有加载浮层），完成事件里会再显示。
        if (tab.Host is { } activeHost)
        {
            activeHost.Visibility = tab.HasCompletedNavigation && tab.HasViewContentReady
                ? Visibility.Visible
                : Visibility.Hidden;
        }
        UpdateTabCount();
        _window.AddressOmniboxController.SyncNavigationBar();
        _window.FileCommandCoordinator.UpdateStatusBar();
        _window.SessionCoordinator.MarkSessionDirty();
        StartupTiming.Mark($"tab-activate {tab.Title} materialized={tab.IsMaterialized} completed={tab.HasCompletedNavigation}");

        if (!tab.HasCompletedNavigation || !tab.HasViewContentReady)
        {
            ShowTabLoadingOverlay(tab);
            if (!tab.IsMaterialized)
            {
                // 解析（实测 431ms）和建视图（277ms）互不依赖，让解析立刻
                // 在后台起跑，别排在物化之后再串一遍。物化完成后的
                // StartInitialNavigation 会直接复用这次预热的结果。
                tab.PrewarmNavigation();
                _window.Dispatcher.BeginInvoke(
                    navigationPriority,
                    new Action(() => EnsureTabMaterialized(tab, navigationPriority)));
            }
            else
            {
                _window.Dispatcher.BeginInvoke(
                    navigationPriority,
                    new Action(tab.StartInitialNavigation));
            }
        }
        else
        {
            HideTabLoadingOverlay();
        }
        // 激活的标签若在标签条可视区外（标签多、窗口窄），把它滚进来。
        // 布局先刷新再取容器，否则 ItemContainerGenerator 还没生成对应项。
        _window.Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() => BringTabIntoView(tab)));
    }

    private void TryRevealLoadedTab(BrowserTab tab)
    {
        if (!ReferenceEquals(_active, tab) || !ReferenceEquals(_loadingTab, tab)) return;
        if (!tab.HasCompletedNavigation) return;
        if (!tab.HasViewContentReady) return;
        if (tab.Host is { } host) host.Visibility = Visibility.Visible;
        HideTabLoadingOverlay(tab);
        if (ReferenceEquals(_focusWhenRevealed, tab))
        {
            _focusWhenRevealed = null;
            var origin = _focusOrigin;
            _focusOrigin = null;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                // 加载期间用户去了地址栏或搜索框，就不抢焦点；按键本来就是在
                // 那个输入框里按下的，则照常把焦点交给文件列表。
                var focused = Keyboard.FocusedElement;
                if (ReferenceEquals(_active, tab) && !_isClosing
                    && (focused is not System.Windows.Controls.Primitives.TextBoxBase
                        || ReferenceEquals(focused, origin)))
                {
                    tab.FocusShellView();
                }
            }));
        }
    }

    private BrowserTab? _focusWhenRevealed;
    private IInputElement? _focusOrigin;

    /// <summary>
    /// 键盘切换或新建标签后，把焦点交给新标签的文件列表。原标签的宿主被隐藏
    /// 后焦点会落空，方向键和 Ctrl+C/V 都要再点一下才恢复。
    /// </summary>
    internal void FocusActiveWhenReady()
    {
        _focusWhenRevealed = null;
        _focusOrigin = Keyboard.FocusedElement;
        if (_active is not { } tab) return;
        if (tab.HasCompletedNavigation && tab.HasViewContentReady) tab.FocusShellView();
        else _focusWhenRevealed = tab;
    }

    internal void ActivateTabFromKeyboard(BrowserTab tab)
    {
        if (!ReferenceEquals(_active, tab)) ActivateTab(tab);
        FocusActiveWhenReady();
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
            if (_window.TabStrip.ItemContainerGenerator.ContainerFromIndex(index)
                is not FrameworkElement container) return;
            container.BringIntoView();
        }
        catch (Exception)
        {
            // 生成器在布局中途可能抛出；滚动失败不影响激活本身。
        }
    }

    /// <summary>
    /// Ctrl+Tab / Ctrl+Shift+Tab step through the open tabs and wrap around.
    /// </summary>
    internal void CycleTabBy(int direction)
    {
        if (_tabs.Count < 2 || _active is null) return;
        var index = _tabs.IndexOf(_active);
        if (index < 0) return;
        var next = (index + direction + _tabs.Count) % _tabs.Count;
        if (next == index) return;
        ActivateTabFromKeyboard(_tabs[next]);
    }

    /// <summary>Ctrl+1…9 直达标签。</summary>
    internal void ActivateTabByNumber(int number)
    {
        var index = ShortcutDescriber.TabIndexForNumber(number, _tabs.Count);
        if (index >= 0) ActivateTabFromKeyboard(_tabs[index]);
    }

    internal void MoveActiveTabBy(int direction)
    {
        if (_active is not { IsPinned: false } tab) return;
        var from = _tabs.IndexOf(tab);
        var target = ShortcutDescriber.MoveTarget(from, direction, _tabs.Count, _tabs.Count(t => t.IsPinned));
        if (from < 0 || target == from) return;
        _tabs.Move(from, target);
        _window.SessionCoordinator.MarkSessionDirty();
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => BringTabIntoView(tab)));
    }

    /// <summary>在当前标签右侧依次打开新标签，并切到第一个。</summary>
    internal void OpenTabsBesideActive(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var insertAt = _active is null ? _tabs.Count : _tabs.IndexOf(_active) + 1;
        insertAt = Math.Max(insertAt, _tabs.Count(t => t.IsPinned));
        BrowserTab? first = null;
        foreach (var path in paths)
        {
            var tab = CreateTab(path);
            _tabs.Move(_tabs.Count - 1, insertAt++);
            first ??= tab;
        }
        ActivateTabFromKeyboard(first!);
    }

    internal void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab.IsPinned) return;

        var wasActive = ReferenceEquals(_active, tab);
        var closedPath = tab.SessionPath;
        _tabs.Remove(tab);
        _window.DualPaneController.DetachTabHost(tab);
        if (ReferenceEquals(_loadingTab, tab)) HideTabLoadingOverlay();
        tab.Dispose();

        if (_tabs.Count == 0)
        {
            if (!string.IsNullOrEmpty(closedPath)) _window.SessionCoordinator.RememberClosedPath(closedPath);
            _window.SessionCoordinator.MarkSessionDirty();
            _window.Close();
            return;
        }
        if (wasActive)
        {
            ActivateTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
            // 被关标签的宿主已销毁，键盘焦点要还给新激活标签的 shell 视图，
            // 否则关闭后方向键/快捷键全部失效，直到用户再点一下。
            FocusActiveWhenReady();
        }
        if (!string.IsNullOrEmpty(closedPath)) _window.SessionCoordinator.RememberClosedPath(closedPath);
        _window.SessionCoordinator.SaveCurrentSession();
    }

    internal void NewTab_Click(object sender, RoutedEventArgs e) => AddTab(AppSettings.Current.NewTabPath);

    /// <summary>
    /// 后台标签休眠：释放非活动、已空闲超过阈值的标签的原生视图，内存从
    /// 数 MB/标签回落到元数据级。路径与标题保留；再次激活走正常的物化 +
    /// 预热流程重建，但滚动位置、选中项和导航历史不保留。
    /// </summary>
    private void HibernateIdleTabs()
    {
        if (_isClosing)
        {
            _tabHibernationTimer.Stop();
            return;
        }
        var maxLiveViews = PerformanceSettingsLogic.ResolveMaxLiveViews(AppSettings.Current.MaxLiveViews);
        if (_tabs.Count <= maxLiveViews) return;

        var candidates = new TabHibernationPolicy.Candidate[_tabs.Count];
        for (var index = 0; index < _tabs.Count; index++)
        {
            var tab = _tabs[index];
            candidates[index] = new TabHibernationPolicy.Candidate(
                tab.IsActive,
                tab.IsMaterialized,
                tab.HasCompletedNavigation,
                tab.DropTargetHint is not null,
                tab.LastActivatedUtc);
        }

        var idleThreshold = TimeSpan.FromSeconds(
            PerformanceSettingsLogic.ResolveIdleThresholdSeconds(AppSettings.Current.IdleThresholdSeconds));
        foreach (var index in TabHibernationPolicy.SelectForHibernation(
                     candidates, DateTime.UtcNow, maxLiveViews, idleThreshold))
        {
            var tab = _tabs[index];
            if (ReferenceEquals(tab, _loadingTab)) continue;
            _window.DualPaneController.DetachTabHost(tab);
            tab.Hibernate();
            AppStorage.Log($"Hibernated tab {tab.SessionPath}");
        }
    }

    internal void TabStripBackground_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // Only the bare strip background belongs to this handler; tabs, the
        // menu and the new-tab button bubble their own visuals.
        if (!ReferenceEquals(e.OriginalSource, _window.TabBar)) return;

        if (e.ClickCount == 2)
        {
            _window.WindowState = _window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        // TabBar now spans the whole title bar so the caption buttons stay on
        // screen, which leaves WPF-UI's TitleBar with no HTCAPTION area to drag
        // (it treats the entire Header as content). Arm a drag on the bare
        // background only; tabs, the menu and the new-tab button keep theirs.
        _titleBarDragStart = e.GetPosition(_window);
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

        var position = e.GetPosition(_window);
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
        if (_window.WindowState == WindowState.Maximized)
        {
            // DragMove keeps a maximized window in place; restore it under the
            // cursor first, the way a native caption drag does.
            var cursor = Mouse.GetPosition(_window);
            var horizontalRatio = _window.ActualWidth > 0 ? cursor.X / _window.ActualWidth : 0.5;
            var screen = _window.PointToScreen(cursor);
            var dpi = VisualTreeHelper.GetDpi(_window);
            _window.WindowState = WindowState.Normal;
            _window.Left = (screen.X / dpi.DpiScaleX) - (_window.Width * horizontalRatio);
            _window.Top = (screen.Y / dpi.DpiScaleY) - 16;
        }

        try
        {
            _window.DragWindow();
        }
        catch (InvalidOperationException)
        {
            // The button was released between the move and the drag call.
        }
    }

    // ui:TitleBar shows the window system menu on every right click bubbling up
    // to it, which swallows the per-tab context menu declared in the tab
    // template. Stop the event at the tab strip so the menu wins.
    internal void TabStrip_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    internal void TabStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (TryStartTitleBarDrag(e)) return;

        if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed) return;
        // Pinned tabs keep their slot, so they are not draggable.
        if (_dragTab.IsPinned) return;
        var delta = e.GetPosition(_window).X - _dragStart.X;
        if (!_isDraggingTab)
        {
            if (Math.Abs(delta) < SystemParameters.MinimumHorizontalDragDistance) return;
            _isDraggingTab = true;
        }

        var from = _tabs.IndexOf(_dragTab);
        if (from < 0) return;
        var tabWidth = 164d;
        if (_window.TabStrip.ItemContainerGenerator.ContainerFromItem(_dragTab) is FrameworkElement container)
            tabWidth = Math.Max(40, container.ActualWidth - 2 * TabScoopWidth - 12);
        var target = from + (int)Math.Floor(delta / tabWidth);
        // Never drag an unpinned tab into the pinned block.
        target = Math.Max(_tabs.Count(t => t.IsPinned), Math.Min(_tabs.Count - 1, target));
        if (target == from) return;

        _tabs.Move(from, target);
        _dragStart = e.GetPosition(_window);
    }

    internal void TabStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isTitleBarDragArmed = false;
        if (_dragTab is null) return;
        var tab = _dragTab;
        _dragTab = null;
        _isDraggingTab = false;
        _window.SessionCoordinator.MarkSessionDirty();
    }

    internal void TabItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            ActivateTab(tab);
            _dragTab = tab;
            _dragStart = e.GetPosition(_window);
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

    // ---------- 休眠标签悬停预取 ----------
    // 指针进入休眠标签先起计时，停留够久才重建视图；离开就取消。这样划过
    // 一排标签不会把它们全部重新物化，停在目标上则点击时已经就绪。

    internal void TabItem_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!AppSettings.Current.EnableHoverPrefetch) return;
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        if (tab.IsMaterialized || ReferenceEquals(tab, _active)) return;
        _hoverPrefetchTarget = tab;
        _tabHoverPrefetchTimer.Stop();
        _tabHoverPrefetchTimer.Start();
    }

    internal void TabItem_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        if (!ReferenceEquals(tab, _hoverPrefetchTarget)) return;
        _tabHoverPrefetchTimer.Stop();
        _hoverPrefetchTarget = null;
    }

    private void CommitHoverPrefetch()
    {
        _tabHoverPrefetchTimer.Stop();
        var tab = _hoverPrefetchTarget;
        _hoverPrefetchTarget = null;
        if (tab is not null) PrefetchTab(tab);
    }

    /// <summary>设置页关闭悬停预取后，清掉已经起跑的 180 ms 计时。</summary>
    internal void CancelHoverPrefetch()
    {
        _tabHoverPrefetchTimer.Stop();
        _hoverPrefetchTarget = null;
    }

    /// <summary>设置页改了存活配额/空闲阈值后立刻按新值评估一次休眠。</summary>
    internal void ReevaluateHibernation()
    {
        if (_isClosing) return;
        HibernateIdleTabs();
    }

    // The tab strip lives inside ui:TitleBar, whose own right-click handling
    // wins over the implicit ContextMenu channel, so open the menu explicitly.
    internal void TabItem_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } element) return;
        menu.PlacementTarget = element;
        if (element.DataContext is BrowserTab tab) _window.ExtensionToolbarCoordinator.SyncTabMenu(menu, tab);
        _window.ShortcutRouter.SyncMenuHints(menu.Items);
        menu.IsOpen = true;
        e.Handled = true;
    }

    internal void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab }) CloseTab(tab);
    }

    // Pinned tabs form a block at the front: pinning appends to that block,
    // unpinning drops the tab right after it.
    internal void TabPin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        MoveToPinnedSlot(tab);
    }

    internal void TogglePin(BrowserTab tab)
    {
        tab.IsPinned = !tab.IsPinned;
        MoveToPinnedSlot(tab);
    }

    private void MoveToPinnedSlot(BrowserTab tab)
    {
        var from = _tabs.IndexOf(tab);
        if (from < 0) return;

        var pinnedCount = _tabs.Count(t => t.IsPinned);
        var target = tab.IsPinned ? pinnedCount - 1 : pinnedCount;
        if (target != from) _tabs.Move(from, target);
        _window.SessionCoordinator.MarkSessionDirty();
    }

    internal void TabCloseOthers_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        CloseOtherTabs(tab);
    }

    internal void CloseOtherTabs(BrowserTab tab)
    {
        foreach (var other in _tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
        {
            CloseTab(other);
        }
    }

    internal void TabCloseRight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        CloseTabsToRight(tab);
    }

    internal void CloseTabsToRight(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        for (var i = _tabs.Count - 1; i > index; i--)
        {
            CloseTab(_tabs[i]);
        }
    }

    internal void TabDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        AddTab(tab.CurrentPath);
    }

    // Open a folder as a tab, reusing an existing tab that already shows it.
    internal void OpenFolderTab(string folderPath)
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
}

