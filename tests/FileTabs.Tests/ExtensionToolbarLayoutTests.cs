using FileTabs;

namespace FileTabs.Tests;

public sealed class ExtensionToolbarLayoutTests
{
    [Fact]
    public void NoEnabledExtensionsHidesTheWholeArea()
    {
        Assert.Equal(0, ExtensionToolbarLayout.ComputeVisibleCount(800, 0));
        Assert.False(ExtensionToolbarLayout.NeedsOverflow(0, 0));
        Assert.False(ExtensionToolbarLayout.ShowsSeparator(0));
    }

    [Fact]
    public void AllIconsFitWithoutOverflow()
    {
        // 6 个图标 = 180px；给足空间时不折叠，也不需要 »。
        Assert.Equal(6, ExtensionToolbarLayout.ComputeVisibleCount(400, 6));
        Assert.Equal(6, ExtensionToolbarLayout.ComputeVisibleCount(180, 6));
        Assert.False(ExtensionToolbarLayout.NeedsOverflow(6, 6));
        Assert.True(ExtensionToolbarLayout.ShowsSeparator(6));
    }

    [Fact]
    public void NarrowWindowFoldsIconsBehindOverflow()
    {
        // 90px 除去 » 按钮与分隔线后只够 2 个图标。
        var visible = ExtensionToolbarLayout.ComputeVisibleCount(90, 6);
        Assert.Equal(2, visible);
        Assert.True(ExtensionToolbarLayout.NeedsOverflow(visible, 6));

        // 119px 才刚好放得下第 3 个（3×30 + 26 + 1 = 117）。
        Assert.Equal(3, ExtensionToolbarLayout.ComputeVisibleCount(119, 6));
    }

    [Fact]
    public void OverflowButtonIsAlwaysKeptEvenWhenNoIconFits()
    {
        // 极端窄窗：图标数为 0，但 » 仍然要出现，否则已启用扩展完全不可达。
        Assert.Equal(0, ExtensionToolbarLayout.ComputeVisibleCount(20, 6));
        Assert.True(ExtensionToolbarLayout.NeedsOverflow(0, 6));
    }

    [Fact]
    public void OverflowNeverShowsAllIconsPlusOverflow()
    {
        // 只要出现 »，可见数就必须小于启用数（不能既全铺开又显示溢出）。
        for (var width = 1; width <= 400; width++)
        {
            var visible = ExtensionToolbarLayout.ComputeVisibleCount(width, 6);
            Assert.InRange(visible, 0, 6);
            if (visible < 6)
            {
                Assert.True(visible <= 5);
                Assert.True(width < 6 * ExtensionToolbarLayout.SlotWidth);
            }
        }
    }

    [Fact]
    public void InvalidWidthsDegradeToOverflowOnly()
    {
        Assert.Equal(0, ExtensionToolbarLayout.ComputeVisibleCount(double.NaN, 6));
        Assert.Equal(0, ExtensionToolbarLayout.ComputeVisibleCount(double.PositiveInfinity, 6));
        Assert.Equal(0, ExtensionToolbarLayout.ComputeVisibleCount(-50, 6));
    }

    [Fact]
    public void SingleExtensionFittingExactlyIsNotFolded()
    {
        Assert.Equal(1, ExtensionToolbarLayout.ComputeVisibleCount(30, 1));
        Assert.False(ExtensionToolbarLayout.NeedsOverflow(1, 1));
    }
}
