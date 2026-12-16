using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 焦点目标选择逻辑的纯函数测试。窗口树形状来自真实 ExplorerBrowser
/// （WindowsFormsHost → ExplorerBrowser → DUIViewWndClassName → 外层
/// DirectUIHWND → CtrlNotifySink → SHELLDLL_DefView → 内层 DirectUIHWND）。
/// </summary>
public sealed class ShellFocusTargetTests
{
    private static ShellFocusTarget.Window W(long handle, string className, long parent)
        => new(new IntPtr(handle), className, new IntPtr(parent));

    private static ShellFocusTarget.Window[] RealTree() =>
    [
        W(1, "DUIViewWndClassName", 0),
        W(2, "DirectUIHWND", 1), // 外层框架，包含导航窗格
        W(3, "NamespaceTreeControl", 2),
        W(4, "CtrlNotifySink", 2),
        W(5, "SHELLDLL_DefView", 4),
        W(6, "DirectUIHWND", 5), // 内层文件列表，真正接收 Ctrl+C/V
    ];

    [Fact]
    public void PicksInnerDirectUiUnderDefView_NotOuterFramework()
    {
        Assert.Equal(new IntPtr(6), ShellFocusTarget.Choose(RealTree()));
    }

    [Fact]
    public void PrefersInnerEvenWhenOuterAppearsFirst()
    {
        // 枚举顺序反过来（先遇到内层）结果也不能变。
        var reversed = RealTree().Reverse().ToArray();
        Assert.Equal(new IntPtr(6), ShellFocusTarget.Choose(reversed));
    }

    [Fact]
    public void FallsBackToFirstDirectUi_WhenDefViewMissing()
    {
        var tree = new[]
        {
            W(1, "DUIViewWndClassName", 0),
            W(2, "DirectUIHWND", 1),
            W(3, "CtrlNotifySink", 2),
        };
        Assert.Equal(new IntPtr(2), ShellFocusTarget.Choose(tree));
    }

    [Fact]
    public void IgnoresDirectUiThatIsNotUnderDefView_WhenInnerExists()
    {
        var tree = new[]
        {
            W(1, "DUIViewWndClassName", 0),
            W(2, "DirectUIHWND", 1),
            W(5, "SHELLDLL_DefView", 2),
            W(6, "DirectUIHWND", 5),
            W(7, "DirectUIHWND", 2), // 与 DefView 平级的另一个 DirectUI，不应被选中
        };
        Assert.Equal(new IntPtr(6), ShellFocusTarget.Choose(tree));
    }

    [Fact]
    public void ReturnsZero_WhenNoDirectUiExists()
    {
        var tree = new[]
        {
            W(1, "DUIViewWndClassName", 0),
            W(2, "CtrlNotifySink", 1),
        };
        Assert.Equal(IntPtr.Zero, ShellFocusTarget.Choose(tree));
    }

    [Fact]
    public void HandlesEmptyAndCyclicInput()
    {
        Assert.Equal(IntPtr.Zero, ShellFocusTarget.Choose([]));
        var cyclic = new[]
        {
            W(1, "DUIViewWndClassName", 0),
            W(2, "DirectUIHWND", 1),
            W(5, "SHELLDLL_DefView", 2),
            W(6, "DirectUIHWND", 7),
            W(7, "CtrlNotifySink", 6), // 坏数据成环，不能死循环
        };
        Assert.Equal(new IntPtr(2), ShellFocusTarget.Choose(cyclic));
    }
}
