using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 命令面板重复触发时只能有一个窗口。判定已抽成不依赖 WPF 的纯函数，
/// 这些用例固定住三条分支，防止再退回"只有 IsLoaded 才复用"的写法。
/// </summary>
public sealed class CommandPaletteOpenDecisionTests
{
    [Fact]
    public void MissingInstanceCreatesThePanel()
    {
        Assert.Equal(
            CommandPaletteOpenAction.Create,
            CommandPaletteLogic.DecideOpen(hasInstance: false, isLoaded: false));
        // 没有实例时 isLoaded 没有意义，仍然只能新建，不能凭空激活。
        Assert.Equal(
            CommandPaletteOpenAction.Create,
            CommandPaletteLogic.DecideOpen(hasInstance: false, isLoaded: true));
    }

    [Fact]
    public void ExistingPanelNotLoadedIsReusedAndActivatedLater()
    {
        // Show() 返回早于 Loaded：此时连按快捷键必须复用，挂一次性 Loaded。
        Assert.Equal(
            CommandPaletteOpenAction.ActivateWhenLoaded,
            CommandPaletteLogic.DecideOpen(hasInstance: true, isLoaded: false));
    }

    [Fact]
    public void ExistingLoadedPanelIsReusedAndActivatedImmediately()
    {
        Assert.Equal(
            CommandPaletteOpenAction.ActivateNow,
            CommandPaletteLogic.DecideOpen(hasInstance: true, isLoaded: true));
    }

    [Fact]
    public void ExistingInstanceNeverAsksForASecondWindow()
    {
        foreach (var isLoaded in new[] { false, true })
        {
            Assert.NotEqual(
                CommandPaletteOpenAction.Create,
                CommandPaletteLogic.DecideOpen(hasInstance: true, isLoaded: isLoaded));
        }
    }
}
