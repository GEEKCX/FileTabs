namespace FileTabs;

/// <summary>文件列表空白处双击后做什么。</summary>
public enum BlankDoubleClickAction
{
    ShowPanel,
    GoUp,
    None,
}

/// <summary>书签面板里一个可导航到的目标（名称 + 路径）。</summary>
public sealed record FavoriteMenuTarget(string Title, string Path);

/// <summary>书签面板主界面上直接列出的内容。</summary>
internal sealed record FavoriteMenuContent(
    IReadOnlyList<Bookmark> Bookmarks,
    IReadOnlyList<Bookmark> MoreBookmarks,
    IReadOnlyList<RecentLocation> Recent);

/// <summary>
/// 书签面板的纯数据逻辑：空白双击判定规则、面板内容、已知文件夹映射。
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

    public const int MaxBookmarks = 6;
    public const int MaxRecent = 4;

    // ---------- 双击行为 ----------

    /// <summary>旧配置只有开关；开关关掉且没有选「返回上一级」时就是关闭。</summary>
    public static BlankDoubleClickAction ResolveDoubleClick(bool enabled, bool goUp)
        => enabled ? BlankDoubleClickAction.ShowPanel
            : goUp ? BlankDoubleClickAction.GoUp
            : BlankDoubleClickAction.None;

    public static (bool Enabled, bool GoUp) StoreDoubleClick(BlankDoubleClickAction action)
        => (action == BlankDoubleClickAction.ShowPanel, action == BlankDoubleClickAction.GoUp);

    // ---------- 面板内容 ----------

    /// <summary>
    /// 书签保持书签栏的顺序，前 6 个直接列出，其余收进「更多书签」。
    /// 最近访问跳过当前文件夹、已列出的书签和已知失效的位置。
    /// </summary>
    internal static FavoriteMenuContent BuildContent(
        IEnumerable<Bookmark> bookmarks,
        IReadOnlyList<RecentLocation> history,
        string? currentPath,
        DateTime now,
        Func<string, bool>? isMissing = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = bookmarks
            .Where(b => !string.IsNullOrWhiteSpace(b.Path) && seen.Add(HistoryLogic.Key(b.Path)))
            .ToList();
        // 只多出一个时直接列出，不为一项单独占一行「更多书签」。
        var shown = all.Count == MaxBookmarks + 1 ? all.Count : Math.Min(all.Count, MaxBookmarks);
        var visible = all.Take(shown).ToList();

        var skip = new HashSet<string>(visible.Select(b => HistoryLogic.Key(b.Path)), StringComparer.OrdinalIgnoreCase);
        skip.Add(HistoryLogic.Key(currentPath));
        var candidates = history
            .Where(item => !string.IsNullOrWhiteSpace(item.Path)
                && skip.Add(HistoryLogic.Key(item.Path))
                && isMissing?.Invoke(item.Path) != true)
            .ToList();
        // 刚离开的两个文件夹排在前面，方便来回切换；其余按常用度排。
        var head = candidates.Take(2).TakeWhile(item => now - item.VisitedAt < TimeSpan.FromHours(12)).Count();
        var recent = candidates.Take(head)
            .Concat(HistoryLogic.RankByUsage(candidates.Skip(head), now))
            .Take(MaxRecent)
            .ToList();
        return new FavoriteMenuContent(visible, all.Skip(shown).ToList(), recent);
    }

    /// <summary>给末尾的「…」留出位置后，一行里能放下几个小按钮。</summary>
    public static int FitCount(IReadOnlyList<double> widths, double available, double gap, double overflowWidth)
    {
        var used = overflowWidth;
        for (var i = 0; i < widths.Count; i++)
        {
            used += widths[i] + gap;
            if (used > available) return i;
        }
        return widths.Count;
    }

    /// <summary>
    /// 上级路径太长时保留末尾几级，同名文件夹靠紧挨着的上级区分。
    /// </summary>
    public static string ShortParent(string parent, int budget = 22)
    {
        static int Width(string text) => text.Sum(c => c > 0x2E7F ? 2 : 1);
        if (Width(parent) <= budget) return parent;
        var parts = parent.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1) return parent;
        var tail = parts[^1];
        var index = parts.Length - 2;
        while (index > 0 && Width(parts[index]) + 1 + Width(tail) + 2 <= budget)
        {
            tail = parts[index] + "\\" + tail;
            index--;
        }
        return "…\\" + tail;
    }

    /// <summary>再去掉最前面一级；只剩一级时返回 null。</summary>
    public static string? ShorterParent(string parent)
    {
        var parts = parent.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var start = parts.Length > 0 && parts[0] == "…" ? 1 : 0;
        return parts.Length - start <= 1 ? null : "…\\" + string.Join('\\', parts.Skip(start + 1));
    }

    /// <summary>「更多命令」里和当前文件夹相关的操作。</summary>
    public static IReadOnlyList<(ShortcutAction Action, string Title, LucideIconKind Icon)> BuildCommands(
        bool dualPane, bool paneSync)
    {
        var commands = new List<(ShortcutAction, string, LucideIconKind)>
        {
            (ShortcutAction.Up, "返回上一级", LucideIconKind.ArrowUp),
            (ShortcutAction.Refresh, "刷新", LucideIconKind.RefreshCw),
            (ShortcutAction.DuplicateTab, "在新标签页打开当前文件夹", LucideIconKind.ExternalLink),
            (ShortcutAction.ToggleDualPane, dualPane ? "关闭双栏视图" : "开启双栏视图", LucideIconKind.Columns2),
        };
        if (dualPane)
        {
            commands.Add((ShortcutAction.TogglePaneSync, paneSync ? "关闭双栏联动" : "开启双栏联动", LucideIconKind.ArrowLeftRight));
        }
        return commands;
    }

    /// <summary>快速预览要先选中文件，双击空白处时没有选中项。</summary>
    public static bool ShowExtension(string id) => id != "quick-look";

    /// <summary>
    /// 鼠标是否正斜着移向已打开的子菜单：落在「上一个位置」与子菜单近侧
    /// 上下两角围成的三角形里。
    /// </summary>
    public static bool IsHeadingToSubmenu(
        (double X, double Y) from, (double X, double Y) to,
        double edgeX, double top, double bottom)
    {
        var toward = edgeX >= from.X ? to.X - from.X : from.X - to.X;
        if (toward <= 0) return false;
        static double Side((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
            => (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        (double, double) upper = (edgeX, top - 8), lower = (edgeX, bottom + 8);
        var d1 = Side(to, from, upper);
        var d2 = Side(to, upper, lower);
        var d3 = Side(to, lower, from);
        return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
    }

    /// <summary>方向键移动后的下标，首尾相接；还没选中时向下取第一项、向上取最后一项。</summary>
    public static int Step(int index, int delta, int count)
    {
        if (count <= 0) return -1;
        if (index < 0 || index >= count) return delta > 0 ? 0 : count - 1;
        return ((index + delta) % count + count) % count;
    }

    /// <summary>
    /// 常用位置：常见已知文件夹，前三个直接显示在面板上。downloads 由调用方
    /// 通过系统接口取得，用户把下载目录移到别处也能找对。
    /// 只返回存在且去重后的目录；不存在/取不到路径的项不显示，避免点了没反应。
    /// </summary>
    public static IReadOnlyList<FavoriteMenuTarget> BuildKnownFolderEntries(
        Func<Environment.SpecialFolder, string> getFolder,
        string? downloads,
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
        Add("下载", downloads);
        Add("文档", getFolder(Environment.SpecialFolder.MyDocuments));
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

    /// <summary>
    /// 子菜单卡片左上角相对主卡片左上角的位置。优先放右侧，放不下放左侧；
    /// 首行与触发行对齐，并整体留在工作区内。
    /// </summary>
    public static (double X, double Y) PlaceSubmenu(
        (double Left, double Top, double Width, double Height) card,
        double rowTop,
        (double Width, double Height) submenu,
        (double Left, double Top, double Right, double Bottom) work)
    {
        const double gap = 4, overlap = 5;
        var x = card.Left + card.Width + gap;
        if (x + submenu.Width > work.Right)
        {
            var left = card.Left - gap - submenu.Width;
            x = left >= work.Left ? left : Math.Max(work.Left, work.Right - submenu.Width);
        }
        var y = Math.Max(work.Top, Math.Min(card.Top + rowTop - overlap, work.Bottom - submenu.Height));
        return (x - card.Left, y - card.Top);
    }

    /// <summary>主卡片左上角：默认在鼠标右下方，放不下就翻到另一侧。</summary>
    public static (double X, double Y) PlaceCard(
        (double X, double Y) anchor,
        (double Width, double Height) card,
        (double Left, double Top, double Right, double Bottom) work)
    {
        const double gap = 4;
        var x = anchor.X + gap;
        if (x + card.Width > work.Right) x = anchor.X - gap - card.Width;
        var y = anchor.Y + gap;
        if (y + card.Height > work.Bottom) y = anchor.Y - gap - card.Height;
        return (Math.Max(work.Left, Math.Min(x, work.Right - card.Width)),
            Math.Max(work.Top, Math.Min(y, work.Bottom - card.Height)));
    }
}
