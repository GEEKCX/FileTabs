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

/// <summary>搜索面板此刻由哪个后端供数。</summary>
internal enum SearchBackend
{
    /// <summary>面板关着，或还没有任何结果。</summary>
    None,
    Everything,
    /// <summary>本地递归扫描（Everything 不可用 / 超时，或用户主动选择）。</summary>
    Local,
}

/// <summary>
/// 搜索面板领域：Everything 搜索的工作线程（单工作线程 + 版本号，只采纳
/// 最新一次请求）、结果面板的布局与类型/范围筛选，以及无 Everything 时的
/// 本地递归回退（PRD 3.2 失败路径 1）。
///
/// 后端选择：Everything 在线走全盘秒搜（2 秒超时保护）；未安装、未启动、
/// IPC 失败或超时都不弹错误框，直接切到 LocalDirectorySearchService 扫描
/// 焦点目录（上限 2,000 项 / 5 秒，可随时停止），面板顶部给出温和引导。
/// </summary>
internal sealed class OmniboxSearchCoordinator
{
    private readonly MainWindow _window;

    internal OmniboxSearchCoordinator(MainWindow window) => _window = window;

    // ---------- Everything 在线状态 ----------

    // 探测结果回来之前按"不可用"处理：最坏情况是启动后的头几毫秒走了
    // 一次本地扫描，而不是在没有 Everything 的机器上抛 DllNotFoundException。
    private bool _everythingAvailable;
    private long _lastProbeAt = long.MinValue / 2;
    private bool _reprobeInFlight;

    /// <summary>Everything 不可用超过这个间隔后再搜一次，用户装好/启动后不必重启。</summary>
    private const long ReprobeIntervalMilliseconds = 30_000;

    internal void ProbeEverythingAvailability()
    {
        if (_reprobeInFlight || _window.IsClosing) return;
        _reprobeInFlight = true;
        _lastProbeAt = Environment.TickCount64;
        var wasAvailable = _everythingAvailable;
        _ = Task.Run(() =>
        {
            var ok = false;
            try
            {
                ok = EverythingClient.IsAvailable();
            }
            catch (Exception ex)
            {
                // SDK 加载失败等极端情况与"没装"同等对待。
                AppStorage.Log($"Everything availability probe failed: {ex.GetType().Name}: {ex.Message}");
            }
            if (_window.IsClosing) return;
            _window.Dispatcher.BeginInvoke(new Action(() =>
            {
                _reprobeInFlight = false;
                if (_window.IsClosing) return;
                _everythingAvailable = ok;
                ApplyBackendChrome();
                // 刚恢复在线：把正在显示的本地回退结果换成 Everything 结果。
                // 用户主动要求的本地搜索（过滤条/Omnibox 的本地递归）不动。
                if (ok && !wasAvailable && !_localForced
                    && _searchBackend == SearchBackend.Local
                    && _window.SearchBox.Text.Trim().Length > 0)
                {
                    StartSearch(delayMilliseconds: 0);
                }
            }));
        });
    }

    /// <summary>
    /// 低端电脑模式（DeferEverythingProbe）下启动时不探测 Everything，推迟到
    /// 首次聚焦/展开搜索框再探测；30 秒节流与“已在探测”守卫和启动路径一致。
    /// </summary>
    internal void EnsureEverythingProbed()
    {
        if (_reprobeInFlight || _everythingAvailable) return;
        if (Environment.TickCount64 - _lastProbeAt < ReprobeIntervalMilliseconds) return;
        ProbeEverythingAvailability();
    }

    /// <summary>搜索框外观与提示文字跟着后端走；没有 Everything 时搜索框照样可用。</summary>
    private void ApplyBackendChrome()
    {
        _window.SearchBox.IsEnabled = true;
        _window.SearchBox.ToolTip = _everythingAvailable
            ? "Everything 搜索"
            : "未检测到 Everything，将搜索当前文件夹及子目录（本地扫描）";
        _window.SearchPlaceholder.Text = _everythingAvailable
            ? "搜索此电脑"
            : "搜索当前文件夹";
        UpdateScopeText();
    }

    internal void UpdateSearchLayout()
    {
        var collapsed = _window.ActualWidth <= _window.MinWidth + 20
            && !_window.SearchBox.IsKeyboardFocusWithin
            && string.IsNullOrEmpty(_window.SearchBox.Text);
        _window.SearchBox.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _window.SearchPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _window.SearchToggleButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        _window.ApplySearchBoxWidth();
        // 窗口变窄时收缩/折叠已打开的搜索结果列，避免把双栏窗格挤出可视区。
        UpdateSearchColumnWidth();
    }

    internal void FocusSearchBox()
    {
        // 延迟探测：打开搜索面板/聚焦搜索框时再问一次 Everything。
        EnsureEverythingProbed();
        // 窄窗口下搜索框被折叠；先展开再聚焦，否则对 Collapsed 元素 Focus 是空操作。
        if (_window.SearchPanel.Visibility != Visibility.Visible || _window.SearchBox.Visibility != Visibility.Visible)
        {
            _window.SearchPanel.Visibility = Visibility.Visible;
            _window.SearchBox.Visibility = Visibility.Visible;
            _window.SearchToggleButton.Visibility = Visibility.Collapsed;
        }
        _window.SearchBox.Focus();
        _window.SearchBox.SelectAll();
    }

    internal void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdateSearchLayout();
    }

    internal void SearchToggleButton_Click(object sender, RoutedEventArgs e)
        => FocusSearchBox();

    internal void ClearSearchBox()
    {
        _window.SearchBox.Clear();
        _window.SearchBox.Focus();
    }

    /// <summary>
    /// Omnibox 意图路由的落点：把关键词交给搜索面板。Everything 在线走全盘，
    /// 离线自动回退本地递归（范围是焦点目录）。
    /// </summary>
    internal void SearchFromOmnibox(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        // 关键词与搜索框现有内容相同时，赋值不会触发 TextChanged，搜索根本
        // 不会启动（例如再次在地址栏输入同一个词回车）。这时主动开搜。
        if (string.Equals(_window.SearchBox.Text, keyword, StringComparison.Ordinal))
        {
            FocusSearchBox();
            StartSearch(delayMilliseconds: 0);
            return;
        }
        _window.SearchBox.Text = keyword;   // TextChanged → StartSearch
        FocusSearchBox();
    }

    /// <summary>只读快照，供集成 API 的 state 输出做取证。</summary>
    internal (SearchBackend Backend, string Query, int Count, string? Status) Snapshot()
        => (_searchBackend,
            _window.SearchBox.Text ?? string.Empty,
            _window.SearchPanelCreated ? _window.SearchResults.Items.Count : 0,
            _searchBackend == SearchBackend.Local && _window.SearchPanelCreated
                ? _window.LocalSearchStatusText.Text
                : null);

    // 搜索结果面板理想宽度。窄窗口放不下时按 (可用宽 - 双栏最小需求) 收缩，
    // 下限 220：再窄列表就不可读了，此时双栏也得让位（见 UpdateSearchColumnWidth）。
    private const double DesiredSearchPanelWidth = 300;
    private const double MinSearchPanelWidth = 220;
    // 双栏左右两列各自 MinWidth=240 + 中缝 5；搜索面板开着时窗口必须给
    // 主体留出这个宽度，否则右窗格被挤到不可用。
    private const double DualPaneMinBodyWidth = 240 * 2 + 5;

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

    internal void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => StartSearch(delayMilliseconds: 150);

    private const string SearchScopeCurrent = "current";

    private string _searchTypeFilter = "all";
    private string? _searchScopePath;
    private string _searchScopeLabel = "此电脑";
    private bool _updatingTypeFilters;
    private SearchBackend _searchBackend;

    internal void SearchTypeFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_window.IsLoaded || _updatingTypeFilters) return;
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
            foreach (var chip in _window.SearchTypePanel.Children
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

    internal void SearchScopeButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = _window.SearchScopeButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth = _window.SearchScopeButton.ActualWidth,
        };

        AddScopeItem(menu, "此电脑", null);
        AddScopeItem(menu, "当前文件夹", SearchScopeCurrent,
            _window.FileCommandCoordinator.CurrentFolderPath() is not null);

        foreach (var drive in _cachedDrives)
        {
            AddScopeItem(menu, drive.Name.TrimEnd('\\'), drive.RootPath);
        }

        menu.IsOpen = true;
        _ = RefreshScopeDrivesAsync(menu);
    }

    private IReadOnlyList<DriveSnapshot> _cachedDrives = Array.Empty<DriveSnapshot>();

    private async Task RefreshScopeDrivesAsync(ContextMenu menu)
    {
        var drives = await BackgroundPathProbe.GetReadyDrivesAsync();
        _cachedDrives = drives;
        if (!menu.IsOpen) return;
        var existing = menu.Items.OfType<MenuItem>()
            .Select(item => item.Header as string)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in drives)
        {
            var label = drive.Name.TrimEnd('\\');
            if (!existing.Add(label)) continue;
            AddScopeItem(menu, label, drive.RootPath);
        }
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
            _searchScopeLabel = label;
            UpdateScopeText();
            StartSearch(delayMilliseconds: 0);
        };
        menu.Items.Add(item);
    }

    private string ComposeSearchQuery(string text)
        => SearchQueryBuilder.Build(text, _searchTypeFilter, SelectedSearchScopePath());

    /// <summary>null 表示不限制范围（此电脑）。</summary>
    private string? SelectedSearchScopePath()
        => _searchScopePath == SearchScopeCurrent ? _window.FileCommandCoordinator.CurrentFolderPath() : _searchScopePath;

    /// <summary>
    /// 本地扫描的起点：选了具体盘符/目录就扫那里；"此电脑"扫不完，"当前
    /// 文件夹"本来就是焦点目录——两者都以焦点目录为准。
    /// </summary>
    private string? LocalSearchRoot()
        => _searchScopePath is { } scope && scope != SearchScopeCurrent
            ? scope
            : _window.FileCommandCoordinator.FocusedFolderPath();

    /// <summary>范围文字如实反映实际扫描的目录，本地模式下"此电脑"没有意义。</summary>
    private void UpdateScopeText()
    {
        if (!_window.SearchPanelCreated) return;
        _window.SearchScopeText.Text =
            _searchBackend == SearchBackend.Local && _searchScopePath is null or SearchScopeCurrent
                ? "当前文件夹"
                : _searchScopeLabel;
    }

    /// <summary>
    /// 输入变化和筛选切换共用同一条搜索路径；筛选点击不等待去抖，
    /// 让结果立刻跟着按钮走。Everything 不可用时同一条路径改走本地扫描。
    /// </summary>
    private void StartSearch(int delayMilliseconds)
    {
        _searchCts?.Cancel();
        CancelPendingSearch();
        CancelLocalSearch();
        var text = _window.SearchBox.Text.Trim();

        if (text.Length == 0)
        {
            _searchCts = null;
            if (_window.SearchPanelCreated) _window.SearchResults.ItemsSource = null;
            CloseSearchPanel();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;

        if (!_everythingAvailable)
        {
            // 不让用户等探测：这次先走本地，探测结果回来后下一次按键自然切回。
            if (Environment.TickCount64 - _lastProbeAt >= ReprobeIntervalMilliseconds)
            {
                ProbeEverythingAvailability();
            }
            _localForced = false;
            _ = QueueLocalSearchAsync(text, cts, delayMilliseconds, notice: null);
            return;
        }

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
            _ = _window.Dispatcher.InvokeAsync(() =>
            {
                lock (_searchGate)
                {
                    if (version != _searchVersion) return;
                }
                if (!string.Equals(ComposeSearchQuery(_window.SearchBox.Text.Trim()), query,
                        StringComparison.Ordinal)) return;
                SetBackend(SearchBackend.Everything, notice: null);
                _window.SearchResultCount.Text = "搜索中…";
                _window.SearchResults.ItemsSource = null;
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

            EverythingSearchBatch? batch = null;
            string? error = null;
            var timedOut = false;
            // Two-second ceiling for the display; the native query cannot be
            // canceled, so let it finish to release the SDK gate, then just
            // report the timeout.
            var searchTask = Task.Run(() => EverythingClient.SearchWithTotal(query, 100, sort: sort));
            if (await Task.WhenAny(searchTask, Task.Delay(2000)).ConfigureAwait(false) == searchTask)
            {
                try
                {
                    batch = await searchTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            else
            {
                timedOut = true;
                // 降级提示要立刻上屏；原生查询不能取消、可能还要跑很久，
                // 先不等它，等回退的本地扫描发起之后再收尾。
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
                await _window.Dispatcher.InvokeAsync(() =>
                {
                    lock (_searchGate)
                    {
                        if (version != _searchVersion) return;
                    }
                    var rawText = _window.SearchBox.Text.Trim();
                    if (!string.Equals(ComposeSearchQuery(rawText), query,
                            StringComparison.Ordinal)) return;
                    if (error is not null)
                    {
                        // IPC 失败 = Everything 不在了：这次本地回退，之后的
                        // 输入也直接走本地，直到重新探测到它回来。
                        AppStorage.Log($"Everything search failed, falling back to local: {error}");
                        _everythingAvailable = false;
                        ApplyBackendChrome();
                        StartLocalSearch(rawText, notice: null);
                        return;
                    }
                    SetBackend(SearchBackend.Everything, notice: null);
                    var results = batch!.Results;
                    _window.SearchResults.ItemsSource = results;
                    _window.SearchResultCount.Text = EverythingResultCount.Format(
                        results.Count, batch.TotalHits);
                    OpenSearchPanel();
                    if (_window.SearchResults.Items.Count > 0) _window.SearchResults.SelectedIndex = 0;
                });
            }
            catch (TaskCanceledException)
            {
                return; // The dispatcher is shutting down.
            }
        }
    }

    /// <summary>
    /// 2 秒没等到 Everything：不弹错误框，直接按同一关键词做本地扫描。
    /// 只影响这一次查询——Everything 可能只是暂时忙，下一次按键照样先试它。
    /// </summary>
    private async Task ShowSearchTimeoutAsync(string query, int version)
    {
        await _window.Dispatcher.InvokeAsync(() =>
        {
            lock (_searchGate)
            {
                if (version != _searchVersion) return;
            }
            var rawText = _window.SearchBox.Text.Trim();
            if (!string.Equals(ComposeSearchQuery(rawText), query,
                    StringComparison.Ordinal)) return;
            AppStorage.Log($"Everything search timed out, falling back to local: {query}");
            StartLocalSearch(rawText, notice: "Everything 搜索超时，已改用当前文件夹的本地扫描。");
        });
    }

    // ---------- 本地递归回退 ----------

    private CancellationTokenSource? _localCts;
    private int _localVersion;
    // 用户主动要求的本地搜索（过滤条 / Omnibox 的"本地递归"）：即使
    // Everything 随后恢复在线也不改回全盘结果。
    private bool _localForced;
    private bool _updatingDismissCheck;
    private DispatcherTimer? _localProgressTimer;

    /// <summary>
    /// 强制走本地递归扫描。Omnibox 意图、过滤条的"在子目录中递归搜索"、
    /// Everything 失败后的回退共用这一个入口。
    /// </summary>
    internal void StartLocalSearch(string text, string? notice = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _searchCts?.Cancel();
        CancelPendingSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = QueueLocalSearchAsync(text, cts, delayMilliseconds: 0, notice);
    }

    private async Task QueueLocalSearchAsync(
        string text, CancellationTokenSource cts, int delayMilliseconds, string? notice)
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
            await RunLocalSearchAsync(text, cts.Token, notice);
        }
        catch (OperationCanceledException)
        {
            // 被下一次输入、关闭面板或新的搜索取代。
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
            cts.Dispose();
        }
    }

    private async Task RunLocalSearchAsync(string text, CancellationToken outer, string? notice)
    {
        if (_window.IsClosing) return;
        var root = LocalSearchRoot();
        if (root is null)
        {
            // "此电脑"、搜索结果这类 Shell 位置没有目录树可扫。
            SetBackend(SearchBackend.Local, "当前文件夹不是文件系统目录，无法本地搜索。");
            _window.SearchResultCount.Text = "0 个结果";
            _window.SearchResults.ItemsSource = null;
            _window.LocalSearchStatusText.Text = string.Empty;
            HideLocalProgress();
            OpenSearchPanel();
            return;
        }

        SetBackend(SearchBackend.Local, notice);
        _window.SearchResultCount.Text = "本地扫描中…";
        _localVisibleResults.Clear();
        _window.SearchResults.ItemsSource = _localVisibleResults;
        _window.LocalSearchStatusText.Text = $"正在扫描 {root}…";
        ShowLocalProgress();
        OpenSearchPanel();

        CancelLocalSearch();
        var localCts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _localCts = localCts;
        var version = ++_localVersion;
        var query = LocalSearchQuery.Parse(text, _searchTypeFilter);

        var stopwatch = Stopwatch.StartNew();
        long firstResultsAt = -1;
        var failures = 0;
        var searchOptions = PerformanceSettingsLogic.BuildLocalSearchOptions(AppSettings.Current);
        // ReuseScan 打开后，同一根目录的后续按键与筛选走内存索引，不再重扫磁盘。
        var result = await Task.Run(() => LocalDirectorySearchService.Search(
            root,
            query,
            searchOptions,
            localCts.Token,
            progress =>
            {
                if (Volatile.Read(ref firstResultsAt) < 0) firstResultsAt = stopwatch.ElapsedMilliseconds;
                // 进度回调在后台线程：只投递，不在后台线程碰控件。过期版本直接丢弃。
                _ = _window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (version != _localVersion || _window.IsClosing) return;
                    if (progress.Finished)
                    {
                        RenderLocalResult(progress.Result!, query.Text, root, stopwatch.ElapsedMilliseconds);
                    }
                    else
                    {
                        RenderLocalProgress(progress);
                    }
                }));
            }));

        // 正常返回时上面那句 Finished 回调已经渲染过；这里只兜住"回调没能
        // 投递到 UI 线程"的情况（例如窗口正在关闭）。
        if (!localCts.IsCancellationRequested && version == _localVersion && !_window.IsClosing
            && ReferenceEquals(_localCts, localCts))
        {
            // 结果已在回调里处理；这里只记录首屏耗时作为取证。
            _ = failures;
        }
        Volatile.Write(ref failures, 0);
        AppStorage.Log(
            $"local search \"{query.Text}\" in {root}: {result.Hits.Count} hits, {result.ScannedEntries} scanned, " +
            $"{result.Reason}, {result.SkippedDirectories} skipped dirs, {result.LinksNotFollowed} links not followed, " +
            $"first results {firstResultsAt}ms, total {stopwatch.ElapsedMilliseconds}ms");
        if (ReferenceEquals(_localCts, localCts)) _localCts = null;
        localCts.Dispose();
    }

    private readonly ObservableCollection<EverythingSearchResult> _localVisibleResults = new();

    private void RenderLocalProgress(LocalSearchProgress progress)
    {
        if (_searchBackend != SearchBackend.Local) return;
        if (!ReferenceEquals(_window.SearchResults.ItemsSource, _localVisibleResults))
        {
            _window.SearchResults.ItemsSource = _localVisibleResults;
        }
        for (var index = _localVisibleResults.Count; index < progress.Hits.Count; index++)
        {
            _localVisibleResults.Add(ToSearchResult(progress.Hits[index]));
        }
        _window.SearchResultCount.Text = $"{progress.Hits.Count} 个结果";
        _window.LocalSearchStatusText.Text =
            $"本地扫描中… 已找到 {progress.Hits.Count} 项 · 已扫描 {progress.ScannedEntries} 项";
    }

    private void RenderLocalResult(LocalSearchResult result, string query, string root, long elapsedMilliseconds)
    {
        if (_searchBackend != SearchBackend.Local) return;
        var results = result.Hits.Select(ToSearchResult).ToList();
        if (!LocalResultsMatch(results))
        {
            _localVisibleResults.Clear();
            foreach (var item in results) _localVisibleResults.Add(item);
        }
        else
        {
            for (var index = _localVisibleResults.Count; index < results.Count; index++)
            {
                _localVisibleResults.Add(results[index]);
            }
        }
        _window.SearchResults.ItemsSource = _localVisibleResults;
        _window.SearchResultCount.Text = $"{results.Count} 个结果";
        // 扫描中用户已经选过的项保留，只在没有选中项时默认选第一项。
        if (results.Count > 0 && _window.SearchResults.SelectedIndex < 0) _window.SearchResults.SelectedIndex = 0;

        // 状态行文案（PRD 7.4）：截断必须明示，受限目录要报数。
        var status = result.Reason switch
        {
            LocalSearchStopReason.HitLimit =>
                $"已显示前 {results.Count} 项结果（本地扫描已达上限，部分深层目录未遍历）。",
            LocalSearchStopReason.Timeout =>
                $"已显示前 {results.Count} 项结果（本地扫描已达 {PerformanceSettingsLogic.FormatBudgetSeconds(TimeSpan.FromMilliseconds(PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(AppSettings.Current.LocalSearchTimeBudgetMs)))} 秒上限，部分深层目录未遍历）。",
            LocalSearchStopReason.Cancelled => $"已停止，共找到 {results.Count} 项。",
            _ => results.Count == 0
                ? $"在当前目录及子目录中未找到 \"{query}\" 的匹配项。"
                : $"扫描完成，共找到 {results.Count} 项。",
        };
        if (result.SkippedDirectories > 0)
        {
            status += $" 已跳过 {result.SkippedDirectories} 个受限子目录";
        }
        _window.LocalSearchStatusText.Text = status;
        HideLocalProgress();
        _ = elapsedMilliseconds;
    }

    private bool LocalResultsMatch(List<EverythingSearchResult> results)
    {
        if (_localVisibleResults.Count > results.Count) return false;
        for (var index = 0; index < _localVisibleResults.Count; index++)
        {
            if (!string.Equals(_localVisibleResults[index].FullPath, results[index].FullPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static EverythingSearchResult ToSearchResult(LocalSearchHit hit)
        => new()
        {
            Name = hit.Name,
            Path = hit.Path,
            FullPath = hit.FullPath,
            IsFolder = hit.IsFolder,
            Size = hit.Size,
            Modified = hit.Modified,
        };

    /// <summary>切换面板后端：引导条、「在 Everything 中打开」与范围文字一起变。</summary>
    private void SetBackend(SearchBackend backend, string? notice)
    {
        _searchBackend = backend;
        if (!_window.SearchPanelCreated)
        {
            // 关闭面板时不必为了复位界面去创建它；开始搜索时则要先建好，
            // 否则首次搜索的引导条、链接和范围文字会停在 XAML 默认值。
            if (backend == SearchBackend.None) return;
            _window.EnsureSearchPanel();
        }
        var local = backend == SearchBackend.Local;
        _window.OpenEverythingLink.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        if (local)
        {
            var limitsText = PerformanceSettingsLogic.DescribeLocalSearchLimits(AppSettings.Current);
            _window.LocalSearchHintText.Text = notice
                ?? (_everythingAvailable
                    // Everything 在线但用户主动选了本地 / 刚超时：不必再劝人安装。
                    ? $"本地扫描模式（{limitsText}）。"
                    : $"未检测到 Everything，当前使用内置本地扫描（{limitsText}）。");
            UpdateLocalHintVisibility();
        }
        else
        {
            _window.LocalSearchHint.Visibility = Visibility.Collapsed;
            HideLocalProgress();
        }
        UpdateScopeText();
    }

    private void UpdateLocalHintVisibility()
    {
        // Everything 在线时没有"安装"可劝；用户勾了"以后不再提示"也不再打扰。
        var show = _searchBackend == SearchBackend.Local
                   && !_everythingAvailable
                   && !AppSettings.Current.DismissEverythingHint;
        _window.LocalSearchHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _updatingDismissCheck = true;
        try
        {
            _window.LocalSearchDismissCheck.IsChecked = AppSettings.Current.DismissEverythingHint;
        }
        finally
        {
            _updatingDismissCheck = false;
        }
    }

    /// <summary>「停止」只在扫描进行中可见；PRD 7.5：进度条超过 200ms 才出现。</summary>
    private void ShowLocalProgress()
    {
        _window.LocalSearchProgress.Visibility = Visibility.Visible;
        _window.LocalSearchStopButton.Visibility = Visibility.Visible;
        _window.LocalSearchProgressBar.Visibility = Visibility.Collapsed;
        _localProgressTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_searchBackend == SearchBackend.Local) _window.LocalSearchProgressBar.Visibility = Visibility.Visible;
        };
        _localProgressTimer = timer;
        timer.Start();
    }

    private void HideLocalProgress()
    {
        if (!_window.SearchPanelCreated)
        {
            _localProgressTimer?.Stop();
            _localProgressTimer = null;
            return;
        }
        _localProgressTimer?.Stop();
        _localProgressTimer = null;
        _window.LocalSearchProgressBar.Visibility = Visibility.Collapsed;
        _window.LocalSearchStopButton.Visibility = Visibility.Collapsed;
        // 进度条所在的整块区域保留：状态行（完成 / 截断 / 已停止）还在里面显示。
    }

    private void CancelLocalSearch()
    {
        var localCts = _localCts;
        _localCts = null;
        _localVersion++;
        if (localCts is null) return;
        localCts.Cancel();
        // 不能在这里 Dispose：扫描线程可能还在读 Token。RunLocalSearchAsync
        // 返回时自己收尾。
    }

    internal void LocalSearchStop_Click(object sender, RoutedEventArgs e)
    {
        // 取消后扫描服务带着已找到的部分结果返回，状态行显示"已停止"。
        _localCts?.Cancel();
    }

    internal void LocalSearchDismiss_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingDismissCheck) return;
        AppSettings.Current.DismissEverythingHint = _window.LocalSearchDismissCheck.IsChecked == true;
        AppStorage.SaveSettings(AppSettings.Current);
        UpdateLocalHintVisibility();
    }

    internal void LearnEverything_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.voidtools.com/") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "无法打开网页");
        }
    }

    // ---------- 结果面板的键盘与动作 ----------

    internal void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _window.SearchResultsPanel.Visibility == Visibility.Visible && _window.SearchResults.Items.Count > 0:
                _window.SearchResults.Focus();
                _window.SearchResults.SelectedIndex = Math.Max(0, _window.SearchResults.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSearchResultFromKeyboard(sender, e);
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSearchPanel();
                _window.FileCommandCoordinator.FocusFocusedShellView();
                e.Handled = true;
                break;
        }
    }

    internal void SearchResults_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up when _window.SearchResults.SelectedIndex <= 0:
                _window.SearchBox.Focus();
                _window.SearchBox.CaretIndex = _window.SearchBox.Text.Length;
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSearchResultFromKeyboard(sender, e);
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSearchPanel();
                _window.FileCommandCoordinator.FocusFocusedShellView();
                e.Handled = true;
                break;
        }
    }

    // Ctrl+Enter 与 Everything 一致：打开所在文件夹。
    private void OpenSearchResultFromKeyboard(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && _window.SearchPanelCreated)
            SearchResultOpenContaining_Click(sender, e);
        else
            OpenSelectedSearchResult();
    }

    /// <summary>把焦点移进已打开的搜索结果列表；没有结果时返回 false。</summary>
    internal bool TryFocusResults()
    {
        if (_window.SearchResultsPanel.Visibility != Visibility.Visible
            || !_window.SearchPanelCreated || _window.SearchResults.Items.Count == 0) return false;
        _window.SearchResults.Focus();
        _window.SearchResults.SelectedIndex = Math.Max(0, _window.SearchResults.SelectedIndex);
        return true;
    }

    internal void SearchResults_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        OpenSelectedSearchResult();
        e.Handled = true;
    }

    private void OpenSelectedSearchResult()
    {
        if (!_window.SearchPanelCreated) return;
        if (_window.SearchResults.SelectedItem is not EverythingSearchResult result) return;
        try
        {
            if (result.IsFolder)
            {
                _window.TabStripController.OpenFolderTab(result.FullPath);
            }
            else
            {
                Process.Start(new ProcessStartInfo(result.FullPath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            if (FailureDialog.ShowOpenSearchResultRetry(_window, result.FullPath, ex.Message))
            {
                OpenSelectedSearchResult();
            }
        }
    }

    private EverythingClient.SortMode _searchSort = EverythingClient.SortMode.ModifiedDescending;

    private void OpenSearchPanel()
    {
        _window.EnsureSearchPanel();
        _window.SearchResultsPanel.Visibility = Visibility.Visible;
        _window.SearchPanelSplitter.Visibility = Visibility.Visible;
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
    internal void UpdateSearchColumnWidth()
    {
        if (_window.SearchResultsPanel.Visibility != Visibility.Visible) return;
        var available = _window.BodyGrid.ActualWidth;
        if (available <= 0) return;
        // 按"双栏此刻是否真的显示"算：窗口较窄时双栏已折成单栏，主体只剩
        // 主窗格，不该再为两栏 + 中缝预留宽度。
        var bodyNeed = _window.DualPaneController.IsSecondPaneDisplayed ? DualPaneMinBodyWidth : 0;
        var room = available - bodyNeed;
        if (room < MinSearchPanelWidth)
        {
            // 宽度不够：搜索面板让位折叠。下次 OpenSearchPanel（重新搜索/
            // 重新打开）会按新宽度再算。
            _window.SearchResultsPanel.Visibility = Visibility.Collapsed;
            _window.SearchPanelSplitter.Visibility = Visibility.Collapsed;
            _window.SearchResultsColumn.Width = new GridLength(0);
            return;
        }
        var width = Math.Min(DesiredSearchPanelWidth, room);
        _window.SearchResultsPanel.Visibility = Visibility.Visible;
        _window.SearchPanelSplitter.Visibility = Visibility.Visible;
        _window.SearchResultsColumn.Width = new GridLength(width);
    }

    private void CloseSearchPanel()
    {
        // 取消在途搜索并让版本号失效：否则 worker 拿到结果或 2 秒超时
        // 回调时仍满足 version/文本校验，会把刚关掉的面板重新打开。
        _searchCts?.Cancel();
        _searchCts = null;
        CancelPendingSearch();
        CancelLocalSearch();
        _window.SearchResultsPanel.Visibility = Visibility.Collapsed;
        _window.SearchPanelSplitter.Visibility = Visibility.Collapsed;
        _window.SearchResultsColumn.Width = new GridLength(0);
        if (_window.SearchPanelCreated) _window.SearchResults.ItemsSource = null;
        SetBackend(SearchBackend.None, null);
    }

    internal void SearchPanelClose_Click(object sender, RoutedEventArgs e) => CloseSearchPanel();

    internal void SearchResultOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedSearchResult();

    internal void SearchResultOpenContaining_Click(object sender, RoutedEventArgs e)
    {
        if (_window.SearchResults.SelectedItem is not EverythingSearchResult result) return;
        _window.TabStripController.OpenFolderTab(result.IsFolder ? result.FullPath : result.Path);
    }

    internal void SearchResultCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_window.SearchResults.SelectedItem is not EverythingSearchResult result) return;
        try
        {
            Clipboard.SetText(result.FullPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "复制路径失败");
        }
    }

    internal void OpenEverything_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var query = ComposeSearchQuery(_window.SearchBox.Text.Trim());
        if (string.IsNullOrWhiteSpace(query)) return;
        try
        {
            Process.Start(new ProcessStartInfo(
                $"everything://{Uri.EscapeDataString(query)}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "打开 Everything 失败");
        }
    }

    /// <summary>搜索结果的排序模式；设置页的"按名称排序"开关套用时同步。</summary>
    internal void ApplySearchSort()
    {
        _searchSort = AppSettings.Current.SearchSortByName
            ? EverythingClient.SortMode.NameAscending
            : EverythingClient.SortMode.ModifiedDescending;
    }
}
