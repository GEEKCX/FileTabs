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

/// <summary>过滤结果列表的一行：名称 + "修改日期 · 类型 · 大小"。</summary>
internal sealed record DirectoryFilterRow(DirectoryListingEntry Entry)
{
    public string Name => Entry.Name;

    public string FullName => Entry.FullName;

    public bool IsFolder => Entry.IsFolder;

    public string Detail { get; } = BuildDetail(Entry);

    private static string BuildDetail(DirectoryListingEntry entry)
    {
        var parts = new List<string>(3);
        if (entry.Modified is { } modified)
        {
            parts.Add(modified.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }
        if (entry.IsFolder)
        {
            parts.Add("文件夹");
        }
        else
        {
            var extension = Path.GetExtension(entry.Name);
            parts.Add(extension.Length > 1 ? extension[1..].ToUpperInvariant() : "文件");
            if (entry.Size > 0) parts.Add(EverythingSearchResult.DescribeSize(entry.Size));
        }
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }
}

/// <summary>
/// 当前目录实时过滤领域（Ctrl+Shift+F）：过滤条的打开/退出、清单加载、
/// 内存匹配、结果浮层，以及把选中的匹配项定位回原生列表。
///
/// 原生 IExplorerBrowser 没有无闪烁的内存过滤接口（PRD 3.2 待决问题 1），
/// 所以这里不动原生视图：匹配项列在独立 HWND 的 Popup 里，回车后通过
/// ShellViewQuery 的 O(1) 选中把条目定位到原生列表——列表的右键菜单、
/// 拖放、键盘操作全部保持原生行为。
///
/// 性能口径（PRD 第十章，1,000 项目录 &lt;= 25ms）：清单只在打开时加载并
/// 排好序，之后每次按键都是一次 O(n) 子串扫描，没有 IO、没有排序。
/// </summary>
internal sealed class DirectoryFilterController
{
    private readonly MainWindow _window;

    // 构造函数运行在窗口的 InitializeComponent 之前（XAML 加载期间就可能
    // 触发事件胶水），所以这里只建计时器、订阅窗口级事件，不碰任何控件。
    internal DirectoryFilterController(MainWindow window)
    {
        _window = window;
        _filterDebounce.Tick += (_, _) =>
        {
            _filterDebounce.Stop();
            ApplyFilter();
        };
        // 切到别的窗口时收起结果浮层（StaysOpen 的 Popup 不会自己让位）。
        _window.Deactivated += (_, _) => UpdatePopupVisibility();
    }

    // ---------- 状态 ----------

    // PRD 3.2：80ms 去抖。
    private const int DebounceMilliseconds = 80;
    // 过滤自己的清单扫描上限比地址栏补全高得多：过滤要覆盖整个目录，
    // 而补全只看开头的一小段。超出上限的清单标记为"不完整"，计数带 + 号。
    private const int MaxFilterDirectoryScan = 50_000;
    private const long MaxFilterScanMilliseconds = 1500;

    private readonly DispatcherTimer _filterDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(DebounceMilliseconds),
    };
    private CancellationTokenSource? _listingCts;
    private DispatcherTimer? _listingProgressTimer;

    private string? _folderPath;
    private BrowserTab? _folderTab;
    private IReadOnlyList<DirectoryListingEntry> _ordered = Array.Empty<DirectoryListingEntry>();
    private bool _listingReady;
    private bool _listingComplete;
    private int _visibleMatchCount;
    private int _visibleTotal;
    private bool _suppressTextChanged;
    private bool _loggedFirstFilter;

    internal bool IsOpen => _window.DirectoryFilterBar.Visibility == Visibility.Visible;

    /// <summary>最近一次按键到结果刷新的纯计算耗时，取证用（目标 &lt;= 25ms）。</summary>
    internal double LastFilterMilliseconds { get; private set; }

    // ---------- 打开 / 退出 ----------

    /// <summary>打开过滤条并聚焦输入框；已经打开时只是把焦点放回去。</summary>
    internal void Open()
    {
        var tab = _window.DualPaneController.FocusedTab;
        var folder = _window.FileCommandCoordinator.FocusedFolderPath();
        if (folder is null)
        {
            // "此电脑"、搜索结果这类 Shell 位置没有可枚举的目录清单。
            _window.ShowStatusHint("当前文件夹不是文件系统目录，无法过滤");
            return;
        }

        if (!IsOpen || !string.Equals(folder, _folderPath, StringComparison.OrdinalIgnoreCase))
        {
            LoadFolder(tab, folder);
        }
        _window.DirectoryFilterBar.Visibility = Visibility.Visible;
        // 焦点要等布局：输入框刚从 Collapsed 变 Visible 时 Focus 是空操作。
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!IsOpen) return;
            _window.DirectoryFilterBox.Focus();
            _window.DirectoryFilterBox.SelectAll();
            UpdatePopupVisibility();
        }));
    }

    /// <summary>退出条件：清空输入、Esc、点关闭、切换目录。</summary>
    internal void Close()
    {
        var hadFocus = _window.DirectoryFilterBox.IsKeyboardFocusWithin
            || _window.DirectoryFilterResults.IsKeyboardFocusWithin;
        _filterDebounce.Stop();
        _listingCts?.Cancel();
        _listingCts = null;
        HideListingProgress();
        _window.DirectoryFilterPopup.IsOpen = false;
        _window.DirectoryFilterBar.Visibility = Visibility.Collapsed;
        _window.DirectoryFilterResults.ItemsSource = null;
        _window.DirectoryFilterEmptyPanel.Visibility = Visibility.Collapsed;
        _window.DirectoryFilterCountText.Text = string.Empty;
        _folderPath = null;
        _folderTab = null;
        _ordered = Array.Empty<DirectoryListingEntry>();
        _listingReady = false;
        _suppressTextChanged = true;
        try
        {
            _window.DirectoryFilterBox.Clear();
        }
        finally
        {
            _suppressTextChanged = false;
        }
        // 隐藏掉正持有键盘焦点的过滤条/结果列表后，把焦点还给文件视图。
        if (hadFocus) _window.FileCommandCoordinator.FocusActiveShellView();
    }

    /// <summary>
    /// 标签切换或导航落地后调用：焦点目录变了就退出过滤（PRD：切目录自动
    /// 清空）；目录没变（刷新）时清单作废重读，避免新文件被漏掉。
    /// </summary>
    internal void OnFocusedFolderChanged()
    {
        if (!IsOpen) return;
        var folder = _window.FileCommandCoordinator.FocusedFolderPath();
        if (folder is null || !string.Equals(folder, _folderPath, StringComparison.OrdinalIgnoreCase))
        {
            Close();
            return;
        }
        LoadFolder(_window.DualPaneController.FocusedTab, folder);
    }

    private void LoadFolder(BrowserTab? tab, string folder)
    {
        _folderPath = folder;
        _folderTab = tab;
        _ordered = Array.Empty<DirectoryListingEntry>();
        _listingReady = false;
        _listingComplete = false;
        _window.DirectoryFilterCountText.Text = "正在读取目录…";
        _window.DirectoryFilterResults.ItemsSource = null;
        _window.DirectoryFilterEmptyPanel.Visibility = Visibility.Collapsed;
        _window.DirectoryFilterPopup.IsOpen = false;
        _ = LoadListingAsync(folder);
    }

    private async Task LoadListingAsync(string folder)
    {
        _listingCts?.Cancel();
        // 上一次加载的 150ms 进度计时器若还挂着，会在新加载期间把进度条
        // 打开且没人再关掉（旧任务 finally 因 ReferenceEquals 不成立跳过）。
        _listingProgressTimer?.Stop();
        _listingProgressTimer = null;
        _window.DirectoryFilterProgressBar.Visibility = Visibility.Collapsed;
        var cts = new CancellationTokenSource();
        _listingCts = cts;

        // PRD 7.5：枚举不到 150ms 不显示任何加载指示器。
        var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        progressTimer.Tick += (_, _) =>
        {
            progressTimer.Stop();
            if (!ReferenceEquals(_listingProgressTimer, progressTimer) || cts.IsCancellationRequested)
            {
                return;
            }
            _window.DirectoryFilterProgressBar.Visibility = Visibility.Visible;
        };
        _listingProgressTimer = progressTimer;
        progressTimer.Start();

        try
        {
            var key = CacheKey(folder);
            var scanned = await Task.Run(() =>
            {
                var scan = DirectoryListingCache.GetOrScan(
                    key, () => DirectoryListingScanner.Scan(
                        // 共享扫描不带调用方 token：被新加载取代时旧 token 会取消，
                        // 但它可能正被另一个调用方共享等待。扫描本身有 5 万项/1.5s 上限。
                        folder, MaxFilterDirectoryScan, MaxFilterScanMilliseconds,
                        CancellationToken.None));
                // 排序也在后台线程做：回到 UI 线程只剩一次 O(n) 扫描。
                return (scan.Complete, Entries: DirectoryFilterLogic.OrderForDisplay(scan.Entries));
            }, cts.Token);

            if (cts.IsCancellationRequested || _window.IsClosing || !IsOpen) return;
            if (!string.Equals(folder, _folderPath, StringComparison.OrdinalIgnoreCase)) return;

            _ordered = scanned.Entries;
            _listingComplete = scanned.Complete;
            _listingReady = true;
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            // 被下一次加载或关闭取代。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            if (!cts.IsCancellationRequested && IsOpen
                && string.Equals(folder, _folderPath, StringComparison.OrdinalIgnoreCase))
            {
                _window.DirectoryFilterCountText.Text = "无法读取此目录";
            }
        }
        finally
        {
            // 只有"这次加载仍是当前加载"时才收尾：被新加载取代的旧任务不能
            // 把新任务的进度计时器一起关掉。
            if (ReferenceEquals(_listingCts, cts))
            {
                _listingCts = null;
                HideListingProgress();
            }
            cts.Dispose();
        }
    }

    private static string CacheKey(string folder)
    {
        try
        {
            return Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return folder;
        }
    }

    private void HideListingProgress()
    {
        _listingProgressTimer?.Stop();
        _listingProgressTimer = null;
        _window.DirectoryFilterProgressBar.Visibility = Visibility.Collapsed;
    }

    // ---------- 输入与匹配 ----------

    internal void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_suppressTextChanged || !IsOpen) return;
        if (_window.DirectoryFilterBox.Text.Length == 0)
        {
            // 清空输入即退出（PRD 退出条件）。刚打开时文本本来就是空的，
            // 这里只响应用户真的把字删光的那一下。
            Close();
            return;
        }
        _filterDebounce.Stop();
        _filterDebounce.Start();
    }

    private void ApplyFilter()
    {
        if (!IsOpen) return;
        var query = _window.DirectoryFilterBox.Text;
        // 清单还没读回来时不下结论：到达后 LoadListingAsync 会补算一次。
        if (query.Length == 0 || !_listingReady) return;

        var foldersOnly = _window.DirectoryFilterFoldersOnly.IsChecked == true;
        var stopwatch = Stopwatch.StartNew();
        var result = DirectoryFilterLogic.Filter(_ordered, query, foldersOnly);
        stopwatch.Stop();
        LastFilterMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
        _visibleMatchCount = result.Matches.Count;
        _visibleTotal = result.VisibleTotal;

        _window.DirectoryFilterCountText.Text =
            DirectoryFilterLogic.FormatCount(result.Matches.Count, result.VisibleTotal, _listingComplete);

        var rows = result.Matches
            .Take(DirectoryFilterLogic.MaxVisibleMatches)
            .Select(entry => new DirectoryFilterRow(entry))
            .ToList();
        _window.DirectoryFilterResults.ItemsSource = rows;

        // 空状态（PRD 7.3）：没有匹配时给两个轻按钮。
        var noMatch = rows.Count == 0;
        _window.DirectoryFilterResults.Visibility = noMatch ? Visibility.Collapsed : Visibility.Visible;
        _window.DirectoryFilterEmptyPanel.Visibility = noMatch ? Visibility.Visible : Visibility.Collapsed;
        if (noMatch)
        {
            _window.DirectoryFilterEmptyHint.Text = DirectoryFilterLogic.NoMatchHint(query);
        }
        else
        {
            // 每次按键都回到第一项：列表内容已经变了，旧的选中位置没有意义。
            _window.DirectoryFilterResults.SelectedIndex = 0;
        }

        UpdatePopupVisibility();

        // 取证日志：每个过滤会话记第一次的耗时，之后只记超预算的。
        if (!_loggedFirstFilter)
        {
            _loggedFirstFilter = true;
            AppStorage.Log(
                $"directory filter: {result.VisibleTotal} entries, {result.Matches.Count} matches in {LastFilterMilliseconds:F2}ms");
        }
        else if (LastFilterMilliseconds > 25)
        {
            AppStorage.Log(
                $"directory filter over budget: {result.VisibleTotal} entries, {result.Matches.Count} matches in {LastFilterMilliseconds:F2}ms");
        }
    }

    internal void FoldersOnly_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    /// <summary>浮层只跟着输入框/结果列表的键盘焦点走：点回文件列表时收起，过滤条与计数保留。</summary>
    private void UpdatePopupVisibility()
    {
        if (!IsOpen)
        {
            _window.DirectoryFilterPopup.IsOpen = false;
            return;
        }
        var focused = _window.DirectoryFilterBox.IsKeyboardFocusWithin
                      || _window.DirectoryFilterResults.IsKeyboardFocusWithin;
        var hasContent = _window.DirectoryFilterResults.Items.Count > 0
                         || _window.DirectoryFilterEmptyPanel.Visibility == Visibility.Visible;
        _window.DirectoryFilterPopup.IsOpen = focused && hasContent && _window.IsActive;
    }

    internal void FilterBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => UpdatePopupVisibility();

    internal void FilterBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => UpdatePopupVisibility();

    // 结果列表拿到焦点后（鼠标点过），键盘仍然能继续操作。
    internal void Results_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => UpdatePopupVisibility();

    internal void Results_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => UpdatePopupVisibility();

    // ---------- 键盘 ----------

    /// <summary>
    /// 上下键在 PreviewKeyDown 里接：TextBox 的类处理会先吃掉方向键，
    /// 实例级 KeyDown 根本收不到。
    /// </summary>
    internal void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            MoveSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveSelection(-1);
            e.Handled = true;
        }
    }

    internal void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // 回车在原生列表里定位；Ctrl+回车直接打开。
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) OpenSelected();
            else LocateSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    internal void Results_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                OpenSelected();
                e.Handled = true;
                break;
            case Key.Enter:
                LocateSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Up when _window.DirectoryFilterResults.SelectedIndex <= 0:
                // 第一项上再按向上，回到输入框继续缩小关键词。
                _window.DirectoryFilterBox.Focus();
                _window.DirectoryFilterBox.CaretIndex = _window.DirectoryFilterBox.Text.Length;
                e.Handled = true;
                break;
        }
    }

    internal void Results_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        OpenSelected();
        e.Handled = true;
    }

    private void MoveSelection(int delta)
    {
        var list = _window.DirectoryFilterResults;
        if (list.Items.Count == 0) return;
        var next = list.SelectedIndex < 0
            ? (delta > 0 ? 0 : list.Items.Count - 1)
            : Math.Clamp(list.SelectedIndex + delta, 0, list.Items.Count - 1);
        list.SelectedIndex = next;
        list.ScrollIntoView(list.SelectedItem);
    }

    // ---------- 对选中项的动作 ----------

    /// <summary>回车：在原生列表里定位并选中，焦点交给原生视图。</summary>
    private void LocateSelected()
    {
        if (_window.DirectoryFilterResults.SelectedItem is not DirectoryFilterRow row) return;
        var tab = _folderTab;
        if (tab?.Browser is not { } browser)
        {
            _window.ShowStatusHint("文件列表尚未就绪");
            return;
        }
        if (!ShellViewQuery.TrySelectItemByPath(browser, row.FullName))
        {
            _window.ShowStatusHint($"无法在列表中定位：{row.Name}");
            return;
        }
        tab.FocusShellView();
        _window.FileCommandCoordinator.SyncSelectionButtonsAndStatusBar();
    }

    /// <summary>双击 / Ctrl+回车：目录就地进入，文件用默认程序打开。</summary>
    private void OpenSelected()
    {
        if (_window.DirectoryFilterResults.SelectedItem is not DirectoryFilterRow row) return;
        if (!row.IsFolder)
        {
            OpenFile(row.FullName);
            return;
        }

        var tab = _folderTab;
        Close();
        if (tab is null) return;
        if (ReferenceEquals(tab, _window.TabStripController.Active))
        {
            _window.AddressOmniboxController.NavigateActive(row.FullName);
        }
        else
        {
            // 双栏的副窗格：直接在它自己的标签上导航，不经过主地址栏。
            tab.NavigateTo(row.FullName);
        }
    }

    private void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "打开失败");
        }
    }

    internal void Locate_Click(object sender, RoutedEventArgs e) => LocateSelected();

    internal void Open_Click(object sender, RoutedEventArgs e) => OpenSelected();

    internal void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_window.DirectoryFilterResults.SelectedItem is not DirectoryFilterRow row) return;
        try
        {
            Clipboard.SetText(row.FullName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "复制路径失败");
        }
    }

    /// <summary>空状态的「清除过滤」：等同退出过滤。</summary>
    internal void Clear_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// 「在子目录中递归搜索」：把关键词交给搜索面板做本地递归扫描
    /// （上限 2,000 项 / 5 秒，可随时停止），不管 Everything 是否在线。
    /// </summary>
    internal void StartRecursiveSearch()
    {
        var query = _window.DirectoryFilterBox.Text.Trim();
        if (query.Length == 0 || _folderPath is null) return;
        var folder = _folderPath;
        Close();
        _window.OmniboxSearchCoordinator.StartLocalSearch(query, folder);
    }

    /// <summary>只读快照，供集成 API 的 state 输出做取证。</summary>
    internal (bool Visible, string Query, int Matched, int Total, double Milliseconds) Snapshot()
        => (IsOpen, _window.DirectoryFilterBox.Text ?? string.Empty,
            _visibleMatchCount, _visibleTotal, LastFilterMilliseconds);
}
