using System.Windows.Input;
using FileTabs;

namespace FileTabs.Tests;

public class ShortcutBindingTests
{
    private static void AssertBinding(ShortcutBinding actual, ModifierKeys modifiers, Key key)
    {
        Assert.Equal(modifiers, actual.Modifiers);
        Assert.Equal(key, actual.WpfKey);
    }

    [Fact]
    public void Defaults_UseExpectedArrowBindings()
    {
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.Back], ModifierKeys.Alt, Key.Left);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.Forward], ModifierKeys.Alt, Key.Right);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.PreviousTab], ModifierKeys.Control, Key.Left);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.NextTab], ModifierKeys.Control, Key.Right);
    }

    [Fact]
    public void Defaults_IncludeDualPaneAndQuickLook()
    {
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.CopyToOtherPane],
            ModifierKeys.Control | ModifierKeys.Shift, Key.C);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.MoveToOtherPane],
            ModifierKeys.Control | ModifierKeys.Shift, Key.M);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.QuickLook],
            ModifierKeys.Control, Key.Q);
    }

    [Fact]
    public void Defaults_IncludeCommandPaletteOnCtrlShiftP()
    {
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.CommandPalette],
            ModifierKeys.Control | ModifierKeys.Shift, Key.P);
        Assert.Equal("打开命令面板", ShortcutDescriber.DisplayName(ShortcutAction.CommandPalette));
        // 设置页按 DisplayOrder 排列，新动作必须在其中才能被改绑。
        Assert.Contains(ShortcutAction.CommandPalette, ShortcutDescriber.DisplayOrder);
        // 默认表、展示顺序都不能出现重复项（重复会让改绑与冲突检测岀错）。
        Assert.Equal(ShortcutDescriber.DisplayOrder.Length,
            ShortcutDescriber.DisplayOrder.Distinct().Count());
        Assert.Equal(ShortcutDescriber.Defaults.Count, ShortcutDescriber.DisplayOrder.Length);
    }

    [Fact]
    public void Defaults_IncludeCurrentDirectoryFilterOnCtrlShiftF()
    {
        // PRD 7.1：Ctrl+Shift+F 打开当前目录实时过滤条，无 Everything 也可用。
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.FilterCurrentDirectory],
            ModifierKeys.Control | ModifierKeys.Shift, Key.F);
        Assert.Equal("过滤当前目录",
            ShortcutDescriber.DisplayName(ShortcutAction.FilterCurrentDirectory));
        Assert.Contains(ShortcutAction.FilterCurrentDirectory, ShortcutDescriber.DisplayOrder);

        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Equal(ShortcutAction.FilterCurrentDirectory,
            ShortcutDescriber.Resolve(bindings, ModifierKeys.Control | ModifierKeys.Shift, Key.F));
        // 与 Ctrl+F（全盘搜索）等其它默认绑定互不冲突。
        Assert.Null(ShortcutDescriber.FindConflict(
            bindings, ShortcutAction.FilterCurrentDirectory,
            ModifierKeys.Control | ModifierKeys.Shift, Key.F));
        // 焦点落在原生 shell 视图里时，子类钩子按同一张绑定表认出这个组合键。
        Assert.True(ShellShortcutRouting.HasBindingFor(bindings, 'F', shift: true));
    }

    [Fact]
    public void OldSettingsWithoutTheFilterActionStillGetTheDefaultBinding()
    {
        // v1 的 settings.json 里没有这一项：读入后必须补上默认的 Ctrl+Shift+F，
        // 而不是让过滤功能在升级后"没有快捷键"。
        var settings = new AppSettings();
        settings.Shortcuts!.Remove(ShortcutAction.FilterCurrentDirectory.ToString());
        var binding = settings.GetShortcutBindings()[ShortcutAction.FilterCurrentDirectory];
        Assert.Equal(Key.F, binding.WpfKey);
        Assert.Equal(ModifierKeys.Control | ModifierKeys.Shift, binding.Modifiers);
    }

    [Fact]
    public void Format_ProducesReadableText()
    {
        Assert.Equal("Ctrl+Shift+T",
            ShortcutDescriber.Format(new ShortcutBinding(
                ModifierKeys.Control | ModifierKeys.Shift, Key.T)));
        Assert.Equal("Alt+Left",
            ShortcutDescriber.Format(new ShortcutBinding(ModifierKeys.Alt, Key.Left)));
        Assert.Equal("未设置", ShortcutDescriber.Format(new ShortcutBinding()));
    }

    [Fact]
    public void Resolve_FindsActionByModifiersAndKey()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Equal(ShortcutAction.Back,
            ShortcutDescriber.Resolve(bindings, ModifierKeys.Alt, Key.Left));
        Assert.Equal(ShortcutAction.NextTab,
            ShortcutDescriber.Resolve(bindings, ModifierKeys.Control, Key.Right));
        Assert.Equal(ShortcutAction.ReopenClosedTab,
            ShortcutDescriber.Resolve(bindings, ModifierKeys.Control | ModifierKeys.Shift, Key.T));
    }

    [Fact]
    public void Resolve_IgnoresBareKeys()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Null(ShortcutDescriber.Resolve(bindings, ModifierKeys.None, Key.Left));
        Assert.Null(ShortcutDescriber.Resolve(bindings, ModifierKeys.None, Key.T));
    }

    [Fact]
    public void FindConflict_DetectsDuplicateBinding()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Equal(ShortcutAction.Back,
            ShortcutDescriber.FindConflict(bindings, ShortcutAction.PreviousTab,
                ModifierKeys.Alt, Key.Left));
        Assert.Null(ShortcutDescriber.FindConflict(bindings, ShortcutAction.NewTab,
            ModifierKeys.Control | ModifierKeys.Alt, Key.T));
    }

    [Fact]
    public void Normalize_FillsMissingAndInvalidBindings()
    {
        var stored = new Dictionary<ShortcutAction, ShortcutBinding>
        {
            [ShortcutAction.NewTab] = new(ModifierKeys.Control, Key.N),
            [ShortcutAction.Back] = new ShortcutBinding(),
        };
        var normalized = ShortcutDescriber.Normalize(stored);
        Assert.Equal(Key.N, normalized[ShortcutAction.NewTab].WpfKey);
        Assert.Equal(Key.Left, normalized[ShortcutAction.Back].WpfKey);
        Assert.Equal(ModifierKeys.Alt, normalized[ShortcutAction.Back].Modifiers);
        Assert.Equal(ShortcutDescriber.Defaults.Count, normalized.Count);
    }

    [Fact]
    public void Normalize_PreservesExplicitlyClearedBinding()
    {
        // 回归：设置页按 Backspace 清空快捷键后保存为 Key="None"，
        // 之前 Normalize 把它当损坏数据恢复成默认键，清空永远不生效。
        var stored = new Dictionary<ShortcutAction, ShortcutBinding>
        {
            [ShortcutAction.CloseTab] = new(ModifierKeys.None, Key.None),
        };
        var normalized = ShortcutDescriber.Normalize(stored);
        Assert.Equal(Key.None, normalized[ShortcutAction.CloseTab].WpfKey);
        Assert.Null(ShortcutDescriber.Resolve(normalized, ModifierKeys.Control, Key.W));
        Assert.Equal("未设置", ShortcutDescriber.Format(normalized[ShortcutAction.CloseTab]));
        // 缺失项与空串 Key 仍回退默认，保持旧行为。
        Assert.Equal(Key.T, normalized[ShortcutAction.NewTab].WpfKey);
    }

    [Fact]
    public void ShortcutBinding_RoundTripsKeyName()
    {
        var binding = new ShortcutBinding(ModifierKeys.Control, Key.F5);
        var copy = binding.Clone();
        Assert.Equal(Key.F5, copy.WpfKey);
        Assert.Equal("F5", copy.Key);
        Assert.Equal(ModifierKeys.Control, copy.Modifiers);
    }

    [Fact]
    public void AppSettings_RebindsAndFallsBackToDefaults()
    {
        var settings = new AppSettings();
        var bindings = settings.GetShortcutBindings();
        Assert.Equal(Key.Left, bindings[ShortcutAction.Back].WpfKey);

        bindings[ShortcutAction.Back] = new ShortcutBinding(ModifierKeys.Control, Key.B);
        settings.SetShortcutBindings(bindings);
        Assert.Equal(Key.B, settings.GetShortcutBindings()[ShortcutAction.Back].WpfKey);

        settings.Shortcuts!.Remove(ShortcutAction.Back.ToString());
        Assert.Equal(Key.Left, settings.GetShortcutBindings()[ShortcutAction.Back].WpfKey);
    }

    [Fact]
    public void ShortcutRow_DisplayFollowsCurrentBinding()
    {
        var row = new ShortcutRow
        {
            Action = ShortcutAction.NextTab,
            DisplayName = ShortcutDescriber.DisplayName(ShortcutAction.NextTab),
            Binding = new ShortcutBinding(ModifierKeys.Control, Key.Right),
        };
        Assert.Equal("Ctrl+Right", row.Display);
    }
}
