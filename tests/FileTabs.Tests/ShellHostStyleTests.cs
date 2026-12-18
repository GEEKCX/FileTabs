using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// shell 宿主窗口去边框的纯计算测试。真实窗口树（WindowsFormsHost →
/// ExplorerBrowser → ExplorerBrowserControl）里，Code Pack 给宿主建的
/// ExplorerBrowserControl 带 WS_BORDER，样式实测为 0x56800000；那圈 1px
/// 深色非客户区边框在双栏时正好夹住中间的分割缝，看起来像两条线。
/// 去掉边框是原生窗口操作，只有这段位运算能在测试进程里覆盖。
/// </summary>
public sealed class ShellHostStyleTests
{
    [Fact]
    public void WsBorderIsTheDocumentedStyleBit()
        => Assert.Equal(0x00800000, BrowserTab.WsBorder);

    [Fact]
    public void RemoveBorderStyleClearsOnlyTheBorderBit()
    {
        // 实测的宿主窗口样式；去掉边框后其余位（CHILD/VISIBLE/CLIPCHILDREN…）不动。
        Assert.Equal(0x56000000, BrowserTab.RemoveBorderStyle(0x56800000));
        // 本来就没有边框：原样返回，重复调用是幂等的。
        Assert.Equal(0x56000000, BrowserTab.RemoveBorderStyle(0x56000000));
        // 只剩边框：清成 0，不能留下别的位。
        Assert.Equal(0, BrowserTab.RemoveBorderStyle(BrowserTab.WsBorder));
    }
}
