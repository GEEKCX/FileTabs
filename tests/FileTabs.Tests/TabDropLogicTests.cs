using System.Collections.Generic;
using System.Windows;
using FileTabs;
using Xunit;

namespace FileTabs.Tests;

/// <summary>
/// 跨标签拖放的纯逻辑测试：effect 跟随修饰键、虚拟文件夹拒绝、标签矩形
/// 命中（边界与空隙）。全部不实例化窗口、不碰 OLE——判定本体抽在
/// TabDropLogic 里就是为了在这里直接覆盖。
/// </summary>
public sealed class TabDropLogicTests
{
    [Theory]
    [InlineData(false, false, TabDropLogic.DropEffectMove)] // 无修饰键 = 移动
    [InlineData(false, true,  TabDropLogic.DropEffectMove)] // Shift 与无修饰键一致
    [InlineData(true,  false, TabDropLogic.DropEffectCopy)] // Ctrl = 复制
    [InlineData(true,  true,  TabDropLogic.DropEffectCopy)] // Ctrl+Shift = 复制
    public void DropEffectForFollowsModifier(bool ctrl, bool shift, uint expected)
        => Assert.Equal(expected, TabDropLogic.DropEffectFor(ctrl, shift));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false)] // "此电脑"
    [InlineData("C:\\Users\\someone", true)]
    [InlineData("D:\\", true)]
    public void IsDroppableTargetRejectsVirtualFolders(string? path, bool expected)
        => Assert.Equal(expected, TabDropLogic.IsDroppableTarget(path));

    [Fact]
    public void HitTestTabIndexOnEmptyStripReturnsNone()
        => Assert.Equal(-1, TabDropLogic.HitTestTabIndex(new List<Rect>(), new Point(50, 15)));

    [Fact]
    public void HitTestTabIndexPointOutsideStripReturnsNone()
    {
        var rects = new List<Rect> { new(0, 0, 100, 30), new(100, 0, 100, 30) };
        Assert.Equal(-1, TabDropLogic.HitTestTabIndex(rects, new Point(50, 40))); // 下方
        Assert.Equal(-1, TabDropLogic.HitTestTabIndex(rects, new Point(-5, 15))); // 左侧
        Assert.Equal(-1, TabDropLogic.HitTestTabIndex(rects, new Point(250, 15))); // 右侧
    }

    [Fact]
    public void HitTestTabIndexReturnsOwningTab()
    {
        var rects = new List<Rect> { new(0, 0, 100, 30), new(100, 0, 100, 30) };
        Assert.Equal(0, TabDropLogic.HitTestTabIndex(rects, new Point(40, 15)));
        Assert.Equal(1, TabDropLogic.HitTestTabIndex(rects, new Point(140, 15)));
    }

    [Fact]
    public void HitTestTabIndexGapBetweenTabsReturnsNone()
    {
        // 两个标签矩形之间的空隙不属于任何标签。
        var rects = new List<Rect> { new(0, 0, 100, 30), new(120, 0, 100, 30) };
        Assert.Equal(-1, TabDropLogic.HitTestTabIndex(rects, new Point(110, 15)));
    }

    [Fact]
    public void HitTestTabIndexInOverlapFirstRectWins()
    {
        // 相邻标签因负边距造型矩形重叠（真实标签栏里收缩命中区后只剩极窄
        // 重叠），落在重叠区时先声明的左侧标签胜出，行为必须确定。
        var rects = new List<Rect> { new(0, 0, 100, 30), new(80, 0, 100, 30) };
        Assert.Equal(0, TabDropLogic.HitTestTabIndex(rects, new Point(90, 15)));
    }
}
