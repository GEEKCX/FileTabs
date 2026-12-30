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
/// 双栏领域：副窗格的创建与销毁、主窗格宿主在单栏/双栏容器间换父级、
/// 焦点窗格仲裁（<see cref="FocusedTab"/>）、双栏联动（同步浏览）与副窗格
/// 自己的精简导航栏。文件操作、状态栏、视图菜单都按 FocusedTab 分发。
/// </summary>
internal sealed class DualPaneController
{
    private readonly MainWindow _window;

    // 只读别名：当前激活标签由标签条持有；副窗格不在标签体系里。
    private BrowserTab? _active => _window.TabStripController.Active;
    private bool _isClosing => _window.IsClosing;

    internal DualPaneController(MainWindow window)
    {
        _window = window;
    }

    /// <summary>副窗格标签；双栏关闭时为 null。它绝不进入标签条与会话。</summary>
    internal BrowserTab? Secondary => _secondary;

    internal bool IsSecondPaneVisible => _secondPaneVisible;

    /// <summary>
    /// 双栏此刻是否真的显示在界面上。窗口太窄时双栏会被折成单栏：用户仍是
    /// 双栏模式（开关保持选中、副窗格保留），但界面上只有主窗格。搜索面板
    /// 让位这类"按实际布局算宽度"的地方必须用它，不能再用 IsSecondPaneVisible。
    /// </summary>
    internal bool IsSecondPaneDisplayed => _secondPaneVisible && !_collapsedForWidth;

    /// <summary>窗口关闭时释放副窗格的 shell 子类化与 COM 对象。</summary>
    internal void DisposeSecondary() => _secondary?.Dispose();

    // 双栏视图状态。副窗格是独立 BrowserTab，绝不进入 _tabs / 标签栏 /
    // BuildSessionData；_active 的语义保持"当前窗格 = 当前激活标签"不变，
    // 需要按焦点分发的地方（文件操作、状态栏、视图菜单）显式走 FocusedTab。
    private BrowserTab? _secondary;
    private bool _secondaryHasFocus;
    private bool _secondPaneVisible;
    // 窗口太窄，双栏暂时折成单栏：副窗格只隐藏，不销毁、不改 SecondPanePath。
    private bool _collapsedForWidth;
    // 折叠时把主窗格（激活标签）的原生导航树也临时收起来，内容区占满整窗；
    // 拉宽后按用户设置恢复。只跟随折叠状态，不写 AppSettings.ShowNativeSidebar。
    private bool _primaryPaneNavTreeHiddenForWidth;
    // 双栏两栏实际显示时的窗口级 UI 覆盖：两个原生预览/详细信息窗格都临时
    // 隐藏（每个窗格一个 ExplorerBrowser，双栏时一起弹很占宽度），书签栏也
    // 临时隐藏。只改内存态，不写 AppSettings，也不缓存覆盖状态。
    // 双栏联动的"预期导航"槽：联动发起导航前记下目标路径，那一侧的
    // NavigationCompleted 消费它并跳过反向同步，两个窗格因此不会互相弹回。
    private string? _expectedPrimarySyncPath;
    private string? _expectedSecondarySyncPath;
    // 副窗格从 SecondPanePath 建出来后的第一趟导航是恢复，不是用户切换。
    private bool _secondaryInitialNavigationDone;

    // ---------- 双栏视图 ----------

    /// <summary>
    /// 焦点所在的窗格：副窗格 shell 视图持焦点时返回副窗格，否则返回当前
    /// 激活标签。文件操作、状态栏、视图菜单按它分发；导航栏同步、标签
    /// 切换、会话保存必须继续锚定 _active（语义不动，避免大面积重构）。
    /// 判定本体是 DualPaneLogic.ResolveFocusedTab，可脱离窗口单测。
    /// </summary>
    internal BrowserTab? FocusedTab
        => DualPaneLogic.ResolveFocusedTab(_secondaryHasFocus, _active, _secondary);

    /// <summary>双栏时主窗格 host 的实际容器；单栏时仍是 ViewContainer。</summary>
    internal System.Windows.Controls.Grid PrimaryHostContainer
        => _secondPaneVisible ? _window.SplitLeftPane : _window.ViewContainer;

    internal void SecondPaneButton_Click(object sender, RoutedEventArgs e)
        => SetSecondPaneVisible(!_secondPaneVisible);

    // ---------- 双栏联动（同步浏览） ----------

    /// <summary>联动开关只在双栏时出现：单栏没有"另一窗格"可同步。</summary>
    internal void UpdateSyncPaneButton()
    {
        if (_window.SyncPaneButton is null) return;
        _window.SyncPaneButton.Visibility = _secondPaneVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        _window.SyncPaneButton.IsChecked = _secondPaneVisible && AppSettings.Current.SyncSecondPane;
        _window.ExtensionToolbarCoordinator.UpdateExtensionToolbarLayout();
    }

    internal void SyncPaneButton_Click(object sender, RoutedEventArgs e)
    {
        // 启动期间控件的 Checked 事件可能先于 IsLoaded，不写设置。
        if (!_window.IsLoaded) return;
        var enabled = _window.SyncPaneButton.IsChecked == true && _secondPaneVisible;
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
    internal void FollowPaneNavigation(BrowserTab navigated)
    {
        if (!AppSettings.Current.SyncSecondPane || !_secondPaneVisible) return;
        if (_skipFollowOnce)
        {
            _skipFollowOnce = false;
            if (ReferenceEquals(navigated, _secondary)) _secondaryInitialNavigationDone = true;
            return;
        }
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
    private void ShowSyncHint(string message) => _window.ShowStatusHint(message);

    /// <summary>
    /// 双栏开关。两个容器互斥显示，主窗格 host 在 ViewContainer 与
    /// SplitLeftPane 之间换父级（WindowsFormsHost 会重建子 HWND，shell
    /// 视图重绘一次，低频操作可接受）；副窗格走"关闭即销毁、开启即重建"
    /// ——ExplorerBrowser 的 HWND 复活路径不可靠（airspace 历史问题多），
    /// 重建比复用宿主安全，位置从 SecondPanePath 恢复。
    /// </summary>
    internal void SetSecondPaneVisible(bool show)
    {
        if (show == _secondPaneVisible) return;
        _secondPaneVisible = show;
        // 同步开关选中态；启动路径在 XAML 连接前可能调用，判空。
        if (_window.SecondPaneButton is { } btn) btn.IsChecked = show;
        if (show)
        {
            _window.EnsureSplitPane();
            // 窄窗口打开双栏：按折叠状态开局（开关仍选中，先只显示主窗格，
            // 拉宽后由 OnWindowWidthChanged 自动展开）。
            _collapsedForWidth = DualPaneWidthLogic.IsCollapsedAtStartup(_window.ActualWidth);
            if (!EnsureSecondaryCreated())
            {
                // 副窗格创建失败：回滚开关，保持单栏，不留下空白右半屏
                // 和无法重试的"已开启"状态。
                _secondPaneVisible = false;
                _collapsedForWidth = false;
                if (_window.SecondPaneButton is { } revertButton) revertButton.IsChecked = false;
                UpdateSyncPaneButton();
                return;
            }
            // 先让容器起来再搬宿主：搬的时候 host 的目标父级必须已处于
            // 可见状态，否则 WindowsFormsHost 会在折叠容器里建出 HWND，
            // 出现"切到双栏但左半边空白"。
            _window.SplitPaneHost.Visibility = Visibility.Visible;
            _window.ViewContainer.Visibility = Visibility.Collapsed;
            MoveActiveHost(intoSplit: true);
            ApplySplitColumns();
            SyncWindowOverrides();
            SyncSecondaryNavigationBar();
            if (_collapsedForWidth) ShowSyncHint(CollapsedForWidthHint);
        }
        else
        {
            _secondaryHasFocus = false;
            _collapsedForWidth = false;
            SaveSecondPanePath();
            if (_secondary is { } tab)
            {
                if (tab.Host is { } host) _window.SplitRightPane.Children.Remove(host);
                tab.Dispose();
            }
            _secondary = null;
            _secondaryInitialNavigationDone = false;
            // 与开启时同理反着来：先把单栏容器恢复可见，再把宿主搬回来。
            _window.ViewContainer.Visibility = Visibility.Visible;
            MoveActiveHost(intoSplit: false);
            _window.SplitPaneHost.Visibility = Visibility.Collapsed;
            SyncWindowOverrides();
        }
        AppSettings.Current.ShowSecondPane = show;
        AppStorage.SaveSettings(AppSettings.Current);
        UpdateSyncPaneButton();
        // 焦点标记在开启时为"主窗格"、关闭时已复位，这里统一刷一次视觉，
        // 免得副窗格刚出现时两侧都停留在 XAML 的默认（非活动）样式。
        UpdatePaneFocusVisuals();
        // 双栏的最小宽度需求变了：已打开的搜索面板按新宽度收缩或折叠。
        _window.OmniboxSearchCoordinator.UpdateSearchColumnWidth();
        // 状态栏跟随焦点窗格；副窗格刚销毁时焦点标记已复位，立即同步一次。
        _window.FileCommandCoordinator.QueueStatusBarUpdate();
    }

    /// <summary>
    /// 创建副窗格。复用 BrowserTab 拿到导航、历史、子类化快捷键、主题等
    /// 全部能力，但绝不 _tabs.Add：不进标签栏、不进 ActivateTab 的
    /// IsActive 循环、不进 BuildSessionData。
    /// </summary>
    private bool EnsureSecondaryCreated()
    {
        if (_secondary is not null) return true;
        _secondaryInitialNavigationDone = false;
        _secondaryRestored = false;
        var tab = new BrowserTab(AppSettings.Current.SecondPanePath);
        // 副窗格不再重复一棵原生导航树：窗口不宽时主窗格那棵已经够用，
        // 两栏里各来一棵会把内容区挤成四栏。导航树只留主窗格那一棵。
        tab.SuppressNativeNavigationPane = true;
        // 副窗格里的快捷键与主窗格共用同一入口，按焦点窗格分发。
        tab.ShellShortcutHandler = _window.ShortcutRouter.HandleShellKey;
        _secondary = tab;
        tab.NavigationStateChanged += (_, _) => SyncSecondaryNavigationBar();
        tab.NavigationCompleted += (_, _) =>
        {
            _window.ApplySavedFolderView(tab);
            SyncSecondaryNavigationBar();
            // 副窗格位置只在导航真正落地后记录，恢复时才不会拿半途路径。
            SaveSecondPanePath();
            RecordSecondaryVisit(tab);
            // 反向同理：副窗格导航时主窗格跟随（仍是同一套回环保护）。
            FollowPaneNavigation(tab);
        };
        tab.ViewModeChanged += (mode, size) => _window.RememberFolderView(tab, mode, size);
        tab.ShellFocusEntered += (_, _) => OnSecondaryShellFocusEntered();
        // 副窗格的空白双击同样弹书签面板，触发窗格就是副窗格自己。
        tab.BlankAreaDoubleClicked += (_, _) => _window.FavoritesMenuController.OnBlankDoubleClick(tab);
        tab.ShellPointerPressed += (_, _) => _window.FavoritesMenuController.CloseIfOpen();
        _window.FileCommandCoordinator.AttachQuickLookKeys(tab);
        // 副窗格的选中变化同样要刷状态栏与文件按钮（焦点在副窗格时）。
        tab.SelectionStateChanged += (_, _) =>
        {
            if (_secondaryHasFocus)
            {
                _window.FileCommandCoordinator.SyncSelectionButtonsAndStatusBar();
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
            return false;
        }
        if (tab.Host is { } host)
        {
            // 副窗格不在 _tabs 里，ActivateTab 的显隐循环管不到它，直接可见。
            host.Visibility = Visibility.Visible;
            _window.SplitRightPane.Children.Add(host);
        }
        _window.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(tab.StartInitialNavigation));
        return true;
    }

    /// <summary>
    /// 运行时有效深浅色变化后重建副窗格的原生 shell 视图。ExplorerBrowser
    /// 只在创建时读取进程级 preferred app mode，旧实例里重新导航仍停留在旧
    /// 主题；这里整只拆掉重建。沿用同一个 BrowserTab 对象，所以外部订阅的
    /// 导航/选区/快捷键等事件与 SuppressNativeNavigationPane 原样保留。
    /// </summary>
    internal void RebuildSecondaryForTheme()
    {
        if (_secondary is not { IsMaterialized: true } tab) return;
        if (tab.Host is { } oldHost) _window.SplitRightPane.Children.Remove(oldHost);
        tab.Hibernate();
        _secondaryInitialNavigationDone = false;
        _secondaryRestored = false;
        _expectedSecondarySyncPath = null;
        try
        {
            tab.Materialize();
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Second pane materialization failed: {ex}");
            tab.Dispose();
            _secondary = null;
            SetSecondPaneVisible(false);
            return;
        }
        SyncWindowOverrides();
        if (tab.Host is { } host)
        {
            host.Visibility = Visibility.Visible;
            _window.SplitRightPane.Children.Add(host);
        }
        _window.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(tab.StartInitialNavigation));
    }

    /// <summary>
    /// 主窗格 host 在 ViewContainer 与 SplitLeftPane 之间换父级。
    /// Contains 判断让重复调用幂等：未物化的标签没有 host，等
    /// EnsureTabMaterialized 时按 PrimaryHostContainer 落位即可。
    /// </summary>
    internal void MoveActiveHost(bool intoSplit)
    {
        if (_active?.Host is not { } host) return;
        var target = intoSplit ? _window.SplitLeftPane : _window.ViewContainer;
        if (target.Children.Contains(host)) return;
        // 悬停预取出来的宿主暂存在窗口外的 PrefetchStage，首次激活时也要从那里搬走。
        _window.PrefetchStage.Children.Remove(host);
        // 单栏启动时双栏控件还没创建，宿主只可能在 ViewContainer 或预取区。
        var other = intoSplit || !_window.SplitPaneCreated
            ? _window.ViewContainer
            : _window.SplitLeftPane;
        other.Children.Remove(host);
        target.Children.Add(host);
    }

    /// <summary>
    /// 宿主是否暂存在窗口外的悬停预取区（未激活的预取标签）。那里的宿主必须
    /// 保持可见才能建出子 HWND，别按普通后台标签的显隐规则去隐藏它。
    /// </summary>
    internal bool IsHostStaged(System.Windows.Forms.Integration.WindowsFormsHost host)
        => _window.PrefetchStage.Children.Contains(host);

    /// <summary>
    /// 把标签宿主从任何可能的容器里摘除。双栏切换只移动 _active 的宿主，
    /// 其余后台标签的宿主可能还留在 ViewContainer，关闭时两边都要清。
    /// </summary>
    internal void DetachTabHost(BrowserTab tab)
    {
        if (tab.Host is not { } host) return;
        _window.ViewContainer.Children.Remove(host);
        // 单栏下关闭或休眠标签也会走到这里，不能为此提前创建双栏控件。
        if (_window.SplitPaneCreated) _window.SplitLeftPane.Children.Remove(host);
        _window.PrefetchStage.Children.Remove(host);
    }

    private void ApplySecondPaneWidth(double ratio)
    {
        var clamped = DualPaneLogic.ClampWidthRatio(ratio);
        _window.SplitLeftColumn.Width = new GridLength(1 - clamped, GridUnitType.Star);
        _window.SplitRightColumn.Width = new GridLength(clamped, GridUnitType.Star);
    }

    // 与 XAML 的列定义保持一致：中缝 5px、每侧最小 240px。折叠时这两列收成 0，
    // 展开时按这里的常量还原，避免列宽在 XAML 与代码里各写一份。
    private const double SplitSplitterColumnWidth = 5;
    private const double SplitPaneMinWidth = 240;

    private const string CollapsedForWidthHint = "窗口较窄，副窗格已折叠";

    /// <summary>
    /// 窗口宽度变化（SizeChanged）时调用。只做阈值比较：没开双栏、或宽度
    /// 没有跨过滞回阈值时立刻返回——不遍历可视化树、不新建/销毁 BrowserTab、
    /// 不写 SecondPaneWidthRatio（那是用户拖拽的结果）。
    /// </summary>
    internal void OnWindowWidthChanged(double windowWidth)
    {
        if (!_secondPaneVisible) return;
        var collapsed = DualPaneWidthLogic.ResolveCollapsed(_collapsedForWidth, windowWidth);
        if (collapsed == _collapsedForWidth) return;
        _collapsedForWidth = collapsed;
        if (collapsed && _secondaryHasFocus)
        {
            // 副窗格马上被折叠，焦点标记必须先还给主窗格，否则文件操作还会
            // 作用在一个看不见的窗格上。
            _secondaryHasFocus = false;
            OnFocusedPaneChanged();
            _window.FileCommandCoordinator.FocusActiveShellView();
        }
        ApplySplitColumns();
        // 折叠/展开翻转了"两栏是否都在显示"，同步窗口级 UI 覆盖。
        SyncWindowOverrides();
        // 宽度约束变了：搜索面板按"现在是否真的双栏"重新决定让不让位。
        _window.OmniboxSearchCoordinator.UpdateSearchColumnWidth();
        if (collapsed) ShowSyncHint(CollapsedForWidthHint);
    }

    /// <summary>
    /// 按折叠状态排布双栏的列宽与可见性。折叠只把右列和中缝收成 0，副窗格的
    /// BrowserTab、宿主 HWND、SecondPanePath 全部保留；展开按拖拽记忆的比例
    /// 还原。全程不换父级、不重建 host，也不切换 ViewContainer/SplitPaneHost。
    /// 主窗格的原生导航树随折叠收起：窄窗口下树占 236px，内容区会被压到只剩
    /// 一键宽。收起用 ApplyNativeSidebarVisibility(false)（会在跨阈值时重建
    /// 一次主窗格 shell 视图，低频可接受），拉宽后按用户设置恢复；瞬态位
    /// 跟随折叠状态，不写 AppSettings.ShowNativeSidebar。
    /// </summary>
    private void ApplySplitColumns()
    {
        // 只剩一栏时，左栏标题和主地址栏重复，收起来。
        _window.EnsureSplitPane().PrimaryNavBar.Visibility =
            _collapsedForWidth ? Visibility.Collapsed : Visibility.Visible;
        SyncPrimaryHeader();
        if (_collapsedForWidth)
        {
            _window.SplitSplitterColumn.Width = new GridLength(0);
            _window.SplitRightColumn.MinWidth = 0;
            _window.SplitRightColumn.Width = new GridLength(0);
            _window.SplitRightFrame.Visibility = Visibility.Collapsed;
            _window.SplitPaneSplitter.Visibility = Visibility.Collapsed;
            if (!_primaryPaneNavTreeHiddenForWidth)
            {
                _primaryPaneNavTreeHiddenForWidth = true;
                // _active 此刻已是真正显示的标签；收起它的导航树，内容区占满整窗。
                if (_window.TabStripController.Active is { } primary)
                {
                    primary.ApplyNativeSidebarVisibility(false);
                }
            }
            return;
        }
        _window.SplitSplitterColumn.Width = new GridLength(SplitSplitterColumnWidth);
        _window.SplitRightColumn.MinWidth = SplitPaneMinWidth;
        _window.SplitRightFrame.Visibility = Visibility.Visible;
        _window.SplitPaneSplitter.Visibility = Visibility.Visible;
        ApplySecondPaneWidth(AppSettings.Current.SecondPaneWidthRatio);
        if (_primaryPaneNavTreeHiddenForWidth)
        {
            _primaryPaneNavTreeHiddenForWidth = false;
            if (_window.TabStripController.Active is { } primary)
            {
                primary.ApplyNativeSidebarVisibility(AppSettings.Current.ShowNativeSidebar);
            }
        }
    }

    /// <summary>
    /// 双栏两栏实际显示时，临时隐藏两个窗格的原生预览/详细信息窗格；书签栏
    /// 按 <c>HideBookmarkBarInDualPane</c> 决定是否一起隐藏。退出双栏（开关
    /// 关闭或窄窗折叠回单栏）后按用户设置恢复。只在两栏真的都在屏幕
    /// （IsSecondPaneDisplayed）时覆盖，绝不写 AppSettings 里对应的持久化
    /// 字段，菜单勾选保持用户原值。每个窗格的原生窗格套用走
    /// ApplyPreviewPaneVisibility / ApplyDetailsPaneVisibility（跨状态翻转时
    /// 会重建一次该窗格的 shell 视图，低频可接受，不会被快速拖拽放大）。
    /// </summary>
    internal void SyncWindowOverrides()
    {
        var target = ResolveWindowOverrides();

        // 不缓存"已覆盖"状态：目标值只取决于「两栏是否在显示 + 用户设置」，
        // 每次按实际状态收敛。BrowserTab 的两个方法在状态未变时直接返回，
        // 重复调用不会多出 shell 视图重建。
        // 双栏时主、副窗格都在屏，两个都要盖；退出双栏后副窗格已销毁，
        // _secondary 为 null 时只盖主窗格（等于直接恢复用户设置）。
        _active?.ApplyPreviewPaneVisibility(target.Preview);
        _secondary?.ApplyPreviewPaneVisibility(target.Preview);
        _active?.ApplyDetailsPaneVisibility(target.Details);
        _secondary?.ApplyDetailsPaneVisibility(target.Details);
        _window.ChromeLayout.SetBookmarkBarVisible(target.Bookmark);
    }

    /// <summary>
    /// 按当前窗口级覆盖收敛单个标签的预览/详细信息窗格可见性。给不在激活态
    /// 的标签用（悬停预取在后台物化休眠标签时，SyncWindowOverrides 只覆盖
    /// _active/_secondary，管不到它）；必须在首次导航之前调用，shell 建视图
    /// 时直接按最终状态建，不用再重建一次。
    /// </summary>
    internal void ApplyWindowOverridesTo(BrowserTab tab)
    {
        var target = ResolveWindowOverrides();
        tab.ApplyPreviewPaneVisibility(target.Preview);
        tab.ApplyDetailsPaneVisibility(target.Details);
    }

    private (bool Preview, bool Details, bool Bookmark) ResolveWindowOverrides()
        => DualPaneOverridesLogic.Resolve(
            IsSecondPaneDisplayed,
            AppSettings.Current.ShowPreviewPane,
            AppSettings.Current.ShowDetailsPane,
            AppSettings.Current.ShowBookmarkBar,
            AppSettings.Current.HideBookmarkBarInDualPane);


    internal void SplitPaneSplitter_DragStarted(
        object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        // 拖拽期间鼠标可能离开 5px 列，样式触发器靠这个标记维持高亮与抓手。
        _window.SplitPaneSplitter.Tag = "Dragging";
    }

    internal void SplitPaneSplitter_DragCompleted(
        object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _window.SplitPaneSplitter.Tag = null;
        var total = _window.SplitLeftPane.ActualWidth + _window.SplitRightPane.ActualWidth;
        if (total <= 0 || !double.IsFinite(total)) return;
        AppSettings.Current.SecondPaneWidthRatio =
            DualPaneLogic.ClampWidthRatio(_window.SplitRightPane.ActualWidth / total);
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
    internal void OnPrimaryShellFocusEntered()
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
        UpdatePaneFocusVisuals();
        _window.NewFolderButton.IsEnabled = _window.FileCommandCoordinator.CanModifyFocusedFolder();
        _window.FileCommandCoordinator.UpdatePasteButton();
        _window.FileCommandCoordinator.SyncSelectionButtonsAndStatusBar();
    }

    /// <summary>
    /// 把焦点状态接到视觉上：活动窗格顶部 2px 强调线，另一侧的标题降为次要色。
    /// 两个样式边宽相同，
    /// 切换焦点不改布局，shell 视图不会因此重建或重排。
    /// </summary>
    private void UpdatePaneFocusVisuals()
    {
        if (_window.TryFindResource("ActivePaneFrameStyle") is not Style active ||
            _window.TryFindResource("InactivePaneFrameStyle") is not Style inactive)
        {
            return;
        }
        _window.SplitLeftFrame.Style = _secondaryHasFocus ? inactive : active;
        _window.SplitRightFrame.Style = _secondaryHasFocus ? active : inactive;
        _window.EnsureSplitPane().SetFocusedPane(_secondaryHasFocus);
        _window.SyncViewModeIcon();
    }

    private static (string Name, string Parent, string Full) DescribeForHeader(BrowserTab tab)
    {
        var path = tab.CurrentPath ?? string.Empty;
        var full = AddressOmniboxController.ShellDisplayName(path, tab.CurrentLocation?.Name ?? tab.Title);
        var (name, parent) = BreadcrumbCollapse.SplitForHeader(path, full);
        return (name, parent, full);
    }

    /// <summary>左栏标题跟随当前激活标签；双栏没开时什么都不做。</summary>
    internal void SyncPrimaryHeader()
    {
        if (!_secondPaneVisible || _active is not { } tab) return;
        var (name, parent, full) = DescribeForHeader(tab);
        _window.EnsureSplitPane().SetPrimaryPath(name, parent, full);
    }

    private void SyncSecondaryNavigationBar()
    {
        if (_secondary is not { } tab) return;
        var log = tab.Browser?.NavigationLog;
        var (name, parent, full) = DescribeForHeader(tab);
        _window.EnsureSplitPane().SetSecondaryPath(name, parent, full);
        _window.SecondaryBackButton.IsEnabled =
            tab.Browser is not null && (log?.CanNavigateBackward ?? false);
        _window.SecondaryForwardButton.IsEnabled =
            tab.Browser is not null && (log?.CanNavigateForward ?? false);
        if (_secondaryHasFocus)
        {
            _window.NewFolderButton.IsEnabled = _window.FileCommandCoordinator.CanModifyFocusedFolder();
            _window.FileCommandCoordinator.UpdatePasteButton();
            _window.FileCommandCoordinator.SyncSelectionButtons();
        }
    }

    internal void SecondaryBack_Click(object sender, RoutedEventArgs e)
    {
        _secondary?.NavigateHistory(NavigationLogDirection.Backward);
        _secondary?.FocusShellView();
    }

    internal void SecondaryForward_Click(object sender, RoutedEventArgs e)
    {
        _secondary?.NavigateHistory(NavigationLogDirection.Forward);
        _secondary?.FocusShellView();
    }

    internal void SecondaryUp_Click(object sender, RoutedEventArgs e)
    {
        if (_secondary?.CurrentLocation?.Parent is { } parent)
        {
            _secondary.NavigateToObject(parent);
        }
        _secondary?.FocusShellView();
    }

    internal void SecondaryRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_secondary is { } tab)
        {
            MainWindow.RefreshTab(tab, tab.CurrentLocation);
            tab.FocusShellView();
        }
    }

    // 窄栏不做面包屑：整条路径栏单击进入编辑，Enter 提交 / Escape 取消，
    // 不弹自动补全（主地址栏的能力）。焦点在副窗格时 Ctrl+L 也编辑这里。
    internal void SecondaryPathText_Click(object sender, MouseButtonEventArgs e)
        => BeginSecondaryPathEdit();

    internal bool IsSecondaryFocused => _secondaryHasFocus && IsSecondPaneDisplayed;

    /// <summary>按键来自哪个窗格，就把焦点标记对齐到哪个窗格。</summary>
    internal void NoteShellKeySource(BrowserTab tab)
    {
        if (ReferenceEquals(tab, _secondary)) OnSecondaryShellFocusEntered();
        else OnPrimaryShellFocusEntered();
    }

    internal void FocusPane(bool secondary)
    {
        if (secondary && IsSecondPaneDisplayed && _secondary is { } tab)
        {
            OnSecondaryShellFocusEntered();
            tab.FocusShellView();
            return;
        }
        OnPrimaryShellFocusEntered();
        _active?.FocusShellView();
    }

    internal void ToggleSync()
    {
        if (!_secondPaneVisible) return;
        _window.SyncPaneButton.IsChecked = !AppSettings.Current.SyncSecondPane;
        SyncPaneButton_Click(_window.SyncPaneButton, new RoutedEventArgs());
    }

    internal void NavigateSecondaryTo(string path) => NavigateSecondary(path);

    // 副窗格建好后的第一趟导航只是恢复位置，不算访问。
    private bool _secondaryRestored;
    // 用户明确要在另一窗格看别的文件夹，这一次不联动。
    private bool _skipFollowOnce;

    private void RecordSecondaryVisit(BrowserTab tab)
    {
        if (!_secondaryRestored)
        {
            _secondaryRestored = true;
            return;
        }
        if (tab.IsPaneRebuildNavigation) return;
        // 联动跟随的那一次由发起的一侧记录。
        if (AppSettings.Current.SyncSecondPane && _expectedSecondarySyncPath is not null
            && DualPaneSyncLogic.SamePath(_expectedSecondarySyncPath, tab.CurrentPath)) return;
        _window.NavigationHistory.RecordRecentLocation(tab.CurrentLocation);
    }

    /// <summary>在副窗格打开指定文件夹，双栏没开就先打开。</summary>
    internal void OpenInSecondary(string path)
    {
        _skipFollowOnce = AppSettings.Current.SyncSecondPane;
        if (!_secondPaneVisible)
        {
            AppSettings.Current.SecondPanePath = path;
            SetSecondPaneVisible(true);
        }
        else if (!DualPaneSyncLogic.SamePath(_secondary?.CurrentPath, path))
        {
            NavigateSecondary(path);
        }
        else _skipFollowOnce = false;
        if (_secondary is null) _skipFollowOnce = false;
        if (IsSecondPaneDisplayed) FocusPane(true);
    }

    /// <summary>从历史记录在主窗格打开另一侧要看的文件夹时，副窗格保持不动。</summary>
    internal void HoldSecondaryOnce() => _skipFollowOnce = AppSettings.Current.SyncSecondPane && _secondPaneVisible;

    internal void BeginSecondaryPathEdit()
    {
        if (_secondary is null) return;
        // 编辑框里放原始 parsing name（含 shell GUID），提交时原样导航。
        _window.SecondaryPathBox.Text = _secondary.CurrentPath;
        _window.SecondaryPathArea.Visibility = Visibility.Collapsed;
        _window.SecondaryPathBox.Visibility = Visibility.Visible;
        _window.SecondaryPathBox.Focus();
        _window.SecondaryPathBox.SelectAll();
    }

    private void EndSecondaryPathEdit()
    {
        _window.SecondaryPathBox.Visibility = Visibility.Collapsed;
        _window.SecondaryPathArea.Visibility = Visibility.Visible;
    }

    internal void SecondaryPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateSecondary(_window.SecondaryPathBox.Text.Trim());
            EndSecondaryPathEdit();
            _secondary?.FocusShellView();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndSecondaryPathEdit();
            _secondary?.FocusShellView();
            e.Handled = true;
        }
    }

    internal void SecondaryPathBox_LostFocus(object sender, RoutedEventArgs e)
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
            if (_isClosing) return;
            var action = FailureDialog.ShowNavigate(
                _window, path, ex.Message, offerThisPc: true);
            if (action == NavigateFailureAction.Retry) NavigateSecondary(path);
            else if (action == NavigateFailureAction.OpenThisPc) NavigateSecondary(BrowserTab.ThisPc);
        }
    }
}

