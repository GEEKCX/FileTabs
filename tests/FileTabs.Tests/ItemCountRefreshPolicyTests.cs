using System;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 行内项目计数节流判定（ItemCountRefreshPolicy）的单元测试。
/// 2026-11-28 P0：UpdateItemCount 的 Task.Run STA COM 读取崩溃修复时抽出。
/// </summary>
public sealed class ItemCountRefreshPolicyTests
{
    private static readonly DateTime T0 = new(2026, 11, 28, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ForceNeverSkips_EvenImmediatelyAfterLastRead()
    {
        // 导航/切标签必须绕过节流，否则刚枚举过的新目录计数会停留在旧值。
        Assert.False(ItemCountRefreshPolicy.ShouldSkip(force: true, T0, T0));
        Assert.False(ItemCountRefreshPolicy.ShouldSkip(
            force: true, T0, T0.AddSeconds(ItemCountRefreshPolicy.ThrottleInterval.TotalSeconds - 0.5)));
    }

    [Fact]
    public void NonForceSkips_WithinThrottleWindow()
    {
        // 选择风暴：窗口内不重复枚举整层。
        Assert.True(ItemCountRefreshPolicy.ShouldSkip(force: false, T0, T0.AddSeconds(1)));
        Assert.True(ItemCountRefreshPolicy.ShouldSkip(
            force: false, T0, T0.AddSeconds(ItemCountRefreshPolicy.ThrottleInterval.TotalSeconds - 0.001)));
    }

    [Fact]
    public void NonForceProceeds_AfterWindowElapsed()
    {
        // 窗口过期（含恰好到期）：允许再次枚举。
        Assert.False(ItemCountRefreshPolicy.ShouldSkip(
            force: false, T0, T0.AddSeconds(ItemCountRefreshPolicy.ThrottleInterval.TotalSeconds)));
        Assert.False(ItemCountRefreshPolicy.ShouldSkip(force: false, T0, T0.AddMinutes(1)));
    }

    [Fact]
    public void NonForceSkips_WhenLastReadAppearsInFuture()
    {
        // lastRead 在"未来"（时钟回拨等异常场景）也按窗口内处理：负差值 < 窗口。
        Assert.True(ItemCountRefreshPolicy.ShouldSkip(force: false, T0.AddMinutes(5), T0));
    }
}
