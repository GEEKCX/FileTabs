using System.Windows.Input;
using FileTabs;

namespace FileTabs.Tests;

public class ShortcutBindingTests
{
    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;

    private static void AssertBinding(ShortcutBinding actual, ModifierKeys modifiers, Key key)
    {
        Assert.Equal(modifiers, actual.Modifiers);
        Assert.Equal(key, actual.WpfKey);
    }

    [Theory]
    [InlineData(Ctrl, Key.T, ShortcutAction.NewTab)]
    [InlineData(Ctrl, Key.W, ShortcutAction.CloseTab)]
    [InlineData(Ctrl, Key.F4, ShortcutAction.CloseTab)]
    [InlineData(CtrlShift, Key.T, ShortcutAction.ReopenClosedTab)]
    [InlineData(Ctrl, Key.Tab, ShortcutAction.NextTab)]
    [InlineData(Ctrl, Key.PageDown, ShortcutAction.NextTab)]
    [InlineData(CtrlShift, Key.Tab, ShortcutAction.PreviousTab)]
    [InlineData(Ctrl, Key.PageUp, ShortcutAction.PreviousTab)]
    [InlineData(CtrlShift, Key.PageUp, ShortcutAction.MoveTabLeft)]
    [InlineData(CtrlShift, Key.PageDown, ShortcutAction.MoveTabRight)]
    [InlineData(CtrlShift, Key.A, ShortcutAction.SearchTabs)]
    [InlineData(ModifierKeys.Alt, Key.Left, ShortcutAction.Back)]
    [InlineData(ModifierKeys.Alt, Key.Right, ShortcutAction.Forward)]
    [InlineData(ModifierKeys.Alt, Key.Up, ShortcutAction.Up)]
    [InlineData(ModifierKeys.Alt, Key.Home, ShortcutAction.Home)]
    [InlineData(Ctrl, Key.L, ShortcutAction.AddressBar)]
    [InlineData(ModifierKeys.Alt, Key.D, ShortcutAction.AddressBar)]
    [InlineData(Ctrl, Key.F, ShortcutAction.Search)]
    [InlineData(ModifierKeys.None, Key.F3, ShortcutAction.Search)]
    [InlineData(Ctrl, Key.R, ShortcutAction.Refresh)]
    [InlineData(ModifierKeys.None, Key.F5, ShortcutAction.Refresh)]
    [InlineData(Ctrl, Key.H, ShortcutAction.History)]
    [InlineData(Ctrl, Key.D, ShortcutAction.AddBookmark)]
    [InlineData(CtrlShift, Key.D, ShortcutAction.BookmarkAllTabs)]
    [InlineData(CtrlShift, Key.B, ShortcutAction.ToggleBookmarkBar)]
    [InlineData(CtrlShift, Key.O, ShortcutAction.SearchBookmarks)]
    [InlineData(CtrlShift, Key.W, ShortcutAction.CloseWindow)]
    [InlineData(ModifierKeys.Alt, Key.F, ShortcutAction.OpenMenu)]
    [InlineData(ModifierKeys.None, Key.F6, ShortcutAction.CycleFocus)]
    [InlineData(Ctrl, Key.OemPlus, ShortcutAction.ZoomIn)]
    [InlineData(Ctrl, Key.Subtract, ShortcutAction.ZoomOut)]
    [InlineData(Ctrl, Key.D0, ShortcutAction.ResetZoom)]
    public void Defaults_FollowChromeConventions(ModifierKeys modifiers, Key key, ShortcutAction expected)
    {
        Assert.Equal(expected, ShortcutDescriber.Resolve(ShortcutDescriber.Normalize(null), modifiers, key));
    }

    [Fact]
    public void Defaults_IncludeDualPaneAndQuickLook()
    {
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.CopyToOtherPane], CtrlShift, Key.C);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.MoveToOtherPane], CtrlShift, Key.M);
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.QuickLook], Ctrl, Key.Q);
    }

    [Fact]
    public void Defaults_IncludeCommandPaletteOnCtrlShiftP()
    {
        AssertBinding(ShortcutDescriber.Defaults[ShortcutAction.CommandPalette], CtrlShift, Key.P);
        Assert.Equal("打开命令面板", ShortcutDescriber.DisplayName(ShortcutAction.CommandPalette));
    }

    [Fact]
    public void Defaults_CoverEveryActionWithoutConflicts()
    {
        Assert.Equal(Enum.GetValues<ShortcutAction>().Order(), ShortcutDescriber.DisplayOrder.Order());
        var bindings = ShortcutDescriber.Normalize(null);
        foreach (var (action, binding) in bindings)
        {
            if (binding.WpfKey == Key.None) continue;
            Assert.True(ShellShortcutRouting.IsSupportedShortcutBinding(binding.Modifiers, binding.WpfKey),
                $"{action} 的默认键 {binding} 不受支持");
            Assert.Null(ShortcutDescriber.FindConflict(bindings, action, binding.Modifiers, binding.WpfKey));
            Assert.Equal(0, ShortcutDescriber.TabNumberFor(binding.Modifiers, binding.WpfKey));
            Assert.Null(ShortcutDescriber.ViewTagFor(binding.Modifiers, binding.WpfKey));
        }
        Assert.Null(ShortcutDescriber.Resolve(bindings, CtrlShift, Key.N));
    }

    [Fact]
    public void Format_ProducesReadableText()
    {
        Assert.Equal("Ctrl+Shift+T", ShortcutDescriber.Format(new ShortcutBinding(CtrlShift, Key.T)));
        Assert.Equal("Alt+←", ShortcutDescriber.Format(new ShortcutBinding(ModifierKeys.Alt, Key.Left)));
        Assert.Equal("Ctrl+0", ShortcutDescriber.Format(new ShortcutBinding(Ctrl, Key.D0)));
        Assert.Equal("Ctrl+Shift+PgUp", ShortcutDescriber.Format(new ShortcutBinding(CtrlShift, Key.PageUp)));
        Assert.Equal("Ctrl+Enter", ShortcutDescriber.Format(new ShortcutBinding(Ctrl, Key.Enter)));
        Assert.Equal("未设置", ShortcutDescriber.Format(new ShortcutBinding()));
    }

    [Fact]
    public void Resolve_IgnoresBareKeys()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Null(ShortcutDescriber.Resolve(bindings, ModifierKeys.None, Key.Left));
        Assert.Null(ShortcutDescriber.Resolve(bindings, ModifierKeys.None, Key.T));
    }

    [Fact]
    public void Aliases_YieldToUserBindingsAndStopAfterRebinding()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Contains("Ctrl+PgDn", ShortcutDescriber.ActiveAliases(bindings, ShortcutAction.NextTab));

        bindings[ShortcutAction.QuickLook] = new ShortcutBinding(Ctrl, Key.PageDown);
        Assert.Equal(ShortcutAction.QuickLook, ShortcutDescriber.Resolve(bindings, Ctrl, Key.PageDown));
        Assert.DoesNotContain("Ctrl+PgDn", ShortcutDescriber.ActiveAliases(bindings, ShortcutAction.NextTab));

        bindings[ShortcutAction.Refresh] = new ShortcutBinding(ModifierKeys.None, Key.None);
        Assert.Null(ShortcutDescriber.Resolve(bindings, ModifierKeys.None, Key.F5));
        Assert.Empty(ShortcutDescriber.ActiveAliases(bindings, ShortcutAction.Refresh));
    }

    [Fact]
    public void FindConflict_DetectsDuplicateBinding()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Equal(ShortcutAction.Back,
            ShortcutDescriber.FindConflict(bindings, ShortcutAction.PreviousTab,
                ModifierKeys.Alt, Key.Left));
        Assert.Equal(ShortcutAction.CycleFocus,
            ShortcutDescriber.FindConflict(bindings, ShortcutAction.PreviousTab,
                ModifierKeys.None, Key.F6));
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
    public void Normalize_MigratesLegacyTabSwitchingButKeepsCustomChoices()
    {
        var legacy = new Dictionary<ShortcutAction, ShortcutBinding>
        {
            [ShortcutAction.NextTab] = new(Ctrl, Key.Right),
            [ShortcutAction.PreviousTab] = new(CtrlShift, Key.Left),
            [ShortcutAction.QuickLook] = new(Ctrl, Key.D),
        };
        var normalized = ShortcutDescriber.Normalize(legacy);
        AssertBinding(normalized[ShortcutAction.NextTab], Ctrl, Key.Tab);
        AssertBinding(normalized[ShortcutAction.PreviousTab], CtrlShift, Key.Left);
        // 旧的 Ctrl+→ 仍可作为备用键切标签。
        Assert.Equal(ShortcutAction.NextTab, ShortcutDescriber.Resolve(normalized, Ctrl, Key.Right));
        // 新动作不抢用户已经占用的键。
        Assert.Equal(ShortcutAction.QuickLook, ShortcutDescriber.Resolve(normalized, Ctrl, Key.D));
        Assert.Equal(Key.None, normalized[ShortcutAction.AddBookmark].WpfKey);

        // 升级后用户主动改回 Ctrl+→，不再迁移。
        normalized[ShortcutAction.NextTab] = new ShortcutBinding(Ctrl, Key.Right);
        AssertBinding(ShortcutDescriber.Normalize(normalized)[ShortcutAction.NextTab], Ctrl, Key.Right);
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
        Assert.False(new ShortcutRow { Binding = normalized[ShortcutAction.CloseTab] }.HasBinding);
        Assert.True(new ShortcutRow { Binding = normalized[ShortcutAction.NewTab] }.HasBinding);
        // 缺失项与空串 Key 仍回退默认，保持旧行为。
        Assert.Equal(Key.T, normalized[ShortcutAction.NewTab].WpfKey);
    }

    [Theory]
    [InlineData(1, 5, 0)]
    [InlineData(5, 5, 4)]
    [InlineData(6, 5, -1)]
    [InlineData(9, 5, 4)]
    [InlineData(9, 12, 11)]
    [InlineData(1, 0, -1)]
    public void TabIndexForNumber_FollowsChrome(int number, int count, int expected)
        => Assert.Equal(expected, ShortcutDescriber.TabIndexForNumber(number, count));

    [Fact]
    public void FixedDigitShortcuts_MapTabsAndViews()
    {
        Assert.Equal(3, ShortcutDescriber.TabNumberFor(Ctrl, Key.D3));
        Assert.Equal(9, ShortcutDescriber.TabNumberFor(Ctrl, Key.NumPad9));
        Assert.Equal(0, ShortcutDescriber.TabNumberFor(Ctrl, Key.D0));
        Assert.Equal("Details", ShortcutDescriber.ViewTagFor(CtrlShift, Key.D6));
        Assert.Null(ShortcutDescriber.ViewTagFor(CtrlShift, Key.D9));
        for (var i = 0; i < 8; i++)
        {
            Assert.NotNull(FolderViewMemory.ModeFor(ShortcutDescriber.ViewTagFor(CtrlShift, Key.D1 + i)!));
        }
    }

    [Theory]
    [InlineData(2, -1, 4, 0, 1)]
    [InlineData(0, -1, 4, 0, 0)]
    [InlineData(3, 1, 4, 0, 3)]
    [InlineData(1, -1, 4, 1, 1)]
    [InlineData(0, 1, 4, 1, 0)]
    public void MoveTarget_RespectsEdgesAndPinnedTabs(int from, int direction, int count, int pinned, int expected)
        => Assert.Equal(expected, ShortcutDescriber.MoveTarget(from, direction, count, pinned));

    [Fact]
    public void ShortcutBinding_RoundTripsKeyName()
    {
        var binding = new ShortcutBinding(ModifierKeys.Control, Key.F5);
        var copy = binding.Clone();
        Assert.Equal(Key.F5, copy.WpfKey);
        Assert.Equal("F5", copy.Key);
        Assert.Equal(ModifierKeys.Control, copy.Modifiers);
        Assert.Equal(Key.PageUp, new ShortcutBinding(Ctrl, Key.PageUp).Clone().WpfKey);
        Assert.Equal(Key.Enter, new ShortcutBinding(Ctrl, Key.Enter).Clone().WpfKey);
    }

    [Fact]
    public void AppSettings_RebindsAndFallsBackToDefaults()
    {
        var settings = new AppSettings();
        var bindings = settings.GetShortcutBindings();
        Assert.Equal(Key.Left, bindings[ShortcutAction.Back].WpfKey);

        bindings[ShortcutAction.Back] = new ShortcutBinding(ModifierKeys.Control, Key.G);
        settings.SetShortcutBindings(bindings);
        Assert.Equal(Key.G, settings.GetShortcutBindings()[ShortcutAction.Back].WpfKey);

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
            Binding = new ShortcutBinding(ModifierKeys.Control, Key.Tab),
        };
        Assert.Equal("Ctrl+Tab", row.Display);
    }
}
