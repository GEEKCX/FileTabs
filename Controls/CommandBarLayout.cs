namespace FileTabs;

/// <summary>命令栏在某个宽度下的排布结果。</summary>
public readonly record struct CommandBarPlan(
    bool ShowLabels,
    bool ShowTools,
    bool ShowUtilities,
    int VisibleExtensions);

/// <summary>
/// 命令栏的纯布局算法。宽度不够时依次收起文字、把扩展图标收进溢出菜单、
/// 把终端和属性收进「更多」、最后把最近访问和扩展管理收进「更多」。
/// 尺寸与 MainWindow.xaml、App.xaml 保持一致，不依赖 ActualWidth。
/// </summary>
public static class CommandBarLayout
{
    /// <summary>30px 按钮加 2px 右边距。</summary>
    public const double Slot = 32;
    public const double Separator = 11;
    /// <summary>「新建」文字 36px 加视图按钮的箭头 16px。</summary>
    public const double Labels = 36 + 16;
    public const double Group = Separator + 2 * Slot;
    private const double Gap = 8;

    // 新建 + 分隔线 + 五个编辑按钮 + 视图 + 双栏 + 更多。
    private const double Core = 9 * Slot + Separator + Gap;

    /// <param name="forceOverflow">其他栏有图标要进溢出菜单时，必须留出溢出按钮。</param>
    public static CommandBarPlan Compute(
        double width, bool syncVisible, int extensionCount, bool forceOverflow = false)
    {
        if (forceOverflow)
        {
            var plan = Compute(width, syncVisible, extensionCount + 1);
            return plan with { VisibleExtensions = Math.Min(plan.VisibleExtensions, extensionCount) };
        }

        if (!double.IsFinite(width) || width <= 0)
        {
            return new CommandBarPlan(true, true, true, Math.Max(0, extensionCount));
        }

        var core = Core + (syncVisible ? Slot : 0);
        var full = core + 2 * Group;
        var extensions = extensionCount > 0 ? extensionCount * Slot + Separator : 0;
        if (full + Labels + extensions <= width)
        {
            return new CommandBarPlan(true, true, true, Math.Max(0, extensionCount));
        }

        var minimum = full + (extensionCount > 0 ? Slot + Separator : 0);
        var tools = width >= minimum;
        var utilities = tools || width >= minimum - Group;
        var used = core + (tools ? Group : 0) + (utilities ? Group : 0);

        var visible = extensionCount > 0
            ? ExtensionToolbarLayout.ComputeVisibleCount(width - used - Separator, extensionCount, Slot, Slot)
            : 0;
        return new CommandBarPlan(false, tools, utilities, visible);
    }
}
