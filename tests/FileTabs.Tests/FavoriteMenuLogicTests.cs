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

    // ---- 面板内容 ----

    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0);

    private static List<Bookmark> Bookmarks(int count)
        => Enumerable.Range(1, count).Select(i => new Bookmark { Name = $"b{i}", Path = $@"D:\b{i}" }).ToList();

    private static RecentLocation Visit(string path, double hoursAgo, int visits = 1)
        => new() { Path = path, VisitedAt = Now.AddHours(-hoursAgo), VisitCount = visits };

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(6, 6, 0)]
    [InlineData(7, 7, 0)]
    [InlineData(30, 6, 24)]
    public void Content_KeepsBookmarkOrderAndOverflow(int total, int shown, int more)
    {
        var bookmarks = Bookmarks(total);
        var content = FavoriteMenuLogic.BuildContent(bookmarks, [], @"C:\", Now);
        Assert.Equal(shown, content.Bookmarks.Count);
        Assert.Equal(more, content.MoreBookmarks.Count);
        Assert.Equal(bookmarks, content.Bookmarks.Concat(content.MoreBookmarks));
    }

    [Fact]
    public void Content_RecentSkipsCurrentShownBookmarksAndMissing()
    {
        var history = new List<RecentLocation>
        {
            Visit(@"C:\here", 0), Visit(@"d:\B1\", 0.1), Visit(@"C:\gone", 0.2),
            Visit(@"C:\a", 0.3), Visit(@"C:\b", 0.4), Visit(@"C:\once", 1),
            Visit(@"C:\often", 30, 50), Visit(@"C:\some", 30, 8), Visit(@"C:\old", 2000),
        };
        var content = FavoriteMenuLogic.BuildContent(Bookmarks(2), history, @"C:\HERE\", Now, p => p == @"C:\gone");
        Assert.Equal([@"C:\a", @"C:\b", @"C:\often", @"C:\some"], content.Recent.Select(r => r.Path));
    }

    [Fact]
    public void Content_OldHistoryIsRankedByUsage()
    {
        var content = FavoriteMenuLogic.BuildContent([], [Visit(@"C:\once", 48), Visit(@"C:\often", 50, 20)], @"C:\", Now);
        Assert.Equal(@"C:\often", content.Recent[0].Path);
    }

    [Fact]
    public void FitCount_ReservesRoomForOverflow()
    {
        Assert.Equal(3, FavoriteMenuLogic.FitCount([40, 40, 40], 200, 4, 30));
        Assert.Equal(2, FavoriteMenuLogic.FitCount([40, 40, 40], 120, 4, 30));
        Assert.Equal(0, FavoriteMenuLogic.FitCount([40], 50, 4, 30));
    }

    [Theory]
    [InlineData(@"D:\Work", @"D:\Work")]
    [InlineData(@"C:\Users\someone\Documents\Projects\alpha", @"…\Projects\alpha")]
    public void ShortParent_KeepsTheNearestFolders(string parent, string expected)
        => Assert.Equal(expected, FavoriteMenuLogic.ShortParent(parent));

    [Theory]
    [InlineData(@"D:\Work\alpha", @"…\Work\alpha")]
    [InlineData(@"…\Work\alpha", @"…\alpha")]
    [InlineData(@"…\alpha", null)]
    [InlineData(@"D:\", null)]
    public void ShorterParent_DropsTheOutermostFolder(string parent, string? expected)
        => Assert.Equal(expected, FavoriteMenuLogic.ShorterParent(parent));

    [Fact]
    public void Commands_FollowPaneState()
    {
        Assert.DoesNotContain(FavoriteMenuLogic.BuildCommands(false, false), c => c.Action == ShortcutAction.TogglePaneSync);
        Assert.Contains(FavoriteMenuLogic.BuildCommands(true, false), c => c.Action == ShortcutAction.TogglePaneSync);
        Assert.All(FavoriteMenuLogic.BuildCommands(true, true), c => Assert.NotEqual(LucideIconKind.None, c.Icon));
        Assert.False(FavoriteMenuLogic.ShowExtension("quick-look"));
        Assert.True(FavoriteMenuLogic.ShowExtension("folder-cleanup"));
    }

    [Fact]
    public void HeadingToSubmenu_AcceptsDiagonalMovesOnly()
    {
        Assert.True(FavoriteMenuLogic.IsHeadingToSubmenu((100, 50), (200, 90), 300, 40, 300));
        Assert.False(FavoriteMenuLogic.IsHeadingToSubmenu((100, 50), (100, 90), 300, 40, 300));
        Assert.False(FavoriteMenuLogic.IsHeadingToSubmenu((100, 50), (80, 90), 300, 40, 300));
        Assert.True(FavoriteMenuLogic.IsHeadingToSubmenu((200, 50), (100, 90), 0, 40, 300));
    }

    [Theory]
    [InlineData(-1, 1, 4, 0)]
    [InlineData(-1, -1, 4, 3)]
    [InlineData(3, 1, 4, 0)]
    [InlineData(0, -1, 4, 3)]
    [InlineData(0, 1, 0, -1)]
    public void Step_Wraps(int index, int delta, int count, int expected)
        => Assert.Equal(expected, FavoriteMenuLogic.Step(index, delta, count));

    [Theory]
    [InlineData(BlankDoubleClickAction.ShowPanel)]
    [InlineData(BlankDoubleClickAction.GoUp)]
    [InlineData(BlankDoubleClickAction.None)]
    public void DoubleClickAction_RoundTrips(BlankDoubleClickAction action)
    {
        var (enabled, goUp) = FavoriteMenuLogic.StoreDoubleClick(action);
        Assert.Equal(action, FavoriteMenuLogic.ResolveDoubleClick(enabled, goUp));
    }

    [Fact]
    public void DoubleClickAction_HonorsLegacySwitch()
    {
        var settings = new AppSettings();
        Assert.Equal(BlankDoubleClickAction.ShowPanel,
            FavoriteMenuLogic.ResolveDoubleClick(settings.EnableFavoritesMenu, settings.BlankDoubleClickGoesUp));
        Assert.Equal(BlankDoubleClickAction.None, FavoriteMenuLogic.ResolveDoubleClick(false, false));
    }

    // ---- 常用位置 ----

    [Fact]
    public void KnownFolders_UsesGivenDownloadsAndFiltersMissing()
    {
        var folders = new Dictionary<Environment.SpecialFolder, string>
        {
            [Environment.SpecialFolder.DesktopDirectory] = @"C:\Users\u\Desktop",
            [Environment.SpecialFolder.MyDocuments] = @"C:\Users\u\Documents",
            [Environment.SpecialFolder.MyPictures] = @"C:\Users\u\Pictures",
            [Environment.SpecialFolder.MyMusic] = @"C:\Users\u\Music",
        };
        var entries = FavoriteMenuLogic.BuildKnownFolderEntries(
            folder => folders.TryGetValue(folder, out var path) ? path : string.Empty,
            @"E:\Moved",
            path => !path.EndsWith("Pictures"));

        Assert.Equal(["桌面", "下载", "文档", "音乐"], entries.Select(e => e.Title));
        Assert.Equal(@"E:\Moved", entries[1].Path);
    }

    [Fact]
    public void KnownFolders_SkipsMissingDownloadsAndDuplicates()
    {
        var entries = FavoriteMenuLogic.BuildKnownFolderEntries(_ => @"C:\Same", null, _ => true);
        Assert.Equal("桌面", Assert.Single(entries).Title);
    }

    [Fact]
    public void DownloadsPath_ComesFromTheShell()
        => Assert.True(System.IO.Path.IsPathFullyQualified(BackgroundPathProbe.DownloadsPath() ?? ""));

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

    private static readonly (double, double, double, double) Screen = (0, 0, 1920, 1040);

    [Fact]
    public void PlaceCard_FlipsAwayFromScreenEdges()
    {
        Assert.Equal((104d, 104d), FavoriteMenuLogic.PlaceCard((100, 100), (300, 400), Screen));
        Assert.Equal((1596d, 596d), FavoriteMenuLogic.PlaceCard((1900, 1000), (300, 400), Screen));
        // 上下都放不下时贴住工作区上沿。
        Assert.Equal(0d, FavoriteMenuLogic.PlaceCard((100, 500), (300, 800), Screen).Y);
    }

    [Fact]
    public void PlaceSubmenu_PrefersRightAndStaysOnScreen()
    {
        Assert.Equal((304d, 95d), FavoriteMenuLogic.PlaceSubmenu((100, 100, 300, 400), 100, (200, 200), Screen));
        Assert.Equal(-204d, FavoriteMenuLogic.PlaceSubmenu((1600, 100, 300, 400), 100, (200, 200), Screen).X);
        Assert.Equal(240d, FavoriteMenuLogic.PlaceSubmenu((100, 600, 300, 400), 350, (200, 200), Screen).Y);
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
