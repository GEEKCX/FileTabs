using System.IO;

namespace FileTabs;

/// <summary>扩展目标栏与刷新范围的纯判断。</summary>
public static class ExtensionContextLogic
{
    public static bool SamePath(string? left, string? right)
        => string.Equals(Trim(left), Trim(right), StringComparison.OrdinalIgnoreCase);

    private static string Trim(string? path)
        => (path ?? "").Trim().TrimEnd('\\', '/');

    /// <summary>
    /// 主窗口换了目标时给用户的切换文案；不需要切换时返回 null。
    /// 跟随选中项的页面只在主窗口有选中项时提示，避免清空选中就打扰。
    /// </summary>
    public static string? SwitchLabel(
        bool followsSelection, string? shownFolder, ExtensionsContext applied, ExtensionsContext live)
    {
        if (followsSelection)
        {
            if (live.SelectedPaths.Count == 0) return null;
            var before = new HashSet<string>(applied.SelectedPaths.Select(Trim), StringComparer.OrdinalIgnoreCase);
            return before.SetEquals(live.SelectedPaths.Select(Trim)) ? null : "切换到当前选中项";
        }
        if (string.IsNullOrWhiteSpace(live.CurrentFolder)) return null;
        return SamePath(shownFolder, live.CurrentFolder) ? null : "切换到当前目录";
    }

    /// <summary>受影响目录的去重集合，供刷新时比对。</summary>
    public static HashSet<string> AffectedFolders(IEnumerable<string?> folders)
        => new(folders.Select(Trim).Where(path => path.Length > 0), StringComparer.OrdinalIgnoreCase);

    public static bool IsAffected(HashSet<string> affected, string? tabPath)
        => !string.IsNullOrWhiteSpace(tabPath) && affected.Contains(Trim(tabPath));

    /// <summary>一批项目所在的目录。</summary>
    public static List<string> ParentsOf(IEnumerable<string> paths)
        => paths.Select(path => Path.GetDirectoryName(Trim(path)))
            .OfType<string>()
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>盘符根目录或网络共享根目录。</summary>
    public static bool IsDriveRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && SamePath(root, path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// 靠主窗口一侧的位置：优先放在主窗口右侧外面，放不下就贴主窗口内侧右边。
    /// 结果始终落在工作区内。
    /// </summary>
    public static (double Left, double Top) DockBeside(
        (double Left, double Top, double Width, double Height) owner,
        (double Left, double Top, double Width, double Height) work,
        double width, double height)
    {
        const double gap = 8, inset = 16, topInset = 96;
        var ownerRight = owner.Left + owner.Width;
        var workRight = work.Left + work.Width;
        double left, top;
        if (ownerRight + gap + width <= workRight)
        {
            left = ownerRight + gap;
            top = owner.Top;
        }
        else
        {
            left = ownerRight - width - inset;
            top = owner.Top + Math.Max(inset, Math.Min(topInset, owner.Height - height - inset));
        }
        left = Math.Max(work.Left, Math.Min(left, workRight - width));
        top = Math.Max(work.Top, Math.Min(top, work.Top + work.Height - height));
        return (left, top);
    }
}
