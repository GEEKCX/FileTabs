using System.Windows.Input;

namespace FileTabs;

/// <summary>
/// 判断哪些 Ctrl 组合由窗口接管、哪些留给原生 shell。两条按键路径共用：
/// WPF 的 PreviewKeyDown 与 BrowserTab 的 shell 子类钩子。抽成纯函数是为了
/// 脱离窗口与 COM 焦点时序直接单测——shell 视图持焦点时这条路径最容易回归。
/// </summary>
public static class ShellShortcutRouting
{
    private const int VkF5 = 0x74;

    /// <summary>
    /// 默认白名单：未注入绑定表查询时使用（BrowserTab 独立构造、单测）。
    /// C/M 只在按住 Shift 时接管，保证普通 Ctrl+C 仍是剪贴板复制。
    /// </summary>
    public static bool IsWindowShortcut(int virtualKey, bool shift)
        => virtualKey is 'T' or 'W' or 'H' or 'F' or 'L' or 'S' or 'O' or 'R' or 'Q' or VkF5
            || (shift && virtualKey is 'C' or 'M');

    /// <summary>
    /// 按当前绑定表判断 shell 视图里按下的 Ctrl(+Shift)+键是否属于窗口快捷键。
    /// 这样设置页改绑到白名单外的键（例如 Ctrl+X）也能在 shell 焦点下触发。
    /// 安全底线：裸 Ctrl+C/V/X/A/Z 是 shell 的文件操作键，即使绑定表里意外
    /// 有动作绑到它们也绝不吞掉——否则复制/剪切/粘贴会全部失效。
    /// </summary>
    public static bool HasBindingFor(
        IReadOnlyDictionary<ShortcutAction, ShortcutBinding> bindings, int virtualKey, bool shift)
    {
        if (!shift && virtualKey is 'C' or 'V' or 'X' or 'A' or 'Z') return false;
        var modifiers = ModifierKeys.Control
            | (shift ? ModifierKeys.Shift : ModifierKeys.None);
        foreach (var binding in bindings.Values)
        {
            if (binding.Modifiers == modifiers
                && binding.WpfKey != Key.None
                && KeyInterop.VirtualKeyFromKey(binding.WpfKey) == virtualKey)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// WPF 按键路径只接管 Ctrl 与 Ctrl+Shift；带 Alt/Win 的组合不属于窗口快捷键。
    /// 原来用 Modifiers == Control 会把 Ctrl+Shift+C/M/T 漏到文件快捷键兜底，
    /// 被当成普通 Ctrl+C 转发给 shell。
    /// </summary>
    public static bool IsRoutableToWindow(int modifiers)
        => (modifiers & 0x2) != 0                     // Ctrl (ModifierKeys.Control)
            && (modifiers & ~(0x2 | 0x4)) == 0;      // 只允许额外的 Shift(0x4)

    /// <summary>
    /// 焦点在可编辑文本控件里时，Ctrl/Alt+左右方向键是文本导航（按词移动、
    /// 按词选择），窗口不能把它抢去切标签页或后退/前进。
    /// </summary>
    public static bool TextEditingClaimsArrow(
        bool textEditingFocus, Key key, ModifierKeys modifiers)
        => textEditingFocus
            && (key is Key.Left or Key.Right)
            && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;

    /// <summary>
    /// 设置页可绑定的组合是否真的会被按键路由分发：Ctrl(+Shift)+字母/F5，
    /// 或 Alt/Ctrl(+Shift)+左右方向键。Shift 单独、Ctrl+Alt、Win 组合在任何
    /// 焦点下都不会触发；裸 Ctrl+C/V/X/A/Z 是 shell 的剪贴板/撤销键，硬性
    /// 保留，绑定了也不会在 shell 焦点下生效。
    /// </summary>
    public static bool IsSupportedShortcutBinding(ModifierKeys modifiers, Key key)
    {
        if (modifiers.HasFlag(ModifierKeys.Windows)) return false;
        var hasCtrl = modifiers.HasFlag(ModifierKeys.Control);
        var hasAlt = modifiers.HasFlag(ModifierKeys.Alt);
        var hasShift = modifiers.HasFlag(ModifierKeys.Shift);
        if (key is Key.Left or Key.Right)
        {
            return hasCtrl ^ hasAlt; // 恰好 Ctrl 或 Alt，可叠加 Shift
        }
        if (key == Key.F5 || (key is >= Key.A and <= Key.Z))
        {
            if (!hasCtrl || hasAlt) return false;
            if (!hasShift && (key is Key.C or Key.V or Key.X or Key.A or Key.Z)) return false;
            return true;
        }
        return false;
    }
}
