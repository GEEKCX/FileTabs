using System.IO;

namespace FileTabs;

/// <summary>收藏夹菜单一级面板里每一行对应的动作。</summary>
public enum FavoriteMenuAction
{
    None,
    QuickAccess,
    ThisPc,
    Documents,
    History,
    OpenFolders,
    PowerShell,
    Commands,
    Options,
}

/// <summary>
/// 收藏夹菜单一级面板的一行。IsSeparator 为 true 时 Title/Icon 为空，
/// 只画一条分隔线；HasSubmenu 决定右侧是否显示 › 箭头。
/// </summary>
public sealed record FavoriteMenuEntry(
    FavoriteMenuAction Action,
    string Title,
    LucideIconKind Icon,
    bool HasSubmenu,
    bool IsSeparator = false)
{
    public static FavoriteMenuEntry Separator { get; } =
        new(FavoriteMenuAction.None, string.Empty, LucideIconKind.None, HasSubmenu: false, IsSeparator: true);
}

/// <summary>二级子菜单里一个可导航到的目标（名称 + 路径）。</summary>
public sealed record FavoriteMenuTarget(string Title, string Path);

/// <summary>
/// 收藏夹菜单的纯数据逻辑：空白双击判定规则、菜单结构、已知文件夹映射。
/// 不碰窗口和 COM，方便单测；窗口相关的部分在 ShellPointHitTest 与
/// FavoritesMenuController。
/// </summary>
public static class FavoriteMenuLogic
{
    // MSAA（oleacc）ROLE_SYSTEM_* 常量，来自 AccessibleObjectFromPoint 的
    // role 链实测。现代 shell 视图是 DirectUI，IFolderView::GetItemPosition
    // 返回 E_NOTIMPL、GetSpacing 恒为 0，只能靠可访问性树区分「空白」和
    // 「文件项 / 列头 / 分组标题 / 滚动条」。
    public const int RoleScrollBar = 3;
    public const int RoleWindow = 9;
    public const int RoleMenuItem = 12;
    public const int RoleGrouping = 20;
    public const int RoleColumnHeader = 28;
    public const int RoleLink = 30;
    public const int RoleList = 33;
    public const int RoleListItem = 34;
    public const int RoleOutlineItem = 35;
    public const int RoleTreeItem = 36;
    public const int RolePushButton = 43;
    public const int RoleHeader = 62;

    private const string NamespaceTreeClassName = "NamespaceTreeControl";

    /// <summary>
    /// 判断某个 HWND（chain[0] 自身，逐级向上）是否是文件列表的 DirectUIHWND。
    /// 窗口树里有两层 DirectUIHWND：外层是浏览器框架，导航树在
    /// NamespaceTreeControl 下；只有 SHELLDLL_DefView 之下的那层才是列表。
    /// </summary>
    public static bool IsFileListWindow(IReadOnlyList<ShellFocusTarget.Window> chain)
    {
        if (chain.Count == 0) return false;
        if (!string.Equals(chain[0].ClassName, ShellFocusTarget.DirectUiClassName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hasDefView = false;
        for (var i = 1; i < chain.Count; i++)
        {
            var className = chain[i].ClassName;
            if (string.Equals(className, NamespaceTreeClassName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (string.Equals(className, ShellFocusTarget.DefViewClassName, StringComparison.OrdinalIgnoreCase))
            {
                hasDefView = true;
            }
        }
        return hasDefView;
    }

    /// <summary>
    /// 给定鼠标位置下的 MSAA role 链（[0] 是命中对象，往上到父节点），判断是否
    /// 落在文件列表空白处。实测结构（Win10 资源管理器 shell 视图）：
    /// - 文件项：LISTITEM(34)，或 TEXT(42)/GRAPHIC(40) 的父节点是 LISTITEM；
    /// - 列头：HEADER(62) 的父节点是标题 LIST(33)，再往上是项目视图 LIST(33)；
    /// - 列头右侧空白带：两个 LIST 连续嵌套（33 → 33）；
    /// - 列表空白：LIST(33) 直接挂在 WINDOW(9) 下；空目录提示文字 STATICTEXT(41)
    ///   的父节点也是项目视图 LIST；
    /// - 分组标题：GROUPING(20) / PUSHBUTTON(43)；滚动条：SCROLLBAR(3)。
    /// 遇到任何可交互角色一律不算空白；链里没碰到 LIST 或数据异常时保守返回
    /// false，宁可漏弹也不抢原生双击。
    /// </summary>
    public static bool IsBlankHit(IReadOnlyList<int> roles)
    {
        if (roles.Count == 0) return false;

        for (var i = 0; i < roles.Count; i++)
        {
            var role = roles[i];
            if (IsInteractiveRole(role)) return false;
            if (role == RoleList)
            {
                if (i + 1 < roles.Count && roles[i + 1] == RoleList) return false;
                return true;
            }
            if (role == RoleWindow) return false;
        }
        return false;
    }

    private static bool IsInteractiveRole(int role) => role is
        RoleScrollBar or RoleMenuItem or RoleGrouping or RoleColumnHeader or RoleLink or
        RoleListItem or RoleOutlineItem or RoleTreeItem or RolePushButton or RoleHeader;

    /// <summary>
    /// 当前这一次左键按下是否构成「双击的第二击」。DirectUIHWND 的窗口类
    /// 没有 CS_DBLCLKS（实测 style=0x4000），Windows 不会生成
    /// WM_LBUTTONDBLCLK，只能按系统双击时间和距离阈值自己配对两次按下。
    /// 时间用 uint 差值比较，TickCount 约 49 天绕回一次也能算对。
    /// </summary>
    public static bool IsDoubleClickSecondPress(
        uint lastPressTicks,
        uint nowTicks,
        uint doubleClickTime,
        int lastX,
        int lastY,
        int x,
        int y,
        int maxDx,
        int maxDy)
    {
        if (lastPressTicks == 0) return false;
        if (unchecked(nowTicks - lastPressTicks) > doubleClickTime) return false;
        return Math.Abs(x - lastX) <= maxDx && Math.Abs(y - lastY) <= maxDy;
    }

    /// <summary>
    /// 一级面板条目，顺序、分组和箭头与参考设计一致：
    /// 快速访问/此电脑/我的文档 | 历史记录/当前打开的文件夹 | PowerShell/命令 | 选项。
    /// </summary>
    public static IReadOnlyList<FavoriteMenuEntry> BuildPrimaryEntries() => new[]
    {
        new FavoriteMenuEntry(FavoriteMenuAction.QuickAccess, "快速访问", LucideIconKind.Star, HasSubmenu: true),
        new FavoriteMenuEntry(FavoriteMenuAction.ThisPc, "此电脑", LucideIconKind.Monitor, HasSubmenu: true),
        new FavoriteMenuEntry(FavoriteMenuAction.Documents, "我的文档", LucideIconKind.Folder, HasSubmenu: true),
        FavoriteMenuEntry.Separator,
        new FavoriteMenuEntry(FavoriteMenuAction.History, "历史记录", LucideIconKind.History, HasSubmenu: true),
        new FavoriteMenuEntry(FavoriteMenuAction.OpenFolders, "当前打开的文件夹", LucideIconKind.FolderTree, HasSubmenu: true),
        FavoriteMenuEntry.Separator,
        new FavoriteMenuEntry(FavoriteMenuAction.PowerShell, "PowerShell", LucideIconKind.Code, HasSubmenu: false),
        new FavoriteMenuEntry(FavoriteMenuAction.Commands, "命令", LucideIconKind.Wrench, HasSubmenu: true),
        FavoriteMenuEntry.Separator,
        new FavoriteMenuEntry(FavoriteMenuAction.Options, "选项", LucideIconKind.Settings, HasSubmenu: false),
    };

    /// <summary>
    /// 「我的文档」子菜单：常见已知文件夹。Downloads 不在
    /// Environment.SpecialFolder 里（.NET 至今没有），用用户目录拼接。
    /// 只返回存在且去重后的目录；不存在/取不到路径的项不显示，避免点了没反应。
    /// </summary>
    public static IReadOnlyList<FavoriteMenuTarget> BuildKnownFolderEntries(
        Func<Environment.SpecialFolder, string> getFolder,
        string userProfile,
        Func<string, bool> directoryExists)
    {
        var candidates = new List<FavoriteMenuTarget>(6);
        void Add(string title, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!directoryExists(path)) return;
            foreach (var existing in candidates)
            {
                if (string.Equals(existing.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            }
            candidates.Add(new FavoriteMenuTarget(title, path));
        }

        Add("桌面", getFolder(Environment.SpecialFolder.DesktopDirectory));
        Add("文档", getFolder(Environment.SpecialFolder.MyDocuments));
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            Add("下载", Path.Combine(userProfile, "Downloads"));
        }
        Add("图片", getFolder(Environment.SpecialFolder.MyPictures));
        Add("音乐", getFolder(Environment.SpecialFolder.MyMusic));
        Add("视频", getFolder(Environment.SpecialFolder.MyVideos));
        return candidates;
    }

    /// <summary>驱动器显示名：有卷标时是「卷标 (C:)」，没有时是「C:」。</summary>
    public static string FormatDriveTitle(string rootPath, string? volumeLabel)
    {
        var drive = rootPath.TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(drive)) drive = rootPath;
        return string.IsNullOrWhiteSpace(volumeLabel) ? drive : $"{volumeLabel.Trim()} ({drive})";
    }

    // 子菜单 Popup 的卡片四周留 10 像素给阴影（与 XAML 里的 Margin 一致），
    // 定位偏移要扣掉这部分，否则可视卡片会离一级卡片/悬停行多出一截。
    private const double SubmenuShadowMargin = 10;
    private const double SubmenuGap = 8;
    private const double SubmenuRowOverlap = 4;

    /// <summary>
    /// 二级子菜单 Popup 以悬停行 Button 为 PlacementTarget、Placement=Right 时的
    /// 偏移量。目标：子菜单可视卡片左缘贴一级卡片右缘外 8 像素，顶缘比悬停行
    /// 顶边高 4 像素（视觉上贴着这一行）。rowRightInCard 是悬停行右缘在一级
    /// 卡片坐标里的 X（卡片边框+内边距之外，通常等于 cardWidth - 5）。
    /// </summary>
    public static (double HorizontalOffset, double VerticalOffset) ComputeSubmenuOffsets(
        double cardWidth,
        double rowRightInCard)
        => (SubmenuGap + (cardWidth - rowRightInCard) - SubmenuShadowMargin,
            -SubmenuRowOverlap - SubmenuShadowMargin);
}
