using System.Text.Json.Serialization;
using System.Windows.Input;

namespace FileTabs;

/// <summary>设置页列表行。Display 随 Binding 实时变化，点击捕获后刷新即可。</summary>
public sealed class ShortcutRow
{
    public ShortcutAction Action { get; set; }
    public string DisplayName { get; set; } = "";
    public ShortcutBinding? Binding { get; set; }
    public string Display => ShortcutDescriber.Format(Binding!);
}

/// <summary>可重新绑定的窗口级动作。原生 shell 视图不介入这些动作。</summary>
public enum ShortcutAction
{
    NewTab,
    CloseTab,
    ReopenClosedTab,
    History,
    Search,
    AddressBar,
    SaveWorkspace,
    OpenWorkspace,
    Refresh,
    Back,
    Forward,
    PreviousTab,
    NextTab,
    CopyToOtherPane,
    MoveToOtherPane,
    QuickLook,
    CommandPalette,
    FilterCurrentDirectory,
}

/// <summary>可序列化的组合键：修饰键位掩码 + WPF Key 名。无 WPF 依赖的部分由 ShortcutDescriber 处理。</summary>
public sealed class ShortcutBinding
{
    public ModifierKeys Modifiers { get; set; }
    public string Key { get; set; } = "";

    [JsonIgnore]
    public Key WpfKey => ShortcutDescriber.ParseKey(Key);

    public ShortcutBinding()
    {
    }

    public ShortcutBinding(ModifierKeys modifiers, Key key)
    {
        Modifiers = modifiers;
        Key = ShortcutDescriber.KeyName(key);
    }

    public ShortcutBinding Clone() => new(Modifiers, ShortcutDescriber.ParseKey(Key));

    public override string ToString() => ShortcutDescriber.Format(this);
}

/// <summary>
/// 快捷键的解析、格式化、冲突检测与默认值，全部不依赖窗口，便于单测。
/// 按键名采用 WPF Key 枚举名（字母为 A-Z，方向键为 Left/Right，F5 为 F5），
/// 与 win32 虚拟键通过 KeyInterop 一一对应。
/// </summary>
public static class ShortcutDescriber
{
    /// <summary>默认绑定。Alt+←/→ 为当前标签页后退/前进，Ctrl+←/→ 为切换左右标签。</summary>
    public static IReadOnlyDictionary<ShortcutAction, ShortcutBinding> Defaults { get; } =
        new Dictionary<ShortcutAction, ShortcutBinding>
        {
            [ShortcutAction.NewTab] = new(ModifierKeys.Control, Key.T),
            [ShortcutAction.CloseTab] = new(ModifierKeys.Control, Key.W),
            [ShortcutAction.ReopenClosedTab] = new(ModifierKeys.Control | ModifierKeys.Shift, Key.T),
            [ShortcutAction.History] = new(ModifierKeys.Control, Key.H),
            [ShortcutAction.Search] = new(ModifierKeys.Control, Key.F),
            [ShortcutAction.AddressBar] = new(ModifierKeys.Control, Key.L),
            [ShortcutAction.SaveWorkspace] = new(ModifierKeys.Control, Key.S),
            [ShortcutAction.OpenWorkspace] = new(ModifierKeys.Control, Key.O),
            [ShortcutAction.Refresh] = new(ModifierKeys.Control, Key.R),
            [ShortcutAction.Back] = new(ModifierKeys.Alt, Key.Left),
            [ShortcutAction.Forward] = new(ModifierKeys.Alt, Key.Right),
            [ShortcutAction.PreviousTab] = new(ModifierKeys.Control, Key.Left),
            [ShortcutAction.NextTab] = new(ModifierKeys.Control, Key.Right),
            [ShortcutAction.CopyToOtherPane] = new(ModifierKeys.Control | ModifierKeys.Shift, Key.C),
            [ShortcutAction.MoveToOtherPane] = new(ModifierKeys.Control | ModifierKeys.Shift, Key.M),
            [ShortcutAction.QuickLook] = new(ModifierKeys.Control, Key.Q),
            [ShortcutAction.CommandPalette] = new(ModifierKeys.Control | ModifierKeys.Shift, Key.P),
            [ShortcutAction.FilterCurrentDirectory] = new(ModifierKeys.Control | ModifierKeys.Shift, Key.F),
        };

    /// <summary>展示顺序，设置页按此排列。</summary>
    public static readonly ShortcutAction[] DisplayOrder =
    [
        ShortcutAction.NewTab,
        ShortcutAction.CloseTab,
        ShortcutAction.ReopenClosedTab,
        ShortcutAction.PreviousTab,
        ShortcutAction.NextTab,
        ShortcutAction.Back,
        ShortcutAction.Forward,
        ShortcutAction.CopyToOtherPane,
        ShortcutAction.MoveToOtherPane,
        ShortcutAction.QuickLook,
        ShortcutAction.CommandPalette,
        ShortcutAction.History,
        ShortcutAction.Search,
        ShortcutAction.FilterCurrentDirectory,
        ShortcutAction.AddressBar,
        ShortcutAction.SaveWorkspace,
        ShortcutAction.OpenWorkspace,
        ShortcutAction.Refresh,
    ];

    /// <summary>设置页展示用的动作名。</summary>
    public static string DisplayName(ShortcutAction action) => action switch
    {
        ShortcutAction.NewTab => "新建标签页",
        ShortcutAction.CloseTab => "关闭当前标签页",
        ShortcutAction.ReopenClosedTab => "重开最近关闭的标签页",
        ShortcutAction.History => "打开历史记录",
        ShortcutAction.Search => "聚焦全盘搜索（无 Everything 时回退本地）",
        ShortcutAction.FilterCurrentDirectory => "过滤当前目录",
        ShortcutAction.AddressBar => "编辑地址栏",
        ShortcutAction.SaveWorkspace => "保存当前标签组为工作区",
        ShortcutAction.OpenWorkspace => "打开 / 切换工作区",
        ShortcutAction.Refresh => "刷新当前文件夹",
        ShortcutAction.Back => "当前标签页后退",
        ShortcutAction.Forward => "当前标签页前进",
        ShortcutAction.PreviousTab => "切换到左侧标签页",
        ShortcutAction.NextTab => "切换到右侧标签页",
        ShortcutAction.CopyToOtherPane => "复制选中项到另一窗格",
        ShortcutAction.MoveToOtherPane => "移动选中项到另一窗格",
        ShortcutAction.QuickLook => "快速预览选中项",
        ShortcutAction.CommandPalette => "打开命令面板",
        _ => action.ToString(),
    };

    public static Key ParseKey(string? name)
        => Enum.TryParse<Key>(name, ignoreCase: true, out var key) ? key : Key.None;

    public static string KeyName(Key key) => key.ToString();

    /// <summary>把修饰键与主键拼成展示文本：Ctrl+Alt+Shift+T。</summary>
    public static string Format(ShortcutBinding binding)
    {
        if (binding is null || binding.WpfKey == Key.None) return "未设置";
        var parts = new List<string>(4);
        if (binding.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (binding.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (binding.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (binding.Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(binding.Key);
        return string.Join("+", parts);
    }

    /// <summary>
    /// 从现有 settings 合并默认值：缺失或损坏的项回退到默认，避免旧版本
    /// settings.json 没有方向键绑定时四个方向键直接失效。
    /// </summary>
    public static Dictionary<ShortcutAction, ShortcutBinding> Normalize(
        IDictionary<ShortcutAction, ShortcutBinding>? stored)
    {
        var result = new Dictionary<ShortcutAction, ShortcutBinding>();
        foreach (var (action, fallback) in Defaults)
        {
            if (stored is not null
                && stored.TryGetValue(action, out var value)
                && value is { } binding
                && (binding.WpfKey != Key.None
                    // 用户按 Backspace 清空快捷键会存成 Key="None"；这是显式选择
                    // “未设置”，不能当损坏数据还原成默认键。空串/未知键名才回退。
                    || string.Equals(binding.Key, nameof(Key.None), StringComparison.OrdinalIgnoreCase)))
            {
                result[action] = binding;
            }
            else
            {
                result[action] = fallback.Clone();
            }
        }
        return result;
    }

    /// <summary>
    /// 查找组合键对应的动作。没有修饰键的方向键不接管（文件列表里要用方向键
    /// 移动选中项），所以要求至少一个修饰键。
    /// </summary>
    public static ShortcutAction? Resolve(
        IDictionary<ShortcutAction, ShortcutBinding> bindings,
        ModifierKeys modifiers,
        Key key)
    {
        if (key == Key.None || modifiers == ModifierKeys.None) return null;
        foreach (var (action, binding) in bindings)
        {
            if (binding.WpfKey == key && binding.Modifiers == modifiers) return action;
        }
        return null;
    }

    /// <summary>返回与目标组合冲突的动作；自己与其它空绑定都不算冲突。</summary>
    public static ShortcutAction? FindConflict(
        IDictionary<ShortcutAction, ShortcutBinding> bindings,
        ShortcutAction target,
        ModifierKeys modifiers,
        Key key)
    {
        if (key == Key.None || modifiers == ModifierKeys.None) return null;
        foreach (var (action, binding) in bindings)
        {
            if (action != target && binding.WpfKey == key && binding.Modifiers == modifiers)
            {
                return action;
            }
        }
        return null;
    }
}
