using System.Text.Json.Serialization;
using System.Windows.Input;

namespace FileTabs;

/// <summary>设置页列表行。Display 随 Binding 实时变化，点击捕获后刷新即可。</summary>
public sealed class ShortcutRow
{
    public ShortcutAction Action { get; set; }
    public string DisplayName { get; set; } = "";
    public ShortcutBinding? Binding { get; set; }
    public string Display => ShortcutDescriber.Format(Binding!);

    /// <summary>分组标题，只在每组第一行有值。</summary>
    public string GroupHeader { get; set; } = "";

    /// <summary>当前生效的备用按键说明；没有时为空串。</summary>
    public string AliasHint { get; set; } = "";

    /// <summary>这一行有快捷键，可以删除。</summary>
    public bool HasBinding => Binding is { WpfKey: not Key.None };

    public bool HasGroupHeader => GroupHeader.Length > 0;
    public bool HasAliasHint => AliasHint.Length > 0;
}

/// <summary>可重新绑定的窗口级动作。原生 shell 视图不介入这些动作。</summary>
public enum ShortcutAction
{
    NewTab,
    CloseTab,
    ReopenClosedTab,
    History,
    Search,
    AddressBar,
    SaveWorkspace,
    OpenWorkspace,
    Refresh,
    Back,
    Forward,
    PreviousTab,
    NextTab,
    CopyToOtherPane,
    MoveToOtherPane,
    QuickLook,
    CommandPalette,

    // 以下为 Chrome 式快捷键扩充。旧配置里没有这些键，迁移靠这一点识别。
    DuplicateTab,
    MoveTabLeft,
    MoveTabRight,
    SearchTabs,
    TogglePinTab,
    CloseOtherTabs,
    CloseTabsToRight,
    OpenInNewTab,
    Up,
    Home,
    CopyPath,
    AddBookmark,
    BookmarkAllTabs,
    ToggleBookmarkBar,
    SearchBookmarks,
    CycleFocus,
    OpenMenu,
    OpenSettings,
    ShowShortcuts,
    CloseWindow,
    ZoomIn,
    ZoomOut,
    ResetZoom,
    TogglePreviewPane,
    ToggleDetailsPane,
    ToggleSidebar,
    ToggleDualPane,
    TogglePaneSync,
    OpenTerminal,

    // 扩展入口，默认不绑定。快速预览沿用 QuickLook。
    OpenFolderTemplate,
    OpenBatchRename,
    OpenFolderInventory,
    OpenFolderCleanup,
    OpenNekoDrop,
    OpenDropPoint,
    OpenFastTransfer,

    OpenFavoritesMenu,
}

/// <summary>可序列化的组合键：修饰键位掩码 + WPF Key 名。无 WPF 依赖的部分由 ShortcutDescriber 处理。</summary>
public sealed class ShortcutBinding
{
    private string _key = "";
    private Key _parsed;

    public ModifierKeys Modifiers { get; set; }

    public string Key
    {
        get => _key;
        set
        {
            _key = value;
            _parsed = ShortcutDescriber.ParseKey(value);
        }
    }

    [JsonIgnore]
    public Key WpfKey => _parsed;

    public ShortcutBinding()
    {
    }

    public ShortcutBinding(ModifierKeys modifiers, Key key)
    {
        Modifiers = modifiers;
        Key = ShortcutDescriber.KeyName(key);
    }

    public ShortcutBinding Clone() => new(Modifiers, ShortcutDescriber.ParseKey(Key));

    public bool Matches(ModifierKeys modifiers, Key key) => Modifiers == modifiers && _parsed == key;

    public bool SameAs(ShortcutBinding other) => Matches(other.Modifiers, other.WpfKey);

    public override string ToString() => ShortcutDescriber.Format(this);
}

/// <summary>
/// 快捷键的解析、格式化、冲突检测与默认值，全部不依赖窗口，便于单测。
/// 按键名采用 WPF Key 枚举名，与 win32 虚拟键通过 KeyInterop 一一对应。
/// </summary>
public static class ShortcutDescriber
{
    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys Alt = ModifierKeys.Alt;
    private const ModifierKeys Shift = ModifierKeys.Shift;
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
    private const ModifierKeys AltShift = ModifierKeys.Alt | ModifierKeys.Shift;

    private sealed record Entry(
        ShortcutAction Action, string Group, string Name, ModifierKeys Modifiers, Key Key);

    private const string TabGroup = "标签页";
    private const string NavGroup = "导航与地址栏";
    private const string BookmarkGroup = "书签与工作区";
    private const string ViewGroup = "视图";
    private const string PaneGroup = "双栏";
    private const string WindowGroup = "窗口与工具";
    private const string ExtensionGroup = "扩展";

    /// <summary>
    /// 默认方案：标签、地址栏、书签、缩放沿用 Chrome；上一级、预览窗格等
    /// 文件管理动作沿用资源管理器；原有的工作区、双栏互拷和快速预览保持不变。
    /// 数组顺序就是设置页的展示顺序。
    /// </summary>
    private static readonly Entry[] Catalog =
    [
        new(ShortcutAction.NewTab, TabGroup, "新建标签页", Ctrl, Key.T),
        new(ShortcutAction.CloseTab, TabGroup, "关闭当前标签页", Ctrl, Key.W),
        new(ShortcutAction.ReopenClosedTab, TabGroup, "重开最近关闭的标签页", CtrlShift, Key.T),
        new(ShortcutAction.NextTab, TabGroup, "切换到右侧标签页", Ctrl, Key.Tab),
        new(ShortcutAction.PreviousTab, TabGroup, "切换到左侧标签页", CtrlShift, Key.Tab),
        new(ShortcutAction.MoveTabLeft, TabGroup, "向左移动当前标签页", CtrlShift, Key.PageUp),
        new(ShortcutAction.MoveTabRight, TabGroup, "向右移动当前标签页", CtrlShift, Key.PageDown),
        new(ShortcutAction.SearchTabs, TabGroup, "搜索已打开的标签页", CtrlShift, Key.A),
        new(ShortcutAction.DuplicateTab, TabGroup, "复制当前标签页", CtrlShift, Key.K),
        new(ShortcutAction.OpenInNewTab, TabGroup, "在新标签页打开选中的文件夹", Ctrl, Key.Enter),
        new(ShortcutAction.TogglePinTab, TabGroup, "固定 / 取消固定当前标签页", ModifierKeys.None, Key.None),
        new(ShortcutAction.CloseOtherTabs, TabGroup, "关闭其他标签页", ModifierKeys.None, Key.None),
        new(ShortcutAction.CloseTabsToRight, TabGroup, "关闭右侧标签页", ModifierKeys.None, Key.None),

        new(ShortcutAction.Back, NavGroup, "当前标签页后退", Alt, Key.Left),
        new(ShortcutAction.Forward, NavGroup, "当前标签页前进", Alt, Key.Right),
        new(ShortcutAction.Up, NavGroup, "返回上一级", Alt, Key.Up),
        new(ShortcutAction.Home, NavGroup, "回到主页（新标签页默认位置）", Alt, Key.Home),
        new(ShortcutAction.Refresh, NavGroup, "刷新当前文件夹", Ctrl, Key.R),
        new(ShortcutAction.AddressBar, NavGroup, "编辑地址栏", Ctrl, Key.L),
        new(ShortcutAction.Search, NavGroup, "聚焦全盘搜索（无 Everything 时回退本地）", Ctrl, Key.F),
        new(ShortcutAction.History, NavGroup, "打开 / 关闭历史记录", Ctrl, Key.H),
        new(ShortcutAction.CopyPath, NavGroup, "复制当前路径", AltShift, Key.C),
        new(ShortcutAction.CycleFocus, NavGroup, "在地址栏、搜索和文件列表间切换焦点", ModifierKeys.None, Key.F6),

        new(ShortcutAction.AddBookmark, BookmarkGroup, "将当前文件夹加入书签", Ctrl, Key.D),
        new(ShortcutAction.BookmarkAllTabs, BookmarkGroup, "将所有标签页加入书签", CtrlShift, Key.D),
        new(ShortcutAction.ToggleBookmarkBar, BookmarkGroup, "显示 / 隐藏书签栏", CtrlShift, Key.B),
        new(ShortcutAction.SearchBookmarks, BookmarkGroup, "搜索书签", CtrlShift, Key.O),
        new(ShortcutAction.OpenFavoritesMenu, BookmarkGroup, "打开 / 关闭书签面板", Alt, Key.B),
        new(ShortcutAction.SaveWorkspace, BookmarkGroup, "保存当前标签组为工作区", Ctrl, Key.S),
        new(ShortcutAction.OpenWorkspace, BookmarkGroup, "打开 / 切换工作区", Ctrl, Key.O),

        new(ShortcutAction.ZoomIn, ViewGroup, "放大图标", Ctrl, Key.OemPlus),
        new(ShortcutAction.ZoomOut, ViewGroup, "缩小图标", Ctrl, Key.OemMinus),
        new(ShortcutAction.ResetZoom, ViewGroup, "恢复详细信息视图", Ctrl, Key.D0),
        new(ShortcutAction.TogglePreviewPane, ViewGroup, "显示 / 隐藏预览窗格", Alt, Key.P),
        new(ShortcutAction.ToggleDetailsPane, ViewGroup, "显示 / 隐藏详细信息窗格", AltShift, Key.P),
        new(ShortcutAction.ToggleSidebar, ViewGroup, "显示 / 隐藏侧边栏", Ctrl, Key.B),

        new(ShortcutAction.ToggleDualPane, PaneGroup, "开启 / 关闭双栏视图", CtrlShift, Key.S),
        new(ShortcutAction.TogglePaneSync, PaneGroup, "开启 / 关闭双栏联动", ModifierKeys.None, Key.None),
        new(ShortcutAction.CopyToOtherPane, PaneGroup, "复制选中项到另一窗格", CtrlShift, Key.C),
        new(ShortcutAction.MoveToOtherPane, PaneGroup, "移动选中项到另一窗格", CtrlShift, Key.M),

        new(ShortcutAction.CommandPalette, WindowGroup, "打开命令面板", CtrlShift, Key.P),
        new(ShortcutAction.OpenMenu, WindowGroup, "打开「更多操作」菜单", Alt, Key.F),
        new(ShortcutAction.OpenSettings, WindowGroup, "打开设置", Ctrl, Key.OemComma),
        new(ShortcutAction.ShowShortcuts, WindowGroup, "查看快捷键", ModifierKeys.None, Key.F1),
        new(ShortcutAction.CloseWindow, WindowGroup, "关闭窗口", CtrlShift, Key.W),
        new(ShortcutAction.OpenTerminal, WindowGroup, "在终端打开当前文件夹", Ctrl, Key.OemTilde),

        new(ShortcutAction.OpenFolderTemplate, ExtensionGroup, "打开目录模板", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenBatchRename, ExtensionGroup, "打开批量重命名", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenFolderInventory, ExtensionGroup, "打开目录清单", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenFolderCleanup, ExtensionGroup, "打开目录清理", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenNekoDrop, ExtensionGroup, "用 NekoDrop 互传", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenDropPoint, ExtensionGroup, "打开拖放中转", ModifierKeys.None, Key.None),
        new(ShortcutAction.OpenFastTransfer, ExtensionGroup, "打开快速传输菜单", ModifierKeys.None, Key.None),
        new(ShortcutAction.QuickLook, ExtensionGroup, "快速预览选中项", Ctrl, Key.Q),
    ];

    private static readonly (string Id, ShortcutAction Action)[] ExtensionActions =
    [
        ("folder-template", ShortcutAction.OpenFolderTemplate),
        ("batch-rename", ShortcutAction.OpenBatchRename),
        ("folder-inventory", ShortcutAction.OpenFolderInventory),
        ("folder-cleanup", ShortcutAction.OpenFolderCleanup),
        ("nekodrop-send", ShortcutAction.OpenNekoDrop),
        ("droppoint", ShortcutAction.OpenDropPoint),
        ("quick-look", ShortcutAction.QuickLook),
        (FastTransferLogic.ExtensionId, ShortcutAction.OpenFastTransfer),
    ];

    /// <summary>扩展对应的快捷键动作。</summary>
    public static ShortcutAction? ActionForExtension(string id)
    {
        foreach (var pair in ExtensionActions)
        {
            if (pair.Id == id) return pair.Action;
        }
        return null;
    }

    /// <summary>快捷键动作对应的扩展 Id；普通动作返回 null。</summary>
    public static string? ExtensionForAction(ShortcutAction action)
    {
        foreach (var pair in ExtensionActions)
        {
            if (pair.Action == action) return pair.Id;
        }
        return null;
    }

    private static readonly Dictionary<ShortcutAction, Entry> ByAction =
        Catalog.ToDictionary(entry => entry.Action);

    public static IReadOnlyDictionary<ShortcutAction, ShortcutBinding> Defaults { get; } =
        Catalog.ToDictionary(entry => entry.Action,
            entry => new ShortcutBinding(entry.Modifiers, entry.Key));

    /// <summary>展示顺序，设置页按此排列。</summary>
    public static readonly ShortcutAction[] DisplayOrder =
        Catalog.Select(entry => entry.Action).ToArray();

    /// <summary>
    /// 备用按键：Chrome 与资源管理器里同一动作的其它常见按法。
    /// Ctrl+←/→ 是旧版默认的切标签键，保留给老用户。
    /// </summary>
    private static readonly (ShortcutAction Action, ModifierKeys Modifiers, Key Key)[] Aliases =
    [
        (ShortcutAction.CloseTab, Ctrl, Key.F4),
        (ShortcutAction.NextTab, Ctrl, Key.PageDown),
        (ShortcutAction.NextTab, Ctrl, Key.Right),
        (ShortcutAction.PreviousTab, Ctrl, Key.PageUp),
        (ShortcutAction.PreviousTab, Ctrl, Key.Left),
        (ShortcutAction.Refresh, ModifierKeys.None, Key.F5),
        (ShortcutAction.Refresh, Ctrl, Key.F5),
        (ShortcutAction.Refresh, Shift, Key.F5),
        (ShortcutAction.Refresh, CtrlShift, Key.R),
        (ShortcutAction.AddressBar, Alt, Key.D),
        (ShortcutAction.AddressBar, ModifierKeys.None, Key.F4),
        (ShortcutAction.Search, ModifierKeys.None, Key.F3),
        (ShortcutAction.Search, Ctrl, Key.E),
        (ShortcutAction.Search, Ctrl, Key.K),
        (ShortcutAction.CycleFocus, Shift, Key.F6),
        (ShortcutAction.ZoomIn, Ctrl, Key.Add),
        (ShortcutAction.ZoomIn, CtrlShift, Key.OemPlus),
        (ShortcutAction.ZoomOut, Ctrl, Key.Subtract),
        (ShortcutAction.ResetZoom, Ctrl, Key.NumPad0),
        (ShortcutAction.OpenMenu, Alt, Key.E),
    ];

    /// <summary>设置页展示用的动作名。</summary>
    public static string DisplayName(ShortcutAction action)
        => ByAction.TryGetValue(action, out var entry) ? entry.Name : action.ToString();

    public static string GroupName(ShortcutAction action)
        => ByAction.TryGetValue(action, out var entry) ? entry.Group : string.Empty;

    /// <summary>按住不放时允许连续触发的动作；其余动作只响应第一次按下。</summary>
    public static bool AllowsRepeat(ShortcutAction action) => action is
        ShortcutAction.NextTab or ShortcutAction.PreviousTab
        or ShortcutAction.MoveTabLeft or ShortcutAction.MoveTabRight
        or ShortcutAction.ZoomIn or ShortcutAction.ZoomOut;

    public static Key ParseKey(string? name)
        => Enum.TryParse<Key>(name, ignoreCase: true, out var key) ? key : Key.None;

    public static string KeyName(Key key) => key switch
    {
        Key.PageUp => "PageUp",
        Key.Enter => "Enter",
        _ => key.ToString(),
    };

    /// <summary>把修饰键与主键拼成展示文本：Ctrl+Alt+Shift+T。</summary>
    public static string Format(ShortcutBinding binding)
    {
        if (binding is null || binding.WpfKey == Key.None) return "未设置";
        return Format(binding.Modifiers, binding.WpfKey);
    }

    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyLabel(key));
        return string.Join("+", parts);
    }

    private static string KeyLabel(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (char)('0' + (key - Key.NumPad0)),
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Enter => "Enter",
        Key.OemPlus => "=",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        Key.Add => "Num+",
        Key.Subtract => "Num-",
        Key.Multiply => "Num*",
        Key.Divide => "Num/",
        _ => key.ToString(),
    };

    /// <summary>
    /// 从现有 settings 合并默认值：缺失或损坏的项回退到默认，避免旧版本
    /// settings.json 没有方向键绑定时四个方向键直接失效。
    /// 回退的默认键若已被用户绑给别的动作，这一项保持未设置。
    /// </summary>
    public static Dictionary<ShortcutAction, ShortcutBinding> Normalize(
        IDictionary<ShortcutAction, ShortcutBinding>? stored)
    {
        var kept = new Dictionary<ShortcutAction, ShortcutBinding>();
        if (stored is not null)
        {
            // 旧配置把默认值也原样存盘。没有任何新动作的键，说明是升级前的配置。
            var legacy = stored.Count > 0 && !stored.Keys.Any(action => action > ShortcutAction.CommandPalette);
            foreach (var (action, binding) in stored)
            {
                if (binding is null || !Defaults.ContainsKey(action)) continue;
                // 用户按 Backspace 清空快捷键会存成 Key="None"；这是显式选择
                // “未设置”，不能当损坏数据还原成默认键。空串/未知键名才回退。
                if (binding.WpfKey == Key.None
                    && !string.Equals(binding.Key, nameof(Key.None), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (legacy && IsLegacyDefault(action, binding)) continue;
                kept[action] = binding;
            }
        }

        var result = new Dictionary<ShortcutAction, ShortcutBinding>();
        foreach (var (action, fallback) in Defaults)
        {
            if (kept.TryGetValue(action, out var binding))
            {
                result[action] = binding;
            }
            else if (FindConflict(kept, action, fallback.Modifiers, fallback.WpfKey) is not null)
            {
                result[action] = new ShortcutBinding(ModifierKeys.None, Key.None);
            }
            else
            {
                result[action] = fallback.Clone();
            }
        }
        return result;
    }

    private static bool IsLegacyDefault(ShortcutAction action, ShortcutBinding binding) => action switch
    {
        ShortcutAction.PreviousTab => binding.Matches(Ctrl, Key.Left),
        ShortcutAction.NextTab => binding.Matches(Ctrl, Key.Right),
        _ => false,
    };

    /// <summary>
    /// 查找组合键对应的动作。用户绑定优先于备用按键。没有修饰键时只认
    /// 功能键，方向键、字母等要留给文件列表。
    /// </summary>
    public static ShortcutAction? Resolve(
        IDictionary<ShortcutAction, ShortcutBinding> bindings,
        ModifierKeys modifiers,
        Key key)
    {
        if (!CanBeShortcut(modifiers, key)) return null;
        foreach (var (action, binding) in bindings)
        {
            if (binding.Matches(modifiers, key)) return action;
        }
        foreach (var alias in Aliases)
        {
            if (alias.Key == key && alias.Modifiers == modifiers && AliasesActive(bindings, alias.Action))
            {
                return alias.Action;
            }
        }
        return null;
    }

    /// <summary>当前生效的备用按键。主按键被改绑或清空后，备用按键一并停用。</summary>
    public static IReadOnlyList<string> ActiveAliases(
        IDictionary<ShortcutAction, ShortcutBinding> bindings, ShortcutAction action)
    {
        if (!AliasesActive(bindings, action)) return [];
        return Aliases
            .Where(alias => alias.Action == action
                && FindConflict(bindings, action, alias.Modifiers, alias.Key) is null)
            .Select(alias => Format(alias.Modifiers, alias.Key))
            .ToList();
    }

    private static bool AliasesActive(
        IDictionary<ShortcutAction, ShortcutBinding> bindings, ShortcutAction action)
        => bindings.TryGetValue(action, out var binding) && binding.SameAs(Defaults[action]);

    private static bool CanBeShortcut(ModifierKeys modifiers, Key key)
        => key != Key.None && (modifiers != ModifierKeys.None || key is >= Key.F1 and <= Key.F24);

    /// <summary>返回与目标组合冲突的动作；自己与其它空绑定都不算冲突。</summary>
    public static ShortcutAction? FindConflict(
        IDictionary<ShortcutAction, ShortcutBinding> bindings,
        ShortcutAction target,
        ModifierKeys modifiers,
        Key key)
    {
        if (!CanBeShortcut(modifiers, key)) return null;
        foreach (var (action, binding) in bindings)
        {
            if (action != target && binding.Matches(modifiers, key))
            {
                return action;
            }
        }
        return null;
    }

    // ---------- 不进入改绑表的固定按键 ----------

    /// <summary>Ctrl+1…8 选第 N 个标签，Ctrl+9 选最后一个。返回 1–9，否则 0。</summary>
    public static int TabNumberFor(ModifierKeys modifiers, Key key)
        => modifiers == Ctrl ? DigitFor(key) : 0;

    /// <summary>把 Ctrl+数字换成标签下标；超出标签数量时返回 -1。</summary>
    public static int TabIndexForNumber(int number, int tabCount)
    {
        if (tabCount <= 0 || number is < 1 or > 9) return -1;
        if (number == 9) return tabCount - 1;
        return number <= tabCount ? number - 1 : -1;
    }

    /// <summary>Ctrl+Shift+1…8 对应的视图菜单 Tag，顺序与资源管理器一致。</summary>
    public static string? ViewTagFor(ModifierKeys modifiers, Key key)
        => modifiers != CtrlShift ? null : DigitFor(key) switch
        {
            1 => "ExtraLargeIcon",
            2 => "LargeIcon",
            3 => "Icon",
            4 => "SmallIcon",
            5 => "List",
            6 => "Details",
            7 => "Tile",
            8 => "Content",
            _ => null,
        };

    private static int DigitFor(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => key - Key.D1 + 1,
        >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1 + 1,
        _ => 0,
    };

    /// <summary>键盘移动标签后的下标。固定标签不动，普通标签不进入固定区。</summary>
    public static int MoveTarget(int from, int direction, int tabCount, int pinnedCount)
    {
        if (from < pinnedCount || from >= tabCount) return from;
        return Math.Clamp(from + direction, pinnedCount, tabCount - 1);
    }

    /// <summary>设置页里只读展示的固定按键。</summary>
    public static IReadOnlyList<FixedShortcut> FixedShortcuts { get; } =
    [
        new("Ctrl+1…8", "切换到第 1–8 个标签页"),
        new("Ctrl+9", "切换到最后一个标签页"),
        new("Alt+Enter", "在地址栏中：用新标签页打开输入的路径"),
        new("Ctrl+Shift+1…8", "切换视图（超大图标到内容，顺序同资源管理器）"),
        new("Ctrl+滚轮", "放大 / 缩小图标"),
        new("Ctrl+Shift+N", "新建文件夹"),
        new("F2", "重命名"),
        new("Alt+Enter", "在文件列表中：查看属性"),
        new("Delete", "删除到回收站"),
        new("Ctrl+C / X / V", "复制 / 剪切 / 粘贴"),
        new("Ctrl+A", "全选"),
        new("Ctrl+Z / Y", "撤销 / 重做"),
        new("Ctrl+Enter", "在搜索结果中：打开所在文件夹"),
        new("1…9", "在书签面板中：打开对应编号的书签"),
        new("Ctrl+Enter", "在书签面板中：在新标签页打开"),
        new("Shift+Enter", "在书签面板中：在另一窗格打开"),
        new("Ctrl+Enter", "在历史记录中：用新标签页打开"),
        new("Shift+Delete", "在历史记录中：移除选中的记录"),
        new("Esc", "退出地址栏编辑，或关闭搜索、历史记录"),
        new("Ctrl+Enter", "在扩展窗口中：执行主操作"),
        new("Esc", "在扩展窗口中：关闭窗口"),
    ];
}

public sealed record FixedShortcut(string Keys, string Name);
