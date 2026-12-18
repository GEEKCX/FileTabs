using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 双栏两栏显示时的窗口级 UI 覆盖判定测试。覆盖只算"该显示什么"：
/// 双栏显示时两个原生窗格总隐藏，书签栏由用户开关决定；退出后都回到
/// 用户自己的 ShowXxx 设置值。
/// </summary>
public sealed class DualPaneOverridesLogicTests
{
    [Theory]
    // 双栏 + 开关打开：两个原生窗格与书签栏都隐藏
    [InlineData(true, true, true, true, true, false, false, false)]
    [InlineData(true, false, false, false, true, false, false, false)]
    [InlineData(true, true, false, true, true, false, false, false)]
    // 双栏 + 开关关闭：原生窗格照藏，书签栏按开关显示（与 ShowBookmarkBar 无关）
    [InlineData(true, true, true, true, false, false, false, true)]
    [InlineData(true, false, true, false, false, false, false, true)]
    [InlineData(true, true, true, false, false, false, false, true)]
    // 单栏：完全按用户设置，开关不参与
    [InlineData(false, true, true, true, true, true, true, true)]
    [InlineData(false, true, true, true, false, true, true, true)]
    [InlineData(false, true, false, true, true, true, false, true)]
    [InlineData(false, false, true, false, false, false, true, false)]
    [InlineData(false, false, false, false, true, false, false, false)]
    public void ResolveHidesBothPanesAndFollowsBookmarkSwitch(
        bool dualDisplayed, bool showPreview, bool showDetails, bool showBookmark,
        bool hideBookmarkInDual, bool expPreview, bool expDetails, bool expBookmark)
    {
        var (preview, details, bookmark) = DualPaneOverridesLogic.Resolve(
            dualDisplayed, showPreview, showDetails, showBookmark, hideBookmarkInDual);
        Assert.Equal(expPreview, preview);
        Assert.Equal(expDetails, details);
        Assert.Equal(expBookmark, bookmark);
    }
}
