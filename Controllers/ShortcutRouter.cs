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
    // 导航、视图与文件动作作用于焦点窗格。
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;

    internal ShortcutRouter(MainWindow window) => _window = window;

    /// <summary>窗口级快捷键映射；设置页修改 AppSettings 后由 RefreshShortcuts 同步。</summary>
    private Dictionary<ShortcutAction, ShortcutBinding> _shortcuts =
        AppSettings.Current.GetShortcutBindings();

    /// <summary>设置页确定后调用，立即让新绑定生效。</summary>
    internal void RefreshShortcuts()
    {
        _shortcuts = AppSettings.Current.GetShortcutBindings();
        _commandItems = null;
        _window.SyncShortcutHints();
        SyncHints();
        _window.ExtensionToolbarCoordinator.SyncShortcutHints();
    }

    internal bool IsShortcut(ShortcutAction action, ModifierKeys modifiers, Key key)
        => ShortcutDescriber.Resolve(_shortcuts, modifiers, key) == action;

    /// <summary>界面上提示用的快捷键文字；未绑定时返回空串。</summary>
    internal string DescribeShortcut(ShortcutAction action)
        => _shortcuts.TryGetValue(action, out var binding) && binding.WpfKey != Key.None
            ? ShortcutDescriber.Format(binding)
            : string.Empty;

    // 命令面板是非模态窗口：同一时间只留一个，重新打开时只是激活。
    private CommandPaletteWindow? _commandPalette;
    private ShortcutAction _paletteScope = ShortcutAction.CommandPalette;

    // ---------- 按键入口 ----------

    /// <summary>原生 shell 视图里的按键。动作推迟到消息处理完之后执行。</summary>
    internal bool HandleShellKey(ShellKeyPress press)
    {
        if (_window.IsClosing || _window.ChromeLayout.IsEditing) return false;
        var run = ResolveKey(press.Modifiers, press.Key, press.Tab, press.InTextEdit, out var repeatable);
        if (run is null && !press.InTextEdit && FastTransferService.Current is not null)
        {
            var transfer = _window.ExtensionToolbarCoordinator.FastTransfer;
            run = transfer.ResolveKey(press.Modifiers, press.Key, press.Tab, fromShell: true, press.Window, press.IsRepeat);
            if (run is null) transfer.NotePassedKey(press.Modifiers, press.Key);
        }
        if (run is null) return false;
        if (press.IsRepeat && !repeatable) return true;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_window.IsClosing) return;
            // 不能在按键消息处理中途同步执行：Ctrl+W 会销毁正在收键的 HWND。
            _window.FavoritesMenuController.CloseIfOpen();
            _window.DualPaneController.NoteShellKeySource(press.Tab);
            run();
        }));
        return true;
    }

    /// <summary>
    /// 主窗口 WPF 一侧的按键也在消息过滤阶段先判断。WindowsFormsHost 的过滤器
    /// 会把 F6 这类键截走，等不到 WndProc 钩子。
    /// </summary>
    private void FilterWindowKey(ref MSG msg, ref bool handled)
    {
        if (handled || msg.message is not ((int)WmKeyDown or (int)WmSysKeyDown)) return;
        if (_window.IsClosing || _windowHandle == IntPtr.Zero) return;

        var vk = (int)msg.wParam.ToInt64();
        if (vk is 0x10 or 0x11 or 0x12) return;
        var modifiers = ModifierKeys.None;
        if (IsKeyDown(0x11)) modifiers |= ModifierKeys.Control;
        if (IsKeyDown(0x12)) modifiers |= ModifierKeys.Alt;
        if (IsKeyDown(0x10)) modifiers |= ModifierKeys.Shift;
        var isRepeat = (msg.lParam.ToInt64() & (1L << 30)) != 0;

        // 书签面板开着时，不论焦点在原生列表还是 WPF 上，按键都先交给它。
        if (_window.FavoritesMenuController.IsOpen
            && !IsKeyDown(0x5B) && !IsKeyDown(0x5C)
            && _window.FavoritesMenuController.HandleKey(
                modifiers, ShellShortcutRouting.KeyFromVirtualKey(vk), isRepeat))
        {
            handled = true;
            return;
        }
        if (_keyboardMenuOpen && _window.ToolbarMenu.IsOpen
            && HandleKeyboardMenuKey(modifiers, ShellShortcutRouting.KeyFromVirtualKey(vk), isRepeat))
        {
            handled = true;
            return;
        }
        if (msg.hwnd != _windowHandle) return;
        if (IsKeyDown(0x5B) || IsKeyDown(0x5C)) return;
        if (HandleWindowKey(vk, modifiers, isRepeat)) handled = true;
    }

    private IntPtr _windowHandle;

    private static bool IsKeyDown(int virtualKey) => (GetKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>顶层窗口钩子。比 WPF 输入系统更早拿到按键。</summary>
    internal bool HandleWindowKey(int virtualKey, ModifierKeys modifiers, bool isRepeat)
        => HandleWpfKey(modifiers, ShellShortcutRouting.KeyFromVirtualKey(virtualKey), isRepeat);

    internal void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 自由布局编辑期间只响应编辑模式自己的按键。
        if (_window.ChromeLayout.IsEditing) return;
        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandleWpfKey(modifiers, key, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        if (e.IsRepeat) return;
        // 兜底：焦点还落在 WPF 控件上时，文件类快捷键进不了 shell 视图。
        // 文本框/列表控件有自己的复制与全选语义，绝不能转发。
        if (WpfFocusClaimsFileShortcuts(Keyboard.FocusedElement)) return;
        var files = _window.FileCommandCoordinator;
        var args = new RoutedEventArgs();
        if (ShellShortcutRouting.IsReservedForFiles(modifiers, key))
        {
            var transfer = FastTransferService.Current is null ? null : _window.ExtensionToolbarCoordinator.FastTransfer;
            if (transfer?.ResolveKey(modifiers, key, FocusedTab, fromShell: false, IntPtr.Zero) is { } run)
            {
                files.FocusFocusedShellView();
                run();
            }
            else
            {
                transfer?.NotePassedKey(modifiers, key);
                ForwardKeyToShellView(key);
            }
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N)
        {
            files.NewFolderButton_Click(_window, args);
        }
        else if (modifiers == ModifierKeys.Alt && key == Key.Enter)
        {
            files.PropertiesButton_Click(_window, args);
        }
        else if (modifiers == ModifierKeys.None && key == Key.F2)
        {
            files.RenameButton_Click(_window, args);
        }
        else
        {
            return;
        }
        e.Handled = true;
    }

    private bool HandleWpfKey(ModifierKeys modifiers, Key key, bool isRepeat)
    {
        if (key == Key.None) return false;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0
            && key is not (>= Key.F1 and <= Key.F24)) return false;
        if (_window.ChromeLayout.IsEditing) return false;

        var focused = Keyboard.FocusedElement;
        var textEditing = focused is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox;
        // 搜索结果列表里的 Ctrl+Enter 用来打开所在文件夹。
        if (key == Key.Enter && WpfFocusClaimsFileShortcuts(focused)) return false;
        // 下拉框用 F4 展开。
        if (key == Key.F4 && modifiers == ModifierKeys.None
            && focused is System.Windows.Controls.ComboBox) return false;

        var run = ResolveKey(modifiers, key, FocusedTab, textEditing, out var repeatable);
        if (run is null) return false;
        // 按住不放产生的重复按键默认不再触发（否则按住 Ctrl+W 会连关多个标签）。
        if (isRepeat && !repeatable) return true;
        _window.FavoritesMenuController.CloseIfOpen();
        run();
        return true;
    }

    /// <summary>把一次按键解析成待执行的动作；不属于窗口时返回 null。</summary>
    private Action? ResolveKey(
        ModifierKeys modifiers, Key key, BrowserTab? tab, bool textEditing, out bool repeatable)
    {
        repeatable = false;
        if (ShellShortcutRouting.Resolve(_shortcuts, modifiers, key, textEditing) is { } action)
        {
            repeatable = ShortcutDescriber.AllowsRepeat(action);
            switch (action)
            {
                case ShortcutAction.CloseTab when _active is null:
                    return null;
                case ShortcutAction.OpenInNewTab:
                    // 选中的是文件时，把 Ctrl+Enter 留给 shell。
                    if (tab is null) return null;
                    var folders = _window.FileCommandCoordinator.SelectedFoldersForNewTabs(tab);
                    return folders.Count == 0
                        ? null
                        : () => _window.TabStripController.OpenTabsBesideActive(folders);
                case ShortcutAction.CycleFocus:
                    var backward = modifiers.HasFlag(ModifierKeys.Shift);
                    return () => CycleFocus(backward);
                case ShortcutAction.OpenSettings or ShortcutAction.ShowShortcuts
                    or ShortcutAction.OpenMenu or ShortcutAction.CloseWindow
                    or ShortcutAction.SaveWorkspace or ShortcutAction.OpenWorkspace
                    or ShortcutAction.OpenFavoritesMenu:
                    // 菜单和模态窗口等这次按键处理完再打开。
                    return () => _window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_window.IsClosing) Execute(action);
                    }));
                default:
                    return () => Execute(action);
            }
        }

        if (ShortcutDescriber.TabNumberFor(modifiers, key) is > 0 and var number)
        {
            return () => _window.TabStripController.ActivateTabByNumber(number);
        }
        if (ShortcutDescriber.ViewTagFor(modifiers, key) is { } tag)
        {
            return () => ApplyViewTag(tag);
        }
        return null;
    }

    /// <summary>书签面板里的命令与快捷键走同一段实现。</summary>
    internal void Run(ShortcutAction action) => Execute(action);

    /// <summary>快捷键与命令面板共用的执行入口。</summary>
    private void Execute(ShortcutAction action)
    {
        var strip = _window.TabStripController;
        var panes = _window.DualPaneController;
        var files = _window.FileCommandCoordinator;
        var args = new RoutedEventArgs();
        switch (action)
        {
            case ShortcutAction.NewTab:
                strip.AddTab(AppSettings.Current.NewTabPath);
                strip.FocusActiveWhenReady();
                break;
            case ShortcutAction.CloseTab:
                if (_active is { IsPinned: true }) _window.ShowStatusHint("标签页已固定，取消固定后才能关闭");
                else if (_active is { } closing) strip.CloseTab(closing);
                break;
            case ShortcutAction.ReopenClosedTab:
                if (_window.SessionCoordinator.RecentlyClosed.Count == 0)
                {
                    _window.ShowStatusHint("没有可重开的标签页");
                    break;
                }
                _window.SessionCoordinator.ReopenClosedTab();
                strip.FocusActiveWhenReady();
                break;
            case ShortcutAction.PreviousTab: strip.CycleTabBy(-1); break;
            case ShortcutAction.NextTab: strip.CycleTabBy(1); break;
            case ShortcutAction.MoveTabLeft: strip.MoveActiveTabBy(-1); break;
            case ShortcutAction.MoveTabRight: strip.MoveActiveTabBy(1); break;
            case ShortcutAction.SearchTabs:
            case ShortcutAction.SearchBookmarks:
            case ShortcutAction.CommandPalette:
                ShowCommandPalette(scope: action);
                break;
            case ShortcutAction.DuplicateTab:
                if (_active is { CurrentPath.Length: > 0 } source) strip.OpenTabsBesideActive([source.CurrentPath]);
                break;
            case ShortcutAction.OpenInNewTab:
                if (FocusedTab is { } owner && files.SelectedFoldersForNewTabs(owner) is { Count: > 0 } folders)
                    strip.OpenTabsBesideActive(folders);
                else
                    _window.ShowStatusHint("请先选中要打开的文件夹（最多 20 个）");
                break;
            case ShortcutAction.TogglePinTab:
                if (_active is { } pin) strip.TogglePin(pin);
                break;
            case ShortcutAction.CloseOtherTabs:
                if (_active is { } keep) strip.CloseOtherTabs(keep);
                break;
            case ShortcutAction.CloseTabsToRight:
                if (_active is { } anchor) strip.CloseTabsToRight(anchor);
                break;

            case ShortcutAction.Back: NavigateFocusedHistory(NavigationLogDirection.Backward); break;
            case ShortcutAction.Forward: NavigateFocusedHistory(NavigationLogDirection.Forward); break;
            case ShortcutAction.Up:
                if (panes.IsSecondaryFocused) panes.SecondaryUp_Click(_window, args);
                else _window.AddressOmniboxController.Up_Click(_window, args);
                break;
            case ShortcutAction.Home:
                var home = AppSettings.Current.NewTabPath;
                if (string.IsNullOrWhiteSpace(home)) home = BrowserTab.ThisPc;
                if (panes.IsSecondaryFocused) panes.NavigateSecondaryTo(home);
                else _window.AddressOmniboxController.NavigateActive(home);
                files.FocusFocusedShellView();
                break;
            case ShortcutAction.Refresh: files.RefreshFocused(); break;
            case ShortcutAction.AddressBar: FocusAddressBar(); break;
            case ShortcutAction.Search: _window.OmniboxSearchCoordinator.FocusSearchBox(); break;
            case ShortcutAction.History: _window.NavigationHistory.ToggleHistoryPage(); break;
            case ShortcutAction.CopyPath:
                if (_window.AddressOmniboxController.CopyFocusedPath() is { } copied)
                    _window.ShowStatusHint($"已复制：{copied}");
                break;
            case ShortcutAction.CycleFocus: CycleFocus(backward: false); break;

            case ShortcutAction.AddBookmark:
                if (FocusedTab is { } target)
                {
                    _window.ShowStatusHint(_window.BookmarkController.AddBookmarksFor([target]) > 0
                        ? $"已加入书签：{target.Title}"
                        : "这个文件夹已在书签中");
                }
                break;
            case ShortcutAction.BookmarkAllTabs:
                var added = _window.BookmarkController.AddBookmarksFor(_tabs);
                _window.ShowStatusHint(added > 0 ? $"已添加 {added} 个书签" : "所有标签页都已在书签中");
                break;
            case ShortcutAction.ToggleBookmarkBar:
                ToggleMenuItem(_window.ShowBookmarkBarMenuItem);
                if (AppSettings.Current.ShowBookmarkBar && _window.BookmarkBar.Visibility != Visibility.Visible)
                    _window.ShowStatusHint("书签栏已开启，退出双栏后显示");
                break;
            case ShortcutAction.OpenFavoritesMenu:
                if (FocusedTab is { } pane) _window.FavoritesMenuController.ShowFromKeyboard(pane);
                break;
            case ShortcutAction.SaveWorkspace: _window.SessionCoordinator.SaveWorkspace_Click(_window, args); break;
            case ShortcutAction.OpenWorkspace: _window.SessionCoordinator.OpenWorkspace_Click(_window, args); break;

            case ShortcutAction.ZoomIn: FocusedTab?.StepViewZoom(1); break;
            case ShortcutAction.ZoomOut: FocusedTab?.StepViewZoom(-1); break;
            case ShortcutAction.ResetZoom: ApplyViewTag("Details"); break;
            case ShortcutAction.TogglePreviewPane:
                ToggleMenuItem(_window.ShowPreviewPaneMenuItem);
                if (AppSettings.Current.ShowPreviewPane && panes.IsSecondPaneDisplayed)
                    _window.ShowStatusHint("预览窗格已开启，退出双栏后显示");
                break;
            case ShortcutAction.ToggleDetailsPane:
                ToggleMenuItem(_window.ShowDetailsPaneMenuItem);
                if (AppSettings.Current.ShowDetailsPane && panes.IsSecondPaneDisplayed)
                    _window.ShowStatusHint("详细信息窗格已开启，退出双栏后显示");
                break;
            case ShortcutAction.ToggleSidebar: ToggleMenuItem(_window.ShowNativeSidebarMenuItem); break;

            case ShortcutAction.ToggleDualPane:
                panes.SetSecondPaneVisible(!panes.IsSecondPaneVisible);
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(files.FocusFocusedShellView));
                break;
            case ShortcutAction.TogglePaneSync:
                if (panes.IsSecondPaneVisible) panes.ToggleSync();
                else _window.ShowStatusHint("请先开启双栏视图");
                break;
            case ShortcutAction.CopyToOtherPane: files.TransferFocusedSelectionToOtherPane(move: false); break;
            case ShortcutAction.MoveToOtherPane: files.TransferFocusedSelectionToOtherPane(move: true); break;

            case ShortcutAction.OpenMenu: OpenToolbarMenu(); break;
            case ShortcutAction.OpenSettings: _window.OpenSettings(); break;
            case ShortcutAction.ShowShortcuts: _window.OpenSettings(showShortcuts: true); break;
            case ShortcutAction.CloseWindow: _window.Close(); break;
            case ShortcutAction.OpenTerminal: files.OpenTerminal_Click(_window, args); break;
            case ShortcutAction.QuickLook: files.ShowQuickLookForFocusedSelection(); break;
            default:
                if (ShortcutDescriber.ExtensionForAction(action) is { } extensionId)
                    _window.ExtensionToolbarCoordinator.LaunchFromShortcut(extensionId);
                break;
        }
    }

    private void NavigateFocusedHistory(NavigationLogDirection direction)
    {
        var tab = FocusedTab;
        if (tab is null) return;
        tab.NavigateHistory(direction);
        tab.FocusShellView();
    }

    private void FocusAddressBar()
    {
        if (_window.DualPaneController.IsSecondaryFocused) _window.DualPaneController.BeginSecondaryPathEdit();
        else _window.AddressOmniboxController.ShowBreadcrumb(shouldEdit: true);
    }

    // 菜单项的 Checked/Unchecked 处理器负责落盘和应用，这里只翻转勾选。
    private static void ToggleMenuItem(MenuItem item) => item.IsChecked = !item.IsChecked;

    private void ApplyViewTag(string tag)
    {
        if (FocusedTab is not { } tab || FolderViewMemory.ModeFor(tag) is not { } mode) return;
        if (AppSettings.Current.DisableThumbnailViews && PerformanceSettingsLogic.IsThumbnailViewTag(tag))
        {
            _window.ShowStatusHint("已在性能设置中禁用大图标视图");
            return;
        }
        try
        {
            tab.SetViewMode(mode, FolderViewMemory.ThumbnailSizeFor(tag));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // 视图正在切换，忽略这一次。
        }
    }

    private void OpenToolbarMenu()
    {
        var menu = _window.ToolbarMenu;
        if (menu.IsOpen)
        {
            menu.IsOpen = false;
            return;
        }
        _window.SyncToolbarMenuState();
        menu.PlacementTarget = _window.ToolbarMenuButton.IsVisible
            ? _window.ToolbarMenuButton
            : _window;
        menu.IsOpen = true;
        if (!menu.IsOpen) return;
        _keyboardMenuOpen = true;
        menu.Closed += OnKeyboardMenuClosed;
        _menuCursor = KeyboardMenuItems().FirstOrDefault();
        // 等菜单项套上模板再上色。
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_keyboardMenuOpen) HighlightMenuItem(_menuCursor);
        }));
    }

    // 焦点在原生 shell 视图里时，WPF 菜单拿不到键盘。用快捷键打开的菜单由
    // 消息过滤器接管方向键、回车和 Esc，并用底色标出当前项。
    private bool _keyboardMenuOpen;
    private MenuItem? _menuCursor;

    private List<MenuItem> KeyboardMenuItems()
        => _window.ToolbarMenu.Items.OfType<MenuItem>()
            .Where(item => item.IsEnabled && item.Visibility == Visibility.Visible)
            .ToList();

    private System.Windows.Controls.Border? _menuCursorFill;

    private void HighlightMenuItem(MenuItem? item)
    {
        _menuCursorFill?.ClearValue(System.Windows.Controls.Border.BackgroundProperty);
        _menuCursorFill = null;
        _menuCursor = item;
        if (item is null) return;
        // 菜单项模板不读取 Background，直接给模板里的底板着色。
        item.ApplyTemplate();
        _menuCursorFill = FindTemplateBorder(item);
        _menuCursorFill?.SetResourceReference(
            System.Windows.Controls.Border.BackgroundProperty, "FileTabs.AccentSoftHoverBrush");
    }

    private static System.Windows.Controls.Border? FindTemplateBorder(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.Border border) return border;
            if (FindTemplateBorder(child) is { } nested) return nested;
        }
        return null;
    }

    private bool HandleKeyboardMenuKey(ModifierKeys modifiers, Key key, bool isRepeat)
    {
        var menu = _window.ToolbarMenu;
        if (ShortcutDescriber.Resolve(_shortcuts, modifiers, key) == ShortcutAction.OpenMenu)
        {
            if (!isRepeat) menu.IsOpen = false;
            return true;
        }
        if (ResolveKey(modifiers, key, FocusedTab, textEditing: false, out _) is { } run)
        {
            menu.IsOpen = false;
            if (!isRepeat) _window.Dispatcher.BeginInvoke(run);
            return true;
        }
        if (modifiers == ModifierKeys.Alt && key == Key.F4) return false;
        if ((modifiers & ~ModifierKeys.Shift) != ModifierKeys.None) return true;

        var items = KeyboardMenuItems();
        var index = _menuCursor is null ? -1 : items.IndexOf(_menuCursor);
        switch (key)
        {
            case Key.Escape:
                menu.IsOpen = false;
                break;
            case Key.Down or Key.Up or Key.Tab when items.Count > 0:
                var step = key == Key.Up || modifiers == ModifierKeys.Shift ? -1 : 1;
                var next = index < 0 ? (step > 0 ? 0 : items.Count - 1) : (index + step + items.Count) % items.Count;
                HighlightMenuItem(items[next]);
                break;
            case Key.Home when items.Count > 0:
                HighlightMenuItem(items[0]);
                break;
            case Key.End when items.Count > 0:
                HighlightMenuItem(items[^1]);
                break;
            case Key.Enter or Key.Space when index >= 0 && !isRepeat:
                var chosen = items[index];
                menu.IsOpen = false;
                _window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_window.IsClosing) return;
                    if (chosen.IsCheckable) chosen.IsChecked = !chosen.IsChecked;
                    chosen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, chosen));
                }));
                break;
        }
        // 菜单开着时，其余普通按键不落进背后的文件列表。
        return true;
    }

    private void OnKeyboardMenuClosed(object sender, RoutedEventArgs e)
    {
        _window.ToolbarMenu.Closed -= OnKeyboardMenuClosed;
        _keyboardMenuOpen = false;
        HighlightMenuItem(null);
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            // 菜单命令自己打开了面板、弹窗或编辑模式时不抢焦点。
            if (_window.IsClosing || !_window.IsActive || _commandPalette is not null
                || _window.ChromeLayout.IsEditing || _window.ToolbarMenu.IsOpen
                || _window.NavigationHistory.IsPanelOpen || _window.ExtensionSwitchPopup.IsOpen
                || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
                    or System.Windows.Controls.ListBox or System.Windows.Controls.ListBoxItem) return;
            _window.FileCommandCoordinator.FocusFocusedShellView();
        }));
    }

    /// <summary>F6 在地址栏、搜索框、搜索结果和各个文件窗格之间轮换焦点。</summary>
    private void CycleFocus(bool backward)
    {
        var panes = _window.DualPaneController;
        var search = _window.OmniboxSearchCoordinator;
        var inAddress = _window.AddressBox.IsKeyboardFocusWithin
            || (panes.IsSecondaryFocused && _window.SecondaryPathBox.IsKeyboardFocusWithin);
        var inSearch = _window.SearchBox.IsKeyboardFocusWithin;
        var inResults = _window.SearchResultsPanel.IsKeyboardFocusWithin;
        var inFiles = !inAddress && !inSearch && !inResults;

        var stops = new List<(bool Current, Action Focus)>
        {
            (inAddress, FocusAddressBar),
            (inSearch, search.FocusSearchBox),
        };
        if (_window.SearchResultsPanel.Visibility == Visibility.Visible
            && _window.SearchPanelCreated && _window.SearchResults.Items.Count > 0)
        {
            stops.Add((inResults, () => search.TryFocusResults()));
        }
        stops.Add((inFiles && !panes.IsSecondaryFocused, () => panes.FocusPane(secondary: false)));
        if (panes.IsSecondPaneDisplayed)
        {
            stops.Add((inFiles && panes.IsSecondaryFocused, () => panes.FocusPane(secondary: true)));
        }

        var index = Math.Max(0, stops.FindIndex(stop => stop.Current));
        stops[(index + (backward ? -1 : 1) + stops.Count) % stops.Count].Focus();
    }

    /// <summary>
    /// 焦点控件是否自己声明了这些 Ctrl 快捷键的语义。命中的按键必须留在
    /// WPF 里处理，不能转发给 shell 视图。
    /// </summary>
    private static bool WpfFocusClaimsFileShortcuts(object? focused)
        => focused is System.Windows.Controls.Primitives.TextBoxBase
            or System.Windows.Controls.PasswordBox
            or System.Windows.Controls.Primitives.Selector
            or System.Windows.Controls.ListBoxItem
            or System.Windows.Controls.TreeViewItem
            or MenuItem
            or ContextMenu;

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
    private const uint WmSysKeyDown = 0x0104;
    // MAPVK_VK_TO_VSC
    private const int MapVirtualKeyVkToVsc = 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern int MapVirtualKey(int virtualKey, int mapType);

    // ---------- 界面上的快捷键提示 ----------

    private static readonly Dictionary<string, ShortcutAction> MenuActions = new()
    {
        ["设置"] = ShortcutAction.OpenSettings,
        ["保存工作区"] = ShortcutAction.SaveWorkspace,
        ["打开工作区"] = ShortcutAction.OpenWorkspace,
        ["撤销关闭标签页"] = ShortcutAction.ReopenClosedTab,
        ["显示书签栏"] = ShortcutAction.ToggleBookmarkBar,
        ["显示原生侧边栏"] = ShortcutAction.ToggleSidebar,
        ["在终端打开"] = ShortcutAction.OpenTerminal,
        ["快速预览"] = ShortcutAction.QuickLook,
        ["复制到另一窗格"] = ShortcutAction.CopyToOtherPane,
        ["移动到另一窗格"] = ShortcutAction.MoveToOtherPane,
        ["命令面板"] = ShortcutAction.CommandPalette,
        ["详细信息窗格"] = ShortcutAction.ToggleDetailsPane,
        ["预览窗格"] = ShortcutAction.TogglePreviewPane,
        ["固定标签页"] = ShortcutAction.TogglePinTab,
        ["关闭"] = ShortcutAction.CloseTab,
        ["关闭其他标签页"] = ShortcutAction.CloseOtherTabs,
        ["关闭右侧标签页"] = ShortcutAction.CloseTabsToRight,
        ["复制此标签页"] = ShortcutAction.DuplicateTab,
    };

    /// <summary>菜单打开时挂上当前绑定的提示。</summary>
    internal void AttachHints()
    {
        _window.SourceInitialized += (_, _) =>
        {
            _windowHandle = new WindowInteropHelper(_window).Handle;
            ComponentDispatcher.ThreadFilterMessage += FilterWindowKey;
        };
        _window.Closed += (_, _) => ComponentDispatcher.ThreadFilterMessage -= FilterWindowKey;

        _window.ToolbarMenu.Opened += (_, _) => SyncMenuHints(_window.ToolbarMenu.Items);
        _window.ViewMenu.Opened += (_, _) => SyncMenuHints(_window.ViewMenu.Items);
        _window.MenuPopup.Opened += (_, _) =>
        {
            if (_window.MenuPopup.Child is System.Windows.Controls.Decorator
                { Child: System.Windows.Controls.Panel panel })
            {
                SyncMenuHints(panel.Children);
            }
        };
        SyncHints();
    }

    internal void SyncMenuHints(System.Collections.IEnumerable items)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (item.Header is string header && MenuActions.TryGetValue(header, out var action))
            {
                item.InputGestureText = DescribeShortcut(action);
            }
            else if (item.Tag is string tag)
            {
                for (var digit = 1; digit <= 8; digit++)
                {
                    const ModifierKeys chord = ModifierKeys.Control | ModifierKeys.Shift;
                    var key = Key.D0 + digit;
                    if (ShortcutDescriber.ViewTagFor(chord, key) != tag) continue;
                    item.InputGestureText = ShortcutDescriber.Resolve(_shortcuts, chord, key) is null
                        ? ShortcutDescriber.Format(chord, key)
                        : string.Empty;
                    break;
                }
            }
        }
    }

    private void SyncHints()
    {
        void Tip(FrameworkElement? element, string title, ShortcutAction action)
        {
            if (element is null) return;
            var shortcut = DescribeShortcut(action);
            element.ToolTip = shortcut.Length > 0 ? $"{title} ({shortcut})" : title;
        }

        Tip(_window.UpButton, "上一级", ShortcutAction.Up);
        Tip(_window.RefreshButton, "刷新", ShortcutAction.Refresh);
        Tip(_window.TabListButton, "标签页列表", ShortcutAction.SearchTabs);
        Tip(_window.SecondPaneButton, "双栏视图", ShortcutAction.ToggleDualPane);
        Tip(_window.SyncPaneButton, "双栏联动（同步浏览）", ShortcutAction.TogglePaneSync);
        Tip(_window.TerminalButton, "在终端打开", ShortcutAction.OpenTerminal);
        Tip(_window.ToolbarMenuButton, "更多操作", ShortcutAction.OpenMenu);
        Tip(_window.CopyPathButton, "复制当前路径", ShortcutAction.CopyPath);
        _window.NewFolderButton.ToolTip = "新建文件夹 (Ctrl+Shift+N)";
        _window.CutButton.ToolTip = "剪切 (Ctrl+X)";
        _window.CopyButton.ToolTip = "复制 (Ctrl+C)";
        _window.PasteButton.ToolTip = "粘贴 (Ctrl+V)";
        _window.RenameButton.ToolTip = "重命名 (F2)";
        _window.DeleteButton.ToolTip = "删除到回收站 (Delete)";
        _window.PropertiesButton.ToolTip = "属性 (Alt+Enter)";
    }

    // ---------- 命令面板 ----------

    internal void CommandPalette_Click(object sender, RoutedEventArgs e) => ShowCommandPalette();

    /// <summary>Omnibox 里输入 &gt; 的落点：打开命令面板并用后续文字预筛。</summary>
    internal void OpenCommandPalette(string? initialQuery = null) => ShowCommandPalette(initialQuery);

    /// <summary>
    /// 打开统一命令面板。非模态：重复触发只激活已开的面板，不会叠出
    /// 第二个。执行动作由 ActivateCommandPaletteItem 分发，面板本身
    /// 不直接操作标签或 shell 视图。
    /// </summary>
    private void ShowCommandPalette(
        string? initialQuery = null, ShortcutAction scope = ShortcutAction.CommandPalette)
    {
        if (!_window.Dispatcher.CheckAccess())
        {
            _ = _window.Dispatcher.BeginInvoke(() => ShowCommandPalette(initialQuery, scope));
            return;
        }
        if (scope == ShortcutAction.SearchBookmarks && _window.BookmarkController.Items.Count == 0)
        {
            _window.ShowStatusHint("还没有书签");
            return;
        }
        // 换一种范围打开时，先收起旧面板。
        if (_commandPalette is { } other && _paletteScope != scope) other.Close();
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

        var palette = scope switch
        {
            ShortcutAction.SearchTabs => BuildTabSearch(),
            ShortcutAction.SearchBookmarks => new CommandPaletteWindow(
                _window.BookmarkController.Items
                    .Select(b => new CommandPaletteItem(CommandPaletteKind.Bookmark, b.Name,
                        AddressOmniboxController.ShellDisplayName(b.Path, b.Name), b.Path))
                    .ToList(),
                ActivateCommandPaletteItem, scopeTitle: "搜索书签"),
            _ => new CommandPaletteWindow(BuildCommandPaletteItems(), ActivateCommandPaletteItem, initialQuery),
        };
        palette.Owner = _window;
        palette.IsToggleKey = (modifiers, key) =>
            ShortcutDescriber.Resolve(_shortcuts, modifiers, key) == scope;
        _commandPalette = palette;
        _paletteScope = scope;
        palette.Closed += (_, _) =>
        {
            if (ReferenceEquals(_commandPalette, palette)) _commandPalette = null;
            if (!_window.IsClosing) _window.FileCommandCoordinator.FocusFocusedShellView();
        };
        palette.Show();
    }

    // 按标签本身切换，两个路径相同的标签也能区分。
    private CommandPaletteWindow BuildTabSearch()
    {
        var tabs = _tabs.ToList();
        var items = tabs.Select((tab, i) => new CommandPaletteItem(
            CommandPaletteKind.Tab, tab.Title,
            AddressOmniboxController.ShellDisplayName(tab.CurrentPath, tab.Title),
            i.ToString(CultureInfo.InvariantCulture))).ToList();
        return new CommandPaletteWindow(items, item =>
        {
            var tab = tabs[int.Parse(item.Target, CultureInfo.InvariantCulture)];
            if (_tabs.Contains(tab)) _window.TabStripController.ActivateTabFromKeyboard(tab);
        }, scopeTitle: "搜索标签页", initialIndex: _active is null ? 0 : tabs.IndexOf(_active));
    }

    /// <summary>
    /// 聚合五类入口：窗口命令（含各自当前绑定的展示文本）、扩展功能
    /// （ExtensionsRegistry 注册表）、命名工作区、已开标签与最近访问。
    /// 全部是读快照，不访问 ExplorerBrowser.Items。
    /// </summary>
    internal List<CommandPaletteItem> BuildCommandPaletteItems()
    {
        var items = new List<CommandPaletteItem>(48);

        void AddCommand(ShortcutAction action, string? title = null)
            => items.Add(new CommandPaletteItem(
                CommandPaletteKind.WindowCommand, title ?? ShortcutDescriber.DisplayName(action),
                DescribeShortcut(action), action.ToString()));

        AddCommand(ShortcutAction.NewTab);
        AddCommand(ShortcutAction.CloseTab);
        AddCommand(ShortcutAction.Refresh);
        AddCommand(ShortcutAction.AddressBar);
        AddCommand(ShortcutAction.History, "打开历史记录");
        AddCommand(ShortcutAction.SaveWorkspace);
        AddCommand(ShortcutAction.OpenWorkspace);

        // 命令面板只列已启用的扩展；关闭后立即从检索结果消失。
        foreach (var feature in ExtensionSettingsLogic.VisibleFeatures(
                     ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions))
        {
            var shortcut = _window.ExtensionToolbarCoordinator.ShortcutFor(feature);
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Extension, feature.Title,
                shortcut.Length > 0 ? $"{shortcut} · {feature.Description}" : feature.Description,
                feature.Id));
        }
        items.Add(new CommandPaletteItem(
            CommandPaletteKind.WindowCommand, "管理扩展…", "打开扩展菜单",
            "manage-extensions"));
        items.Add(new CommandPaletteItem(
            CommandPaletteKind.WindowCommand, "自由布局", "拖动调整各栏顺序和扩展图标位置",
            "edit-layout"));

        foreach (var workspace in AppStorage.LoadWorkspaces()
                     .OrderByDescending(w => w.LastUsedAt))
        {
            if (string.IsNullOrWhiteSpace(workspace.Name)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Workspace, workspace.Name,
                $"工作区 · {workspace.Tabs.Count} 个标签", workspace.Name));
        }

        // 其余动作排在扩展和工作区之后。
        var dualPane = _window.DualPaneController.IsSecondPaneVisible;
        foreach (var action in ShortcutDescriber.DisplayOrder)
        {
            if (action is ShortcutAction.NewTab or ShortcutAction.CloseTab or ShortcutAction.Refresh
                or ShortcutAction.QuickLook or ShortcutAction.AddressBar or ShortcutAction.History
                or ShortcutAction.SaveWorkspace or ShortcutAction.OpenWorkspace
                or ShortcutAction.CommandPalette or ShortcutAction.CycleFocus or ShortcutAction.OpenMenu)
            {
                continue;
            }
            // 扩展已在上面按启用状态列出。
            if (ShortcutDescriber.ExtensionForAction(action) is not null) continue;
            if (!dualPane && action is ShortcutAction.TogglePaneSync
                or ShortcutAction.CopyToOtherPane or ShortcutAction.MoveToOtherPane) continue;
            AddCommand(action, action == ShortcutAction.Search ? "搜索文件" : null);
        }

        foreach (var tab in _tabs)
        {
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Tab, tab.Title, tab.CurrentPath, tab.CurrentPath));
        }

        var now = DateTime.Now;
        foreach (var location in _window.NavigationHistory.RankedLocations)
        {
            if (string.IsNullOrWhiteSpace(location.Path)) continue;
            items.Add(new CommandPaletteItem(
                CommandPaletteKind.Recent, location.Path, "最近访问", location.Path)
            {
                Weight = HistoryLogic.Score(location, now),
            });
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
            case CommandPaletteKind.Bookmark:
                _window.AddressOmniboxController.NavigateActive(item.Target);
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
        if (command == "manage-extensions")
        {
            _window.ExtensionToolbarCoordinator.RefreshExtensionSwitchRows();
            _window.ExtensionSwitchPopup.IsOpen = true;
        }
        else if (command == "edit-layout")
        {
            _window.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, _window.ChromeLayout.EnterEditMode);
        }
        else if (command == nameof(ShortcutAction.History))
        {
            _window.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => _window.NavigationHistory.ShowHistoryPage()));
        }
        else if (Enum.TryParse<ShortcutAction>(command, out var action))
        {
            Execute(action);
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

