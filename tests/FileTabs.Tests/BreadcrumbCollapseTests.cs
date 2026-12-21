using System;
using System.Collections.Generic;
using System.IO;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 面包屑折叠与地址栏行纯逻辑（BreadcrumbCollapse）的单元测试。
/// 折叠算法按行为规格验证：隐藏区间从中间层起步，左右交替扩展。
/// </summary>
public sealed class BreadcrumbCollapseTests
{
    private static List<BreadcrumbSegment> Segments(params string[] labels)
    {
        var list = new List<BreadcrumbSegment>();
        var path = string.Empty;
        foreach (var label in labels)
        {
            path = path.Length == 0 ? label : path + "\\" + label;
            list.Add(new BreadcrumbSegment(path, label, 0, label.Length));
        }
        return list;
    }

    // ---------- Plan：折叠纯函数 ----------

    [Fact]
    public void PlanKeepsEverythingWhenWidthIsEnough()
    {
        // 宽度充足：总宽 280 < 400，不折叠。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 80, 60, 90 }, available: 400, ellipsisWidth: 24);
        Assert.False(plan.HasHidden);
        Assert.Equal(-1, plan.HiddenStart);
    }

    [Fact]
    public void PlanCollapsesMiddleLevelsWhenWidthIsShort()
    {
        // 总宽 440，可用 300：从中间层开始藏，藏到 [1,2)（段1、段2）后
        // 440-200+24=264 ≤ 300，首段（盘符）与末段（当前文件夹）保留。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 100, 100, 100, 90 }, available: 300, ellipsisWidth: 24);
        Assert.True(plan.HasHidden);
        Assert.Equal(1, plan.HiddenStart);
        Assert.Equal(2, plan.HiddenCount);
    }

    [Fact]
    public void PlanNeverHidesFirstAndLastSegments()
    {
        // 总宽 440，可用 170：交替扩展到极限（隐藏 1、2、3）后
        // 50+90+24=164 ≤ 170，放得下「盘符 › … › 当前文件夹」，
        // 首段（盘符）与末段（当前文件夹）不被折叠。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 100, 100, 100, 90 }, available: 170, ellipsisWidth: 24);
        Assert.True(plan.HasHidden);
        Assert.Equal(1, plan.HiddenStart);
        Assert.Equal(3, plan.HiddenCount); // 隐藏 1、2、3；段0 与段4 可见
    }

    [Fact]
    public void PlanHidesDriveTooWhenEvenFirstPlusLastOverflows()
    {
        // 总宽 440，可用 150：「盘符+…+当前文件夹」需要 164 > 150，
        // 回退分支把盘符也藏掉（只剩「… › 当前文件夹」）。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 100, 100, 100, 90 }, available: 150, ellipsisWidth: 24);
        Assert.True(plan.HasHidden);
        Assert.Equal(0, plan.HiddenStart);
        Assert.Equal(4, plan.HiddenCount);
    }

    [Fact]
    public void PlanFallsBackToEllipsisPlusCurrentFolderWhenTiny()
    {
        // 3 段且空间极小（30）：中间层不够藏，回退把盘符也藏掉，
        // 只剩「… › 当前文件夹」。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 100, 90 }, available: 30, ellipsisWidth: 24);
        Assert.True(plan.HasHidden);
        Assert.Equal(0, plan.HiddenStart);
        Assert.Equal(2, plan.HiddenCount); // 隐藏 0、1；只有末段可见
    }

    [Fact]
    public void PlanAlternatesLeftAndRightExpansion()
    {
        // n=7，起手藏段3；总宽 160，省略号 24。
        // 可用 70：先左扩 [2,4)（74 > 70），再右扩 [2,5)（64 ≤ 70）→ (2,3)。
        var widths = new double[] { 10, 10, 10, 100, 10, 10, 10 };
        var first = BreadcrumbCollapse.Plan(widths, available: 70, ellipsisWidth: 24);
        Assert.Equal(2, first.HiddenStart);
        Assert.Equal(3, first.HiddenCount);

        // 可用 60：左右各扩一次后仍未放下，下一轮回到左侧 [1,5)（54 ≤ 60）→ (1,4)。
        var second = BreadcrumbCollapse.Plan(widths, available: 60, ellipsisWidth: 24);
        Assert.Equal(1, second.HiddenStart);
        Assert.Equal(4, second.HiddenCount);
    }

    [Fact]
    public void PlanSkipsCollapseForFewerThanThreeSegments()
    {
        // 2 段没有"中间层"可折叠，n<3 直接返回 None。
        var plan = BreadcrumbCollapse.Plan(
            new double[] { 50, 60 }, available: 10, ellipsisWidth: 24);
        Assert.False(plan.HasHidden);
    }

    [Fact]
    public void PlanHiddenWidthNeverExceedsTotalIncludingEllipsis()
    {
        // 折叠后的显示总宽必须单调不劣于全显示（隐藏层换成「…」不会更宽）。
        var widths = new double[] { 50, 120, 130, 110, 90 };
        var plan = BreadcrumbCollapse.Plan(widths, available: 250, ellipsisWidth: 24);
        if (!plan.HasHidden) return;
        double total = 0;
        foreach (var w in widths) total += w;
        double hidden = 0;
        for (var i = plan.HiddenStart; i < plan.HiddenStart + plan.HiddenCount; i++) hidden += widths[i];
        Assert.True(total - hidden + 24 <= total);
    }

    // ---------- CollapseBreadcrumbs：任务卡要求的估算版入口 ----------

    [Fact]
    public void CollapseBreadcrumbsKeepsAllWhenRoomy()
    {
        var segments = Segments("C:\\", "Users", "11713", "Downloads");
        var plan = BreadcrumbCollapse.CollapseBreadcrumbs(segments, availableWidth: 500, segmentWidth: 8);
        Assert.False(plan.HasHidden);
    }

    [Fact]
    public void CollapseBreadcrumbsCarriesCorrectHiddenLevels()
    {
        // segmentWidth=8、基准 8 字符/段：每段估宽 = 标签长度。
        // C:\(3) Users(5) 11713(5) Downloads(9)，总 22，可用 15。
        // 从 mid=1 起藏 [1,2)：22-10+24=36 > 15；只能向右扩到 [1,3)：
        // 22-14+24=32 > 15；盘符左侧无层可藏，回退藏 [0,3)：只剩 Downloads。
        var segments = Segments("C:\\", "Users", "11713", "Downloads");
        var plan = BreadcrumbCollapse.CollapseBreadcrumbs(segments, availableWidth: 15, segmentWidth: 8);
        Assert.True(plan.HasHidden);
        Assert.Equal(0, plan.HiddenStart);
        Assert.Equal(3, plan.HiddenCount);

        var items = BreadcrumbCollapse.BuildDisplayItems(segments, plan);
        Assert.Equal(2, items.Count);
        Assert.IsType<BreadcrumbEllipsis>(items[0]);
        Assert.IsType<BreadcrumbSegment>(items[1]);
        var ellipsis = (BreadcrumbEllipsis)items[0];
        Assert.Equal(3, ellipsis.HiddenSegments.Count);
        Assert.Equal("C:\\", ellipsis.HiddenSegments[0].Label);
        Assert.Equal("Users", ellipsis.HiddenSegments[1].Label);
        Assert.Equal("11713", ellipsis.HiddenSegments[2].Label);
        Assert.Equal("Downloads", ((BreadcrumbSegment)items[1]).Label);
    }

    [Fact]
    public void BuildDisplayItemsWithoutCollapseHasNoEllipsis()
    {
        var segments = Segments("C:\\", "Users", "Downloads");
        var items = BreadcrumbCollapse.BuildDisplayItems(segments, BreadcrumbCollapsePlan.None);
        Assert.Equal(3, items.Count);
        foreach (var item in items)
        {
            Assert.IsType<BreadcrumbSegment>(item);
        }
    }

    [Fact]
    public void BuildDisplayItemsInsertsEllipsisAtPlanPosition()
    {
        var segments = Segments("C:\\", "Users", "11713", "Projects", "FileTabs");
        // 隐藏 [1,3)（Users、11713），显示 C:\ › … › Projects › FileTabs。
        var plan = new BreadcrumbCollapsePlan(1, 2);
        var items = BreadcrumbCollapse.BuildDisplayItems(segments, plan);
        Assert.Equal(4, items.Count);
        Assert.IsType<BreadcrumbSegment>(items[0]);   // C:\（盘符保留）
        Assert.IsType<BreadcrumbEllipsis>(items[1]);
        Assert.IsType<BreadcrumbSegment>(items[2]);   // Projects
        Assert.IsType<BreadcrumbSegment>(items[3]);   // FileTabs（当前文件夹保留）
        var ellipsis = (BreadcrumbEllipsis)items[1];
        Assert.Equal(2, ellipsis.HiddenSegments.Count);
        Assert.Equal("Users", ellipsis.HiddenSegments[0].Label);
        Assert.Equal("11713", ellipsis.HiddenSegments[1].Label);
    }

    // ---------- 同级菜单父目录 ----------

    [Fact]
    public void SiblingMenuParentIsParentFolderOfSegment()
    {
        Assert.Equal(@"C:\Users\11713", BreadcrumbCollapse.SiblingMenuParent(@"C:\Users\11713\Downloads"));
    }

    [Fact]
    public void SiblingMenuParentIsNullForDriveRoot()
    {
        // 盘符段（首段）前的 › 没有父层，保持装饰性。
        Assert.Null(BreadcrumbCollapse.SiblingMenuParent(@"C:\"));
    }

    [Fact]
    public void SiblingMenuParentIsNullForShellLocations()
    {
        Assert.Null(BreadcrumbCollapse.SiblingMenuParent("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));
        Assert.Null(BreadcrumbCollapse.SiblingMenuParent("search-ms:query=x"));
        Assert.Null(BreadcrumbCollapse.SiblingMenuParent(""));
        Assert.Null(BreadcrumbCollapse.SiblingMenuParent(null!));
    }

    [Fact]
    public void SiblingMenuParentWorksForUncPaths()
    {
        Assert.Equal(@"\\server\share", BreadcrumbCollapse.SiblingMenuParent(@"\\server\share\dir"));
    }

    [Fact]
    public void IsFileSystemPathDistinguishesDriveUncAndVirtual()
    {
        Assert.True(BreadcrumbCollapse.IsFileSystemPath(@"C:\Users"));
        Assert.True(BreadcrumbCollapse.IsFileSystemPath(@"\\server\share"));
        Assert.False(BreadcrumbCollapse.IsFileSystemPath("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));
        Assert.False(BreadcrumbCollapse.IsFileSystemPath("search-ms:query=x"));
        Assert.False(BreadcrumbCollapse.IsFileSystemPath(null));
        Assert.False(BreadcrumbCollapse.IsFileSystemPath(""));
    }

    [Fact]
    public void IsSameFolderIgnoresTrailingSeparatorAndCase()
    {
        Assert.True(BreadcrumbCollapse.IsSameFolder(@"C:\Users", @"C:\USERS"));
        Assert.True(BreadcrumbCollapse.IsSameFolder(@"C:\Users", @"C:\Users\"));
        Assert.False(BreadcrumbCollapse.IsSameFolder(@"C:\Users", @"C:\Users\Public"));
    }

    // ---------- 同级文件夹枚举（后台线程版，带 ThreadGuard 断言） ----------

    [Fact]
    public void EnumerateSiblingFoldersListsSortedFoldersOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"filetabs-sibling-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "beta"));
            Directory.CreateDirectory(Path.Combine(root, "alpha"));
            Directory.CreateDirectory(Path.Combine(root, "Alpha2"));
            File.WriteAllText(Path.Combine(root, "file.txt"), "x");

            var listing = BreadcrumbCollapse.EnumerateSiblingFolders(root);

            Assert.False(listing.Failed);
            Assert.Equal(3, listing.Folders.Count); // 文件不进菜单
            Assert.Equal("alpha", listing.Folders[0].Name); // OrdinalIgnoreCase 排序
            Assert.Equal("Alpha2", listing.Folders[1].Name);
            Assert.Equal("beta", listing.Folders[2].Name);
            Assert.StartsWith(root, listing.Folders[2].Path, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void EnumerateSiblingFoldersReportsFailureInsteadOfThrowing()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"filetabs-none-{Guid.NewGuid():N}");
        var listing = BreadcrumbCollapse.EnumerateSiblingFolders(missing);
        Assert.True(listing.Failed);
        Assert.Empty(listing.Folders);
    }
}
