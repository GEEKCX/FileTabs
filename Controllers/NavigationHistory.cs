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
/// 导航历史：history.json 的加载、记录与节流落盘，"最近访问"下拉与历史记录
/// 抽屉。新的在前；地址栏补全、命令面板与集成 API 都只读这份列表。
/// </summary>
internal sealed class NavigationHistory
{
    private readonly MainWindow _window;

    // 只读别名：激活标签由标签条持有；关掉历史抽屉时若没有激活标签要回到第一个。
    private BrowserTab? _active => _window.TabStripController.Active;
    private ObservableCollection<BrowserTab> _tabs => _window.TabStripController.Tabs;
    private bool _isClosing => _window.IsClosing;

    internal NavigationHistory(MainWindow window)
    {
        _window = window;
        _historySaveTimer.Tick += (_, _) => FlushRecentLocations();
    }

    /// <summary>导航历史（新的在前）；其它领域只读它，记录一律走 RecordRecentLocation。</summary>
    internal List<RecentLocation> RecentLocations => _recentLocations;

    /// <summary>
    /// 退出/崩溃前把 1 秒节流里挂着的最后一次历史写入落盘。
    /// SaveCurrentSession 会等所有排队写入（含这一次）完成，最后一次导航
    /// 才能在进程退出前进 history.json。
    /// </summary>
    internal void FlushHistoryIfPending()
    {
        if (_historySaveTimer.IsEnabled)
        {
            FlushRecentLocations();
        }
    }

    /// <summary>恢复备份前停掉节流定时器，避免嵌套消息循环里再写一次。</summary>
    internal void StopHistorySaveTimer() => _historySaveTimer.Stop();

    private readonly List<RecentLocation> _recentLocations = new();
    // History is rewritten on every navigation; throttle it so the UI thread
    // does not serialize the whole list for each folder change.
    private readonly DispatcherTimer _historySaveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    // 后台读取 history.json 完成前，列表里只有本次启动后的 1-2 条导航；
    // 这时写盘会把旧历史整体覆盖掉。
    private volatile bool _historyLoaded;
    private bool _dirtyBeforeLoad;

    internal void LoadRecentLocations()
    {
        // history.json 首帧不可见（仅历史面板与地址栏补全使用），放后台读取，
        // 避免阻塞首帧标签激活与导航。
        _ = Task.Run(() => AppStorage.LoadRecentLocations()
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Path))
            .OrderByDescending(item => item.VisitedAt)
            .ToList())
            .ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    _window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _historyLoaded = true;
                        if (_dirtyBeforeLoad)
                        {
                            _dirtyBeforeLoad = false;
                            FlushRecentLocations();
                        }
                    }));
                    return;
                }
                if (_isClosing) return;
                var loaded = task.Result;
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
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
                    _historyLoaded = true;
                    if (_dirtyBeforeLoad)
                    {
                        _dirtyBeforeLoad = false;
                        FlushRecentLocations();
                    }
                    RefreshRecentLocationsDropdown();
                }));
            }, TaskScheduler.Default);
    }

    // Chrome-style access history: navigation events are coalesced so fast
    // programmatic navigation and duplicate refreshes do not flood the list.
    internal void RecordRecentLocation(ShellObject? location)
    {
        var path = location?.ParsingName;
        if (string.IsNullOrWhiteSpace(path)) return;

        if (_recentLocations.Count > 0 &&
            string.Equals(_recentLocations[0].Path, path, StringComparison.OrdinalIgnoreCase) &&
            DateTime.Now - _recentLocations[0].VisitedAt < TimeSpan.FromSeconds(2))
        {
            _recentLocations[0] = new RecentLocation { Path = path, VisitedAt = DateTime.Now };
            // 时间戳变了也要落盘，否则重启后这条记录的排序时间还是旧的。
            if (!_historySaveTimer.IsEnabled) _historySaveTimer.Start();
            return;
        }

        _recentLocations.RemoveAll(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        _recentLocations.Insert(0, new RecentLocation { Path = path, VisitedAt = DateTime.Now });
        if (_recentLocations.Count > 500) _recentLocations.RemoveRange(500, _recentLocations.Count - 500);
        // At most one write per second; the popup rebuilds on open instead of
        // on every navigation.
        if (!_historySaveTimer.IsEnabled) _historySaveTimer.Start();
        if (_window.RecentLocationsPopup.IsOpen) RefreshRecentLocationsDropdown();
        if (_window.HistoryPanel.Visibility == Visibility.Visible) RefreshHistoryPage();
    }

    private void FlushRecentLocations()
    {
        _historySaveTimer.Stop();
        if (!_historyLoaded)
        {
            _dirtyBeforeLoad = true;
            return;
        }
        AppStorage.SaveRecentLocationsAsync(_recentLocations);
    }

    // Chrome-style access-history window: matches the recent-items dropdown,
    // but exposes the whole local list with a simple path filter.
    private void RefreshRecentLocationsDropdown()
    {
        _window.RecentLocationsList.ItemsSource = _recentLocations
            .Take(10)
            .Select(item => new RecentLocationDisplay(item))
            .ToList();
    }

    internal void RecentLocationsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRecentLocationsDropdown();
        _window.RecentLocationsPopup.IsOpen = true;
    }

    private void OpenSelectedRecentLocation()
    {
        if (_window.RecentLocationsList.SelectedItem is not RecentLocationDisplay item) return;
        _window.RecentLocationsPopup.IsOpen = false;
        _window.TabStripController.OpenFolderTab(item.Path);
        // 弹层关闭后焦点还留在列表/按钮上，文件视图收不到快捷键；归还。
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void RecentLocationsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        OpenSelectedRecentLocation();
    }

    internal void RecentLocationsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelectedRecentLocation();
                e.Handled = true;
                break;
            case Key.Escape:
                _window.RecentLocationsPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    internal void RecentLocationsOpenFullPage_Click(object sender, RoutedEventArgs e)
    {
        _window.RecentLocationsPopup.IsOpen = false;
        ShowHistoryPage();
    }

    internal void ShowHistoryPage()
    {
        _window.RecentLocationsPopup.IsOpen = false;
        // Keep the file view mounted; the drawer takes the bottom 45%.
        _window.HistoryRow.Height = new GridLength(45, GridUnitType.Star);
        _window.BodyRow.Height = new GridLength(55, GridUnitType.Star);
        _window.EnsureHistoryPanel();
        _window.HistoryPanel.Visibility = Visibility.Visible;
        RefreshHistoryPage();
        // 首次打开时面板刚创建，模板还没展开，不先布局就拿不到焦点。
        _window.HistoryPanel.UpdateLayout();
        _window.HistorySearchBox.Focus();
    }

    /// <summary>Ctrl+H 再按一次收起历史记录。</summary>
    internal void ToggleHistoryPage()
    {
        if (_window.HistoryPanel.Visibility == Visibility.Visible) CloseHistoryPage();
        else ShowHistoryPage();
    }

    private void CloseHistoryPage()
    {
        var hadFocus = _window.HistoryPanel.IsKeyboardFocusWithin;
        _window.BodyRow.Height = new GridLength(1, GridUnitType.Star);
        _window.HistoryRow.Height = new GridLength(0);
        _window.HistoryPanel.Visibility = Visibility.Collapsed;
        if (_window.HistoryPanelCreated)
        {
            _window.HistorySearchBox.Clear();
            _window.HistoryItems.ItemsSource = null;
        }
        if (_active is null && _tabs.Count > 0) _window.TabStripController.ActivateTab(_tabs[0]);
        if (hadFocus) _window.FileCommandCoordinator.FocusFocusedShellView();
    }

    internal void HistoryPageClose_Click(object sender, RoutedEventArgs e) => CloseHistoryPage();

    private static string RecentLocationTimeText(DateTime visitedAt)
    {
        var today = DateTime.Today;
        if (visitedAt.Date == today) return visitedAt.ToString("HH:mm");
        if (visitedAt.Date == today.AddDays(-1)) return $"昨天 {visitedAt:HH:mm}";
        return visitedAt.ToString("yyyy-MM-dd HH:mm");
    }

    private void RefreshHistoryPage()
    {
        var query = _window.HistorySearchBox.Text.Trim();
        var matches = string.IsNullOrEmpty(query)
            ? _recentLocations.ToList()
            : _recentLocations.Where(item =>
                item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _window.HistoryItems.ItemsSource = matches.Select(item => new RecentLocationDisplay(item)).ToList();
        _window.HistoryEmptyHint.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void HistorySearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        RefreshHistoryPage();
    }

    internal void HistorySearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _window.HistoryItems.Items.Count > 0:
                _window.HistoryItems.Focus();
                _window.HistoryItems.SelectedIndex = 0;
                e.Handled = true;
                break;
            case Key.Enter when _window.HistoryItems.Items.Count > 0:
                _window.HistoryItems.SelectedIndex = 0;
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
        if (_window.HistoryItems.SelectedItem is not RecentLocationDisplay item) return;
        CloseHistoryPage();
        _window.TabStripController.OpenFolderTab(item.Path);
    }

    internal void HistoryItems_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        OpenSelectedHistoryItem();
    }

    internal void HistoryItems_PreviewKeyDown(object sender, KeyEventArgs e)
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
        public string DisplayTitle => AddressOmniboxController.ShellDisplayName(Path, TryShellName(Path));
        public string VisitedAtText => RecentLocationTimeText(VisitedAt);

        private static string? TryShellName(string path)
        {
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return null;
            return AddressOmniboxController.ResolveCachedShellName(path);
        }
    }
}

