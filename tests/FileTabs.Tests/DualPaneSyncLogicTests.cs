using FileTabs;

namespace FileTabs.Tests;

public sealed class DualPaneSyncLogicTests
{
    [Fact]
    public void FollowsOnlyWhenEnabledAndPanesDiffer()
    {
        Assert.True(DualPaneSyncLogic.ShouldFollow(true, true, @"C:\Windows", @"D:\Projects"));
        // 关闭联动 / 不是双栏 / 领导者路径为空都不跟随。
        Assert.False(DualPaneSyncLogic.ShouldFollow(false, true, @"C:\Windows", @"D:\Projects"));
        Assert.False(DualPaneSyncLogic.ShouldFollow(true, false, @"C:\Windows", @"D:\Projects"));
        Assert.False(DualPaneSyncLogic.ShouldFollow(true, true, null, @"D:\Projects"));
        Assert.False(DualPaneSyncLogic.ShouldFollow(true, true, "  ", @"D:\Projects"));
    }

    [Fact]
    public void SamePathIgnoresCaseAndTrailingSeparator()
    {
        Assert.True(DualPaneSyncLogic.SamePath(@"C:\Windows\", @"c:\windows"));
        Assert.True(DualPaneSyncLogic.SamePath(@"D:\Projects\FileTabs\", @"D:\Projects\FileTabs"));
        Assert.False(DualPaneSyncLogic.SamePath(@"C:\Windows", @"C:\Windows\System32"));
        Assert.False(DualPaneSyncLogic.SamePath(null, @"C:\Windows"));
        Assert.False(DualPaneSyncLogic.SamePath(@"C:\Windows", null));
        Assert.True(DualPaneSyncLogic.SamePath(null, null));
    }

    [Fact]
    public void AlreadyInSameFolderDoesNotFollow()
    {
        // 两个窗格已经在同一目录时不能再导航（会白刷新一次并闪烁）。
        Assert.False(DualPaneSyncLogic.ShouldFollow(true, true,
            @"C:\Windows\", @"c:\WINDOWS"));
    }

    [Fact]
    public void ExpectedNavigationIsConsumedOnceAndOnlyOnMatch()
    {
        string? expected = @"C:\Windows";

        // 还没到：不消费，槽保留（预期那次导航不能提前丢掉）。
        Assert.False(DualPaneSyncLogic.ConsumeExpectedNavigation(ref expected, @"C:\Users"));
        Assert.Equal(@"C:\Windows", expected);

        // 到了：消费并清空，调用方据此跳过反向同步。
        Assert.True(DualPaneSyncLogic.ConsumeExpectedNavigation(ref expected, @"c:\windows\"));
        Assert.Null(expected);

        // 已消费：同一条导航再次到达时不会重复拦载（不会把用户手动的
        // 导航当成联动引起的）。
        Assert.False(DualPaneSyncLogic.ConsumeExpectedNavigation(ref expected, @"C:\Windows"));
    }

    [Fact]
    public void InitialRestoreNavigationNeverPullsTheActiveTab()
    {
        // 副窗格从持久化路径建出来时，第一趟导航只是「回到原位」，
        // 不能把当前激活标签一起导航到 SecondPanePath。
        Assert.False(DualPaneSyncLogic.ShouldFollowOnNavigation(
            true, true, isInitialNavigation: true,
            @"D:\Projects\FileTabs", @"C:\Windows"));

        // 之后的导航才按正常的联动规则判断。
        Assert.True(DualPaneSyncLogic.ShouldFollowOnNavigation(
            true, true, isInitialNavigation: false,
            @"D:\Projects\FileTabs", @"C:\Windows"));
        Assert.False(DualPaneSyncLogic.ShouldFollowOnNavigation(
            true, true, isInitialNavigation: false,
            @"D:\Projects\FileTabs", @"D:\Projects\FileTabs\"));
    }

    [Fact]
    public void InitialRestoreGuardStillHonoursDisabledOrSinglePane()
    {
        // 关闭联动 / 非双栏 / 空路径时，即使是「非首次导航」也不能跟随。
        Assert.False(DualPaneSyncLogic.ShouldFollowOnNavigation(
            false, true, isInitialNavigation: false,
            @"C:\Windows", @"D:\Projects"));
        Assert.False(DualPaneSyncLogic.ShouldFollowOnNavigation(
            true, false, isInitialNavigation: false,
            @"C:\Windows", @"D:\Projects"));
        Assert.False(DualPaneSyncLogic.ShouldFollowOnNavigation(
            true, true, isInitialNavigation: false,
            null, @"D:\Projects"));
    }

    [Fact]
    public void ClearedExpectationNeverConsumes()
    {
        string? expected = null;
        Assert.False(DualPaneSyncLogic.ConsumeExpectedNavigation(ref expected, @"C:\Windows"));
        Assert.Null(expected);
    }

    [Fact]
    public void TwoPanePingPongTerminates()
    {
        // 模拟 A→B 与 B→A 的双向同步：只要每次导航前写入对方的预期槽，
        // 另一个窗格的导航就会消费它并停止，不会无限来回。
        string? expectedPrimary = null;
        string? expectedSecondary = null;
        var steps = 0;

        // 用户在主窗格导航到 D:\A。
        Assert.False(DualPaneSyncLogic.ConsumeExpectedNavigation(
            ref expectedPrimary, @"D:\A"));

        // 副窗格跟随（相当于导航前写入预期）。
        expectedSecondary = DualPaneSyncLogic.NormalizePath(@"D:\A");
        steps++;

        // 副窗格导航完成：被预期导航拦截，不反推主窗格。
        Assert.True(DualPaneSyncLogic.ConsumeExpectedNavigation(
            ref expectedSecondary, @"D:\A"));
        Assert.Null(expectedSecondary);
        Assert.Null(expectedPrimary);

        // 只有一步联动导航发生，没有循环。
        Assert.Equal(1, steps);
    }

    [Fact]
    public void PaneRebuildNavigationSuppressesFollow()
    {
        // 切换详细信息 / 预览窗格会让 shell 先跳到临时位置再回来；这一趟
        // 不是用户导航，联动必须忽略，否则另一窗格被带到临时目录。
        Assert.True(DualPaneSyncLogic.ShouldSkipFollowForPaneRebuild(
            primaryRebuilding: true, secondaryRebuilding: false));
        Assert.True(DualPaneSyncLogic.ShouldSkipFollowForPaneRebuild(
            primaryRebuilding: false, secondaryRebuilding: true));
        Assert.True(DualPaneSyncLogic.ShouldSkipFollowForPaneRebuild(
            primaryRebuilding: true, secondaryRebuilding: true));

        // 两侧都不在重建时按正常联动规则继续。
        Assert.False(DualPaneSyncLogic.ShouldSkipFollowForPaneRebuild(false, false));
    }
}
