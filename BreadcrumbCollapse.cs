using System.IO;

namespace FileTabs;

/// <summary>面包屑里的一段路径。</summary>
public sealed record BreadcrumbSegment(
    string Path,
    string Label,
    int TextStart,
    int TextLength);

/// <summary>折叠省略段：点击弹出被隐藏层级的菜单。</summary>
public sealed record BreadcrumbEllipsis(IReadOnlyList<BreadcrumbSegment> HiddenSegments);

/// <summary>
/// 折叠计算结果。<see cref="HiddenStart"/> &lt; 0 表示全部可见；
/// 否则 <c>[HiddenStart, HiddenStart + HiddenCount)</c> 是被隐藏的段区间。
/// </summary>
public sealed record BreadcrumbCollapsePlan(int HiddenStart, int HiddenCount)
{
    public static BreadcrumbCollapsePlan None { get; } = new(-1, 0);

    public bool HasHidden => HiddenCount > 0;
}

/// <summary>同级目录菜单的一项。</summary>
public sealed record SiblingFolder(string Path, string Name);

/// <summary>
/// 同级目录枚举结果。<see cref="Failed"/> 表示无权限/慢盘/路径不存在等
/// 读取失败，菜单显示「无法读取」而不是抛异常到 UI。
/// </summary>
public sealed record SiblingFolderListing(IReadOnlyList<SiblingFolder> Folders, bool Failed)
{
    public static SiblingFolderListing FailedListing { get; } =
        new(Array.Empty<SiblingFolder>(), true);
}

/// <summary>
/// 地址栏一行的纯逻辑：面包屑折叠、行内项目计数文案、同级目录枚举。
/// 与窗口和 shell view 解耦，折叠算法与文案可以脱离 UI 单测。
/// 折叠算法移植自 Arke `explorer_layout.rs:329-381` 的 `collapse_crumbs`。
/// </summary>
public static class BreadcrumbCollapse
{
    /// <summary>折叠后单个显示项的最小估算宽度（过窄的盘符段也要能点）。</summary>
    private const double MinEstimatedSegmentWidth = 16;

    /// <summary>估算版包装的基准标签长度：<paramref name="segmentWidth"/> 对应 8 个字符。</summary>
    public const int ReferenceLabelLength = 8;

    /// <summary>
    /// 折叠算法核心（Arke `collapse_crumbs` 的直译）：放得下全部显示；
    /// 放不下从中间层（整数除法自动偏向盘符一侧）开始隐藏，左右交替扩展，
    /// 优先保留靠近当前文件夹的层；循环里永不折叠首段（盘符）和末段
    /// （当前文件夹）。连首尾之间的层全藏都放不下时，盘符也藏（Arke 一致），
    /// 只剩「… › 当前文件夹」。
    /// </summary>
    public static BreadcrumbCollapsePlan Plan(
        IReadOnlyList<double> widths,
        double available,
        double ellipsisWidth)
    {
        var n = widths.Count;
        if (n < 3) return BreadcrumbCollapsePlan.None;
        double total = 0;
        for (var i = 0; i < n; i++) total += widths[i];
        if (total <= available) return BreadcrumbCollapsePlan.None;

        double ShownWidth(int start, int count)
        {
            double hiddenWidth = 0;
            for (var i = start; i < start + count; i++) hiddenWidth += widths[i];
            return total - hiddenWidth + ellipsisWidth;
        }

        var start = Math.Max(1, (n - 1) / 2);
        var count = 1;
        var leftTurn = true;
        while (ShownWidth(start, count) > available)
        {
            var canLeft = start > 1;
            var canRight = start + count < n - 1;
            if (!canLeft && !canRight) break;
            var goLeft = canLeft && (!canRight || leftTurn);
            if (goLeft)
            {
                start--;
                count++;
            }
            else
            {
                count++;
            }
            leftTurn = !leftTurn;
        }
        if (ShownWidth(start, count) > available)
        {
            count += start;
            start = 0;
        }
        return new BreadcrumbCollapsePlan(start, count);
    }

    /// <summary>
    /// 任务卡要求的估算版入口：输入段列表 + 可用宽度 + 单段估算宽度。
    /// 每段宽度按标签长度相对 <see cref="ReferenceLabelLength"/> 线性折算
    /// （不含段间箭头，估算只影响折叠时机，真实渲染宽度由 UI 层用
    /// FormattedText 测量后走 <see cref="Plan"/>）。
    /// </summary>
    public static BreadcrumbCollapsePlan CollapseBreadcrumbs(
        IReadOnlyList<BreadcrumbSegment> segments,
        double availableWidth,
        double segmentWidth,
        double ellipsisWidth = 24.0)
    {
        var widths = new double[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            widths[i] = Math.Max(
                MinEstimatedSegmentWidth,
                segmentWidth * Math.Max(1, segments[i].Label.Length) / ReferenceLabelLength);
        }
        return Plan(widths, availableWidth, ellipsisWidth);
    }

    /// <summary>
    /// 由段列表 + 折叠计划生成显示项：不折叠时就是全部段；
    /// 折叠时在 <see cref="BreadcrumbCollapsePlan.HiddenStart"/> 处插入一个
    /// 携带被隐藏层的「…」段。
    /// </summary>
    public static List<object> BuildDisplayItems(
        IReadOnlyList<BreadcrumbSegment> segments,
        BreadcrumbCollapsePlan plan)
    {
        var items = new List<object>(segments.Count);
        if (!plan.HasHidden)
        {
            for (var i = 0; i < segments.Count; i++) items.Add(segments[i]);
            return items;
        }
        var end = plan.HiddenStart + plan.HiddenCount;
        for (var i = 0; i < segments.Count;)
        {
            if (i == plan.HiddenStart)
            {
                var hidden = new List<BreadcrumbSegment>(plan.HiddenCount);
                for (var j = i; j < end && j < segments.Count; j++) hidden.Add(segments[j]);
                items.Add(new BreadcrumbEllipsis(hidden));
                i = end;
                continue;
            }
            items.Add(segments[i]);
            i++;
        }
        return items;
    }

    /// <summary>
    /// 行内计数文案：N ≤ 0 时不显示（返回 null，UI 隐藏文本）。
    /// 隐藏项数量来自 shell view 自身的枚举层，FileTabs 没有廉价 API 可拿，
    /// 文案只含总数。
    /// </summary>
    public static string? FormatItemCountText(int count)
    {
        if (count <= 0) return null;
        return $"{count} 个项目";
    }

    /// <summary>
    /// 盘符路径或 UNC 才做计数/同级枚举；shell 虚拟位置（::{...}）与
    /// search-ms: 等一律不算文件系统路径。
    /// </summary>
    public static bool IsFileSystemPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        return path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';
    }

    /// <summary>
    /// 段间 › 的同级菜单父目录：该段路径的父文件夹。盘符段（首段）与
    /// shell 位置没有父层，返回 null（› 保持装饰性）。
    /// </summary>
    public static string? SiblingMenuParent(string path)
    {
        if (!IsFileSystemPath(path)) return null;
        try
        {
            return Path.GetDirectoryName(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// 同级文件夹枚举：必须在 <c>Task.Run</c> 后台线程调用（架构规则，
    /// <c>ThreadGuard</c> 断言）。最小实现直接走 <see cref="Directory"/>，
    /// 无权限/慢盘/路径不存在返回 <see cref="SiblingFolderListing.Failed"/>，
    /// 绝不把异常抛到 UI。按名称忽略大小写排序，当前段不加粗（UI 层负责）。
    /// </summary>
    public static SiblingFolderListing EnumerateSiblingFolders(string parent)
    {
        ThreadGuard.AssertBackground(nameof(EnumerateSiblingFolders));
        var folders = new List<SiblingFolder>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parent))
            {
                var trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var name = Path.GetFileName(trimmed);
                if (string.IsNullOrEmpty(name)) name = dir;
                folders.Add(new SiblingFolder(dir, name));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            return SiblingFolderListing.FailedListing;
        }
        folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return new SiblingFolderListing(folders, Failed: false);
    }

    /// <summary>菜单项与当前段是不是同一路径（忽略结尾分隔符与大小写）。</summary>
    public static bool IsSameFolder(string path, string currentPath)
    {
        return string.Equals(
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            currentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }
}
