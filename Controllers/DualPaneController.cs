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
        _syncHintTimer.Tick += (_, _) =>
        {
            _syncHintTimer.Stop();
            _window.SyncHintText.Visibility = Visibility.Collapsed;
        };
    }

    /// <summary>副窗格标签；双栏关闭时为 null。它绝不进入标签条与会话。</summary>
    internal BrowserTab? Secondary => _secondary;

    internal bool IsSecondPaneVisible => _secondPaneVisible;

    /// <summary>窗口关闭时释放副窗格的 shell 子类化与 COM 对象。</summary>
    internal void DisposeSecondary() => _secondary?.Dispose();

    // 双栏视图状态。副窗格是独立 BrowserTab，绝不进入 _tabs / 标签栏 /
    // BuildSessionData；_active 的语义保持"当前窗格 = 当前激活标签"不变，
    // 需要按焦点分发的地方（文件操作、状态栏、视图菜单）显式走 FocusedTab。
    private BrowserTab? _secondary;
    private bool _secondaryHasFocus;
    private bool _secondPaneVisible;
    // 双栏联动的"预期导航"槽：联动发起导航前记下目标路径，那一侧的
    // NavigationCompleted 消费它并跳过反向同步，两个窗格因此不会互相弹回。
    private string? _expectedPrimarySyncPath;
    private string? _expectedSecondarySyncPath;
    // 副窗格从 SecondPanePath 建出来后的第一趟导航是恢复，不是用户切换。
    private bool _secondaryInitialNavigationDone;
    private readonly DispatcherTimer _syncHintTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };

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
        _window.SyncHintText.Text = message;
        _window.SyncHintText.Visibility = Visibility.Visible;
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
    internal void SetSecondPaneVisible(bool show)
    {
        if (show == _secondPaneVisible) return;
        _secondPaneVisible = show;
        // 同步开关选中态；启动路径在 XAML 连接前可能调用，判空。
        if (_window.SecondPaneButton is { } btn) btn.IsChecked = show;
        if (show)
        {
            ApplySecondPaneWidth(AppSettings.Current.SecondPaneWidthRatio);
            if (!EnsureSecondaryCreated())
            {
                // 副窗格创建失败：回滚开关，保持单栏，不留下空白右半屏
                // 和无法重试的"已开启"状态。
                _secondPaneVisible = false;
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
            SyncSecondaryNavigationBar();
        }
        else
        {
            _secondaryHasFocus = false;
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
        }
        AppSettings.Current.ShowSecondPane = show;
        AppStorage.SaveSettings(AppSettings.Current);
        UpdateSyncPaneButton();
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
        var tab = new BrowserTab(AppSettings.Current.SecondPanePath);
        tab.SetShortcutResolver(_window.ShortcutRouter.IsShellWindowShortcut);
        _secondary = tab;
        tab.NavigationStateChanged += (_, _) => SyncSecondaryNavigationBar();
        tab.NavigationCompleted += (_, _) =>
        {
            _window.ApplySavedFolderView(tab);
            SyncSecondaryNavigationBar();
            // 副窗格位置只在导航真正落地后记录，恢复时才不会拿半途路径。
            SaveSecondPanePath();
            // 反向同理：副窗格导航时主窗格跟随（仍是同一套回环保护）。
            FollowPaneNavigation(tab);
            _window.DirectoryFilterController.OnFocusedFolderChanged();
        };
        tab.ViewModeChanged += (mode, size) => _window.RememberFolderView(tab, mode, size);
        tab.ShellFocusEntered += (_, _) => OnSecondaryShellFocusEntered();
        // Alt/Ctrl + 方向键作用于副窗格自己的历史或焦点窗格，由统一映射分发；
        // 绝不能走 CycleTabBy——副窗格不在标签体系里。
        tab.ShortcutRequested += _window.ShortcutRouter.HandleShellDirectionShortcut;
        // Ctrl+T/W/F/L… 是窗口级动作，与主窗格共用同一入口。
        tab.ShellShortcutRequested += _window.ShortcutRouter.HandleShellShortcut;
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
    /// 主窗格 host 在 ViewContainer 与 SplitLeftPane 之间换父级。
    /// Contains 判断让重复调用幂等：未物化的标签没有 host，等
    /// EnsureTabMaterialized 时按 PrimaryHostContainer 落位即可。
    /// </summary>
    internal void MoveActiveHost(bool intoSplit)
    {
        if (_active?.Host is not { } host) return;
        if (intoSplit)
        {
            if (_window.SplitLeftPane.Children.Contains(host)) return;
            _window.ViewContainer.Children.Remove(host);
            _window.SplitLeftPane.Children.Add(host);
        }
        else
        {
            if (_window.ViewContainer.Children.Contains(host)) return;
            _window.SplitLeftPane.Children.Remove(host);
            _window.ViewContainer.Children.Add(host);
        }
    }

    /// <summary>
    /// 把标签宿主从任何可能的容器里摘除。双栏切换只移动 _active 的宿主，
    /// 其余后台标签的宿主可能还留在 ViewContainer，关闭时两边都要清。
    /// </summary>
    internal void DetachTabHost(BrowserTab tab)
    {
        if (tab.Host is not { } host) return;
        _window.ViewContainer.Children.Remove(host);
        _window.SplitLeftPane.Children.Remove(host);
    }

    private void ApplySecondPaneWidth(double ratio)
    {
        var clamped = DualPaneLogic.ClampWidthRatio(ratio);
        _window.SplitLeftColumn.Width = new GridLength(1 - clamped, GridUnitType.Star);
        _window.SplitRightColumn.Width = new GridLength(clamped, GridUnitType.Star);
    }

    internal void SplitPaneSplitter_DragCompleted(
        object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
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
        _window.NewFolderButton.IsEnabled = _window.FileCommandCoordinator.CanModifyFocusedFolder();
        _window.FileCommandCoordinator.UpdatePasteButton();
        _window.FileCommandCoordinator.SyncSelectionButtonsAndStatusBar();
    }

    private void SyncSecondaryNavigationBar()
    {
        if (_secondary is not { } tab) return;
        var log = tab.Browser?.NavigationLog;
        _window.SecondaryPathText.Text = AddressOmniboxController.ShellDisplayName(
            tab.CurrentPath, tab.CurrentLocation?.Name ?? tab.Title);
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
    // 不弹自动补全（主地址栏的能力，副窗格不接 Ctrl+L）。
    internal void SecondaryPathText_Click(object sender, MouseButtonEventArgs e)
        => BeginSecondaryPathEdit();

    private void BeginSecondaryPathEdit()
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
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndSecondaryPathEdit();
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
            if (!_isClosing)
            {
                MessageBox.Show(_window, ex.Message, "Navigate failed");
            }
        }
    }
}

