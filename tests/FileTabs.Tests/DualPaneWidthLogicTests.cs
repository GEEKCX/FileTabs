using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 双栏宽度折叠的纯判定测试。断点与滞回带是产品约定（>=760 窄于即折叠、
/// 740/780 之间保持现状），这里把边界值固定下来，避免以后"顺手调一下阈值"
/// 时把滞回带改成 0，让拖窗口边缘重新抖起来。
/// </summary>
public sealed class DualPaneWidthLogicTests
{
    [Theory]
    [InlineData(759.9, true)]  // 窄于断点：折叠开局
    [InlineData(760, false)]   // 断点本身算宽
    [InlineData(1024, false)]
    [InlineData(520, true)]    // 窗口下限
    public void StartupCollapsesBelowTheBreakpoint(double width, bool expected)
        => Assert.Equal(expected, DualPaneWidthLogic.IsCollapsedAtStartup(width));

    [Fact]
    public void StartupTreatsUnmeasuredWidthAsWide()
    {
        // 布局还没量出宽度时按"宽"开局，避免启动瞬间把双栏误折起来。
        Assert.False(DualPaneWidthLogic.IsCollapsedAtStartup(double.NaN));
    }

    [Fact]
    public void HysteresisBandIsFortyPixels()
        => Assert.Equal(40, DualPaneWidthLogic.RestoreAboveWidth - DualPaneWidthLogic.CollapseBelowWidth);

    [Theory]
    [InlineData(true, 700, true)]    // 已折叠，更窄：保持折叠
    [InlineData(true, 739.9, true)]  // 回到下界内：继续折叠
    [InlineData(true, 740, true)]    // 下界本身落在滞回带里：保持
    [InlineData(true, 760, true)]    // 带中央：保持
    [InlineData(true, 780, true)]    // 上界本身仍保持
    [InlineData(true, 780.1, false)] // 越过上界：展开
    [InlineData(false, 900, false)]  // 已展开，更宽：保持展开
    [InlineData(false, 780.1, false)]// 带外宽侧：保持展开
    [InlineData(false, 780, false)]  // 上界本身保持
    [InlineData(false, 760, false)]  // 带中央保持
    [InlineData(false, 740, false)]  // 下界本身保持
    [InlineData(false, 739.9, true)] // 越过下界：折叠
    [InlineData(false, 600, true)]
    public void KeepsCurrentStateInsideTheBand(bool currentlyCollapsed, double width, bool expected)
        => Assert.Equal(expected, DualPaneWidthLogic.ResolveCollapsed(currentlyCollapsed, width));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsCurrentStateWhenWidthIsNotFinite(bool currentlyCollapsed)
    {
        Assert.Equal(currentlyCollapsed,
            DualPaneWidthLogic.ResolveCollapsed(currentlyCollapsed, double.NaN));
        Assert.Equal(currentlyCollapsed,
            DualPaneWidthLogic.ResolveCollapsed(currentlyCollapsed, double.PositiveInfinity));
    }
}
