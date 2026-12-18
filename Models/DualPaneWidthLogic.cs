namespace FileTabs;

/// <summary>
/// 双栏随窗口宽度折叠的纯判定。断点 760 只用于"没有历史状态"的时刻（启动、
/// 用户刚打开双栏）；之后靠 740 / 780 的 40px 滞回：拖窗口边缘时落在滞回带
/// 里就保持现状，不会在阈值附近反复折叠、展开。
/// 抽成静态纯函数是为了能脱离 WPF 窗口直接单测（MainWindow 在测试进程里
/// 无法实例化），尺寸变化路径只调用这里、不再做别的判断。
/// </summary>
public static class DualPaneWidthLogic
{
    /// <summary>无历史状态时的断点：窄于它按折叠开局。</summary>
    public const double CompactBreakpointWidth = 760;

    /// <summary>滞回下界：窄于它一定折叠。</summary>
    public const double CollapseBelowWidth = 740;

    /// <summary>滞回上界：宽于它一定展开。</summary>
    public const double RestoreAboveWidth = 780;

    /// <summary>启动 / 用户刚打开双栏时的决定：没有"当前状态"可保持。</summary>
    public static bool IsCollapsedAtStartup(double windowWidth)
        => double.IsFinite(windowWidth) && windowWidth < CompactBreakpointWidth;

    /// <summary>
    /// 滞回判定：低于下界折叠、高于上界展开，两者之间维持入参状态。
    /// 宽度不是有限值（布局尚未完成）时同样维持现状。
    /// </summary>
    public static bool ResolveCollapsed(bool currentlyCollapsed, double windowWidth)
    {
        if (!double.IsFinite(windowWidth)) return currentlyCollapsed;
        if (windowWidth < CollapseBelowWidth) return true;
        if (windowWidth > RestoreAboveWidth) return false;
        return currentlyCollapsed;
    }
}
