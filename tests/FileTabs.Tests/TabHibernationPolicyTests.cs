using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 后台标签休眠的纯策略测试。MainWindow 在测试进程里无法构造，选取规则
/// 抽在 TabHibernationPolicy 里，这里直接覆盖各种边界。
/// 配额（MaxLiveViews = 8）：最近使用的 8 个已物化标签永远保留视图，
/// 只有超出配额的标签才可能被休眠。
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
    public void SelectsOnlyIdleTabsBeyondTheLiveViewQuota()
    {
        // 10 个标签：最近使用的 8 个（下标 2..9）占满配额，超出的 0、1 号
        // 空闲够久 → 只休眠它们。
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.2),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.1),
            Tab(active: true, idleMinutes: 0),
        };

        var selected = TabHibernationPolicy.SelectForHibernation(tabs, Now);

        Assert.Equal(new[] { 0, 1 }, selected);
    }

    [Fact]
    public void NeverSelectsTheActiveTab()
    {
        // 激活标签恰好最旧（超出配额）：最近 8 个名额被别的标签占满，只剩它
        // 自己既超配额又空闲，但 active 必须排除。
        var tabs = new[]
        {
            Tab(active: true, idleMinutes: 10),
            Tab(idleMinutes: 4),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.1),
            Tab(idleMinutes: 2.05),
            Tab(idleMinutes: 0.5),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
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
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.2),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.1),
            Tab(active: true, idleMinutes: 0),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsThatAreDropTargets()
    {
        var tabs = new[]
        {
            Tab(dropTarget: true, idleMinutes: 10),
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.2),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.1),
            Tab(active: true, idleMinutes: 0),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsWithoutAView()
    {
        var tabs = new[]
        {
            Tab(materialized: false, idleMinutes: 10),
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.2),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.1),
            Tab(active: true, idleMinutes: 0),
        };

        Assert.Equal(new[] { 1 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void SkipsTabsInsideTheGracePeriod()
    {
        // 超配额的两个标签都还没到 2 分钟空闲阈值。
        var tabs = new[]
        {
            Tab(idleMinutes: 1),
            Tab(idleMinutes: 0.5),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.15),
            Tab(idleMinutes: 0.1),
            Tab(idleMinutes: 0.05),
            Tab(idleMinutes: 0.04),
            Tab(idleMinutes: 0.03),
            Tab(idleMinutes: 0.02),
            Tab(active: true, idleMinutes: 0),
        };

        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void KeepsTheMostRecentQuotaWhenTimestampsTie()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 10),
        };

        Assert.Equal(new[] { 8, 9 }, TabHibernationPolicy.SelectForHibernation(tabs, Now));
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

    [Fact]
    public void QuotaSizedTabSetIsLeftAlone()
    {
        // 标签数正好等于配额（"几个文件夹"的典型场景）：哪怕全部闲置很久
        // 也不拆视图——切回任何一个标签都不该等重建。
        var tabs = Enumerable.Range(0, TabHibernationPolicy.MaxLiveViews)
            .Select(index => Tab(active: index == 0, idleMinutes: 10))
            .ToArray();

        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, Now));
    }

    [Fact]
    public void ExcessTabsWarmUpAsTheQuotaFills()
    {
        // 超配额的标签被唤醒后成为"最近使用"，原先配额内最旧的那个反而
        // 成了该休眠的人选：视图总数始终收敛回配额。
        var tabs = new[]
        {
            Tab(idleMinutes: 10),
            Tab(idleMinutes: 5),
            Tab(idleMinutes: 3),
            Tab(idleMinutes: 2.5),
            Tab(idleMinutes: 2.2),
            Tab(idleMinutes: 0.4),
            Tab(idleMinutes: 0.3),
            Tab(idleMinutes: 0.2),
            Tab(idleMinutes: 0.1),
            Tab(active: true, idleMinutes: 0),
        };
        // 0 号刚被预取/唤醒：时间戳刷新到最新。
        tabs[0] = tabs[0] with { LastActivatedUtc = Now };

        var selected = TabHibernationPolicy.SelectForHibernation(tabs, Now);

        // 配额内变成 0,3,4,5,6,7,8,9；1、2 号出局且都空闲够久。
        Assert.Equal(new[] { 1, 2 }, selected);
    }
}
