namespace FileTabs;

/// <summary>
/// 从 ExplorerBrowser 的窗口树里挑出真正接收文件键盘输入的 HWND。
/// 窗口树里有两层 DirectUIHWND：外层是浏览器框架（承载导航窗格），
/// 内层在 SHELLDLL_DefView 之下，才是文件列表。聚焦外层时 shell 会吞掉
/// 按键，Ctrl+C/Ctrl+V 全部失效；聚焦内层才会走复制粘贴。纯数据逻辑，
/// 便于脱离窗口直接单测。
/// </summary>
public static class ShellFocusTarget
{
    public const string DefViewClassName = "SHELLDLL_DefView";
    public const string DirectUiClassName = "DirectUIHWND";

    public readonly record struct Window(IntPtr Handle, string ClassName, IntPtr Parent);

    /// <summary>
    /// 优先返回 SHELLDLL_DefView 子树里的 DirectUIHWND；视图还没建出内层时
    /// 退回第一个 DirectUIHWND；一个都没有返回 Zero，由调用方回退宿主 HWND。
    /// </summary>
    public static IntPtr Choose(IReadOnlyList<Window> windows)
    {
        var defViews = new HashSet<IntPtr>();
        foreach (var window in windows)
        {
            if (string.Equals(window.ClassName, DefViewClassName, StringComparison.OrdinalIgnoreCase))
            {
                defViews.Add(window.Handle);
            }
        }

        var firstDirectUi = IntPtr.Zero;
        foreach (var window in windows)
        {
            if (!string.Equals(window.ClassName, DirectUiClassName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (firstDirectUi == IntPtr.Zero) firstDirectUi = window.Handle;
            if (defViews.Count > 0 && IsUnderAny(windows, window.Parent, defViews))
            {
                return window.Handle;
            }
        }
        return firstDirectUi;
    }

    private static bool IsUnderAny(IReadOnlyList<Window> windows, IntPtr parent, HashSet<IntPtr> ancestors)
    {
        // 窗口树深度有限；限制步数防止调用方传入带环的坏数据时死循环。
        for (var depth = 0; depth < 64 && parent != IntPtr.Zero; depth++)
        {
            if (ancestors.Contains(parent)) return true;
            var next = IntPtr.Zero;
            foreach (var window in windows)
            {
                if (window.Handle == parent)
                {
                    next = window.Parent;
                    break;
                }
            }
            parent = next;
        }
        return false;
    }
}
