using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.WindowsAPICodePack.Controls;
using Microsoft.WindowsAPICodePack.Controls.WindowsForms;
using Microsoft.WindowsAPICodePack.Shell;

namespace FileTabs;

/// <summary>
/// One tab owns one ExplorerBrowser instance and its hosting element.
/// All tabs are stacked in the same Grid; activation toggles Visibility only,
/// so each tab keeps its own view state, scroll position and history.
/// </summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    // CLSID of the shell "This PC" folder, used as the fallback target.
    public const string ThisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    public ExplorerBrowser? Browser { get; private set; }
    public WindowsFormsHost? Host { get; private set; }

    public bool IsMaterialized => Browser is not null;

    public bool HasCompletedNavigation { get; private set; }

    /// <summary>
    /// 当前是否处于"切换窗格可见性"引起的临时跳转（先离开原目录再回来）。
    /// 双栏联动必须跳过这一趟，否则副窗格会把另一窗格带到“此电脑”。
    /// 返回成功后会清空，返回到原目录那一趟按正常导航处理。
    /// </summary>
    public bool IsPaneRebuildNavigation => _paneRebuildTarget is not null;

    /// <summary>
    /// Location known for this tab before the shell view exists. Saved sessions
    /// restore background tabs from this property instead of creating a view.
    /// </summary>
    public string CurrentPath =>
        Browser?.NavigationLog?.CurrentLocation?.ParsingName ?? _currentPath;

    public ShellObject? CurrentLocation => Browser?.NavigationLog?.CurrentLocation;

    /// <summary>
    /// Path to persist for this tab. When the saved location was unreachable
    /// and the view fell back to This PC, keep the original so a later start
    /// can retry it instead of silently replacing it.
    /// </summary>
    public string SessionPath => _unavailablePath ?? CurrentPath;

    public string SessionTitle => _unavailableTitle ?? Title;

    /// <summary>保存的原路径暂时不可用、当前显示的是兜底位置。</summary>
    public bool IsShowingUnavailableFallback => _unavailablePath is not null;

    public string? UnavailablePath => _unavailablePath;

    /// <summary>当前导航周期是否已经确认列表内容（含空目录）。</summary>
    public bool HasViewContentReady { get; private set; }

    /// <summary>
    /// Raised after navigation or item changes; the handler re-reads
    /// <see cref="Browser"/>.SelectedItems. That property queries the live
    /// shell view, but each access disposes the collection returned by the
    /// previous one, so handlers must re-read it rather than keep the
    /// collection from the event. Deferring the read (e.g. to a background
    /// dispatcher pass) is fine.
    /// </summary>
    public event EventHandler? SelectionStateChanged;

    public event EventHandler? NavigationCompleted;

    public event EventHandler? NavigationFailed;

    /// <summary>
    /// 当前导航周期的视图枚举已经结束。空目录项数为 0 时也会触发，
    /// 加载遮罩据此收起，避免空目录一直盖着。
    /// </summary>
    public event EventHandler? ViewEnumerationCompleted;

    /// <summary>首导航解析失败并退回此电脑时触发，供界面做非打断提示。</summary>
    public event EventHandler? UnavailableFallbackApplied;

    public event EventHandler? NavigationStateChanged;

    /// <summary>
    /// 本标签的 shell 视图（含任意子窗口）收到 WM_SETFOCUS 时触发。
    /// HwndHost 的鼠标/键盘事件进不了 WPF，这个子类化回调是"哪个窗格
    /// 持有键盘焦点"的唯一可靠信号；MainWindow 据此在双栏下判定
    /// FocusedTab。消息本身不吞，焦点机制照常走 DefSubclassProc。
    /// </summary>
    public event EventHandler? ShellFocusEntered;

    /// <summary>
    /// 文件列表空白处被双击（不在文件项、列头、分组标题或滚动条上）时触发。
    /// 在 UI 线程、双击消息序列处理完之后异步上报；参数不带鼠标坐标，弹窗
    /// 直接按当前鼠标位置定位（Popup Placement="Mouse"）。消息本身不吞，
    /// 文件项上的双击仍走 Explorer 原生打开。
    /// </summary>
    public event EventHandler? BlankAreaDoubleClicked;

    /// <summary>
    /// 本标签的 shell 视图（含子窗口）收到鼠标左/右/中键按下时触发。收藏夹菜单
    /// 的两个 Popup 都设了 StaysOpen=True、不抢鼠标捕获，点击落在原生 shell 上
    /// 不会经过 WPF 的 PreviewMouseDown，订阅方靠这个事件收起菜单。只通知不吞消息。
    /// </summary>
    public event EventHandler? ShellPointerPressed;

    /// <summary>
    /// 该标签第一次真正拿到非零视图项时触发一次。NavigationComplete 只代表
    /// 地址切换完成，此时 DirectUI 列表还没填充；用它收起等待提示会让用户
    /// 只剩系统那句"正在处理…"。这里以 ItemsChanged 且项数 &gt; 0 为准。
    /// 每个标签每个导航周期只触发一次，滚动/刷新不会重复触发。
    /// </summary>
    public event EventHandler? ItemsPresented;

    /// <summary>
    /// Alt/Ctrl+方向键在原生 shell 视图里有焦点时上报。参数依次是虚拟键码与
    /// 修饰键位掩码，窗口按可配置映射决定是前进后退还是切换标签。
    /// </summary>
    public event Action<int, ModifierKeys>? ShortcutRequested;

    /// <summary>
    /// A Ctrl shortcut typed while the native shell view owns the focus. The
    /// shell's child HWNDs take the keyboard, so WM_KEYDOWN never reaches the
    /// main window and the WPF key path cannot see it; the subclass reports
    /// the virtual key instead. Arguments are the virtual key code and whether
    /// Shift was held.
    /// </summary>
    public event Action<int, bool>? ShellShortcutRequested;

    /// <summary>
    /// 视图模式被显式设置时上报（菜单、Ctrl+滚轮、按文件夹恢复都走这里）。
    /// MainWindow 用它把「这个文件夹用哪种视图」写进 settings，实现按文件夹记忆。
    /// </summary>
    public event Action<ExplorerBrowserViewMode, int?>? ViewModeChanged;

    // ExplorerBrowser throws when ViewMode is assigned before the shell view
    // exists; remember the request and push it once the handle is created.
    private ExplorerBrowserViewMode _requestedViewMode = ExplorerBrowserViewMode.Auto;
    private int? _requestedThumbnailSize;

    private string _currentPath;
    private string _committedPath;
    private string _committedTitle;
    private string _committedTabKind;
    private bool _initialNavigationDone;
    private int _navigationGeneration;
    private string? _unavailablePath;
    private string? _unavailableTitle;

    // ExplorerBrowserNavigationLog keeps its history in private managed
    // fields; the package does not expose a way to remove one synthetic
    // navigation after a pane rebuild.
    private static readonly FieldInfo? NavigationLogLocationsField =
        typeof(ExplorerBrowserNavigationLog).GetField(
            "_locations",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? NavigationLogCurrentIndexField =
        typeof(ExplorerBrowserNavigationLog).GetField(
            "currentLocationIndex",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private string _title = "New tab";
    private bool _isActive;
    private string? _dropTargetHint;
    private bool _isPinned;
    private string _tabKind = "Folder";
    private ShellObject? _paneRebuildTarget;
    private List<ShellObject>? _historyBeforePaneRebuild;
    private int _historyIndexBeforePaneRebuild;
    private string? _paneRebuildEscapePath;
    private string? _paneRebuildTargetPath;
    private bool _paneRebuildReturnStarted;
    private bool _isNavigating;
    /// <summary>本轮导航是否已经报过"拿到非零项"，避免滚动/刷新重复触发。</summary>
    private bool _itemsPresented;
    private TabViewState? _pendingViewRestore;
    /// <summary>ItemsChanged 脏标志：大目录下事件是风暴（实测 4.8 万次），
    /// 只在 UI 周期合并处理一次，不能逐次执行。</summary>
    private bool _itemsChangedPending;
    /// <summary>SelectionChanged 脏标志：框选拖动时 shell 连续触发（一次框选
    /// 可打几十到几百次），每次都同步刷状态栏+菜单会占满 UI 线程。与
    /// ItemsChanged 一样合并到 UI 周期处理。</summary>
    private bool _selectionChangedPending;
    private bool _historyNavigationPending;
    private NavigationLogDirection _pendingHistoryDirection;
    private int _historyResumeAttempts;
    // 一次挂起的历史导航最多重试这么多次（每次间隔 50ms，约 1 秒）。
    // 无上限的 BeginInvoke 递归会在 shell 迟迟不就绪时占满 UI 调度队列。
    private const int MaxHistoryResumeAttempts = 20;

    // 「在文件夹中显示」/ /select 的目标：视图就绪后在原生列表里选中它。
    // 导航去别的文件夹或释放视图时作废，绝不对旧视图重放。
    private string? _pendingRevealFolder;
    private string? _pendingRevealItemPath;
    private DispatcherTimer? _pendingRevealTimer;
    private int _pendingRevealAttempts;
    private const int PendingRevealMaxAttempts = 10;

    // 冷启动时 ShellObject.FromParsingName 实测要 431ms（::{
    // 20D04FE0-3AEA-1069-A2D8-08002B30309D}）。原来它要等 Materialize
    // （277ms 建 ExplorerBrowser）之后才发起，两段全额串行计入"看到文件
    // 内容"的时间。让解析在视图物化之前先跑，两者重叠，关键路径只剩较慢
    // 的那一段。
    private Task<ShellObject?>? _prewarmedParse;
    private string? _prewarmedParsePath;

    /// <summary>
    /// 提前在后台解析首导航目标，与视图物化并行。同一路径重复调用是空操作；
    /// 目标变了（物化期间用户改了地址）会让旧结果作废，由下一次解析接管。
    /// </summary>
    public void PrewarmNavigation(string? path = null)
    {
        var target = path ?? _currentPath;
        if (string.IsNullOrWhiteSpace(target)) return;
        if (_prewarmedParse is not null &&
            string.Equals(_prewarmedParsePath, target, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _prewarmedParsePath = target;
        _prewarmedParse = ParseShellLocationAsync(target);
    }

    // 解析失败返回 null 而不是抛出：调用方本来就有 This PC 兜底，而没人
    // await 的故障 Task 会变成 UnobservedTaskException 拖到进程退出才报。
    private static Task<ShellObject?> ParseShellLocationAsync(string path)
        => Task.Run<ShellObject?>(() =>
        {
            try
            {
                return ShellObject.FromParsingName(path);
            }
            catch (Exception)
            {
                return null;
            }
        });

    // 只清掉同一个目标的预热：解析期间用户换了地址时，新目标的预热不能被
    // 旧导航的收尾顺手抹掉。
    private void ClearPrewarm(string path)
    {
        if (!string.Equals(_prewarmedParsePath, path, StringComparison.OrdinalIgnoreCase)) return;
        _prewarmedParse = null;
        _prewarmedParsePath = null;
    }

    public string Title
    {
        get => _title;
        private set
        {
            _title = value;
            OnPropertyChanged();
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 最近一次被激活的时间（UTC）。后台休眠按它做 LRU：最近几个不释放。
    /// </summary>
    public DateTime LastActivatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// 跨标签拖放悬停提示（"移动到 xxx"/"复制到 xxx"）；null 表示当前不是
    /// 拖放目标。放在标签对象上走绑定驱动模板里的高亮层，避免 code-behind
    /// 直接翻找模板内部元素。
    /// </summary>
    public string? DropTargetHint
    {
        get => _dropTargetHint;
        set
        {
            _dropTargetHint = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Pinned tabs sit at the front of the strip, hide their close button and
    /// ignore close shortcuts; the state travels with the saved session.
    /// </summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            _isPinned = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Folder / Computer / Network / RecycleBin / Library.
    /// The tab template maps this to a glyph; a string avoids depending on
    /// WPF UI's symbol enum in the view model.
    /// </summary>
    public string TabKind
    {
        get => _tabKind;
        private set
        {
            _tabKind = value;
            OnPropertyChanged();
        }
    }

    public BrowserTab(string initialPath, string? initialTitle = null)
    {
        _currentPath = NormalizeNavigationPath(initialPath);
        _title = string.IsNullOrWhiteSpace(initialTitle)
            ? CheapTitleFor(initialPath)
            : initialTitle!;
        _tabKind = KindFor(initialPath);
        _committedPath = _currentPath;
        _committedTitle = _title;
        _committedTabKind = _tabKind;
    }

    /// <summary>
    /// 这个标签不要原生导航树（快速访问 / 此电脑 / 网络）。双栏时副窗格
    /// 只有半窗宽度，再叠一棵树会让内容区变成四栏；导航树只留主窗格。
    /// 必须在 <see cref="Materialize"/> 之前设置，且优先于用户的外观设置
    /// <c>ShowNativeSidebar</c>——后者对副窗格不生效。
    /// </summary>
    public bool SuppressNativeNavigationPane { get; set; }

    /// <summary>
    /// Creates the native shell view. Background restored tabs stay as
    /// metadata until the user first activates them.
    /// </summary>
    public void Materialize()
    {
        if (Browser is not null) return;

        var browser = new ExplorerBrowser { Dock = System.Windows.Forms.DockStyle.Fill };
        Browser = browser;

        // The WPF breadcrumb bar replaces the shell command bar by default.
        // The native navigation pane follows the appearance setting, except
        // for tabs that opt out (the dual-pane secondary pane). Shell view
        // state still respects the user's Explorer folder-type settings.
        browser.NavigationOptions.PaneVisibility.Commands =
            AppSettings.Current.ShowNativeCommandBar
                ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
                : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        browser.NavigationOptions.PaneVisibility.Navigation =
            AppSettings.Current.ShowNativeSidebar && !SuppressNativeNavigationPane
                ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
                : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        browser.NavigationOptions.PaneVisibility.Preview = AppSettings.Current.ShowPreviewPane
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        browser.NavigationOptions.PaneVisibility.Details = AppSettings.Current.ShowDetailsPane
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;

        Host = new WindowsFormsHost
        {
            Child = browser,
            Visibility = IsActive ? Visibility.Visible : Visibility.Hidden,
        };
        // 导航完成时宿主还藏着，那时下发的壳层主题赶不上随后才画出来的
        // 导航树分割条。宿主真正显示后再补一次，粗白线才会变成深色缝。
        Host.IsVisibleChanged += OnHostVisibleChanged;
        Host.SizeChanged += OnHostSizeChanged;

        browser.NavigationComplete += (_, e) =>
        {
            _isNavigating = false;
            _currentPath = e.NewLocation?.ParsingName ?? _currentPath;
            HasCompletedNavigation = true;
            if (_unavailablePath is not null &&
                !string.Equals(_currentPath, ThisPc, StringComparison.OrdinalIgnoreCase))
            {
                // The user navigated away from the fallback; the original
                // location is no longer what this tab represents.
                _unavailablePath = null;
                _unavailableTitle = null;
            }
            var title = !string.IsNullOrWhiteSpace(e.NewLocation?.Name)
                ? e.NewLocation!.Name
                : e.NewLocation?.ParsingName;
            if (!string.IsNullOrWhiteSpace(title)) Title = title!;
            TabKind = KindFor(e.NewLocation?.ParsingName);
            _committedPath = _currentPath;
            _committedTitle = _title;
            _committedTabKind = _tabKind;
            // Navigation rebuilds the DirectUI view; reapply without it the
            // new shell surface follows the light system theme again.
            ApplyShellTheme();
            // The rebuilt view means new child HWNDs to cover for wheel/keys.
            InstallShellSubclassTree();
            // 第一次导航之后 shell 宿主窗口才一定建好，这里补一次去边框。
            RemoveShellHostBorder();
            // DirectUI 子树是懒创建的：导航刚结束时部分子窗口还没建出来，
            // 立即枚举会漏。推迟到 Background 优先级再补一次；不做定时轮询
            // （无谓烧 CPU）。InstallShellSubclass 有去重，重复调用安全。
            // 这时宿主通常还是 Hidden，分割条要等宿主显示后再补主题。
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                DispatcherPriority.Background, new Action(() =>
                {
                    // 首次下发（上面那行）永远是深色模式的正确性要求；这里只
                    // 受低端开关控制是否补第二次，子类树照常补齐晚创建的子窗口。
                    if (AppSettings.Current.ShellThemeOnNavigate) ApplyShellTheme();
                    InstallShellSubclassTree();
                    if (Host is { IsVisible: true }) ScheduleExternalShellTheme();
                }));
            ContinuePaneRebuild(e.NewLocation);
            SelectionStateChanged?.Invoke(this, EventArgs.Empty);
            NavigationCompleted?.Invoke(this, EventArgs.Empty);
            // 放在 NavigationCompleted 之后：订阅方（TabStripController）在
            // 那里把宿主设为可见，选中后 FocusShellView 才能真正拿到焦点。
            TryApplyPendingReveal();
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            ResumePendingHistoryNavigation();
        };
        browser.NavigationPending += (_, _) =>
        {
            _isNavigating = true;
            HasViewContentReady = false;
            // 新一轮导航：重置"已报过项"的标志，否则第二次进目录时不会通知。
            _itemsPresented = false;
            // 待选目标只对当初的文件夹有效；切去别处就作废，别在回来时
            // 对着一个完全不同的导航周期重放。
            if (_pendingRevealFolder is { } pendingFolder &&
                !PathMatchesFolder(_currentPath, pendingFolder))
            {
                ClearPendingReveal();
            }
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        };
        browser.NavigationFailed += (_, _) =>
        {
            _isNavigating = false;
            ClearPaneRebuild();
            NavigationFailed?.Invoke(this, EventArgs.Empty);
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            ResumePendingHistoryNavigation();
        };
        browser.HandleCreated += (_, _) =>
        {
            ApplyShellTheme();
            ApplyViewMode();
            InstallShellSubclassTree();
            RemoveShellHostBorder();
        };
        browser.HandleDestroyed += (_, _) =>
        {
            ReleaseShellSubclasses();
            // 宿主 HWND 随句柄一起消失，缓存的"已去边框"记录必须作废。
            _shellHostWithoutBorder = IntPtr.Zero;
        };
        browser.SelectionChanged += (_, _) =>
        {
            if (_selectionChangedPending) return;
            _selectionChangedPending = true;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_selectionChangedPending) return;
                _selectionChangedPending = false;
                SelectionStateChanged?.Invoke(this, EventArgs.Empty);
            }));
        };
        // ItemsChanged 在大目录下是"事件风暴"：实测 WinSxS(2.4万项) 会在 50ms 内
        // 触发约 4.8 万次。每来一次就刷状态栏 + 同步菜单勾选，会把 UI 线程占满，
        // shell 拿不到消息泵，表现就是"正在加载"永不结束。
        // 所以这里只置一个脏标志，由 UI 周期合并处理，绝不逐次执行。
        browser.ItemsChanged += (_, _) =>
        {
            if (_itemsChangedPending) return;
            _itemsChangedPending = true;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_itemsChangedPending) return;
                _itemsChangedPending = false;
                SelectionStateChanged?.Invoke(this, EventArgs.Empty);
            }));
        };
        // 真正的"枚举完成"信号：大目录下只触发一次（WinSxS 实测 3417ms）。
        // 仅在有订阅者时用 O(1) 的 IFolderView.ItemCount 检查，避免访问
        // browser.Items 触发全目录 ShellObject 物化（System32 实测 338ms）。
        browser.ViewEnumerationComplete += (_, _) =>
        {
            try
            {
                var count = ShellViewQuery.GetItemCount(browser);
                HasViewContentReady = true;
                if (count > 0 && !_itemsPresented)
                {
                    _itemsPresented = true;
                    TryApplyPendingReveal();
                    ItemsPresented?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    TryApplyPendingReveal();
                }
                TryRestorePendingViewState();
                ViewEnumerationCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                HasViewContentReady = true;
                AppStorage.Log($"ViewEnumerationComplete read failed for {_currentPath}: {ex.GetType().Name}");
                ViewEnumerationCompleted?.Invoke(this, EventArgs.Empty);
            }
        };

        // Navigate once the host is loaded and its HWND exists;
        // navigating before that can be dropped by the control.
        Host.Loaded += (_, _) => StartInitialNavigation();
    }

    public void StartInitialNavigation()
    {
        if (_initialNavigationDone || Browser is not { } browser || !browser.IsHandleCreated) return;
        _initialNavigationDone = true;
        ApplyShellTheme();
        var generation = ++_navigationGeneration;
        var target = _currentPath;
        _ = ResolveAndNavigateAsync(browser, target, generation);
    }

    // Resolving an unreachable UNC path inside SHParseDisplayName blocks for
    // the SMB timeout. Keep it off the dispatcher so the loading overlay and
    // its 3s fallback timer stay responsive.
    private async Task ResolveAndNavigateAsync(
        ExplorerBrowser browser, string target, int generation)
    {
        // 命中预热就省掉整段等待；没预热（直接点开后台标签等路径）就现解析。
        var parse = _prewarmedParse;
        if (parse is null ||
            !string.Equals(_prewarmedParsePath, target, StringComparison.OrdinalIgnoreCase))
        {
            StartupTiming.Mark($"nav-parse-begin {target}");
            parse = ParseShellLocationAsync(target);
        }
        else
        {
            StartupTiming.Mark($"nav-parse-reuse {target}");
        }

        ShellObject? location;
        try
        {
            location = await parse;
            StartupTiming.Mark($"nav-parse-end {target}");
        }
        catch (Exception)
        {
            StartupTiming.Mark($"nav-parse-failed {target}");
            location = null;
        }
        ClearPrewarm(target);

        if (location is null)
        {
            if (generation != _navigationGeneration) return;
            // 快速解析失败与 3 秒超时走同一套保留规则：会话继续保存原路径。
            MarkUnavailable();
            UnavailableFallbackApplied?.Invoke(this, EventArgs.Empty);
            try
            {
                location = await Task.Run(() => ShellObject.FromParsingName(ThisPc));
                _currentPath = ThisPc;
            }
            catch (Exception)
            {
                return;
            }
        }

        if (generation != _navigationGeneration ||
            !ReferenceEquals(Browser, browser) ||
            browser.IsDisposed)
        {
            return;
        }

        try
        {
            _isNavigating = true;
            browser.Navigate(location);
            StartupTiming.Mark("nav-browse-called");
        }
        catch (Exception)
        {
            _isNavigating = false;
            // The view was torn down while the path was being resolved.
        }
    }

    public void MarkUnavailable()
    {
        if (string.IsNullOrWhiteSpace(_currentPath)) return;
        _unavailablePath = _currentPath;
        _unavailableTitle = Title;
    }

    /// <summary>
    /// 测试钩子：仅当仍是指定代际时标记不可用，过期解析失败不得改会话路径。
    /// </summary>
    internal bool TryMarkUnavailableForGeneration(int generation)
    {
        if (generation != _navigationGeneration) return false;
        MarkUnavailable();
        return true;
    }

    internal int NavigationGeneration => _navigationGeneration;

    internal void BumpNavigationGenerationForTests() => _navigationGeneration++;

    // 测试钩子：允许单元测试注入可控延迟/失败的解析与导航回调，验证代际竞态。
    internal Func<string, Task<ShellObject?>>? ParseLocationOverride { get; set; }
    internal Action<ShellObject>? NavigateOverride { get; set; }
    internal bool? IsReadyForDirectNavigationOverride { get; set; }

    /// <summary>
    /// Sets the destination before or after materialization. Before the view
    /// exists this only updates metadata; the initial navigation consumes it.
    /// </summary>
    public void NavigateTo(string path)
    {
        _ = NavigateToFireAndForgetAsync(path);
    }

    private async Task NavigateToFireAndForgetAsync(string path)
    {
        try
        {
            await NavigateToAsync(path);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Async navigation failed for {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// 直接导航到已解析好的 <see cref="ShellObject"/>（如 Up 按钮的 Parent），
    /// 省去一次多余的 FromParsingName 解析。
    /// </summary>
    public void NavigateToObject(ShellObject location)
    {
        if (location is null) return;
        var path = location.ParsingName;
        if (string.IsNullOrWhiteSpace(path)) return;
        var previousPath = _currentPath;
        var previousTitle = Title;
        var previousKind = TabKind;
        _currentPath = path;
        Title = !string.IsNullOrWhiteSpace(location.Name) ? location.Name : CheapTitleFor(path);
        TabKind = KindFor(path);
        if (!IsMaterialized || !_initialNavigationDone || Browser is not { } browser || browser.IsDisposed)
        {
            return;
        }
        _navigationGeneration++;
        _isNavigating = true;
        NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            browser.Navigate(location);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // 导航失败必须回滚状态，否则 _isNavigating 永远为 true，
            // 后续后退/前进只会排队，刷新/重导航也被提前 return 跳过。
            AppStorage.Log($"NavigateToObject failed for {path}: {ex.Message}");
            _currentPath = previousPath;
            Title = previousTitle;
            TabKind = previousKind;
            _isNavigating = false;
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 在后台线程解析目标路径后回到 UI 线程导航，避免离线 UNC / 慢网络盘冻结界面。
    /// 通过 <c>_navigationGeneration</c> 保证后发先至的旧解析不会覆盖更新的导航。
    /// </summary>
    public async Task NavigateToAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        // JSON / 外部工具常把 Windows 路径写成正斜杠；SHParseDisplayName
        // 解析失败会静默回落到“此电脑”，所以先归一成反斜杠形式。
        path = NormalizeNavigationPath(path);

        var previousPath = Browser?.NavigationLog?.CurrentLocation?.ParsingName ?? _committedPath;
        var previousTitle = Browser?.NavigationLog?.CurrentLocation?.Name is { Length: > 0 } committedName
            ? committedName
            : _committedTitle;
        var previousKind = _committedTabKind;

        _currentPath = path;
        Title = CheapTitleFor(path);
        TabKind = KindFor(path);

        var ready = IsReadyForDirectNavigationOverride ?? (IsMaterialized && _initialNavigationDone);
        if (!ready) return;

        var browser = Browser;
        if (NavigateOverride is null && (browser is null || browser.IsDisposed)) return;

        var generation = ++_navigationGeneration;
        _isNavigating = true;
        NavigationStateChanged?.Invoke(this, EventArgs.Empty);

        ShellObject? location;
        try
        {
            location = ParseLocationOverride is not null
                ? await ParseLocationOverride(path)
                : await Task.Run(() => ShellObject.FromParsingName(path));
        }
        catch (Exception)
        {
            // 仅当仍是最新一代导航时恢复旧元数据并向上抛出错误；
            // 若已被更新的导航取代，静默丢弃旧失败结果。
            if (generation == _navigationGeneration)
            {
                _isNavigating = false;
                _currentPath = previousPath;
                Title = previousTitle;
                TabKind = previousKind;
                NavigationStateChanged?.Invoke(this, EventArgs.Empty);
                throw;
            }
            return;
        }

        if (generation != _navigationGeneration ||
            (NavigateOverride is null && (!ReferenceEquals(Browser, browser) || browser!.IsDisposed)))
        {
            location?.Dispose();
            return;
        }

        if (location is null)
        {
            _isNavigating = false;
            _currentPath = previousPath;
            Title = previousTitle;
            TabKind = previousKind;
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            throw new DirectoryNotFoundException($"无法解析路径：{path}");
        }

        try
        {
            if (NavigateOverride is not null)
            {
                NavigateOverride(location);
            }
            else
            {
                browser!.Navigate(location);
            }
        }
        catch (Exception)
        {
            if (generation == _navigationGeneration)
            {
                _isNavigating = false;
                _currentPath = previousPath;
                Title = previousTitle;
                TabKind = previousKind;
                NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            }
            throw;
        }
    }

    public bool NavigateHistory(NavigationLogDirection direction)
    {
        if (Browser is not { } browser) return false;
        if (!CanNavigateHistory(direction)) return false;
        if (_isNavigating || _historyNavigationPending)
        {
            QueueHistoryNavigation(direction);
            return true;
        }
        if (browser.NavigateLogLocation(direction))
        {
            _isNavigating = true;
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        // NavigateLog returns false while another traversal is pending, but
        // CanNavigate* keeps reporting true. Preserve the click and retry it
        // when the current navigation completes or fails.
        QueueHistoryNavigation(direction);
        NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool CanNavigateHistory(NavigationLogDirection direction)
    {
        var log = Browser?.NavigationLog;
        return direction == NavigationLogDirection.Backward
            ? log?.CanNavigateBackward ?? false
            : log?.CanNavigateForward ?? false;
    }

    private void QueueHistoryNavigation(NavigationLogDirection direction)
    {
        _pendingHistoryDirection = direction;
        _historyNavigationPending = true;
        _historyResumeAttempts = 0;
    }

    private void ResumePendingHistoryNavigation()
    {
        if (!_historyNavigationPending || Browser is not { } browser || browser.IsDisposed)
        {
            _historyResumeAttempts = 0;
            return;
        }
        var direction = _pendingHistoryDirection;
        if (!CanNavigateHistory(direction))
        {
            _historyNavigationPending = false;
            _historyResumeAttempts = 0;
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (browser.NavigateLogLocation(direction))
        {
            _historyNavigationPending = false;
            _historyResumeAttempts = 0;
            _isNavigating = true;
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (++_historyResumeAttempts > MaxHistoryResumeAttempts)
        {
            // shell 一直不就绪：放弃这次挂起请求并记日志，不再无限重试。
            _historyNavigationPending = false;
            _historyResumeAttempts = 0;
            AppStorage.Log($"Pending history navigation gave up after {MaxHistoryResumeAttempts} retries.");
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        // The shell can still be unwinding. Wait 50ms before retrying instead
        // of posting back-to-back dispatcher turns, which would starve input.
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (browser.IsDisposed || !_historyNavigationPending) return;
            ResumePendingHistoryNavigation();
        };
        timer.Start();
    }

    /// <summary>
    /// 记住要在该文件夹里选中的文件。视图已就绪就立刻应用；否则等
    /// NavigationComplete / ViewEnumerationComplete 后重试。
    /// </summary>
    public void QueueReveal(string folderPath, string? itemPath)
    {
        var folder = NormalizeFolderForComparison(folderPath);
        if (folder.Length == 0 || string.IsNullOrWhiteSpace(itemPath))
        {
            ClearPendingReveal();
            return;
        }
        _pendingRevealFolder = folder;
        _pendingRevealItemPath = NormalizeNavigationPath(itemPath);
        _pendingRevealAttempts = 0;
        if (IsMaterialized && HasCompletedNavigation &&
            PathMatchesFolder(CurrentPath, folder))
        {
            TryApplyPendingReveal();
        }
    }

    /// <summary>
    /// 在原生列表里选中待选文件。视图条目可能比导航完成晚一拍，失败时用
    /// 短定时器重试；重试上限后放弃，只记日志，不弹窗。
    /// </summary>
    public void TryApplyPendingReveal()
    {
        var itemPath = _pendingRevealItemPath;
        var folder = _pendingRevealFolder;
        if (string.IsNullOrEmpty(itemPath) || folder is null) return;
        if (!PathMatchesFolder(CurrentPath, folder))
        {
            // 已经不在目标文件夹里了，旧目标不再适用。
            ClearPendingReveal();
            return;
        }
        if (Browser is not { IsHandleCreated: true } browser || browser.IsDisposed) return;

        if (ShellViewQuery.TrySelectItemByPath(browser, itemPath))
        {
            AppStorage.Log($"Revealed '{itemPath}' in '{folder}'.");
            ClearPendingReveal();
            FocusShellView();
            return;
        }
        StartPendingRevealTimer();
    }

    private void StartPendingRevealTimer()
    {
        if (_pendingRevealAttempts >= PendingRevealMaxAttempts)
        {
            AppStorage.Log(
                $"Reveal gave up after {PendingRevealMaxAttempts} retries: " +
                $"'{_pendingRevealItemPath}'.");
            ClearPendingReveal();
            return;
        }
        _pendingRevealAttempts++;
        _pendingRevealTimer ??= CreatePendingRevealTimer();
        _pendingRevealTimer.Stop();
        _pendingRevealTimer.Start();
    }

    private DispatcherTimer CreatePendingRevealTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            TryApplyPendingReveal();
        };
        return timer;
    }

    private void ClearPendingReveal()
    {
        _pendingRevealFolder = null;
        _pendingRevealItemPath = null;
        _pendingRevealAttempts = 0;
        _pendingRevealTimer?.Stop();
    }

    private static string NormalizeFolderForComparison(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return NormalizeNavigationPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool PathMatchesFolder(string? currentPath, string folderPath)
        => string.Equals(
            NormalizeFolderForComparison(currentPath),
            folderPath,
            StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _navigationGeneration++;
        _hostShowThemeGeneration++;
        _externalThemeTimer?.Stop();
        _isNavigating = false;
        _historyNavigationPending = false;
        _historyResumeAttempts = 0;
        // 休眠/关闭时若正在做窗格重建往返，不清掉的话重新激活后会把
        // 旧浏览器里的 ShellObject 历史写进新视图的 NavigationLog。
        ClearPaneRebuild();
        ClearPendingReveal();
        // 预热 Task 可能还握着 COM 对象；丢弃引用，别让它跟死的视图纠缠，
        // 已在跑的那次解析自己会收尾。
        _prewarmedParse = null;
        _prewarmedParsePath = null;
        ReleaseShellSubclasses();
        if (Host is { } host)
        {
            host.IsVisibleChanged -= OnHostVisibleChanged;
            host.SizeChanged -= OnHostSizeChanged;
            host.Dispose();
        }
        Host = null;
        Browser?.Dispose();
        Browser = null;
        _initialNavigationDone = false;
        HasCompletedNavigation = false;
        HasViewContentReady = false;
    }

    /// <summary>
    /// 释放后台标签的原生视图，只保留位置/标题元数据；下次激活时重建。
    /// 滚动位置、选中项和导航历史不会保留。
    /// </summary>
    public void Hibernate()
    {
        if (!IsMaterialized) return;
        CaptureViewStateBeforeHibernate();
        // 曾经因路径不可达退回"此电脑"的标签，休眠时把元数据指回原路径，
        // 下次激活重试原位置，而不是把兜底位置当成标签本身。
        if (_unavailablePath is not null)
        {
            _currentPath = _unavailablePath;
            Title = _unavailableTitle ?? Title;
        }
        Dispose();
    }

    private void CaptureViewStateBeforeHibernate()
    {
        if (Browser is not { IsHandleCreated: true } browser || browser.IsDisposed) return;
        try
        {
            var captured = ShellViewQuery.CaptureViewState(browser);
            var history = new List<string>();
            var index = 0;
            if (browser.NavigationLog is { } log)
            {
                index = log.CurrentLocationIndex;
                if (NavigationLogLocationsField?.GetValue(log) is List<ShellObject> locations)
                {
                    foreach (var location in locations)
                    {
                        history.Add(location.ParsingName ?? string.Empty);
                    }
                }
            }

            _pendingViewRestore = new TabViewState
            {
                ScrollPosition = captured.ScrollPosition,
                SelectedPaths = captured.SelectedPaths,
                HistoryPaths = history,
                HistoryIndex = index,
            };
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Capture hibernation view state failed for {_currentPath}: {ex.GetType().Name}");
            _pendingViewRestore = null;
        }
    }

    private void TryRestorePendingViewState()
    {
        if (_pendingViewRestore is not { } state) return;
        if (Browser is not { } browser || browser.IsDisposed) return;
        try
        {
            TryRestoreNavigationHistory(browser, state);
            ShellViewQuery.RestoreViewState(browser, state, _pendingRevealItemPath);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Restore hibernation view state failed for {_currentPath}: {ex.GetType().Name}");
        }
        finally
        {
            _pendingViewRestore = null;
        }
    }

    private void TryRestoreNavigationHistory(ExplorerBrowser browser, TabViewState state)
    {
        if (state.HistoryPaths.Count == 0) return;
        if (NavigationLogLocationsField?.GetValue(browser.NavigationLog) is not List<ShellObject> locations)
        {
            AppStorage.Log("Hibernation history restore skipped: navigation log fields unavailable.");
            return;
        }

        try
        {
            var rebuilt = new List<ShellObject>(state.HistoryPaths.Count);
            foreach (var path in state.HistoryPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                rebuilt.Add(ShellObject.FromParsingName(path));
            }
            if (rebuilt.Count == 0) return;
            locations.Clear();
            locations.AddRange(rebuilt);
            var index = Math.Clamp(state.HistoryIndex, 0, rebuilt.Count - 1);
            NavigationLogCurrentIndexField?.SetValue(browser.NavigationLog, index);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Hibernation history restore failed: {ex.GetType().Name}");
        }
    }

    public void ApplyShellTheme()
    {
        if (Browser is { IsHandleCreated: true } browser)
        {
            ThemeManager.ApplyShellTheme(browser.Handle);
        }
    }

    private int _hostShowThemeGeneration;

    private void OnHostVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Host is { IsVisible: true }) ApplyShellThemeAfterHostShown();
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Host is { IsVisible: true }) ScheduleExternalShellTheme();
    }

    /// <summary>
    /// 宿主显示后，主进程自己下发的主题改不了文件列表左侧的分割条。
    /// 稍后再让独立进程从窗口外补一次，深色下那条粗白线才会收掉。
    /// </summary>
    public void ApplyShellThemeAfterHostShown()
    {
        ApplyShellTheme();
        ScheduleExternalShellTheme();
    }

    private DispatcherTimer? _externalThemeTimer;

    /// <summary>
    /// 主进程里的 SetWindowTheme 改不了文件列表左侧那条分割条。宿主显示、
    /// 分割条已经画出来之后，另起一个短进程从窗口外再下发一次主题。
    /// </summary>
    private void ScheduleExternalShellTheme()
    {
        if (!ThemeManager.IsDarkActive()) return;
        if (!AppSettings.Current.ShellThemeOnNavigate) return;
        _externalThemeTimer ??= CreateExternalThemeTimer();
        _externalThemeTimer.Stop();
        _externalThemeTimer.Start();
    }

    private DispatcherTimer CreateExternalThemeTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Host is not { IsVisible: true }) return;
            LaunchShellThemeHelper();
        };
        return timer;
    }

    private static void LaunchShellThemeHelper()
    {
        var window = System.Windows.Application.Current?.MainWindow;
        if (window is null) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        var exe = Environment.ProcessPath;
        if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"{ShellThemeHelper.Argument} {hwnd.ToInt64()} dark",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Shell theme helper failed: {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 把真实文件系统路径归一成 shell 能解析的形式：仅处理盘符 / UNC 路径，
    /// shell 命名空间（::{...}）与相对路径原样返回，避免 Path.GetFullPath
    /// 把 CLSID 路径拼成当前目录下的怪路径。
    /// </summary>
    internal static string NormalizeNavigationPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var rooted = (path.Length >= 3
                      && char.IsLetter(path[0])
                      && path[1] == ':'
                      && (path[2] == '/' || path[2] == '\\'))
                     || path.StartsWith(@"\\", StringComparison.Ordinal)
                     || path.StartsWith("//", StringComparison.Ordinal);
        if (!rooted) return path;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or System.Security.SecurityException)
        {
            return path;
        }
    }

    private static string CheapTitleFor(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "New tab";
        if (path.Equals(ThisPc, StringComparison.OrdinalIgnoreCase)) return "此电脑";
        if (path.Contains("F02C1A0D-BE21-4350-88B0-7367FC96EF3C",
                StringComparison.OrdinalIgnoreCase)) return "网络";
        if (path.Contains("645FF040-5081-101B-9F08-00AA002F954E",
                StringComparison.OrdinalIgnoreCase)) return "回收站";
        if (path.Contains("031E4825-7B94-4DC3-B131-E946B44C8DD5",
                StringComparison.OrdinalIgnoreCase)) return "库";

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed;
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }

    private static string KindFor(string? parsingName)
    {
        if (string.IsNullOrEmpty(parsingName)) return "Folder";
        if (parsingName.Equals(ThisPc, StringComparison.OrdinalIgnoreCase)) return "Computer";
        if (parsingName.Contains("F02C1A0D-BE21-4350-88B0-7367FC96EF3C",
                StringComparison.OrdinalIgnoreCase)) return "Network";
        if (parsingName.Contains("645FF040-5081-101B-9F08-00AA002F954E",
                StringComparison.OrdinalIgnoreCase)) return "RecycleBin";
        if (parsingName.Contains("031E4825-7B94-4DC3-B131-E946B44C8DD5",
                StringComparison.OrdinalIgnoreCase)) return "Library";
        return "Folder";
    }

    public void ApplyNativeSidebarVisibility(bool visible)
    {
        if (Browser is not { } browser) return;
        // 关掉导航树的标签（副窗格）不跟随外观设置：否则用户一切换菜单，
        // 副窗格就又长出第二棵树。状态已是 Hide 时直接返回，不触发重建。
        var state = visible && !SuppressNativeNavigationPane
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        if (browser.NavigationOptions.PaneVisibility.Navigation == state) return;
        browser.NavigationOptions.PaneVisibility.Navigation = state;

        // The shell only reads pane visibility when it creates the view, so
        // re-navigate the current location to rebuild it with the new state.
        RenavigateCurrentLocation();
    }

    public void ApplyNativeCommandBarVisibility(bool visible)
    {
        if (Browser is not { } browser) return;
        var state = visible
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        if (browser.NavigationOptions.PaneVisibility.Commands == state) return;
        browser.NavigationOptions.PaneVisibility.Commands = state;

        // Like the other pane states, Commands is applied while the shell
        // creates a view, so force a fresh navigation to make it visible
        // before the current tab is re-created.
        RenavigateCurrentLocation();
    }

    /// <summary>
    /// The shell only reads pane visibility when it creates the view, and
    /// Details is not part of the options object once the view exists, so a
    /// re-navigation rebuilds the surface with the new state.
    /// </summary>
    public void ApplyDetailsPaneVisibility(bool visible)
    {
        if (Browser is not { } browser) return;
        var state = visible
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        if (browser.NavigationOptions.PaneVisibility.Details == state) return;
        browser.NavigationOptions.PaneVisibility.Details = state;

        ApplyPaneVisibilityChange();
    }

    public void ApplyPreviewPaneVisibility(bool visible)
    {
        if (Browser is not { } browser) return;
        var state = visible
            ? Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show
            : Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Hide;
        if (browser.NavigationOptions.PaneVisibility.Preview == state) return;
        browser.NavigationOptions.PaneVisibility.Preview = state;

        ApplyPaneVisibilityChange();
    }

    /// <summary>
    /// 优先在不离开当前目录的情况下切换窗格。Shell 控件做不到时再走
    /// 离开再回来，但中间位置对用户不可见，并尽量保住后退历史。
    /// </summary>
    private void ApplyPaneVisibilityChange()
    {
        if (TryApplyPaneVisibilityInPlace()) return;
        RenavigateCurrentLocation();
    }

    private bool TryApplyPaneVisibilityInPlace()
    {
        if (Browser is not { IsHandleCreated: true } browser || browser.IsDisposed) return false;
        try
        {
            // 视图创建后 NavigationOptions 只被下次建视图读取；Refresh 不会
            // 重建窗格。这里只在预览/详细信息子窗口已经存在时就地显隐。
            var preview = browser.NavigationOptions.PaneVisibility.Preview
                == Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show;
            var details = browser.NavigationOptions.PaneVisibility.Details
                == Microsoft.WindowsAPICodePack.Controls.PaneVisibilityState.Show;
            return ShellViewQuery.TrySetExplorerPanesVisible(browser, preview, details);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"In-place pane toggle failed: {ex.GetType().Name}");
            return false;
        }
    }

    private void RenavigateCurrentLocation()
    {
        if (Browser is not { } browser ||
            browser.NavigationLog.CurrentLocation is not { } location) return;
        if (_isNavigating) return;

        // Pane visibility is read while the shell creates its view. Navigating
        // to the same location reuses the existing view even with
        // AlwaysNavigate, so briefly visit another location and come back.
        // 宿主先藏起来，避免中间位置闪到用户眼前。
        if (Host is { } host) host.Visibility = System.Windows.Visibility.Hidden;
        if (Browser is { } live) CaptureViewStateBeforePaneRebuild(live);
        var escapePath = EscapeLocation(location.ParsingName);
        CaptureHistoryBeforePaneRebuild(location, escapePath);
        var generation = ++_navigationGeneration;
        _isNavigating = true;
        _ = NavigateEscapeAsync(browser, escapePath, generation);
    }

    private void CaptureViewStateBeforePaneRebuild(ExplorerBrowser browser)
    {
        try
        {
            _pendingViewRestore = ShellViewQuery.CaptureViewState(browser);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Capture pane-rebuild view state failed: {ex.GetType().Name}");
        }
    }

    private async Task NavigateEscapeAsync(ExplorerBrowser browser, string escapePath, int generation)
    {
        ShellObject? escapeLocation;
        try
        {
            escapeLocation = await Task.Run(() => ShellObject.FromParsingName(escapePath));
        }
        catch (Exception)
        {
            if (generation == _navigationGeneration)
            {
                _isNavigating = false;
                ClearPaneRebuild();
            }
            return;
        }

        if (generation != _navigationGeneration || !ReferenceEquals(Browser, browser) || browser.IsDisposed)
        {
            escapeLocation.Dispose();
            return;
        }

        try
        {
            browser.Navigate(escapeLocation);
        }
        catch (Exception)
        {
            if (generation == _navigationGeneration)
            {
                _isNavigating = false;
                ClearPaneRebuild();
            }
        }
    }

    private void CaptureHistoryBeforePaneRebuild(ShellObject target, string escapePath)
    {
        if (Browser is not { } browser ||
            NavigationLogLocationsField?.GetValue(browser.NavigationLog) is not List<ShellObject> locations)
        {
            AppStorage.Log("Pane rebuild history capture skipped: navigation log fields unavailable.");
            _paneRebuildTarget = target;
            _paneRebuildEscapePath = escapePath;
            _paneRebuildTargetPath = target.ParsingName;
            _paneRebuildReturnStarted = false;
            return;
        }

        _paneRebuildTarget = target;
        _historyBeforePaneRebuild = new List<ShellObject>(locations);
        _historyIndexBeforePaneRebuild = browser.NavigationLog.CurrentLocationIndex;
        _paneRebuildEscapePath = escapePath;
        _paneRebuildTargetPath = target.ParsingName;
        _paneRebuildReturnStarted = false;
    }

    private void ContinuePaneRebuild(ShellObject? newLocation)
    {
        if (_paneRebuildTarget is not { } target || _paneRebuildTargetPath is null) return;
        if (Browser is not { } browser)
        {
            ClearPaneRebuild();
            return;
        }

        var parsingName = newLocation?.ParsingName;
        if (!_paneRebuildReturnStarted)
        {
            if (!string.Equals(parsingName, _paneRebuildEscapePath, StringComparison.OrdinalIgnoreCase))
            {
                ClearPaneRebuild();
                return;
            }

            // The first navigation must finish before the second one is issued;
            // back-to-back Navigate calls are dropped by the shell control.
            _paneRebuildReturnStarted = true;
            browser.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (browser.IsDisposed) return;
                    _isNavigating = true;
                    browser.Navigate(target);
                }
                catch (Exception)
                {
                    _isNavigating = false;
                    ClearPaneRebuild();
                }
            }));
            return;
        }

        if (string.Equals(parsingName, _paneRebuildTargetPath, StringComparison.OrdinalIgnoreCase))
        {
            if (NavigationLogLocationsField?.GetValue(browser.NavigationLog) is List<ShellObject> locations &&
                _historyBeforePaneRebuild is { } originalHistory)
            {
                locations.Clear();
                locations.AddRange(originalHistory);
                NavigationLogCurrentIndexField?.SetValue(
                    browser.NavigationLog,
                    _historyIndexBeforePaneRebuild);
            }
            else
            {
                AppStorage.Log("Pane rebuild history restore failed: navigation log fields unavailable.");
            }
            TryRestorePendingViewState();
            if (Host is { } host && IsActive)
            {
                host.Visibility = System.Windows.Visibility.Visible;
            }
        }
        ClearPaneRebuild();
    }

    private void ClearPaneRebuild()
    {
        _paneRebuildTarget = null;
        _historyBeforePaneRebuild = null;
        _paneRebuildEscapePath = null;
        _paneRebuildTargetPath = null;
        _paneRebuildReturnStarted = false;
    }

    private static string EscapeLocation(string current)
    {
        var candidates = new[]
        {
            ThisPc,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        return candidates.FirstOrDefault(candidate =>
                   !string.IsNullOrWhiteSpace(candidate) &&
                   !string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase))
               ?? ThisPc;
    }

    public void SetViewMode(ExplorerBrowserViewMode mode, int? thumbnailSize = null)
    {
        // 禁用缩略图视图时把所有入口（菜单/记忆恢复/快捷键）统一收口到详细信息，
        // 不依赖各个调用点各自判断。
        if (AppSettings.Current.DisableThumbnailViews
            && mode is ExplorerBrowserViewMode.Thumbnail or ExplorerBrowserViewMode.ThumbStrip)
        {
            mode = ExplorerBrowserViewMode.Details;
            thumbnailSize = null;
        }
        _requestedViewMode = mode;
        _requestedThumbnailSize = thumbnailSize;
        if (Browser is { IsHandleCreated: true })
        {
            ApplyViewMode();
            // 切视图模式会让 DirectUI 重建子窗口，新窗口同样需要补上子类化，
            // 否则 Ctrl+滚轮 / Alt+Left 在新窗口上会漏。
            InstallShellSubclassTree();
        }
        ViewModeChanged?.Invoke(mode, thumbnailSize);
    }

    /// <summary>
    /// 没有该文件夹的记忆时清掉强制模式，让 shell 用它自己的文件夹模板。
    /// 否则用户在某处选过一次视图后，之后每个文件夹都会被强制成同一模式。
    /// </summary>
    public void ClearForcedViewMode()
    {
        _requestedViewMode = ExplorerBrowserViewMode.Auto;
        _requestedThumbnailSize = null;
    }

    private void ApplyViewMode()
    {
        if (Browser is not { IsHandleCreated: true } browser) return;
        // Auto lets each folder use its own saved template; forcing a mode on
        // every navigation would override the user's per-folder view.
        if (_requestedViewMode == ExplorerBrowserViewMode.Auto) return;
        if (_requestedThumbnailSize is { } size)
        {
            browser.ContentOptions.ThumbnailSize = size;
        }
        browser.ContentOptions.ViewMode = _requestedViewMode;
    }

    // ---------- native input bridge ----------

    private const uint WmNcDestroy = 0x0082;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private const uint WmLeftButtonDblClk = 0x0203;
    private const uint WmRightButtonDown = 0x0204;
    private const uint WmMiddleButtonDown = 0x0207;
    private const int SmCxDoubleClk = 36;
    private const int SmCyDoubleClk = 37;
    // 按下与抬起的位移超过这个像素数就当作拖拽（框选），不算一次点击。
    private const int ClickSlop = 4;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmKeyDown = 0x0100;
    private const uint WmSetFocus = 0x0007;
    private const int VkControl = 0x11;
    private const int VkLeft = 0x25;
    private const int VkRight = 0x27;
    private const int VkShift = 0x10;
    private const int VkF5 = 0x74;

    // Ctrl shortcuts the window owns. The shell has its own bindings on most
    // of these (Ctrl+F search, Ctrl+L address bar, Ctrl+H history, Ctrl+W
    // close window), so the subclass swallows the key and lets the window act
    // instead. Everything else -- Ctrl+A/C/V/X/Z, Ctrl+Shift+N -- must reach
    // the shell untouched or file operations break.
    /// <summary>
    /// 由 MainWindow 注入：查当前绑定表判断 shell 视图里的按键是否属于窗口快捷键。
    /// 未注入时用默认白名单（BrowserTab 单独构造 / 单测场景）。
    /// </summary>
    private Func<int, bool, bool>? _isWindowShortcut;

    public void SetShortcutResolver(Func<int, bool, bool> resolver)
        => _isWindowShortcut = resolver;

    private static bool DefaultWindowShortcut(int vk, bool shift)
        => ShellShortcutRouting.IsWindowShortcut(vk, shift);

    // Keyboard and wheel messages go to the deepest shell window, not to the
    // ExplorerBrowser HWND itself, so every descendant needs the subclass.
    // The callback is static, hence the HWND -> tab map; it is cleared when
    // the browser handle is destroyed.
    private static readonly Dictionary<IntPtr, BrowserTab> ShellSubclassOwners = new();
    private readonly HashSet<IntPtr> _shellSubclassed = new();

    // 真实双击检测状态。DirectUIHWND 的窗口类没置 CS_DBLCLKS，系统不会
    // 生成 WM_LBUTTONDBLCLK，只能在 DOWN/UP 里自己配对：记录上一次完整
    // 点击的位置与时刻，下一次按下落在系统双击阈值内就算第二击。
    private uint _lastClickTicks;
    private IntPtr _lastClickHwnd;
    private int _lastClickX;
    private int _lastClickY;
    private IntPtr _pressedHwnd;
    private int _pressedX;
    private int _pressedY;
    private bool _pressedOnList;
    private bool _secondPress;

    private void InstallShellSubclassTree()
    {
        if (Browser is not { IsHandleCreated: true } browser) return;
        InstallShellSubclass(browser.Handle);
        _ = EnumChildWindows(browser.Handle, (hwnd, _) =>
        {
            InstallShellSubclass(hwnd);
            return true;
        }, IntPtr.Zero);
    }

    private void InstallShellSubclass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_shellSubclassed.Add(hwnd)) return;
        ShellSubclassOwners[hwnd] = this;
        SetWindowSubclass(hwnd, ShellSubclassProcRef, UIntPtr.Zero, IntPtr.Zero);
    }

    // ---------- shell 宿主窗口的 1px 边框 ----------

    // Windows API Code Pack 在创建 shell 宿主窗口（ExplorerBrowserControl）时带
    // WS_BORDER，系统用窗口边框色在视图四周画一圈 1px 深色边。单栏时它贴着窗口
    // 边缘不显眼；双栏时两块视图的这条边正好夹住中间的分割缝，看上去就是"两条线
    // 夹一条缝"。去掉后视图铺到容器边缘，分割位置只剩我们自己画的那一条线。
    private const string ShellHostWindowClass = "ExplorerBrowserControl";
    private const int GwlStyle = -16;
    private const uint WmSize = 0x0005;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    /// <summary>WS_BORDER：非客户区边框，shell 视图那 1px 深色边就是它。</summary>
    public const int WsBorder = 0x00800000;

    /// <summary>去掉边框后的窗口样式；纯函数，位运算由单测覆盖。</summary>
    public static int RemoveBorderStyle(int style) => style & ~WsBorder;

    private IntPtr _shellHostWithoutBorder;

    /// <summary>
    /// 摘掉 shell 宿主窗口的 WS_BORDER。宿主 HWND 只在浏览器句柄重建时变化，
    /// 所以记住处理过的那一个，重复调用直接返回（每次导航后都会走到这里）。
    /// </summary>
    private void RemoveShellHostBorder()
    {
        if (Browser is not { IsHandleCreated: true } browser) return;
        _ = EnumChildWindows(browser.Handle, (hwnd, _unused) =>
        {
            if (hwnd == _shellHostWithoutBorder) return false;
            Span<char> buffer = stackalloc char[32];
            var length = GetClassName(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
            if (length <= 0 || new string(buffer[..length]) != ShellHostWindowClass) return true;

            var style = GetWindowLong(hwnd, GwlStyle);
            if ((style & WsBorder) != 0)
            {
                _ = SetWindowLong(hwnd, GwlStyle, RemoveBorderStyle(style));
                // 客户区变大而外层窗口尺寸没变，收不到 WM_SIZE：补一次框重算，
                // 再手动发一条 WM_SIZE，让宿主把里面的 shell 视图按新客户区铺满，
                // 否则四周会留 1px 空圈。
                _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
                if (GetClientRect(hwnd, out var client))
                {
                    var packed = (IntPtr)((client.Bottom << 16) | (client.Right & 0xFFFF));
                    _ = SendMessage(hwnd, WmSize, IntPtr.Zero, packed);
                }
            }
            _shellHostWithoutBorder = hwnd;
            return false; // 每个浏览器只有一格宿主窗口
        }, IntPtr.Zero);
    }

    /// <summary>
    /// 把键盘焦点还给当前标签的 shell 视图。真正接收文件键盘输入的是
    /// SHELLDLL_DefView 之下的内层 DirectUIHWND；外层 DirectUIHWND 是浏览器
    /// 框架，聚焦它时 Ctrl+C/V 会被吞掉，所以用 ShellFocusTarget 挑内层。
    /// 找不到内层时退回外层，再没有退回宿主 HWND。WPF 工具栏按钮被点过后
    /// 必须走这里归还焦点，否则 Ctrl+C/X/V 在视图里全部失效。
    /// </summary>
    public void FocusShellView()
    {
        // 先失效缓存：视图不可用时调用方（按键转发）必须放弃，不能对旧
        // HWND 补发消息。
        LastFocusedShellHandle = IntPtr.Zero;
        if (Browser is not { IsHandleCreated: true } browser || !HasCompletedNavigation) return;
        var windows = new List<ShellFocusTarget.Window>();
        _ = EnumChildWindows(browser.Handle, (hwnd, _) =>
        {
            Span<char> buffer = stackalloc char[32];
            var len = GetClassName(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
            if (len > 0)
            {
                windows.Add(new ShellFocusTarget.Window(
                    hwnd, new string(buffer[..len]), GetParent(hwnd)));
            }
            return true; // 必须完整遍历：外层 DirectUIHWND 先被枚举到，内层在后面
        }, IntPtr.Zero);
        var target = ShellFocusTarget.Choose(windows);
        if (target == IntPtr.Zero) target = browser.Handle;
        LastFocusedShellHandle = target;
        _ = SetFocus(target);
    }

    /// <summary>
    /// 最近一次 FocusShellView 聚焦的 HWND；窗口侧的按键转发用它补发模拟
    /// 按键。视图不可用时为 Zero，调用方必须据此放弃转发。
    /// </summary>
    public IntPtr LastFocusedShellHandle { get; private set; }

    private void ReleaseShellSubclasses()
    {
        foreach (var hwnd in _shellSubclassed)
        {
            _ = RemoveWindowSubclass(hwnd, ShellSubclassProcRef, UIntPtr.Zero);
            ShellSubclassOwners.Remove(hwnd);
        }
        _shellSubclassed.Clear();
    }

    private static IntPtr ShellSubclassProc(
        IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WmNcDestroy)
        {
            // DirectUI 每次导航都会销毁旧子窗口；即时摘除子类化并清理映射，
            // 防止长会话累积死 HWND，也避免 Windows 复用句柄时错路由到旧标签。
            _ = RemoveWindowSubclass(hwnd, ShellSubclassProcRef, id);
            if (ShellSubclassOwners.Remove(hwnd, out var owner))
            {
                owner._shellSubclassed.Remove(hwnd);
            }
            return DefSubclassProc(hwnd, msg, wParam, lParam);
        }

        if (!ShellSubclassOwners.TryGetValue(hwnd, out var tab))
        {
            return DefSubclassProc(hwnd, msg, wParam, lParam);
        }

        // 文件列表空白处双击：DirectUIHWND 的窗口类没有 CS_DBLCLKS（实测
        // style=0x4000），真实鼠标双击送来的仍是 WM_LBUTTONDOWN，收不到
        // WM_LBUTTONDBLCLK，所以在这里配对两次按下自行判定。判定本身不进
        // 消息流：MSAA 命中测试和弹 Popup 都投递到 Dispatcher 再做。
        if (msg is WmLeftButtonDown or WmLeftButtonUp or WmRightButtonDown or WmMiddleButtonDown)
        {
            if (msg != WmLeftButtonUp)
            {
                // 按下就通知（不等抬起），菜单在鼠标按下的瞬间收起。
                tab.ShellPointerPressed?.Invoke(tab, EventArgs.Empty);
            }
            tab.TrackMouseClick(hwnd, msg, lParam);
        }

        // 焦点进入本标签 shell 视图的信号。只发事件不吞消息：
        // DefSubclassProc 必须继续处理，焦点机制本身不能被打断。
        if (msg == WmSetFocus)
        {
            tab.ShellFocusEntered?.Invoke(tab, EventArgs.Empty);
        }

        // 少数窗口类置了 CS_DBLCLKS 时会直接发 DBLCLK，保留这条路径兜底。
        if (msg == WmLeftButtonDblClk && IsFileListWindowHandle(hwnd))
        {
            var packed = lParam.ToInt64();
            var clientX = unchecked((short)(packed & 0xFFFF));
            var clientY = unchecked((short)((packed >> 16) & 0xFFFF));
            tab.QueueBlankAreaDoubleClick(hwnd, clientX, clientY);
        }

        if (msg == WmMouseWheel && (GetKeyState(VkControl) & 0x8000) != 0
            && AppSettings.Current.EnableWheelViewSwitch)
        {
            var delta = unchecked((short)((long)wParam >> 16));
            tab.StepViewByWheel(delta > 0 ? 1 : -1);
            // Swallow the message so the shell does not scroll as well.
            return IntPtr.Zero;
        }

        var isRepeat = (lParam.ToInt64() & (1L << 30)) != 0;
        var ctrlHeld = (GetKeyState(VkControl) & 0x8000) != 0;

        // Alt+方向键在 shell 视图里是系统键；bit 29 区分按住 Alt 的变体。
        // 上报原始虚拟键与修饰键，由窗口按可配置映射决定是前进后退还是切标签。
        if (msg == WmSysKeyDown && (lParam.ToInt64() & (1L << 29)) != 0)
        {
            var vk = wParam.ToInt64();
            if (vk is VkLeft or VkRight)
            {
                if (!isRepeat)
                {
                    var modifiers = ModifierKeys.Alt;
                    if (ctrlHeld) modifiers |= ModifierKeys.Control;
                    if ((GetKeyState(VkShift) & 0x8000) != 0) modifiers |= ModifierKeys.Shift;
                    tab.ShortcutRequested?.Invoke((int)vk, modifiers);
                }
                return IntPtr.Zero;
            }
        }

        // Ctrl + 方向键到达 shell 视图时是普通 WM_KEYDOWN（不是系统键）。
        // 同样转发给窗口，让默认 Ctrl+Left/Right 切标签生效。
        if (msg == WmKeyDown && ctrlHeld)
        {
            var vk = wParam.ToInt64();
            if (vk is VkLeft or VkRight)
            {
                if (!isRepeat)
                {
                    var modifiers = ModifierKeys.Control;
                    if ((GetKeyState(VkShift) & 0x8000) != 0) modifiers |= ModifierKeys.Shift;
                    tab.ShortcutRequested?.Invoke((int)vk, modifiers);
                }
                return IntPtr.Zero;
            }
        }

        // Ctrl shortcuts never reach the main window while the shell owns the
        // keyboard, so the window's PreviewKeyDown handler would never fire.
        // Report the key and swallow it, otherwise the shell runs its own
        // binding for the same chord as well.
        if (msg == WmKeyDown && ctrlHeld)
        {
            var vk = (int)wParam.ToInt64();
            var shift = (GetKeyState(VkShift) & 0x8000) != 0;
            if ((tab._isWindowShortcut ?? DefaultWindowShortcut)(vk, shift))
            {
                if (!isRepeat)
                {
                    // 不能在自己的子类过程里同步执行：Ctrl+W 会 Dispose 当前
                    // 标签（含本 HWND 的子类化/销毁），在消息处理中途拆掉
                    // 正在执行的窗口不安全，也可能让焦点无处可去。
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher is not null)
                    {
                        dispatcher.BeginInvoke(new Action(() =>
                            tab.ShellShortcutRequested?.Invoke(vk, shift)));
                    }
                    else
                    {
                        tab.ShellShortcutRequested?.Invoke(vk, shift);
                    }
                }
                return IntPtr.Zero;
            }
        }

        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// DOWN/UP 配对判定双击：只有「按下与抬起几乎在同一点」才算一次点击，
    /// 避免框选拖拽的抬起被当成点击；第二击的 DOWN 落在系统双击时间与
    /// 距离阈值内才触发。触发点用第二击按下的位置，也就是用户双击处。
    /// </summary>
    private void TrackMouseClick(IntPtr hwnd, uint msg, IntPtr lParam)
    {
        var packed = lParam.ToInt64();
        var x = unchecked((short)(packed & 0xFFFF));
        var y = unchecked((short)((packed >> 16) & 0xFFFF));

        if (msg != WmLeftButtonDown)
        {
            if (msg != WmLeftButtonUp)
            {
                // 右键/中键按下打断连击，避免「左-右-左」被当成双击。
                _secondPress = false;
                _lastClickTicks = 0;
                return;
            }

            var isClick = Math.Abs(x - _pressedX) <= ClickSlop
                && Math.Abs(y - _pressedY) <= ClickSlop;
            if (_secondPress && isClick && hwnd == _pressedHwnd && _pressedOnList)
            {
                var hwndAtPress = _pressedHwnd;
                var pressX = _pressedX;
                var pressY = _pressedY;
                _secondPress = false;
                _lastClickTicks = 0;
                QueueBlankAreaDoubleClick(hwndAtPress, pressX, pressY);
                return;
            }

            // 第二击落在别处或拖动过：按普通点击重新计时（拖动则清空）。
            _lastClickTicks = isClick ? (uint)Environment.TickCount : 0;
            _lastClickHwnd = _pressedHwnd;
            _lastClickX = _pressedX;
            _lastClickY = _pressedY;
            _secondPress = false;
            return;
        }

        _pressedHwnd = hwnd;
        _pressedX = x;
        _pressedY = y;
        _pressedOnList = IsFileListWindowHandle(hwnd);
        _secondPress = _pressedOnList
            && _lastClickTicks != 0
            && hwnd == _lastClickHwnd
            && FavoriteMenuLogic.IsDoubleClickSecondPress(
                _lastClickTicks,
                (uint)Environment.TickCount,
                GetDoubleClickTime(),
                _lastClickX,
                _lastClickY,
                x,
                y,
                GetSystemMetrics(SmCxDoubleClk),
                GetSystemMetrics(SmCyDoubleClk));
        if (_secondPress)
        {
            // 触发后立刻清空，避免第三次按下又和这次配成一对。
            _lastClickTicks = 0;
        }
    }

    private void QueueBlankAreaDoubleClick(IntPtr hwnd, int clientX, int clientY)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null)
        {
            // Background 优先级：让随后的 WM_LBUTTONUP 先被 shell 处理完，
            // 再打开会捕获鼠标的 Popup，避免 shell 收不到鼠标抬起。
            dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => HandleBlankAreaDoubleClick(hwnd, clientX, clientY)));
        }
        else
        {
            HandleBlankAreaDoubleClick(hwnd, clientX, clientY);
        }
    }

    private void HandleBlankAreaDoubleClick(IntPtr hwnd, int clientX, int clientY)
    {
        if (Browser is not { IsDisposed: false } || !IsFileListWindowHandle(hwnd)) return;
        if (!ShellPointHitTest.TryIsBlankArea(hwnd, clientX, clientY, out var isBlank) || !isBlank)
        {
            return;
        }
        BlankAreaDoubleClicked?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsFileListWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var chain = new List<ShellFocusTarget.Window>(8);
        var current = hwnd;
        for (var depth = 0; depth < 32 && current != IntPtr.Zero; depth++)
        {
            Span<char> buffer = stackalloc char[64];
            var length = GetClassName(current, ref MemoryMarshal.GetReference(buffer), buffer.Length);
            var className = length > 0 ? new string(buffer[..length]) : string.Empty;
            var parent = GetParent(current);
            chain.Add(new ShellFocusTarget.Window(current, className, parent));
            current = parent;
        }
        return FavoriteMenuLogic.IsFileListWindow(chain);
    }

    private void StepViewByWheel(int direction)
    {
        if (!AppSettings.Current.EnableWheelViewSwitch) return;
        if (Browser is not { IsHandleCreated: true } browser || browser.IsDisposed) return;
        try
        {
            var ladder = PerformanceSettingsLogic.BuildWheelViewLadder(
                allowThumbnails: !AppSettings.Current.DisableThumbnailViews);
            var index = Math.Min(CurrentWheelLadderIndex(), ladder.Count - 1);
            var next = Math.Clamp(index + direction, 0, ladder.Count - 1);
            if (next == index) return;
            var (mode, size) = ladder[next];
            SetViewMode(mode, size);
        }
        catch (COMException)
        {
            // The shell can be between views mid-navigation; skip this tick.
        }
    }

    private int CurrentWheelLadderIndex()
    {
        ExplorerBrowserViewMode mode;
        var thumbnailSize = 0;
        if (Browser is not { } browser) return 1;
        try
        {
            mode = browser.ContentOptions.ViewMode;
            thumbnailSize = browser.ContentOptions.ThumbnailSize;
        }
        catch (COMException)
        {
            return 1;
        }

        return mode switch
        {
            ExplorerBrowserViewMode.Details => 0,
            ExplorerBrowserViewMode.List => 1,
            ExplorerBrowserViewMode.SmallIcon => 2,
            ExplorerBrowserViewMode.Icon => 3,
            ExplorerBrowserViewMode.Thumbnail or ExplorerBrowserViewMode.ThumbStrip =>
                thumbnailSize >= 160 ? 5 : 4,
            // Tile and Content sit outside the ladder; the nearest stop keeps
            // the next tick moving in the expected direction.
            ExplorerBrowserViewMode.Tile => 3,
            ExplorerBrowserViewMode.Content => 1,
            _ => 2,
        };
    }

    private delegate IntPtr SubclassProcDelegate(
        IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

    private delegate bool EnumChildProcDelegate(IntPtr hwnd, IntPtr lParam);

    // Keep the delegate alive: SetWindowSubclass stores the raw function
    // pointer for the lifetime of the HWND.
    private static readonly SubclassProcDelegate ShellSubclassProcRef = ShellSubclassProc;

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hwnd, SubclassProcDelegate pfnSubclass, UIntPtr id, IntPtr refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hwnd, SubclassProcDelegate pfnSubclass, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(
        IntPtr parent, EnumChildProcDelegate callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, ref char className, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out ClientRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
