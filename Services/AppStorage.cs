using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json;

namespace FileTabs;

public sealed class Bookmark : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isCurrent;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>运行时状态：当前标签正停在这个书签指向的目录。</summary>
    [JsonIgnore]
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsCurrent)));
        }
    }

    public string Name { get; set; } = "";
    public string Path { get; set; } = "";

    // Older bookmarks have no IsFolder field and do not break deserialization:
    // the initializer supplies the default. A missing target still renders as
    // a folder, matching 360's yellow folder glyph.
    public bool IsFolder { get; set; } = true;
}

public sealed class SessionData
{
    // JSON 里的显式 null（"Tabs": null）会绕过属性初始化器直接赋 null；
    // 读入后各处按非空列表使用，所以在 setter 里统一兜底成空列表。
    private List<string> _tabs = new();
    private List<string> _recentlyClosed = new();
    private List<bool> _pinned = new();
    private List<string> _titles = new();

    public List<string> Tabs { get => _tabs; set => _tabs = value ?? new(); }
    public int ActiveIndex { get; set; }
    public List<string> RecentlyClosed { get => _recentlyClosed; set => _recentlyClosed = value ?? new(); }
    // Parallel to Tabs; kept separate so older session files still load.
    public List<bool> Pinned { get => _pinned; set => _pinned = value ?? new(); }
    // Parallel to Tabs. Lazy-restored tabs need a title before their shell
    // view exists; older files have no titles and fall back to the path name.
    public List<string> Titles { get => _titles; set => _titles = value ?? new(); }
    // 未知字段往返：更新的版本（或外部工具）写进来的字段不在这里显式
    // 建模，但保存时必须原样写回。object 用 string → JsonElement 保存，
    // AppStorageJsonContext 源生成器直接支持 JsonExtensionData。
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class Workspace
{
    private List<string> _tabs = new();

    public string Name { get; set; } = "";
    public List<string> Tabs { get => _tabs; set => _tabs = value ?? new(); }
    public int ActiveIndex { get; set; }
    public DateTime LastUsedAt { get; set; }
}

public sealed class RecentLocation
{
    public string Path { get; set; } = "";
    public DateTime VisitedAt { get; set; }
    /// <summary>访问次数。旧版 history.json 没有这个字段，读取时按 1 次算。</summary>
    public int VisitCount { get; set; } = 1;
}

/// <summary>
/// 按文件夹记住的视图选择。Tag 与视图菜单的 MenuItem.Tag 同一套字符串
/// （Details / List / LargeIcon…），避免把 shell 枚举写进 settings.json。
/// </summary>
public sealed class FolderViewEntry
{
    public string Path { get; set; } = "";
    public string Tag { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>一次批量重命名中成功执行的一项，用于撤销。</summary>
public sealed class RenameHistoryItem
{
    public string OldPath { get; set; } = "";
    public string NewPath { get; set; } = "";
}

/// <summary>
/// 只保留最近一次批量重命名。撤销后即删除，避免旧记录在文件已经
/// 被移动或再次改名后误操作。
/// </summary>
public sealed class RenameHistory
{
    private List<RenameHistoryItem> _items = new();

    public DateTime At { get; set; }
    public List<RenameHistoryItem> Items { get => _items; set => _items = value ?? new(); }
}

/// <summary>
/// 单个 Window 类扩展记住的最近尺寸。键为扩展 Id，只在用户主动
/// 调整后写入；超出工作区的尺寸由宿主夹取。
/// </summary>
public sealed class ExtensionWindowSize
{
    public double Width { get; set; }
    public double Height { get; set; }
}

/// <summary>
/// settings.json 里的 Extensions 节点。Enabled 中未出现的 Id 一律视为
/// false；快速传输自 v2 起默认开启，其余扩展保持默认关闭。
/// 用字典而不是多个 bool，新增扩展时不需要改类定义。
/// </summary>
public sealed class ExtensionSettings
{
    internal const int FastTransferDefaultVersion = 2;

    private Dictionary<string, bool> _enabled = new(StringComparer.Ordinal)
    {
        [FastTransferLogic.ExtensionId] = true,
    };
    private Dictionary<string, int> _order = new(StringComparer.Ordinal);
    private Dictionary<string, ExtensionWindowSize> _windowSizes = new(StringComparer.Ordinal);

    public int Version { get; set; } = FastTransferDefaultVersion;

    public Dictionary<string, bool> Enabled { get => _enabled; set => _enabled = value ?? new(StringComparer.Ordinal); }

    public Dictionary<string, int> Order { get => _order; set => _order = value ?? new(StringComparer.Ordinal); }

    public Dictionary<string, ExtensionWindowSize> WindowSizes { get => _windowSizes; set => _windowSizes = value ?? new(StringComparer.Ordinal); }

    private List<string> _unpinned = new();
    private Dictionary<string, string> _options = new(StringComparer.Ordinal);

    /// <summary>已启用但不固定到工具栏的扩展。缺省为空，旧配置里启用的扩展照旧显示。</summary>
    public List<string> Unpinned { get => _unpinned; set => _unpinned = value ?? new(); }

    /// <summary>各扩展上次使用的选项，键形如 "batch-rename.mode"。</summary>
    public Dictionary<string, string> Options { get => _options; set => _options = value ?? new(StringComparer.Ordinal); }
}

/// <summary>
/// App-wide user settings. Current is a lazy singleton: loaded once on first
/// access, then treated as the authoritative in-memory state for the process.
/// Persisted explicitly via AppStorage.SaveSettings.
/// </summary>
public sealed class AppSettings
{
    public static AppSettings Current { get; } = Load();

    public string NewTabPath { get; set; } = BrowserTab.ThisPc;

    // Interface options persisted with the rest of the settings.
    public bool ShowBookmarkBar { get; set; } = true;

    public bool ShowNativeSidebar { get; set; } = true;

    public bool ShowNativeCommandBar { get; set; }

    public string Theme { get; set; } = nameof(AppTheme.FollowSystem);

    public bool SearchSortByName { get; set; }

    /// <summary>
    /// "以后不再提示安装 Everything"：勾选后本地扫描引导条不再出现。
    /// 旧 settings.json 没有这个字段，读入即默认 false，不影响 v1 兼容。
    /// </summary>
    public bool DismissEverythingHint { get; set; }

    /// <summary>启动后静默检查更新（每 24 小时一次）。</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>最近一次成功检查更新的 UTC 时间；空 = 从未检查过。</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>用户点了「跳过此版本」的版本号（如 "2.1.0"）；空 = 没跳过。</summary>
    public string? SkippedUpdateVersion { get; set; }

    public bool ShowPreviewPane { get; set; }

    public bool ShowDetailsPane { get; set; } = true;

    /// <summary>
    /// 双栏两栏都在显示时临时隐藏书签栏。只影响双栏期间的可见性，不改
    /// <see cref="ShowBookmarkBar"/> 本身，退出双栏后按它恢复。旧
    /// settings.json 没有这个字段，读入默认 true（保持原有行为）。
    /// </summary>
    public bool HideBookmarkBarInDualPane { get; set; } = true;

    /// <summary>
    /// 文件列表空白处双击弹出收藏夹菜单。默认开启；旧 settings.json 没有
    /// 这个字段，读入时保留初始化值（开启），不改变既有行为。
    /// </summary>
    public bool EnableFavoritesMenu { get; set; } = true;

    /// <summary>不弹书签面板时，空白处双击改为返回上一级。</summary>
    public bool BlankDoubleClickGoesUp { get; set; }

    // ---------- 低端电脑 / 性能（设置页「低端电脑 / 性能」分组） ----------
    // 所有字段默认取普通模式的值；旧 settings.json 没有这些字段时反序列化
    // 落到属性初始化器，不改变既有行为。一键预设与恢复默认的清单见
    // PerformanceSettingsLogic.ApplyLowEndPreset / ApplyDefaults。

    /// <summary>Default / LowEnd；低端电脑模式总开关的持久化值。</summary>
    public string PerformanceProfile { get; set; } = PerformanceSettingsLogic.ProfileDefault;

    /// <summary>选中文件夹时是否自动递归统计大小（机械盘上大目录扫描很重）。</summary>
    public bool AutoFolderSize { get; set; } = true;

    /// <summary>同时保留原生 shell 视图的标签上限（最近使用的 N 个）。</summary>
    public int MaxLiveViews { get; set; } = PerformanceSettingsLogic.DefaultMaxLiveViews;

    /// <summary>后台标签离开激活多久后被休眠（秒）。</summary>
    public int IdleThresholdSeconds { get; set; } = PerformanceSettingsLogic.DefaultIdleThresholdSeconds;

    /// <summary>禁用缩略图/大图标视图并强制详细信息视图。</summary>
    public bool DisableThumbnailViews { get; set; }

    /// <summary>指针悬停休眠标签时是否预取并重建其原生视图。</summary>
    public bool EnableHoverPrefetch { get; set; } = true;

    /// <summary>地址栏输入时是否扫描同级目录给出补全。</summary>
    public bool EnableAddressSuggestions { get; set; } = true;

    /// <summary>文件列表里 Ctrl+滚轮是否切换视图模式。</summary>
    public bool EnableWheelViewSwitch { get; set; } = true;

    /// <summary>禁用收藏夹菜单阴影、弹窗淡入动画与 DropPoint 计数动画。</summary>
    public bool DisableEffects { get; set; }

    /// <summary>弹窗改为不透明普通窗口（关闭 AllowsTransparency）。</summary>
    public bool DisableLayeredPopups { get; set; }

    /// <summary>启动时不探测 Everything，推迟到首次聚焦/打开搜索框再探测。</summary>
    public bool DeferEverythingProbe { get; set; }

    /// <summary>本地搜索兜底单次最多返回的命中数。</summary>
    public int LocalSearchMaxResults { get; set; } = PerformanceSettingsLogic.DefaultLocalSearchMaxResults;

    /// <summary>本地搜索兜底的最长扫描时间（毫秒）。</summary>
    public int LocalSearchTimeBudgetMs { get; set; } = PerformanceSettingsLogic.DefaultLocalSearchTimeBudgetMs;

    /// <summary>本地搜索兜底的进度回调最小间隔（毫秒）。</summary>
    public int LocalSearchProgressIntervalMs { get; set; } = PerformanceSettingsLogic.DefaultLocalSearchProgressIntervalMs;

    /// <summary>本地目录内存索引最多保留的条目数。超出后按 LRU 淘汰整棵根目录。</summary>
    public int LocalSearchIndexMaxEntries { get; set; } = 500_000;

    /// <summary>本地目录内存索引的大约字节上限（默认 64 MB）。</summary>
    public long LocalSearchIndexMaxBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>已索引根目录闲置多久后释放内存与监视句柄（分钟）。</summary>
    public int LocalSearchIndexIdleMinutes { get; set; } = 10;

    /// <summary>
    /// 导航完成后是否在 Background 补做第二遍壳层主题下发。首次下发永远是
    /// 深色模式的正确性要求，不受此开关影响。
    /// </summary>
    public bool ShellThemeOnNavigate { get; set; } = true;

    /// <summary>RdwUpdateNow（等待重绘完成）/ RdwInvalidate（异步重绘）。</summary>
    public string ShellRedrawMode { get; set; } = PerformanceSettingsLogic.ShellRedrawUpdateNow;

    /// <summary>
    /// 按文件夹记住的视图模式，最多 500 条（新的在前）。没有记录的文件夹
    /// 交回 shell 自己的文件夹模板，不强行套用上一次的选择。
    /// </summary>
    public List<FolderViewEntry> FolderViews
    {
        get => _folderViews;
        set => _folderViews = value ?? new();
    }
    private List<FolderViewEntry> _folderViews = new();

    /// <summary>
    /// 允许外部 AI 应用通过 MCP（<c>--mcp-stdio</c>）连接：只读状态查询 +
    /// 打开目录 / 白名单导航命令。默认关闭；旧 settings.json 缺该字段时为
    /// false。MCP 服务每次 tools/call 都重新读取此值，切换开关后立即生效。
    /// </summary>
    public bool EnableMcpServer { get; set; } = false;

    /// <summary>Turn on the Explorer takeover (phase 1: window hook only).</summary>
    public bool CaptureExplorer { get; set; }

    /// <summary>
    /// Phase 2 registry redirect: launch FileTabs.exe for double-clicked
    /// folders and drives. Only touches HKCU\Software\Classes; no admin
    /// rights needed and fully reversible.
    /// </summary>
    public bool RedirectFolders { get; set; }

    /// <summary>
    /// 扩展开关与排序。默认全空 = 6 个内置扩展全部关闭。
    /// </summary>
    public ExtensionSettings Extensions
    {
        get => _extensions;
        set => _extensions = value ?? new();
    }
    private ExtensionSettings _extensions = new();

    /// <summary>自由布局：各栏顺序与扩展图标位置。默认全空。</summary>
    public ChromeLayoutSettings Layout
    {
        get => _layout;
        set => _layout = value ?? new();
    }
    private ChromeLayoutSettings _layout = new();

    /// <summary>
    /// 旧版 DropPoint 顶层开关，仅为兼容老 settings.json 而保留（读写往返）。
    /// 新版一律以 <see cref="Extensions"/> 为准；升级时不自动迁移为开启。
    /// </summary>
    public bool DropPointEnabled { get; set; }

    /// <summary>该扩展是否启用（统一入口，避免各处各自读字典）。</summary>
    public bool IsExtensionEnabled(string id)
        => ExtensionSettingsLogic.IsEnabled(Extensions, id);

    /// <summary>
    /// 删除时优先尝试本地固定 NTFS 卷的快速回收站（直接 MoveFileExW 成
    /// $R + 写 $I）。任何检查不确定或失败都会静默回退 IFileOperation。
    /// 默认开启。
    /// </summary>
    public bool FastRecycleEnabled { get; set; } = true;

    /// <summary>Restore the previous tab session when the app starts.</summary>
    public bool RestoreLastSession { get; set; } = true;

    /// <summary>点主窗口关闭按钮时隐藏到托盘而不是退出。</summary>
    public bool CloseToTray { get; set; }

    /// <summary>Terminal used by the "open in terminal" action.</summary>
    public string Terminal { get; set; } = nameof(TerminalKind.WindowsTerminal);

    /// <summary>
    /// 可重新绑定的窗口级快捷键。字典键为 ShortcutAction 的字符串形式：
    /// System.Text.Json 对 Dictionary&lt;enum, T&gt; 的键序列化为枚举名，
    /// 用字符串键可避免枚举项重命名时旧 settings.json 整体反序列化失败。
    /// </summary>
    public Dictionary<string, ShortcutBinding> Shortcuts { get; set; } =
        ShortcutDescriber.Defaults.ToDictionary(
            pair => pair.Key.ToString(),
            pair => pair.Value.Clone());

    /// <summary>返回按键动作映射，缺失项自动回退默认值。</summary>
    public Dictionary<ShortcutAction, ShortcutBinding> GetShortcutBindings()
    {
        Dictionary<ShortcutAction, ShortcutBinding>? parsed = null;
        if (Shortcuts is not null)
        {
            parsed = new Dictionary<ShortcutAction, ShortcutBinding>();
            foreach (var (name, binding) in Shortcuts)
            {
                if (Enum.TryParse<ShortcutAction>(name, ignoreCase: true, out var action))
                {
                    parsed[action] = binding;
                }
            }
        }
        return ShortcutDescriber.Normalize(parsed);
    }

    public void SetShortcutBindings(IDictionary<ShortcutAction, ShortcutBinding> bindings)
    {
        Shortcuts = bindings.ToDictionary(
            pair => pair.Key.ToString(),
            pair => pair.Value.Clone());
    }

    // ---------- 双栏视图 ----------

    /// <summary>双栏视图开关：true 时启动即恢复副窗格。</summary>
    public bool ShowSecondPane { get; set; }

    /// <summary>副窗格上次浏览的目录；启动恢复用，不进标签会话。</summary>
    public string SecondPanePath { get; set; } = BrowserTab.ThisPc;

    /// <summary>
    /// 副窗格占内容区的宽度比例。两侧都要保住可交互的最小宽度，所以存盘
    /// 前必须经过 DualPaneLogic.ClampWidthRatio 夹取（0.2~0.8）。
    /// </summary>
    public double SecondPaneWidthRatio { get; set; } = 0.5;

    /// <summary>
    /// 双栏联动（同步浏览）开关：任一侧切换文件夹后另一侧跟随。
    /// 默认关闭，开启后由 DualPaneSyncLogic 的预期导航做防循环保护。
    /// </summary>
    public bool SyncSecondPane { get; set; }

    /// <summary>
    /// Last normal window placement. NaN until the user has moved or resized
    /// the window, so the first run keeps the XAML default centered position.
    /// </summary>
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1000;
    public double WindowHeight { get; set; } = 640;
    public bool WindowMaximized { get; set; }

    /// <summary>
    /// 未知字段往返保留：旧版本读到的 settings.json 里可能有更新的版本
    /// 写入的字段。显式属性之外的键统一收在这里，保存时原样写回，
    /// 不会因为降级/换安装方式把用户设置悄悄丢掉。
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    private static AppSettings Load()
    {
        var settings = AppStorage.LoadSettings();
        return settings ?? new AppSettings();
    }

    /// <summary>旧版设置没有快速传输开关时迁移为默认开启；之后用户可显式关闭。</summary>
    internal static void EnsureFastTransferDefault(ExtensionSettings settings)
    {
        if (settings.Version >= ExtensionSettings.FastTransferDefaultVersion) return;
        if (!settings.Enabled.ContainsKey(FastTransferLogic.ExtensionId))
        {
            settings.Enabled[FastTransferLogic.ExtensionId] = true;
        }
        settings.Version = ExtensionSettings.FastTransferDefaultVersion;
    }
}

/// <summary>窗口位置哨兵判定：NaN 是"尚未保存"，旧版本还曾把 NaN 写成 (0,0)。</summary>
public static class WindowPlacementLogic
{
    public static bool HasSavedPosition(double left, double top)
        => double.IsFinite(left) && double.IsFinite(top) && (left != 0 || top != 0);
}

/// <summary>
/// 双栏视图的纯判定逻辑。抽成静态函数是为了让宽度夹取与焦点窗格选择
/// 能脱离 WPF 窗口直接做单元测试（MainWindow 在测试进程里无法实例化）。
/// </summary>
public static class DualPaneLogic
{
    public const double MinPaneWidthRatio = 0.2;
    public const double MaxPaneWidthRatio = 0.8;
    public const double DefaultPaneWidthRatio = 0.5;

    /// <summary>
    /// 副窗格宽度比例夹取：非法值（NaN/无穷）回退默认值，越界值夹到上下限。
    /// splitter 拖动落点与启动恢复共用这一条规则，保证 settings.json 里
    /// 永远不会写入两侧窄到不可用的比例。
    /// </summary>
    public static double ClampWidthRatio(double value)
    {
        if (!double.IsFinite(value)) return DefaultPaneWidthRatio;
        if (value < MinPaneWidthRatio) return MinPaneWidthRatio;
        if (value > MaxPaneWidthRatio) return MaxPaneWidthRatio;
        return value;
    }

    /// <summary>
    /// 焦点窗格判定：副窗格的 shell 视图持有键盘焦点（WM_SETFOCUS 信号）
    /// 时文件操作作用于副窗格，否则仍锚定当前激活标签。副窗格不存在或
    /// 未持焦点时永远返回主窗格，与单栏行为完全一致。
    /// </summary>
    public static BrowserTab? ResolveFocusedTab(
        bool secondaryHasFocus, BrowserTab? active, BrowserTab? secondary)
        => secondaryHasFocus && secondary is { } pane ? pane : active;
}

public enum TerminalKind
{
    WindowsTerminal,
    PowerShell,
    CommandPrompt,
    Warp,
    Herdr,
}

/// <summary>
/// Owns all app data under %APPDATA%\FileTabs: bookmarks and session.
/// User-edited files are pretty-printed with CJK left unescaped; the two
/// machine files (session.json, history.json) are compact because they are
/// rewritten on navigation and never read by hand.
/// Writes are atomic: save to a temp file, flush to disk, then rename over
/// the target so a crash cannot leave a half-written JSON behind. Every
/// replacement also keeps the previous version as &lt;file&gt;.bak, and loading
/// falls back to that copy if the primary is missing or corrupt.
/// Failures are logged to app.log instead of interrupting the caller.
/// </summary>
[JsonSourceGenerationOptions(
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ExtensionSettings))]
[JsonSerializable(typeof(ChromeLayoutSettings))]
[JsonSerializable(typeof(SessionData))]
[JsonSerializable(typeof(List<Bookmark>))]
[JsonSerializable(typeof(IEnumerable<Bookmark>))]
[JsonSerializable(typeof(List<Workspace>))]
[JsonSerializable(typeof(IEnumerable<Workspace>))]
[JsonSerializable(typeof(List<FolderTemplate>))]
[JsonSerializable(typeof(IEnumerable<FolderTemplate>))]
[JsonSerializable(typeof(RenameHistory))]
[JsonSerializable(typeof(List<RecentLocation>))]
[JsonSerializable(typeof(IEnumerable<RecentLocation>))]
internal sealed partial class AppStorageJsonContext : JsonSerializerContext
{
}

public static class AppStorage
{
    // FILETABS_DATA_DIR lets automated checks run against a scratch profile
    // instead of the signed-in user's real session and history.
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("FILETABS_DATA_DIR") is { Length: > 0 } customDataDir
            ? Path.GetFullPath(customDataDir)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileTabs");

    private static readonly IJsonTypeInfoResolver SharedResolver =
        JsonTypeInfoResolver.Combine(AppStorageJsonContext.Default, new DefaultJsonTypeInfoResolver());

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // WindowLeft/Top use NaN as the "no saved placement yet" sentinel.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = SharedResolver,
    };

    // Same shape as JsonOptions without indentation, for files that are
    // written whole on every navigation.
    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = SharedResolver,
    };

    // UTF-8 without BOM keeps the file compact and diff-friendly.
    private static readonly Encoding JsonFileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static List<Bookmark> LoadBookmarks()
    {
        var file = Path.Combine(DataDirectory, "bookmarks.json");
        return TryLoadJsonWithBackup<List<Bookmark>>(file, JsonOptions, out var bookmarks)
            ? bookmarks ?? new List<Bookmark>()
            : new List<Bookmark>();
    }

    public static void SaveBookmarks(IEnumerable<Bookmark> bookmarks)
    {
        try
        {
            var json = JsonSerializer.Serialize(bookmarks, JsonOptions);
            GetWriteQueue("bookmarks.json").WriteAndWait(json, TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveBookmarks failed: {ex.Message}");
        }
    }

    public static void SaveBookmarksAsync(IEnumerable<Bookmark> bookmarks)
    {
        try
        {
            var json = JsonSerializer.Serialize(bookmarks, JsonOptions);
            GetWriteQueue("bookmarks.json").Post(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveBookmarksAsync failed: {ex.Message}");
        }
    }

    public static SessionData? LoadSession()
    {
        var file = Path.Combine(DataDirectory, "session.json");
        return TryLoadJsonWithBackup<SessionData>(file, CompactJsonOptions, out var session)
            ? session
            : null;
    }

    public static void SaveSession(SessionData session)
    {
        try
        {
            var json = JsonSerializer.Serialize(session, CompactJsonOptions);
            // 走与 SaveSessionAsync 相同的写队列并等待完成：如果后台泵里
            // 还有旧快照在写，直接写盘会被它后落盘覆盖；排队则保证这份
            // 最终内容最后写入。
            GetWriteQueue("session.json").WriteAndWait(json, TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveSession failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Snapshot-and-forget variant used while the window is running: the JSON
    /// is captured on the caller thread, the fsync and rename happen off it.
    /// Only the newest snapshot per file is written when several arrive
    /// while a write is already in flight.
    /// </summary>
    public static void SaveSessionAsync(SessionData session)
    {
        try
        {
            var json = JsonSerializer.Serialize(session, CompactJsonOptions);
            GetWriteQueue("session.json").Post(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveSessionAsync failed: {ex.Message}");
        }
    }

    public static List<Workspace> LoadWorkspaces()
    {
        var file = Path.Combine(DataDirectory, "workspaces.json");
        return TryLoadJsonWithBackup<List<Workspace>>(file, JsonOptions, out var workspaces)
            ? workspaces ?? new List<Workspace>()
            : new List<Workspace>();
    }

    public static void SaveWorkspaces(IEnumerable<Workspace> workspaces)
    {
        try
        {
            WriteFileAtomically(Path.Combine(DataDirectory, "workspaces.json"),
                JsonSerializer.Serialize(workspaces, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"SaveWorkspaces failed: {ex.Message}");
        }
    }

    public static string FolderTemplatePath =>
        Path.Combine(DataDirectory, "folder-templates.json");

    public static List<FolderTemplate> LoadFolderTemplates()
    {
        return TryLoadJsonWithBackup<List<FolderTemplate>>(
                FolderTemplatePath, JsonOptions, out var templates)
            ? templates ?? new List<FolderTemplate>()
            : new List<FolderTemplate>();
    }

    public static bool SaveFolderTemplates(IEnumerable<FolderTemplate> templates)
    {
        try
        {
            WriteFileAtomically(FolderTemplatePath,
                JsonSerializer.Serialize(templates, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"SaveFolderTemplates failed: {ex.Message}");
            return false;
        }
    }

    public static string RenameHistoryPath =>
        Path.Combine(DataDirectory, "rename-history.json");

    public static RenameHistory? LoadRenameHistory()
    {
        return TryLoadJsonWithBackup<RenameHistory>(
                RenameHistoryPath, JsonOptions, out var history)
            ? history
            : null;
    }

    public static bool SaveRenameHistory(RenameHistory history)
    {
        try
        {
            WriteFileAtomically(RenameHistoryPath,
                JsonSerializer.Serialize(history, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"SaveRenameHistory failed: {ex.Message}");
            return false;
        }
    }

    public static void ClearRenameHistory()
    {
        try
        {
            // The .bak must go too: otherwise the next load would restore the
            // history the user just cleared.
            foreach (var path in new[] { RenameHistoryPath, BackupPath(RenameHistoryPath) })
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"ClearRenameHistory failed: {ex.Message}");
        }
    }

    public static List<RecentLocation> LoadRecentLocations()
    {
        var file = Path.Combine(DataDirectory, "history.json");
        return TryLoadJsonWithBackup<List<RecentLocation>>(file, CompactJsonOptions, out var locations)
            ? locations ?? new List<RecentLocation>()
            : new List<RecentLocation>();
    }

    public static void SaveRecentLocations(IEnumerable<RecentLocation> recentLocations)
    {
        try
        {
            WriteFileLocked(Path.Combine(DataDirectory, "history.json"),
                JsonSerializer.Serialize(recentLocations, CompactJsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"SaveRecentLocations failed: {ex.Message}");
        }
    }

    public static void SaveRecentLocationsAsync(IEnumerable<RecentLocation> recentLocations)
    {
        try
        {
            var json = JsonSerializer.Serialize(recentLocations, CompactJsonOptions);
            GetWriteQueue("history.json").Post(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveRecentLocationsAsync failed: {ex.Message}");
        }
    }

    /// <summary>Lets the close path wait for an in-flight background write.</summary>
    public static void WaitForPendingWrites(TimeSpan timeout)
    {
        LatestWriteQueue[] queues;
        lock (WriteQueues) queues = WriteQueues.Values.ToArray();
        foreach (var queue in queues)
        {
            queue.WaitForIdle(timeout);
        }
    }

    private static readonly string[] RestorableFileNames =
    {
        "session.json",
        "bookmarks.json",
        "workspaces.json",
        "folder-templates.json",
        "rename-history.json",
        "settings.json",
        "history.json",
    };

    /// <summary>True when at least one of the data files has a .bak to restore.</summary>
    public static bool HasLatestBackups()
    {
        foreach (var fileName in RestorableFileNames)
        {
            if (File.Exists(BackupPath(Path.Combine(DataDirectory, fileName))))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Overwrite every primary JSON with its .bak after validating the backup.
    /// Used by the settings-page recovery entry. Returns the number of files
    /// restored; the backup itself is left in place so the operation can be
    /// inspected afterwards.
    /// </summary>
    public static int RestoreLatestBackups()
    {
        var restored = 0;
        foreach (var fileName in RestorableFileNames)
        {
            var file = Path.Combine(DataDirectory, fileName);
            var backup = BackupPath(file);
            if (!File.Exists(backup)) continue;
            try
            {
                var content = File.ReadAllText(backup);
                // A corrupt backup must never replace a readable primary.
                using var _ = JsonDocument.Parse(content);
                lock (WriteLock)
                {
                    WriteFileAtomically(file, content, keepPreviousVersion: false);
                }
                restored++;
                Log($"{fileName} restored from backup by user request.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Log($"Failed to restore {fileName} from backup: {ex.Message}");
            }
        }
        return restored;
    }

    public static bool TryOpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = DataDirectory,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log($"Failed to open data directory: {ex.Message}");
            return false;
        }
    }

    // Guards the temp-file + rename step so a synchronous save (settings,
    // bookmarks, final session flush) cannot race a queued background write.
    private static readonly object WriteLock = new();
    private static readonly Dictionary<string, LatestWriteQueue> WriteQueues = new(StringComparer.Ordinal);

    private static LatestWriteQueue GetWriteQueue(string fileName)
    {
        lock (WriteQueues)
        {
            if (!WriteQueues.TryGetValue(fileName, out var queue))
            {
                queue = new LatestWriteQueue(Path.Combine(DataDirectory, fileName));
                WriteQueues[fileName] = queue;
            }
            return queue;
        }
    }

    private static void WriteFileLocked(string path, string content)
    {
        lock (WriteLock)
        {
            WriteFileAtomically(path, content);
        }
    }

    // Writes the most recent snapshot at a time: while one fsync runs, newer
    // snapshots replace the pending payload instead of queueing behind it.
    private sealed class LatestWriteQueue
    {
        private readonly string _path;
        private readonly object _gate = new();
        private string? _pendingContent;
        private Task _pump = Task.CompletedTask;
        private bool _running;

        public LatestWriteQueue(string path) => _path = path;

        public void Post(string content)
        {
            lock (_gate)
            {
                _pendingContent = content;
                EnsurePumpLocked();
            }
        }

        /// <summary>
        /// 把同步保存也排进同一条写队列并等它落盘：与后台泵共享顺序，
        /// 避免"等超时后直接写盘、旧快照随后落盘覆盖最终内容"。
        /// </summary>
        public void WriteAndWait(string content, TimeSpan timeout)
        {
            Task pump;
            lock (_gate)
            {
                _pendingContent = content;
                EnsurePumpLocked();
                pump = _pump;
            }
            WaitPump(pump, timeout);
        }

        public void WaitForIdle(TimeSpan timeout)
        {
            Task pump;
            lock (_gate) pump = _pump;
            WaitPump(pump, timeout);
        }

        private void WaitPump(Task pump, TimeSpan timeout)
        {
            try
            {
                if (!pump.Wait(timeout))
                {
                    Log($"Background write to {Path.GetFileName(_path)} did not finish within {timeout.TotalSeconds:0.#}s.");
                }
            }
            catch (AggregateException ex)
            {
                Log($"Background write did not finish: {ex.GetBaseException().Message}");
            }
        }

        private void EnsurePumpLocked()
        {
            if (_running) return;
            _running = true;
            _pump = Task.Run(PumpAsync);
        }

        private async Task PumpAsync()
        {
            try
            {
                while (true)
                {
                    string? content;
                    lock (_gate)
                    {
                        content = _pendingContent;
                        _pendingContent = null;
                        if (content is null) return;
                    }
                    try
                    {
                        await Task.Run(() => WriteFileLocked(_path, content));
                    }
                    catch (Exception ex)
                    {
                        // 任何异常都不能让泵带着 _running=true 退出，否则后续
                        // 写入永远排不进来。
                        Log($"Background write to {Path.GetFileName(_path)} failed: {ex.Message}");
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _running = false;
                    // 退出瞬间可能有新内容刚好 Post 进来（看到 _running=true
                    // 没起新泵），这里补拉一次。
                    if (_pendingContent is not null) EnsurePumpLocked();
                }
            }
        }
    }

    public static AppSettings? LoadSettings()
    {
        var file = Path.Combine(DataDirectory, "settings.json");
        var loaded = TryLoadJsonWithBackup<AppSettings>(file, JsonOptions, out var settings)
            ? settings ?? new AppSettings()
            : new AppSettings();
        AppSettings.EnsureFastTransferDefault(loaded.Extensions);
        return loaded;
    }

    // 数据恢复流程把备份直接写回主文件后、进程重启前，任何内存态的延迟
    // 写入（文件夹视图定时器、启动更新检查）都不能再覆盖恢复结果。
    private static volatile bool _settingsWritesSuspended;

    public static void SuspendSettingsWrites(bool suspended)
        => _settingsWritesSuspended = suspended;

    public static void SaveSettings(AppSettings settings)
    {
        if (_settingsWritesSuspended) return;
        try
        {
            AppSettings.EnsureFastTransferDefault(settings.Extensions);
            // JsonOptions 已开启 AllowNamedFloatingPointLiterals，NaN 哨兵可以
            // 直接序列化为 "NaN" 并原样读回；不再临时改成 0，避免把窗口
            // 位置改成屏幕左上角，也避免并发写入看到被改过的值。
            // 与后台写队列共用 WriteLock：设置保存和队列写盘不会交错
            // 覆盖同一个临时文件/目标文件。
            WriteFileLocked(Path.Combine(DataDirectory, "settings.json"),
                JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"SaveSettings failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Load a data file, falling back to the copy saved before the previous
    /// successful write. A primary file that fails to parse is archived as
    /// .bad first, then the .bak is promoted back to the primary path so the
    /// next save rotates from a known-good file instead of a corrupt one.
    /// </summary>
    private static bool TryLoadJsonWithBackup<T>(
        string file, JsonSerializerOptions options, out T? value)
    {
        var backup = BackupPath(file);
        var primaryExists = File.Exists(file);

        if (TryReadJson(file, options, out value, out var primaryError))
        {
            return true;
        }

        if (primaryExists && primaryError is JsonException)
        {
            ArchiveCorruptFile(file);
        }

        if (TryReadJson(backup, options, out value, out var backupError))
        {
            Log($"{Path.GetFileName(file)} was restored from {Path.GetFileName(backup)}.");
            TryRestorePrimary(file, backup);
            return true;
        }

        if (primaryError is JsonException)
        {
            Log($"{Path.GetFileName(file)} is corrupt; ignored.");
        }
        else if (primaryError is not null)
        {
            Log($"{Path.GetFileName(file)} could not be read: {primaryError.Message}");
        }
        if (backupError is JsonException)
        {
            Log($"{Path.GetFileName(backup)} is corrupt; ignored.");
        }

        return false;
    }

    private static bool TryReadJson<T>(
        string file, JsonSerializerOptions options, out T? value, out Exception? error)
    {
        value = default;
        error = null;
        if (!File.Exists(file)) return false;
        try
        {
            var parsed = JsonSerializer.Deserialize<T>(File.ReadAllText(file), options);
            // 文件内容就是 "null" 时反序列化成功但值为 null：这不是有效
            // 数据，按损坏处理，否则会顶掉可读的 .bak 并把内存状态重置。
            if (parsed is null)
            {
                error = new JsonException("JSON root is null.");
                return false;
            }
            value = parsed;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            error = ex;
            return false;
        }
    }

    private static void TryRestorePrimary(string file, string backup)
    {
        try
        {
            // No backup rotation here: the valid backup must survive even if
            // this restore fails.
            WriteFileAtomically(file, File.ReadAllText(backup), keepPreviousVersion: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Failed to restore {Path.GetFileName(file)}: {ex.Message}");
        }
    }

    private static string BackupPath(string path) => path + ".bak";

    private static bool TryCreateBackup(string path, string backup)
    {
        try
        {
            File.Copy(path, backup, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Failed to back up {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Write to a unique temp file so concurrent saves never see a partial
    /// payload, then swap it over the target. The rename is atomic on NTFS.
    /// The previous version is kept as &lt;file&gt;.bak: File.Replace does the
    /// swap and backup in one step; the copy+move fallback still refuses to
    /// overwrite the primary when the backup cannot be created.
    /// </summary>
    private static void WriteFileAtomically(
        string path, string content, bool keepPreviousVersion = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, JsonFileEncoding))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (!keepPreviousVersion || !File.Exists(path))
            {
                File.Move(temp, path, overwrite: true);
                return;
            }

            var backup = BackupPath(path);
            try
            {
                File.Replace(temp, path, backup, ignoreMetadataErrors: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
                // File.Replace is unavailable on some file systems. Copy the
                // old file first; if even that fails, keep the primary intact
                // rather than writing without a recoverable previous version.
                if (!TryCreateBackup(path, backup))
                {
                    throw new IOException(
                        $"Could not back up {Path.GetFileName(path)}; previous file kept.", ex);
                }
                File.Move(temp, path, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Rename a corrupt JSON aside so the user's data is not silently erased.</summary>
    private static void ArchiveCorruptFile(string file)
    {
        try
        {
            File.Move(file, $"{file}.bad", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Failed to archive corrupt file {file}: {ex.Message}");
        }
    }

    /// <summary>Best-effort append-only log for data failures we deliberately swallow.</summary>
    public static void Log(string message) => AppendLogLine("app.log", message);

    /// <summary>
    /// Separate, longer-lived record for unhandled exceptions so a crash can
    /// be diagnosed even after app.log has rotated.
    /// </summary>
    public static void LogCrash(string message, Exception? exception = null)
    {
        var details = exception is null
            ? message
            : $"{message}{Environment.NewLine}{exception}";
        AppendLogLine("crash.log", details);
    }

    private static void AppendLogLine(string fileName, string message)
    {
        // Crash handlers run on different threads; serialize appends so two
        // concurrent File.AppendAllText calls cannot fail each other.
        lock (LogLock)
        {
            AppendLogLineCore(fileName, message);
        }
    }

    private static readonly object LogLock = new();

    private static void AppendLogLineCore(string fileName, string message)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var logPath = Path.Combine(DataDirectory, fileName);
        // Logs are append-only and only written on failures; cap each so a
        // long-lived install cannot grow one without bound. One previous file
        // is enough to keep the context around a recent failure. Rotation is
        // best-effort: if it fails (another process holds the file), still
        // append below instead of dropping the line.
        try
        {
            var info = new FileInfo(logPath);
            if (info.Exists && info.Length >= MaxLogBytes)
            {
                File.Move(logPath, logPath + ".1", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep logging into the current file; retry next time.
        }

        try
        {
            File.AppendAllText(logPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}",
                JsonFileEncoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing a log line must not crash the app.
        }
    }

    private const long MaxLogBytes = 1024 * 1024;
}
