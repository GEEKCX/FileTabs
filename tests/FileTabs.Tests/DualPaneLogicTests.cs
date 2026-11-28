using System.IO;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 双栏视图的纯逻辑测试：宽度夹取与焦点窗格判定。全部不实例化 WPF 窗口
/// ——MainWindow 在测试进程里无法构造，判定本体抽在 DualPaneLogic 里
/// 就是为了在这里直接覆盖。AppSettings 的默认值与序列化往返在
/// AppStorageTests 里覆盖（AppStorage.DataDirectory 首次访问即固化，
/// 第二个 fixture 类会与 AppStorageTests 并行抢初始化，见该文件 fixture）。
/// </summary>
public sealed class DualPaneLogicTests
{
    [Theory]
    [InlineData(0.2, 0.2)] // 下边界原样保留
    [InlineData(0.5, 0.5)] // 默认值原样保留
    [InlineData(0.8, 0.8)] // 上边界原样保留
    [InlineData(0.1, 0.2)] // 低于下限夹回
    [InlineData(0.9, 0.8)] // 高于上限夹回
    [InlineData(-0.3, 0.2)]
    [InlineData(1.5, 0.8)]
    [InlineData(0.0, 0.2)]
    [InlineData(1.0, 0.8)]
    public void ClampWidthRatioKeepsBoundariesAndClampsOverflow(
        double input, double expected)
        => Assert.Equal(expected, DualPaneLogic.ClampWidthRatio(input), precision: 9);

    [Fact]
    public void ClampWidthRatioFallsBackToDefaultOnNonFinite()
    {
        Assert.Equal(0.5, DualPaneLogic.ClampWidthRatio(double.NaN), 9);
        Assert.Equal(0.5, DualPaneLogic.ClampWidthRatio(double.PositiveInfinity), 9);
        Assert.Equal(0.5, DualPaneLogic.ClampWidthRatio(double.NegativeInfinity), 9);
    }

    [Fact]
    public void FocusedTabFollowsSecondaryOnlyWhileItHasFocus()
    {
        var active = new BrowserTab(@"C:\Windows");
        var secondary = new BrowserTab(@"D:\Projects");

        // 副窗格存在但未持焦点：一切保持单栏语义。
        Assert.Same(active, DualPaneLogic.ResolveFocusedTab(false, active, secondary));
        // 副窗格持有键盘焦点：文件操作作用于副窗格。
        Assert.Same(secondary, DualPaneLogic.ResolveFocusedTab(true, active, secondary));
        // 副窗格不存在（单栏 / 已关闭）：即使焦点标记残留也必须退回主窗格。
        Assert.Same(active, DualPaneLogic.ResolveFocusedTab(true, active, null));
        // 两者皆空：无窗格可作用。
        Assert.Null(DualPaneLogic.ResolveFocusedTab(false, null, null));
        Assert.Null(DualPaneLogic.ResolveFocusedTab(true, null, null));
    }
}
