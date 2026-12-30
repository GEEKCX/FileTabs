using System.Windows.Input;

namespace FileTabs;

/// <summary>原生 shell 视图里的一次按键。</summary>
internal readonly record struct ShellKeyPress(
    BrowserTab Tab, ModifierKeys Modifiers, Key Key, bool IsRepeat, bool InTextEdit, IntPtr Window = default);

/// <summary>
/// 判断哪些组合键由窗口接管、哪些留给原生 shell 或文本框。两条按键路径共用：
/// WPF 的按键路径与 BrowserTab 的 shell 按键钩子。抽成纯函数是为了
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
    /// </summary>
    public static bool HasBindingFor(
        IReadOnlyDictionary<ShortcutAction, ShortcutBinding> bindings, int virtualKey, bool shift)
        => Resolve(
            bindings as IDictionary<ShortcutAction, ShortcutBinding>
                ?? new Dictionary<ShortcutAction, ShortcutBinding>(bindings),
            ModifierKeys.Control | (shift ? ModifierKeys.Shift : ModifierKeys.None),
            KeyFromVirtualKey(virtualKey),
            textEditing: false) is not null;

    public static Key KeyFromVirtualKey(int virtualKey)
        => virtualKey is > 0 and < 0xFF ? KeyInterop.KeyFromVirtualKey(virtualKey) : Key.None;

    /// <summary>
    /// 两条按键路径共用的解析入口。裸 Ctrl+C/V/X/A/Z/Y 是文件操作键，即使
    /// 绑定表里意外有动作绑到它们也绝不吞掉。
    /// </summary>
    public static ShortcutAction? Resolve(
        IDictionary<ShortcutAction, ShortcutBinding> bindings,
        ModifierKeys modifiers, Key key, bool textEditing)
    {
        if (IsReservedForFiles(modifiers, key)) return null;
        if (TextEditingClaimsKey(textEditing, key, modifiers)) return null;
        var action = ShortcutDescriber.Resolve(bindings, modifiers, key);
        // 文本框里的 Ctrl+Enter 留给输入框自己。
        if (textEditing && key == Key.Enter) return null;
        return action;
    }

    /// <summary>原生视图里会写入系统撤销栈的按键。</summary>
    public static bool IsNativeMutationKey(ModifierKeys modifiers, Key key) => (modifiers, key) switch
    {
        (ModifierKeys.None or ModifierKeys.Shift, Key.Delete) => true,
        (ModifierKeys.None, Key.F2) => true,
        (ModifierKeys.Shift, Key.Insert) => true,
        (ModifierKeys.Control, Key.D or Key.V or Key.Z or Key.Y) => true,
        (ModifierKeys.Control | ModifierKeys.Shift, Key.N) => true,
        _ => false,
    };

    /// <summary>文件剪贴板、全选、撤销键。除快速传输接管的粘贴和撤销外，窗口不处理。</summary>
    public static bool IsReservedForFiles(ModifierKeys modifiers, Key key)
        => modifiers == ModifierKeys.Control
            && key is Key.C or Key.V or Key.X or Key.A or Key.Z or Key.Y;

    /// <summary>
    /// 焦点在可编辑文本控件里时，Ctrl/Alt+左右方向键是文本导航（按词移动、
    /// 按词选择），窗口不能把它抢去切标签页或后退/前进。
    /// </summary>
    public static bool TextEditingClaimsArrow(
        bool textEditingFocus, Key key, ModifierKeys modifiers)
        => textEditingFocus
            && (key is Key.Left or Key.Right)
            && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;

    /// <summary>文本框自己要用的按键：方向键、Ctrl+Home/End 等。</summary>
    public static bool TextEditingClaimsKey(bool textEditingFocus, Key key, ModifierKeys modifiers)
    {
        if (!textEditingFocus) return false;
        if (TextEditingClaimsArrow(true, key, modifiers)) return true;
        return modifiers.HasFlag(ModifierKeys.Control)
            && key is Key.Up or Key.Down or Key.Home or Key.End or Key.Insert or Key.Delete;
    }

    /// <summary>
    /// 设置页可绑定的组合是否真的会被按键路由分发。
    /// Ctrl(+Shift) 或 Alt(+Shift) 搭配字母、数字、符号、方向键、翻页键；
    /// 功能键可以单按。Ctrl+Alt（AltGr）与 Win 组合不接受。
    /// </summary>
    public static bool IsSupportedShortcutBinding(ModifierKeys modifiers, Key key)
    {
        if (modifiers.HasFlag(ModifierKeys.Windows)) return false;
        var hasCtrl = modifiers.HasFlag(ModifierKeys.Control);
        var hasAlt = modifiers.HasFlag(ModifierKeys.Alt);
        if (hasCtrl && hasAlt) return false;

        if (key is >= Key.F1 and <= Key.F12)
        {
            // F2 留给重命名，F10 是系统菜单键，Alt+F4 是系统关闭窗口。
            if (key == Key.F10) return false;
            if (key == Key.F2 && !hasCtrl && !hasAlt) return false;
            return !(hasAlt && key == Key.F4);
        }
        if (!hasCtrl && !hasAlt) return false;
        if (IsReservedForFiles(modifiers, key)) return false;

        return key switch
        {
            >= Key.A and <= Key.Z => true,
            >= Key.D0 and <= Key.D9 => true,
            >= Key.NumPad0 and <= Key.NumPad9 => true,
            Key.Left or Key.Right or Key.Up or Key.Down => true,
            Key.Home or Key.End or Key.PageUp or Key.PageDown => true,
            // Alt+Tab 归系统，Alt+Enter 是属性。
            Key.Tab or Key.Enter => hasCtrl,
            Key.OemPlus or Key.OemMinus or Key.OemComma or Key.OemPeriod
                or Key.OemQuestion or Key.OemSemicolon or Key.OemQuotes
                or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.OemPipe or Key.OemTilde
                or Key.Add or Key.Subtract or Key.Multiply or Key.Divide => true,
            _ => false,
        };
    }
}
