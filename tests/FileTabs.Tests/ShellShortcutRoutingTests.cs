using System.Windows.Input;
using FileTabs;

namespace FileTabs.Tests;

public class ShellShortcutRoutingTests
{
    private const int VkF5 = 0x74;

    [Theory]
    [InlineData('T', false)]
    [InlineData('W', false)]
    [InlineData('H', false)]
    [InlineData('F', false)]
    [InlineData('L', false)]
    [InlineData('Q', false)]
    [InlineData(VkF5, false)]
    [InlineData('C', true)]
    [InlineData('M', true)]
    public void IsWindowShortcut_ClaimsWindowChords(int vk, bool shift)
    {
        Assert.True(ShellShortcutRouting.IsWindowShortcut(vk, shift));
    }

    [Theory]
    [InlineData('C', false)]  // plain Ctrl+C must reach the shell
    [InlineData('M', false)]
    [InlineData('V', false)]
    [InlineData('A', false)]
    [InlineData('X', false)]
    [InlineData('Z', false)]
    [InlineData('N', true)]   // Ctrl+Shift+N = new folder in the shell
    public void IsWindowShortcut_LeavesShellFileOperationsAlone(int vk, bool shift)
    {
        Assert.False(ShellShortcutRouting.IsWindowShortcut(vk, shift));
    }

    [Fact]
    public void HasBindingFor_FindsReboundKeyOutsideDefaultWhitelist()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        // 用户把 QuickLook 改绑到 Ctrl+P（默认白名单里没有 P，也不是文件操作键）。
        bindings[ShortcutAction.QuickLook] = new ShortcutBinding(ModifierKeys.Control, Key.P);

        Assert.True(ShellShortcutRouting.HasBindingFor(bindings, 'P', shift: false));
    }

    [Fact]
    public void HasBindingFor_NeverStealsShellFileOperations()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        // 即使绑定表里真有动作绑到裸 Ctrl+C（不该发生，但防御性排除）。
        bindings[ShortcutAction.QuickLook] = new ShortcutBinding(ModifierKeys.Control, Key.C);

        foreach (var vk in new[] { 'C', 'V', 'X', 'A', 'Z' })
        {
            Assert.False(ShellShortcutRouting.HasBindingFor(bindings, vk, shift: false));
        }
    }

    [Fact]
    public void HasBindingFor_RespectsShift()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        // 默认 Ctrl+Shift+C = 复制到另一窗格：带 Shift 命中，不带 Shift 不命中。
        Assert.True(ShellShortcutRouting.HasBindingFor(bindings, 'C', shift: true));
        Assert.False(ShellShortcutRouting.HasBindingFor(bindings, 'C', shift: false));
        // 默认 Ctrl+Shift+M 同理。
        Assert.True(ShellShortcutRouting.HasBindingFor(bindings, 'M', shift: true));
    }

    [Fact]
    public void Resolve_LeavesTextNavigationAndEnterToTextBoxes()
    {
        var bindings = ShortcutDescriber.Normalize(null);
        Assert.Null(ShellShortcutRouting.Resolve(bindings, ModifierKeys.Control, Key.Right, textEditing: true));
        Assert.Null(ShellShortcutRouting.Resolve(bindings, ModifierKeys.Control, Key.Enter, textEditing: true));
        Assert.Equal(ShortcutAction.NextTab,
            ShellShortcutRouting.Resolve(bindings, ModifierKeys.Control, Key.Tab, textEditing: true));
        Assert.Equal(ShortcutAction.OpenInNewTab,
            ShellShortcutRouting.Resolve(bindings, ModifierKeys.Control, Key.Enter, textEditing: false));
    }

    [Theory]
    [InlineData(0x09, Key.Tab)]
    [InlineData(0x21, Key.PageUp)]
    [InlineData(0x22, Key.PageDown)]
    [InlineData(0x31, Key.D1)]
    [InlineData(0xBB, Key.OemPlus)]
    [InlineData(0xBD, Key.OemMinus)]
    [InlineData(0xBC, Key.OemComma)]
    [InlineData(0x0D, Key.Enter)]
    public void KeyFromVirtualKey_CoversNewKeys(int vk, Key expected)
        => Assert.Equal(expected, ShellShortcutRouting.KeyFromVirtualKey(vk));

    [Fact]
    public void TextEditingClaimsArrow_KeepsCtrlAndAltArrowsInsideTextBoxes()
    {
        Assert.True(ShellShortcutRouting.TextEditingClaimsArrow(
            textEditingFocus: true, Key.Left, ModifierKeys.Control));
        Assert.True(ShellShortcutRouting.TextEditingClaimsArrow(
            textEditingFocus: true, Key.Right, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.True(ShellShortcutRouting.TextEditingClaimsArrow(
            textEditingFocus: true, Key.Left, ModifierKeys.Alt));
        // 焦点不在文本框里时方向键仍归窗口。
        Assert.False(ShellShortcutRouting.TextEditingClaimsArrow(
            textEditingFocus: false, Key.Left, ModifierKeys.Control));
        // 普通按键（如 Ctrl+W）不受影响。
        Assert.False(ShellShortcutRouting.TextEditingClaimsArrow(
            textEditingFocus: true, Key.W, ModifierKeys.Control));
    }

    [Theory]
    [InlineData(ModifierKeys.Control, Key.T, true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, Key.T, true)]
    [InlineData(ModifierKeys.Control, Key.F5, true)]
    [InlineData(ModifierKeys.Alt, Key.Left, true)]
    [InlineData(ModifierKeys.Control, Key.Right, true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, Key.Left, true)]
    [InlineData(ModifierKeys.Control, Key.C, false)]   // 剪贴板保留键
    [InlineData(ModifierKeys.Control, Key.V, false)]
    [InlineData(ModifierKeys.Control, Key.X, false)]
    [InlineData(ModifierKeys.Control, Key.A, false)]
    [InlineData(ModifierKeys.Control, Key.Z, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, Key.C, true)]
    [InlineData(ModifierKeys.Shift, Key.T, false)]     // 只有 Shift 不会触发
    [InlineData(ModifierKeys.Alt, Key.T, true)]
    [InlineData(ModifierKeys.Control, Key.Tab, true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, Key.PageUp, true)]
    [InlineData(ModifierKeys.None, Key.F7, true)]
    [InlineData(ModifierKeys.None, Key.F2, false)]     // 重命名
    [InlineData(ModifierKeys.None, Key.T, false)]
    [InlineData(ModifierKeys.Alt, Key.F4, false)]
    [InlineData(ModifierKeys.Alt, Key.Tab, false)]
    [InlineData(ModifierKeys.Alt, Key.Enter, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Alt, Key.T, false)]
    public void IsSupportedShortcutBinding_MatchesWhatRoutingCanDispatch(
        ModifierKeys modifiers, Key key, bool expected)
    {
        Assert.Equal(expected, ShellShortcutRouting.IsSupportedShortcutBinding(modifiers, key));
    }

    [Fact]
    public void IsSupportedShortcutBinding_RejectsUnroutableCombos()
    {
        Assert.False(ShellShortcutRouting.IsSupportedShortcutBinding(
            ModifierKeys.Control | ModifierKeys.Alt, Key.Left));
        Assert.False(ShellShortcutRouting.IsSupportedShortcutBinding(
            ModifierKeys.Control | ModifierKeys.Windows, Key.T));
    }
}
