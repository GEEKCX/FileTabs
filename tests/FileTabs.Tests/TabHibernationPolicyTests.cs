using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 后台标签休眠的纯策略测试。MainWindow 在测试进程里无法构造，选取规则
/// 抽在 TabHibernationPolicy 里，这里直接覆盖各种边界。
/// </summary>
public sealed class TabHibernationPolicyTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static TabHibernationPolicy.Candidate Tab(
        bool active = false,
        bool materialized = true,
        bool completed = true,
        bool dropTarget = false,
        double idleMinutes = 0)
        => new(active, materialized, completed, dropTarget, Now.AddMinutes(-idleMinutes));

    [Fact]
    public void SelectsOnlyTabsOlderThanThresholdOutsideRecentThree()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(active: true, idleMinutes: 0),
        };

        var selected = TabHibernationPolicy.SelectForHibernation(tabs, Now);

        Assert.Equal(new[] { 0, 1 }, selected);
    }

    [Fact]
    public void NeverSelectsTheActiveTab()
    {
        // 激活标签恰好是最旧的：最近三个名额被别的标签占满，只剩它自己
        // 满足空闲条件，但 active 必须排除。
        var tabs = new[]
        {
            Tab(active: true, idleMinutes: 10),
            Tab(idleMinutes: 4),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.1),
        };

        var selected = TabHibernationPolicy.SelectForHibernation(tabs, Now);

        Assert.Equal(new[] { 1 }, selected);
    }

    [Fact]
    public void SkipsTabsThatHaveNotCompletedNavigation()
    {
        var tabs = new[]
        {
            Tab(completed: false, idleMinutes: 10),
            Tab(idleMinutes: 9),
            Tab(idleMinutes: 8),
            Tab(idleMinutes: 7),
            Tab(active: true, idleMinutes: 6),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsThatAreDropTargets()
    {
        var tabs = new[]
        {
            Tab(dropTarget: true, idleMinutes: 10),
            Tab(idleMinutes: 9),
            Tab(idleMinutes: 8),
            Tab(idleMinutes: 7),
            Tab(active: true, idleMinutes: 6),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsWithoutAView()
    {
        var tabs = new[]
        {
            Tab(materialized: false, idleMinutes: 10),
            Tab(idleMinutes: 9),
            Tab(idleMinutes: 8),
            Tab(idleMinutes: 7),
            Tab(active: true, idleMinutes: 6),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsInsideTheGracePeriod()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 1),
            Tab(idleMinutes: 0.5),
            Tab(idleMinutes: 0.2),
            Tab(active: true, idleMinutes: 0),
        };

        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void KeepsTheThreeMostRecentWhenTimestampsTie()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
        };

        Assert.Equal(new[] { 3 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SmallTabSetIsLeftAlone()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(active: true, idleMinutes: 10),
        };

        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }
}
