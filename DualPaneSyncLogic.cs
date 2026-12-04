using System.IO;

namespace FileTabs;

/// <summary>
/// 双栏联动（同步浏览）的纯判定逻辑。抽出来是为了让"要不要跟随"
/// 与"这次导航是不是自己发起的回环"能脱离 WPF 窗口直接做单测。
///
/// 防循环的机制是"预期导航"：A 窗格导航时把目标路径记在 B 窗格的
/// 待消费槽里再让 B 导航；B 的 NavigationCompleted 先消费这个槽，
/// 命中就说明这次是联动引起的，不再反向同步回 A。因此两个窗格互相
/// 跟随也只会走一步，不会 A→B→A→… 无限来回。
/// </summary>
public static class DualPaneSyncLogic
{
    /// <summary>
    /// 跟随方是否需要导航到领导者路径。关闭联动、非双栏、空路径或
    /// 两侧已经是同一个目录（大小写与末尾分隔符归一后）都不动。
    /// </summary>
    public static bool ShouldFollow(
        bool enabled, bool secondPaneVisible, string? leaderPath, string? followerPath)
        => enabled
            && secondPaneVisible
            && !string.IsNullOrWhiteSpace(leaderPath)
            && !SamePath(leaderPath, followerPath);

    /// <summary>
    /// 跟随判定（含副窗格恢复导航）：副窗格刚建出来时，第一趟导航只是
    /// 回到持久化的 SecondPanePath，不是用户切换文件夹，不能反向把当前
    /// 激活标签一起导航过去。调用方在副窗格的第一趟 NavigationCompleted
    /// 传 isInitialNavigation = true。
    /// </summary>
    public static bool ShouldFollowOnNavigation(
        bool enabled, bool secondPaneVisible, bool isInitialNavigation,
        string? leaderPath, string? followerPath)
        => !isInitialNavigation
            && ShouldFollow(enabled, secondPaneVisible, leaderPath, followerPath);

    /// <summary>
    /// 切换详细信息 / 预览 / 原生侧边栏时，shell 会先导航到临时位置再回到
    /// 原目录（RenavigateCurrentLocation）。这一趟不是用户切换文件夹，
    /// 联动必须整体跳过，否则另一窗格会被带到临时路径再被拉回来。
    /// 任一侧处于窗格重建中都跳过。
    /// </summary>
    public static bool ShouldSkipFollowForPaneRebuild(
        bool primaryRebuilding, bool secondaryRebuilding)
        => primaryRebuilding || secondaryRebuilding;

    /// <summary>路径归一：去掉末尾分隔符（根目录 "C:\" 变成 "C:"），null 视为空串。</summary>
    public static string NormalizePath(string? path)
        => (path ?? string.Empty).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>归一后忽略大小写比较（Windows 路径语义）。</summary>
    public static bool SamePath(string? left, string? right)
        => string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 消费"预期导航"槽：本次导航正是联动发起的，命中时把槽清空并
    /// 返回 true（调用方跳过反向同步）；不命中或槽为空返回 false，
    /// 槽保持不变（预期那次导航还没到，不能提前清掉）。
    /// </summary>
    public static bool ConsumeExpectedNavigation(ref string? expectedPath, string? completedPath)
    {
        if (expectedPath is null) return false;
        if (!SamePath(expectedPath, completedPath)) return false;
        expectedPath = null;
        return true;
    }
}
