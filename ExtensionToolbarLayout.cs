namespace FileTabs;

/// <summary>
/// 工具栏扩展图标区的纯布局算法。全部是静态计算，不碰 WPF，
/// 这样 520px 窄窗下"放得下几个图标、何时出现 » 溢出按钮"
/// 可以直接单测，不依赖窗口实例。
/// </summary>
public static class ExtensionToolbarLayout
{
    /// <summary>一个 30×30 纯图标按钮占用的横向宽度。</summary>
    public const double SlotWidth = 30;

    /// <summary>» 溢出按钮占用的宽度（比普通图标窄一点）。</summary>
    public const double OverflowButtonWidth = 26;

    /// <summary>扩展区与「双栏视图」之间分隔线的宽度。</summary>
    public const double SeparatorWidth = 1;

    /// <summary>
    /// 计算可平铺的扩展图标数。
    /// - 没有启用扩展：0（调用方连分隔线一起隐藏）。
    /// - 全部放得下：返回 enabledCount，不出现溢出按钮。
    /// - 放不下：预留 » 按钮与分隔线后按槽位向下取整，且至少给溢出菜单留一项。
    /// - 极端窄窗 / 非有限宽度：0，只保留 » 按钮。
    /// </summary>
    public static int ComputeVisibleCount(
        double availableWidth,
        int enabledCount,
        double slotWidth = SlotWidth,
        double overflowButtonWidth = OverflowButtonWidth)
    {
        if (enabledCount <= 0) return 0;
        if (!double.IsFinite(availableWidth) || availableWidth <= 0) return 0;

        var fullWidth = enabledCount * slotWidth;
        if (fullWidth <= availableWidth) return enabledCount;

        var room = availableWidth - overflowButtonWidth - SeparatorWidth;
        if (room <= 0) return 0;

        var fit = (int)Math.Floor(room / slotWidth);
        return Math.Clamp(fit, 0, enabledCount - 1);
    }

    /// <summary>是否需要显示 » 溢出按钮（有图标被折叠时）。</summary>
    public static bool NeedsOverflow(int visibleCount, int enabledCount)
        => enabledCount > 0 && visibleCount < enabledCount;

    /// <summary>是否需要显示扩展区前置分隔线（有扩展图标或溢出按钮时）。</summary>
    public static bool ShowsSeparator(int enabledCount) => enabledCount > 0;
}
