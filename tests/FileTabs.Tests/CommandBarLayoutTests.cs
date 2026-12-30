namespace FileTabs.Tests;

public sealed class CommandBarLayoutTests
{
    [Fact]
    public void WideWindow_ShowsEverything()
        => Assert.Equal(new CommandBarPlan(true, true, true, 4), CommandBarLayout.Compute(984, false, 4));

    [Fact]
    public void Narrowing_HidesLabelsBeforeAnyButton()
    {
        var plan = CommandBarLayout.Compute(480, false, 0);
        Assert.False(plan.ShowLabels);
        Assert.True(plan.ShowTools);
        Assert.True(plan.ShowUtilities);
    }

    [Fact]
    public void Narrowing_MovesToolsBeforeUtilities()
    {
        Assert.Equal(new CommandBarPlan(false, false, true, 0), CommandBarLayout.Compute(420, false, 0));
        Assert.Equal(new CommandBarPlan(false, false, false, 0), CommandBarLayout.Compute(350, false, 0));
    }

    [Theory]
    [InlineData(504, false, 0)]
    [InlineData(504, true, 7)]
    [InlineData(600, true, 7)]
    [InlineData(800, false, 7)]
    public void Plan_FitsTheAvailableWidth(double width, bool sync, int extensions)
    {
        var plan = CommandBarLayout.Compute(width, sync, extensions);
        var used = (9 + (sync ? 1 : 0)) * CommandBarLayout.Slot + CommandBarLayout.Separator
            + (plan.ShowLabels ? CommandBarLayout.Labels : 0)
            + (plan.ShowTools ? CommandBarLayout.Group : 0)
            + (plan.ShowUtilities ? CommandBarLayout.Group : 0);
        if (extensions > 0)
        {
            var slots = plan.VisibleExtensions + (plan.VisibleExtensions < extensions ? 1 : 0);
            used += slots * CommandBarLayout.Slot + CommandBarLayout.Separator;
        }
        Assert.True(used <= width, $"{used} > {width}");
    }

    [Fact]
    public void UnknownWidth_KeepsTheFullLayout()
        => Assert.Equal(new CommandBarPlan(true, true, true, 3), CommandBarLayout.Compute(0, false, 3));

    [Theory]
    [InlineData(@"D:\Projects\Assets", "Assets", @"D:\Projects")]
    [InlineData(@"D:\Projects\", "Projects", @"D:\")]
    [InlineData(@"D:\", @"D:\", "")]
    [InlineData(@"\\server", @"\\server", "")]
    [InlineData(@"\\server\share", "share", @"\\server")]
    public void PaneHeader_PutsTheFolderNameFirst(string path, string name, string parent)
        => Assert.Equal((name, parent), BreadcrumbCollapse.SplitForHeader(path, path));

    [Fact]
    public void PaneHeader_KeepsVirtualFolderNames()
        => Assert.Equal(("此电脑", ""), BreadcrumbCollapse.SplitForHeader(BrowserTab.ThisPc, "此电脑"));

    [Fact]
    public void EveryIcon_HasGeometryInsideTheCanvas()
    {
        foreach (var kind in Enum.GetValues<LucideIconKind>())
        {
            if (kind == LucideIconKind.None) continue;
            Assert.True(LucideIcon.TryGetBounds(kind, out var bounds), kind.ToString());
            // Lucide 图标四周留 2 格边距；越界通常说明某段圆弧画反了。
            var inset = kind == LucideIconKind.FolderFilled ? 0 : 1.5;
            Assert.True(bounds.Left >= inset && bounds.Top >= inset
                && bounds.Right <= 24 - inset && bounds.Bottom <= 24 - inset,
                $"{kind}: {bounds}");
        }
    }
}
