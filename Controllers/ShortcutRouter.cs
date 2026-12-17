using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Diagnostics;
using Microsoft.WindowsAPICodePack.Controls;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define these names; WPF wins here.
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using StackPanel = System.Windows.Controls.StackPanel;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Wpf.Ui.Controls;

namespace FileTabs;

/// <summary>
/// 快捷键与命令入口的唯一调度点：WPF 按键路径、顶层窗口钩子和原生 shell
/// 子类三处都汇到 DispatchShortcut，保证设置页改绑后所有焦点位置一致。
/// 命令面板的构建与执行也走同一批动作，不另写一套文件操作。
/// </summary>
internal sealed class ShortcutRouter
{
    private readonly MainWindow _window;

    // 只读别名：标签与最近访问由各自领域持有，这里只用来构建面板条目。
    private BrowserTab? _active => _window.TabStripController.Active;
    private ObservableCollection<BrowserTab> _tabs => _window.TabStripController.Tabs;
    private List<RecentLocation> _recentLocations => _window.NavigationHistory.RecentLocations;
    // 后退/前进与"最近访问"作用于焦点窗格。
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;

    internal ShortcutRouter(MainWindow window) => _window = window;

    // ToKey 只认 F5 与字母；Ctrl/Alt/Shift 的键码由窗口钩子自己持有。
    private const int VkF5 = 0x74;

    /// <summary>窗口级快捷键映射；设置页修改 AppSettings 后由 RefreshShortcuts 同步。</summary>
    private Dictionary<ShortcutAction, ShortcutBinding> _shortcuts =
        AppSettings.Current.GetShortcutBindings();

    /// <summary>设置页确定后调用，立即让新绑定生效。</summary>
    internal void RefreshShortcuts()
        => _shortcuts = AppSettings.Current.GetShortcutBindings();
    // 命令面板是非模态窗口：同一时间只留一个，重新打开时只是激活。
    private CommandPaletteWindow? _commandPalette;

    /// <summary>
    /// 解析一次组合键并调用对应动作。WPF 按键路径、native shell 子类、
    /// 顶层窗口钩子三处共用这一入口，保证设置页改完后所有焦点位置一致。
    /// </summary>
    internal bool DispatchShortcut(ModifierKeys modifiers, Key key, bool shift)
    {
        var action = ShortcutDescriber.Resolve(_shortcuts, modifiers, key);
        if (action is null) return false;
        return action switch
        {
            ShortcutAction.NewTab => AddTabAndClaim(AppSettings.Current.NewTabPath),
            ShortcutAction.CloseTab when _active is not null => CloseTabAndClaim(_active),
            ShortcutAction.ReopenClosedTab => Claim(_window.SessionCoordinator.ReopenClosedTab),
            ShortcutAction.History => Claim(_window.NavigationHistory.ShowHistoryPage),
            ShortcutAction.Search => Claim(_window.OmniboxSearchCoordinator.FocusSearchBox),
            ShortcutAction.AddressBar => Claim(() => _window.AddressOmniboxController.ShowBreadcrumb(shouldEdit: true)),
            ShortcutAction.SaveWorkspace => Claim(() =>
                _window.SessionCoordinator.SaveWorkspace_Click(_window, new RoutedEventArgs())),
            ShortcutAction.OpenWorkspace => Claim(() =>
                _window.SessionCoordinator.OpenWorkspace_Click(_window, new RoutedEventArgs())),
            ShortcutAction.Refresh => Claim(_window.FileCommandCoordinator.RefreshFocused),
            ShortcutAction.Back => Claim(() => NavigateFocusedHistory(NavigationLogDirection.Backward)),
            ShortcutAction.Forward => Claim(() => NavigateFocusedHistory(NavigationLogDirection.Forward)),
            ShortcutAction.PreviousTab => Claim(() => _window.TabStripController.CycleTabBy(-1)),
            ShortcutAction.NextTab => Claim(() => _window.TabStripController.CycleTabBy(1)),
            ShortcutAction.CopyToOtherPane => Claim(() => _window.FileCommandCoordinator.TransferFocusedSelectionToOtherPane(move: false)),
            ShortcutAction.MoveToOtherPane => Claim(() => _window.FileCommandCoordinator.TransferFocusedSelectionToOtherPane(move: true)),
            ShortcutAction.QuickLook => Claim(() => _window.FileCommandCoordinator.ShowQuickLookForFocusedSelection()),
            ShortcutAction.CommandPalette => Claim(() => ShowCommandPalette()),
            ShortcutAction.FilterCurrentDirectory => Claim(_window.DirectoryFilterController.Open),
            _ => false,
        };

        bool Claim(Action run) { run(); return true; }
        bool AddTabAndClaim(string path) { _window.TabStripController.AddTab(path); return true; }
        bool CloseTabAndClaim(BrowserTab tab) { _window.TabStripController.CloseTab(tab); return true; }
    }

    private void NavigateFocusedHistory(NavigationLogDirection direction)
    {
        var tab = FocusedTab;
        if (tab is null) return;
        tab.NavigateHistory(direction);
        tab.FocusShellView();
    }

    // shell 子类只上报"是否按住 Shift"，Ctrl 一定按着才进来；这里必须
    // 还原成 Ctrl(+Shift)，否则 Ctrl+Shift+T 这类组合在 shell 焦点下解析不到。
    internal bool DispatchShortcut(Key key, bool shift)
        => DispatchShortcut(
            ModifierKeys.Control | (shift ? ModifierKeys.Shift : ModifierKeys.None),
            key,
            shift);

    internal void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 按住不放产生的重复按键不再重复触发快捷键（否则按住 Ctrl+W 会连关多个标签）。
        if (e.IsRepeat) return;
        // Alt / Ctrl + 方向键由统一映射处理；原生 shell 视图里同样组合会走
        // BrowserTab 的子类钩子并转发到 DispatchShortcut。
        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var textEditingFocus = Keyboard.FocusedElement
            is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox;
        if (key is Key.Left or Key.Right
            && (modifiers.HasFlag(ModifierKeys.Alt) || modifiers.HasFlag(ModifierKeys.Control))
            && !ShellShortcutRouting.TextEditingClaimsArrow(textEditingFocus, key, modifiers))
        {
            if (DispatchShortcut(modifiers, key,
                modifiers.HasFlag(ModifierKeys.Shift)))
            {
                e.Handled = true;
                return;
            }
        }

        // 无修饰键的 F5 单独保留：工具栏 ToolTip 承诺了"刷新 (F5)"，但焦点
        // 落在 WPF 控件上时既进不了 Ctrl 分支，也到不了 shell 视图。只有
        // 用户没把 Refresh 改绑走时才由这里接住。
        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None
            && ShortcutDescriber.Resolve(_shortcuts, ModifierKeys.Control, Key.F5)
                == ShortcutAction.Refresh)
        {
            _window.FileCommandCoordinator.RefreshFocused();
            e.Handled = true;
            return;
        }

        var shift = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
        if (ShellShortcutRouting.IsRoutableToWindow((int)Keyboard.Modifiers)
            && DispatchShortcut(e.Key, shift))
        {
            e.Handled = true;
            return;
        }
        // 兜底：焦点还落在 WPF 控件上时，文件类 Ctrl 快捷键进不了 shell
        // 视图（窗口自己的快捷键上面已处理完）。文本框/列表控件有自己的
        // 复制与全选语义，绝不能转发，否则"复制文本、全选列表"会被抢成
        // "复制文件、全选文件"。
        if (WpfFocusClaimsFileShortcuts(Keyboard.FocusedElement)) return;
        if (e.Key is not (Key.C or Key.X or Key.V or Key.A or Key.Z or Key.Y)) return;
        ForwardKeyToShellView(e.Key);
        e.Handled = true;
    }

    /// <summary>
    /// 焦点控件是否自己声明了这些 Ctrl 快捷键的语义。命中的按键必须留在
    /// WPF 里处理，不能转发给 shell 视图。
    /// </summary>
    private static bool WpfFocusClaimsFileShortcuts(object? focused)
        => focused is System.Windows.Controls.Primitives.TextBoxBase
            || focused is System.Windows.Controls.PasswordBox
            || focused is System.Windows.Controls.Primitives.Selector
            || focused is System.Windows.Controls.Primitives.MultiSelector;

    private void ForwardKeyToShellView(Key key)
    {
        if (FocusedTab is not { } tab) return;
        // 先把焦点还给 shell 视图，再补发一次按下/抬起。WM_KEYDOWN 的
        // lParam 必须带扫描码和 down 位（位 0），否则部分 shell 窗口会
        // 忽略这条消息；抬起消息还需要"前次按下"(位 30)与"释放"(位 31)。
        tab.FocusShellView();
        var hwnd = tab.LastFocusedShellHandle;
        if (hwnd == IntPtr.Zero) return;
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        var scanCode = MapVirtualKey(virtualKey, MapVirtualKeyVkToVsc);
        var down = 0x00000001 | (scanCode << 16);
        var up = (int)((uint)down | 0xC0000000u);
        PostMessage(hwnd, WmKeyDown, (IntPtr)virtualKey, (IntPtr)down);
        PostMessage(hwnd, WmKeyUp, (IntPtr)virtualKey, (IntPtr)up);
    }

    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    // MAPVK_VK_TO_VSC
    private const int MapVirtualKeyVkToVsc = 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int MapVirtualKey(int virtualKey, int mapType);

    internal void HandleShellDirectionShortcut(int virtualKey, ModifierKeys modifiers)
        => DispatchShortcut(modifiers, ToKey(virtualKey),
            modifiers.HasFlag(ModifierKeys.Shift));

    /// <summary>
    /// Entry point for shortcuts typed inside the native shell view. Only the
    /// chords BrowserTab decided the window owns get here, so no extra
    /// filtering is needed.
    /// </summary>
    internal void HandleShellShortcut(int virtualKey, bool shift)
        => DispatchShortcut(ToKey(virtualKey), shift);

    /// <summary>
    /// 注入给 BrowserTab 的 shell 子类钩子：按当前绑定表判断按键是否属于窗口快捷键。
    /// 这样设置页改绑到默认白名单之外的键（例如 Ctrl+X）也能在原生 shell 视图
    /// 持焦点时触发；裸 Ctrl+C/V/X/A/Z 由 ShellShortcutRouting 硬性排除。
    /// </summary>
    internal bool IsShellWindowShortcut(int virtualKey, bool shift)
        => ShellShortcutRouting.HasBindingFor(_shortcuts, virtualKey, shift);

    /// <summary>
    /// Maps the virtual keys the shortcuts use onto WPF's Key enum. Only the
    /// keys listed here can arrive from the shell subclass or the window hook,
    /// so the letter range plus F5 covers every case.
    /// </summary>
    internal static Key ToKey(int virtualKey) => virtualKey switch
    {
        VkF5 => Key.F5,
        0x25 => Key.Left,
        0x27 => Key.Right,
        >= 'A' and <= 'Z' => (Key)((int)Key.A + (virtualKey - 'A')),
        _ => Key.None,
    };

    // ---------- 命令面板 ----------

    internal void CommandPalette_Click(object sender, RoutedEventArgs e) => ShowCommandPalette();

    /// <summary>Omnibox 里输入 &gt; 的落点：打开命令面板并用后续文字预筛。</summary>
    internal void OpenCommandPalette(string? initialQuery = null) => ShowCommandPalette(initialQuery);

    /// <summary>
    /// 打开统一命令面板。非模态：重复触发只激活已开的面板，不会叠出
    /// 第二个。执行动作由 ActivateCommandPaletteItem 分发，面板本身
    /// 不直接操作标签或 shell 视图。
    /// </summary>
    private void ShowCommandPalette(string? initialQuery = null)
    {
        if (!_window.Dispatcher.CheckAccess())
        {
            _ = _window.Dispatcher.BeginInvoke(() => ShowCommandPalette(initialQuery));
            return;
        }
        // 判定本身在 CommandPaletteLogic.DecideOpen 里，有单测钉住；这里只负责
        // 执行：只有 Create 才继续往下新建，其余一律复用已有面板。
        var action = CommandPaletteLogic.DecideOpen(
            _commandPalette is not null, _commandPalette?.IsLoaded == true);
        if (action != CommandPaletteOpenAction.Create && _commandPalette is { } existing)
        {
            if (action == CommandPaletteOpenAction.ActivateNow) existing.Activate();
            else existing.Loaded += (_, _) => existing.Activate();
            return;
        }

        var palette = new CommandPaletteWindow(
            BuildCommandPaletteItems(), ActivateCommandPaletteItem, initialQuery)
        {
            Owner = _window,
        };
        _commandPalette = palette;
        palette.Closed += (_, _) =>
        {
            if (ReferenceEquals(_commandPalette, palette)) _commandPalette = null;
        };
        palette.Show();
    }

    /// <summary>
    /// 聚合五类入口：窗口命令（含各自当前绑定的展示文本）、扩展功能
    /// （ExtensionsRegistry 注册表）、命名工作区、已开标签与最近访问。
    /// 全部是读快照，不访问 ExplorerBrowser.Items。
    /// </summary>
    private List<CommandPaletteItem> BuildCommandPaletteItems()
    {
        var items = new List<CommandPaletteItem>(16);

        void AddCommand(string title, ShortcutAction action, string command)
        {
            var shortcut = _shortcuts.TryGetValue(action, out var binding)
                ? ShortcutDescriber.Format(binding)
                : string.Empty;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.WindowCommand, title, shortcut, command));
        }

        AddCommand("新建标签页", ShortcutAction.NewTab, "new-tab");
        AddCommand("关闭当前标签页", ShortcutAction.CloseTab, "close-tab");
        AddCommand("刷新当前文件夹", ShortcutAction.Refresh, "refresh");
        if (AppSettings.Current.IsExtensionEnabled("quick-look"))
        {
            AddCommand("快速预览选中项", ShortcutAction.QuickLook, "quick-look");
        }
        AddCommand("编辑地址栏", ShortcutAction.AddressBar, "address-bar");
        AddCommand("过滤当前目录", ShortcutAction.FilterCurrentDirectory, "filter-current-directory");
        AddCommand("打开历史记录", ShortcutAction.History, "history");
        AddCommand("保存当前标签组为工作区", ShortcutAction.SaveWorkspace, "save-workspace");
        AddCommand("打开 / 切换工作区", ShortcutAction.OpenWorkspace, "open-workspace");

        // 命令面板只列已启用的扩展；关闭后立即从检索结果消失。
        foreach (var feature in ExtensionSettingsLogic.VisibleFeatures(
                     ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions))
        {
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Extension, feature.Title, feature.Description, feature.Id));
        }
        items.Add(new CommandPaletteItem(
            CommandPaletteKind.WindowCommand, "管理扩展…", "打开扩展开关中心",
            "manage-extensions"));

        foreach (var workspace in AppStorage.LoadWorkspaces()
                     .OrderByDescending(w => w.LastUsedAt))
        {
            if (string.IsNullOrWhiteSpace(workspace.Name)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Workspace, workspace.Name,
                $"工作区 · {workspace.Tabs.Count} 个标签", workspace.Name));
        }

        foreach (var tab in _tabs)
        {
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Tab, tab.Title, tab.CurrentPath, tab.CurrentPath));
        }

        foreach (var location in _recentLocations)
        {
            if (string.IsNullOrWhiteSpace(location.Path)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Recent, location.Path, "最近访问", location.Path));
            if (items.Count >= CommandPaletteLogic.MaxResults + 16) break;
        }

        return items;
    }

    /// <summary>
    /// Omnibox 里输入 &gt; 时的命令建议：与命令面板同一份数据、同一套过滤规则。
    /// 输入是逐键触发的，聚合（含读取工作区文件）做一小段缓存，不每次都重算。
    /// </summary>
    internal IReadOnlyList<CommandPaletteItem> CommandSuggestionsFor(string query)
    {
        var now = Environment.TickCount64;
        if (_commandItems is null || now - _commandItemsAt > CommandItemsCacheMilliseconds)
        {
            _commandItems = BuildCommandPaletteItems();
            _commandItemsAt = now;
        }
        return CommandPaletteLogic.Filter(_commandItems, query);
    }

    private const long CommandItemsCacheMilliseconds = 1500;
    private List<CommandPaletteItem>? _commandItems;
    private long _commandItemsAt;

    /// <summary>Omnibox 回车执行一条命令建议；与命令面板走同一个分发入口。</summary>
    internal void RunCommandSuggestion(CommandPaletteItem item) => ActivateCommandPaletteItem(item);

    private void ActivateCommandPaletteItem(CommandPaletteItem item)
    {
        switch (item.Kind)
        {
            case CommandPaletteKind.WindowCommand:
                RunCommandPaletteCommand(item.Target);
                break;
            case CommandPaletteKind.Extension:
                if (ExtensionsRegistry.Find(item.Target) is { } feature) _window.ExtensionToolbarCoordinator.LaunchExtension(feature);
                break;
            case CommandPaletteKind.Workspace:
                _window.SessionCoordinator.OpenNamedWorkspace(item.Target);
                break;
            case CommandPaletteKind.Tab:
                ActivateTabByPath(item.Target);
                break;
            case CommandPaletteKind.Recent:
                if (FocusedTab is { } tab) tab.NavigateTo(item.Target);
                else _window.TabStripController.AddTab(item.Target);
                break;
        }
    }

    /// <summary>
    /// 面板命令与菜单/快捷键走同一段实现，不另写一套文件操作。
    /// 未知命令静默忽略（面板数据可能来自旧快照）。
    /// </summary>
    private void RunCommandPaletteCommand(string command)
    {
        switch (command)
        {
            case "new-tab":
                _window.TabStripController.AddTab(AppSettings.Current.NewTabPath);
                break;
            case "close-tab":
                if (_active is { } active) _window.TabStripController.CloseTab(active);
                break;
            case "manage-extensions":
                _window.ExtensionToolbarCoordinator.RefreshExtensionSwitchRows();
                _window.ExtensionSwitchPopup.IsOpen = true;
                break;
            case "refresh":
                _window.FileCommandCoordinator.RefreshFocused();
                break;
            case "quick-look":
                _window.FileCommandCoordinator.ShowQuickLookForFocusedSelection();
                break;
            case "address-bar":
                _window.AddressOmniboxController.ShowBreadcrumb(shouldEdit: true);
                break;
            case "filter-current-directory":
                _window.DirectoryFilterController.Open();
                break;
            case "history":
                _window.NavigationHistory.ShowHistoryPage();
                break;
            case "save-workspace":
                _window.SessionCoordinator.SaveWorkspace_Click(_window, new RoutedEventArgs());
                break;
            case "open-workspace":
                _window.SessionCoordinator.OpenWorkspace_Click(_window, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>按路径激活已开标签；找不到（已关闭）时回到新建标签。</summary>
    private void ActivateTabByPath(string path)
    {
        var normalized = TrimTrailingSeparators(path);
        foreach (var tab in _tabs)
        {
            if (string.Equals(TrimTrailingSeparators(tab.CurrentPath), normalized,
                    StringComparison.OrdinalIgnoreCase))
            {
                _window.TabStripController.ActivateTab(tab);
                return;
            }
        }
        _window.TabStripController.AddTab(path);
    }

    private static string TrimTrailingSeparators(string? path)
        => (path ?? string.Empty).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

