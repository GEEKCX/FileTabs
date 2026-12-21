namespace FileTabs.Tests;

/// <summary>
/// 收藏夹菜单纯逻辑测试：空白双击判定规则、窗口分类、菜单结构与已知文件夹映射。
/// 不创建窗口、不弹 Popup。
/// </summary>
public sealed class FavoriteMenuLogicTests
{
    private static ShellFocusTarget.Window W(long handle, string className, long parent)
        => new(new IntPtr(handle), className, new IntPtr(parent));

    // ---- IsBlankHit：role 链样例来自 Win10 资源管理器 shell 视图实测 ----

    [Theory]
    [InlineData(new[] { 33, 9, 10, 9, 16 })] // Details 视图列表空白
    [InlineData(new[] { 33, 9 })]            // 空目录空白
    [InlineData(new[] { 41, 33, 9 })]        // 空目录提示文字「此文件夹为空。」
    public void BlankHit_IsBlank_OnEmptyListAreas(int[] roles)
    {
        Assert.True(FavoriteMenuLogic.IsBlankHit(roles));
    }

    [Theory]
    [InlineData(new[] { 34, 33, 9 })]        // Details 视图文件项图标
    [InlineData(new[] { 42, 34, 33, 9 })]    // Details 视图文件项文字
    [InlineData(new[] { 40, 34, 20, 33, 9 })] // 图标视图/此电脑分组里的文件项
    [InlineData(new[] { 62, 33, 33, 9 })]    // 列头单元格
    [InlineData(new[] { 33, 33, 9 })]        // 列头右侧空白带（两个 LIST 嵌套）
    [InlineData(new[] { 43, 43, 20, 33, 9 })] // 分组标题折叠按钮
    [InlineData(new[] { 20, 33, 9 })]        // 分组容器
    [InlineData(new[] { 3, 9, 33, 9 })]      // 滚动条
    public void BlankHit_IsNotBlank_OnItemsHeadersGroupsAndScrollbars(int[] roles)
    {
        Assert.False(FavoriteMenuLogic.IsBlankHit(roles));
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 9, 10 })] // 链里没有 LIST
    public void BlankHit_IsConservative_OnUnknownOrEmptyChains(int[] roles)
    {
        Assert.False(FavoriteMenuLogic.IsBlankHit(roles));
    }

    // ---- IsFileListWindow：窗口树样例来自真实 ExplorerBrowser ----

    private static ShellFocusTarget.Window[] ListChain() =>
    [
        W(10, "DirectUIHWND", 9),          // 内层文件列表（消息目标）
        W(9, "SHELLDLL_DefView", 8),
        W(8, "CtrlNotifySink", 7),
        W(7, "DirectUIHWND", 6),           // 外层框架
        W(6, "DUIViewWndClassName", 5),
        W(5, "ExplorerBrowserControl", 0),
    ];

    [Fact]
    public void FileListWindow_AcceptsInnerDirectUiUnderDefView()
    {
        Assert.True(FavoriteMenuLogic.IsFileListWindow(ListChain()));
        // 列表 DirectUIHWND 与 DefView 之间隔着 CtrlNotifySink 也算。
        var withSink = new[]
        {
            W(20, "DirectUIHWND", 19),
            W(19, "CtrlNotifySink", 9),
            W(9, "SHELLDLL_DefView", 8),
            W(7, "DirectUIHWND", 6),
        };
        Assert.True(FavoriteMenuLogic.IsFileListWindow(withSink));
    }

    [Fact]
    public void FileListWindow_RejectsNavigationTreeOuterFrameAndScrollBars()
    {
        // 导航树（NamespaceTreeControl 下）
        Assert.False(FavoriteMenuLogic.IsFileListWindow(new[]
        {
            W(30, "SysTreeView32", 31),
            W(31, "NamespaceTreeControl", 32),
            W(32, "CtrlNotifySink", 7),
            W(7, "DirectUIHWND", 6),
            W(6, "DUIViewWndClassName", 5),
        }));
        // 外层 DirectUIHWND（浏览器框架）
        Assert.False(FavoriteMenuLogic.IsFileListWindow(new[]
        {
            W(7, "DirectUIHWND", 6),
            W(6, "DUIViewWndClassName", 5),
            W(5, "ExplorerBrowserControl", 0),
        }));
        // 滚动条：消息目标是 ScrollBar 而非 DirectUIHWND
        Assert.False(FavoriteMenuLogic.IsFileListWindow(new[]
        {
            W(40, "ScrollBar", 41),
            W(41, "CtrlNotifySink", 10),
            W(10, "DirectUIHWND", 9),
            W(9, "SHELLDLL_DefView", 8),
        }));
        // NamespaceTreeControl 之下的 DirectUIHWND 也不算
        Assert.False(FavoriteMenuLogic.IsFileListWindow(new[]
        {
            W(50, "DirectUIHWND", 31),
            W(31, "NamespaceTreeControl", 32),
            W(9, "SHELLDLL_DefView", 8),
        }));
        Assert.False(FavoriteMenuLogic.IsFileListWindow(Array.Empty<ShellFocusTarget.Window>()));
    }

    // ---- 一级菜单结构 ----

    [Fact]
    public void PrimaryEntries_MatchReferenceLayout()
    {
        var entries = FavoriteMenuLogic.BuildPrimaryEntries();
        var visible = entries.Where(e => !e.IsSeparator).ToList();

        Assert.Equal(
            new[] { "快速访问", "此电脑", "我的文档", "历史记录", "当前打开的文件夹", "PowerShell", "命令", "选项" },
            visible.Select(e => e.Title).ToArray());
        Assert.Equal(
            new[]
            {
                FavoriteMenuAction.QuickAccess, FavoriteMenuAction.ThisPc, FavoriteMenuAction.Documents,
                FavoriteMenuAction.History, FavoriteMenuAction.OpenFolders, FavoriteMenuAction.PowerShell,
                FavoriteMenuAction.Commands, FavoriteMenuAction.Options,
            },
            visible.Select(e => e.Action).ToArray());
        // 带子菜单的项右侧显示 › 箭头；PowerShell / 选项 直接执行。
        Assert.Equal(
            new[] { true, true, true, true, true, false, true, false },
            visible.Select(e => e.HasSubmenu).ToArray());
        // 分隔线把 8 项分成 4 组：快速访问/此电脑/我的文档 | 历史记录/当前打开的文件夹 | PowerShell/命令 | 选项。
        Assert.Equal(
            new[] { false, false, false, true, false, false, true, false, false, true, false },
            entries.Select(e => e.IsSeparator).ToArray());
    }

    [Fact]
    public void PrimaryEntries_AllHaveDistinctIcons()
    {
        var visible = FavoriteMenuLogic.BuildPrimaryEntries().Where(e => !e.IsSeparator).ToList();
        Assert.All(visible, e => Assert.NotEqual(LucideIconKind.None, e.Icon));
        Assert.Equal(visible.Count, visible.Select(e => e.Icon).Distinct().Count());
    }

    [Theory]
    [InlineData(LucideIconKind.Star)]
    [InlineData(LucideIconKind.Settings)]
    [InlineData(LucideIconKind.ChevronRight)]
    [InlineData(LucideIconKind.Code)]
    [InlineData(LucideIconKind.Wrench)]
    public void NewStrokeIcons_HaveRenderableGeometry(LucideIconKind kind)
    {
        Assert.True(LucideIcon.TryGetBounds(kind, out var bounds));
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
    }

    // ---- 「我的文档」子菜单 ----

    [Fact]
    public void KnownFolders_FiltersMissingAndDeduplicates()
    {
        var folders = new Dictionary<Environment.SpecialFolder, string>
        {
            [Environment.SpecialFolder.DesktopDirectory] = @"C:\Users\u\Desktop",
            [Environment.SpecialFolder.MyDocuments] = @"C:\Users\u\Documents",
            [Environment.SpecialFolder.MyPictures] = @"C:\Users\u\Pictures",
            [Environment.SpecialFolder.MyMusic] = @"C:\Users\u\Music",
            [Environment.SpecialFolder.MyVideos] = @"C:\Users\u\Videos",
        };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Users\u\Desktop",
            @"C:\Users\u\Documents",
            @"C:\Users\u\Downloads",
            @"C:\Users\u\Music",
        };

        var entries = FavoriteMenuLogic.BuildKnownFolderEntries(
            folder => folders.TryGetValue(folder, out var path) ? path : string.Empty,
            @"C:\Users\u",
            existing.Contains);

        Assert.Equal(new[] { "桌面", "文档", "下载", "音乐" }, entries.Select(e => e.Title).ToArray());
        Assert.Equal(@"C:\Users\u\Downloads", entries[2].Path);
    }

    [Fact]
    public void KnownFolders_SkipsDownloads_WhenUserProfileMissing_AndHandlesDuplicates()
    {
        var entries = FavoriteMenuLogic.BuildKnownFolderEntries(
            _ => @"C:\Same",
            userProfile: string.Empty,
            directoryExists: _ => true);

        Assert.Single(entries);
        Assert.Equal("桌面", entries[0].Title);
    }

    [Theory]
    [InlineData(@"C:\", "OS", "OS (C:)")]
    [InlineData(@"D:\", "", "D:")]
    [InlineData(@"E:\", "   ", "E:")]
    [InlineData(@"F:\", null, "F:")]
    [InlineData(@"C:\", " 数据 ", "数据 (C:)")]
    public void DriveTitle_UsesVolumeLabelWhenPresent(string root, string? label, string expected)
    {
        Assert.Equal(expected, FavoriteMenuLogic.FormatDriveTitle(root, label));
    }

    [Fact]
    public void SubmenuOffsets_AlignCardToRowRightAndTop()
    {
        // 一级卡片宽 210，悬停行右缘在卡片坐标 205（卡片边框 1 + 内边距 4）。
        // 子菜单卡片在 Popup 内有 10px 阴影留白：Placement=Right 时 Popup 左缘
        // = 行右缘 + H，可视卡片左缘 = Popup 左缘 + 10，要求落在卡片右缘外 8px：
        // 205 + H + 10 = 210 + 8 → H = 3；同理可视顶缘 = 行顶 + V + 10，要求比
        // 行顶高 4px → V = -14。
        var (horizontal, vertical) = FavoriteMenuLogic.ComputeSubmenuOffsets(210, 205);
        Assert.Equal(3, horizontal, 3);
        Assert.Equal(-14, vertical, 3);
    }

    [Fact]
    public void DoubleClickSecondPress_AcceptsPressWithinTimeAndDistance()
    {
        Assert.True(FavoriteMenuLogic.IsDoubleClickSecondPress(
            10_000, 10_300, 500, 100, 100, 102, 103, 4, 4));
    }

    [Fact]
    public void DoubleClickSecondPress_RejectsSlowPress()
    {
        Assert.False(FavoriteMenuLogic.IsDoubleClickSecondPress(
            10_000, 10_501, 500, 100, 100, 100, 100, 4, 4));
    }

    [Fact]
    public void DoubleClickSecondPress_RejectsDistantPress()
    {
        Assert.False(FavoriteMenuLogic.IsDoubleClickSecondPress(
            10_000, 10_100, 500, 100, 100, 106, 100, 4, 4));
    }

    [Fact]
    public void DoubleClickSecondPress_RejectsMissingFirstClick()
    {
        Assert.False(FavoriteMenuLogic.IsDoubleClickSecondPress(
            0, 10_100, 500, 100, 100, 100, 100, 4, 4));
    }

    [Fact]
    public void DoubleClickSecondPress_HandlesTickCountWrap()
    {
        // TickCount 每约 49 天绕回一次：差值要用 uint 环绕计算。
        Assert.True(FavoriteMenuLogic.IsDoubleClickSecondPress(
            uint.MaxValue - 100, 200, 500, 100, 100, 100, 100, 4, 4));
    }
}
