using System.Windows;
using System.Windows.Threading;
using Microsoft.WindowsAPICodePack.Shell;

namespace FileTabs;

/// <summary>
/// 导航历史：history.json 的加载、记录与节流落盘，以及历史记录浮层。
/// 新的在前；地址栏补全、命令面板与集成 API 都只读这份列表。
/// </summary>
internal sealed class NavigationHistory : IHistoryHost
{
    private readonly MainWindow _window;

    private BrowserTab? _active => _window.TabStripController.Active;
    private bool _isClosing => _window.IsClosing;

    internal NavigationHistory(MainWindow window)
    {
        _window = window;
        _historySaveTimer.Tick += (_, _) => FlushRecentLocations();
    }

    /// <summary>导航历史（新的在前）；其它领域只读它，记录一律走 RecordRecentLocation。</summary>
    internal List<RecentLocation> RecentLocations => _recentLocations;

    /// <summary>按常用度排序的历史，给地址栏补全和命令面板用。</summary>
    internal List<RecentLocation> RankedLocations => HistoryLogic.RankByUsage(_recentLocations, DateTime.Now);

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
                    // 启动期间用户可能已经导航并记录了新的位置，保留较新的记录并累加次数。
                    HistoryLogic.Merge(_recentLocations, loaded, DateTime.Now);
                    _historyLoaded = true;
                    if (_dirtyBeforeLoad)
                    {
                        _dirtyBeforeLoad = false;
                        FlushRecentLocations();
                    }
                    if (_panel is not null)
                    {
                        RebuildEntries();
                        _panel.Refresh();
                        ProbeInBackground();
                    }
                }));
            }, TaskScheduler.Default);
    }

    // Chrome-style access history: navigation events are coalesced so fast
    // programmatic navigation and duplicate refreshes do not flood the list.
    internal void RecordRecentLocation(ShellObject? location)
    {
        var path = location?.ParsingName;
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!BreadcrumbCollapse.IsFileSystemPath(path))
            AddressOmniboxController.RememberShellName(path, location!.Name);
        Record(path);
    }

    private void Record(string path)
    {
        HistoryLogic.Record(_recentLocations, path, DateTime.Now);
        _missing.Remove(HistoryLogic.Key(path));
        // At most one write per second; the panel rebuilds on open instead of
        // on every navigation.
        if (!_historySaveTimer.IsEnabled) _historySaveTimer.Start();
        if (_panel is not null)
        {
            RebuildEntries();
            _panel.Refresh(keepSelection: true);
        }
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

    // ---------- 浮层 ----------

    private HistoryWindow? _panel;
    private CancellationTokenSource? _probe;
    private long _dismissedAt;
    private bool _secondary;
    private List<HistoryEntry> _entries = new();
    private List<HistoryEntry> _closed = new();
    private HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _bookmarks = new(StringComparer.OrdinalIgnoreCase);
    // 上次检查的结果留着，再次打开时不必等后台检查。
    private HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsPanelOpen => _panel is not null;

    internal void RecentLocationsButton_Click(object sender, RoutedEventArgs e)
    {
        // 点按钮时面板已经因失去焦点而关闭，这一下就是“收起”。
        if (sender is not System.Windows.Controls.MenuItem
            && Environment.TickCount64 - _dismissedAt < 400) return;
        ToggleHistoryPage();
    }

    internal void ShowHistoryPage(BrowserTab? source = null)
    {
        if (_isClosing || !_window.IsVisible) return;
        if (_panel is not null)
        {
            _panel.Activate();
            return;
        }
        var panes = _window.DualPaneController;
        _secondary = source is not null
            ? panes.IsSecondPaneDisplayed && ReferenceEquals(source, panes.Secondary)
            : panes.IsSecondaryFocused;

        _open = new HashSet<string>(
            _window.TabStripController.Tabs.Select(tab => HistoryLogic.Key(tab.CurrentPath)),
            StringComparer.OrdinalIgnoreCase);
        if (!_secondary && panes.IsSecondPaneDisplayed && panes.Secondary is { } side)
            _open.Add(HistoryLogic.Key(side.CurrentPath));
        _bookmarks = new HashSet<string>(
            _window.BookmarkController.Items.Select(b => HistoryLogic.Key(b.Path)),
            StringComparer.OrdinalIgnoreCase);
        _closed = _window.SessionCoordinator.RecentlyClosed
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .DistinctBy(HistoryLogic.Key, StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .Select(path => Describe(path, default))
            .ToList();
        RebuildEntries();

        var panel = new HistoryWindow(this)
        {
            Owner = _window,
            IsToggleKey = (modifiers, key) => _window.ShortcutRouter.IsShortcut(ShortcutAction.History, modifiers, key),
        };
        panel.PlaceOver(_window.BodyGrid);
        panel.Closed += (_, _) => OnPanelClosed(panel);
        _panel = panel;
        panel.Show();
        panel.Activate();
        ProbeInBackground();
    }

    /// <summary>Ctrl+H 再按一次收起历史记录。</summary>
    internal void ToggleHistoryPage()
    {
        if (_panel is not null) _panel.Dismiss();
        else ShowHistoryPage();
    }

    internal void CloseHistoryPage() => _panel?.Dismiss();

    private void OnPanelClosed(HistoryWindow panel)
    {
        if (ReferenceEquals(_panel, panel)) _panel = null;
        _probe?.Cancel();
        _probe = null;
        _entries = new();
        _closed = new();
        if (_isClosing) return;

        if (panel.PendingUndo is { } undo)
            _window.ShowStatusHint(undo.Message, "撤销", () => ((IHistoryHost)this).Restore(undo.Removed));

        if (panel.ClosedByDeactivation)
        {
            _dismissedAt = Environment.TickCount64;
            return;
        }
        _window.Activate();
        _window.DualPaneController.FocusPane(_secondary);
    }

    private BrowserTab? TargetTab => _secondary ? _window.DualPaneController.Secondary ?? _active : _active;

    private static HistoryEntry Describe(string path, DateTime visitedAt)
        => HistoryLogic.Describe(path, visitedAt,
            BreadcrumbCollapse.IsFileSystemPath(path) ? null : AddressOmniboxController.KnownShellName(path));

    private void RebuildEntries()
    {
        var current = TargetTab?.CurrentPath;
        _entries = _recentLocations
            .Where(item => !HistoryLogic.SamePath(item.Path, current))
            .Select(item => Describe(item.Path, item.VisitedAt))
            .ToList();
    }

    private async void ProbeInBackground()
    {
        _probe?.Cancel();
        var probe = _probe = new CancellationTokenSource();
        var panel = _panel;
        var paths = _entries.Select(entry => entry.Path).ToList();
        var unnamed = _entries.Concat(_closed)
            .Where(entry => !entry.IsFileSystem && entry.Name == entry.Path)
            .Select(entry => entry.Path).Distinct().ToList();
        try
        {
            var missing = await Task.Run(() => HistoryLogic.FindMissing(paths, probe.Token));
            if (probe.IsCancellationRequested || panel is null || !ReferenceEquals(panel, _panel)) return;
            _missing = missing;
            panel.RefreshMissing();

            if (unnamed.Count == 0) return;
            var resolved = await Task.Run(() => unnamed.Count(path =>
                !probe.IsCancellationRequested && AddressOmniboxController.ResolveCachedShellName(path) is not null));
            if (resolved == 0 || probe.IsCancellationRequested || !ReferenceEquals(panel, _panel)) return;
            RebuildEntries();
            panel.Refresh(keepSelection: true);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"History probe failed: {ex.Message}");
        }
    }

    // ---------- IHistoryHost ----------

    IReadOnlyList<HistoryEntry> IHistoryHost.Entries => _entries;
    IReadOnlyList<HistoryEntry> IHistoryHost.RecentlyClosed => _closed;
    bool IHistoryHost.HasHistory => _recentLocations.Count > 0;
    bool IHistoryHost.InSecondaryPane => _secondary;
    bool IHistoryHost.IsOpen(string path) => _open.Contains(HistoryLogic.Key(path));
    bool IHistoryHost.IsBookmarked(string path) => _bookmarks.Contains(HistoryLogic.Key(path));
    bool IHistoryHost.IsMissing(string path) => _missing.Contains(HistoryLogic.Key(path));

    void IHistoryHost.Open(HistoryEntry entry, HistoryOpenMode mode)
    {
        if (_isClosing) return;
        var path = entry.Path;
        var tabs = _window.TabStripController;
        var panes = _window.DualPaneController;
        switch (mode)
        {
            case HistoryOpenMode.NewTab:
                OpenNewTab(path);
                return;
            case HistoryOpenMode.OtherPane:
                if (_secondary)
                {
                    if (!HistoryLogic.SamePath(_active?.CurrentPath, path)) panes.HoldSecondaryOnce();
                    NavigatePrimary(path);
                }
                else
                {
                    panes.OpenInSecondary(path);
                    if (panes.IsSecondPaneDisplayed) Record(path);
                }
                return;
            case HistoryOpenMode.Default:
                if (tabs.Tabs.FirstOrDefault(tab => HistoryLogic.SamePath(tab.CurrentPath, path)) is { } existing)
                {
                    panes.FocusPane(false);
                    tabs.ActivateTabFromKeyboard(existing);
                    Record(path);
                    return;
                }
                if (!_secondary && panes.IsSecondPaneDisplayed
                    && HistoryLogic.SamePath(panes.Secondary?.CurrentPath, path))
                {
                    panes.FocusPane(true);
                    Record(path);
                    return;
                }
                break;
        }

        if (_secondary && panes.IsSecondPaneDisplayed)
        {
            panes.NavigateSecondaryTo(path);
            panes.FocusPane(true);
        }
        else NavigatePrimary(path);
    }

    private void NavigatePrimary(string path)
    {
        if (_active is null)
        {
            OpenNewTab(path);
            return;
        }
        _window.DualPaneController.FocusPane(false);
        _window.AddressOmniboxController.NavigateActive(path);
        _window.TabStripController.FocusActiveWhenReady();
    }

    private void OpenNewTab(string path)
    {
        _window.DualPaneController.OnPrimaryShellFocusEntered();
        _window.TabStripController.OpenTabsBesideActive([path]);
    }

    void IHistoryHost.Reopen(HistoryEntry entry)
    {
        if (_isClosing) return;
        _window.DualPaneController.OnPrimaryShellFocusEntered();
        _window.SessionCoordinator.ReopenClosedTab(entry.Path);
        _window.TabStripController.FocusActiveWhenReady();
    }

    bool IHistoryHost.ToggleBookmark(HistoryEntry entry)
    {
        var added = _window.BookmarkController.ToggleBookmark(entry.Path, entry.Name);
        if (added) _bookmarks.Add(HistoryLogic.Key(entry.Path));
        else _bookmarks.Remove(HistoryLogic.Key(entry.Path));
        return added;
    }

    List<RecentLocation> IHistoryHost.Remove(Func<RecentLocation, bool> match)
    {
        var removed = HistoryLogic.Remove(_recentLocations, match);
        if (removed.Count > 0) AfterEdit();
        return removed;
    }

    void IHistoryHost.Restore(IReadOnlyList<RecentLocation> removed)
    {
        HistoryLogic.Restore(_recentLocations, removed, DateTime.Now);
        AfterEdit();
    }

    private void AfterEdit()
    {
        FlushRecentLocations();
        if (_panel is not null) RebuildEntries();
    }
}
