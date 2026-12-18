using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
// WinForms (UseWindowsForms) 与 WPF 重名类型；这里要 WPF 的。
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace FileTabs;

/// <summary>
/// 收藏夹菜单领域：文件列表空白处双击后，在鼠标位置弹出 Listary 风格面板。
/// 触发窗格由 BrowserTab.BlankAreaDoubleClicked 带过来（不用 FocusedTab：
/// 它只在 WM_SETFOCUS 时更新，和双击存在时序竞态）。
/// 一级面板和二级面板是同一个 Popup 里的两张卡片（两个独立 Popup 会互相
/// 抢鼠标捕获，悬浮切换子菜单就收不到 MouseEnter）；子菜单数据在悬浮
/// 到对应行时才构建，避免每次双击都枚举驱动器/读历史。
/// </summary>
internal sealed class FavoritesMenuController
{
    private const int MaxSubmenuItems = 20;
    private const double MaxSubmenuHeight = 460;
    private const double SubmenuMinHeight = 120;
    // Popup 根 StackPanel 的 Margin(10) 加上阴影留白，避免滚动条贴到屏幕边缘。
    private const double SubmenuBottomPadding = 24;

    private readonly MainWindow _window;
    private readonly IReadOnlyList<FavoriteMenuEntry> _entries = FavoriteMenuLogic.BuildPrimaryEntries();
    private BrowserTab? _triggerTab;
    private FrameworkElement? _submenuRow;
    private FavoriteMenuAction _submenuAction = FavoriteMenuAction.None;
    private readonly DispatcherTimer _hoverTimer;
    private FrameworkElement? _hoverRow;
    private bool _suppressRestoreOnClose;

    internal static void Diag(string message)
    {
        try
        {
            File.AppendAllText(@"C:\Users\Administrator\AppData\Local\Temp\fttest\dbg.log",
                $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}\n");
        }
        catch { }
    }

    internal FavoritesMenuController(MainWindow window)
    {
        _window = window;
        // 悬浮一小段时间再弹子菜单：鼠标只是划过时不要连续开关。
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hoverRow is { DataContext: FavoriteMenuEntry entry } row && entry.HasSubmenu)
            {
                OpenSubmenu(entry, row, _triggerTab);
            }
        };
        // 切到别的窗口时收起面板（StaysOpen=False 的 Popup 不会自己让位）；
        // 与搜索面板同一思路。
        _window.Deactivated += (_, _) => { Diag("window Deactivated -> Close"); Close(); };
    }

    /// <summary>
    /// 一级面板某一行被鼠标悬浮：带 › 的行延迟展开子菜单，其它行收起
    /// 子菜单（Listary 的交互：不用点击，一级面板也不消失）。
    /// </summary>
    internal void RowMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FavoriteMenuEntry entry } row || entry.IsSeparator)
        {
            return;
        }
        if (!entry.HasSubmenu)
        {
            _hoverRow = null;
            _hoverTimer.Stop();
            CloseSubmenu();
            return;
        }
        if (ReferenceEquals(_submenuRow, row)) return;
        _hoverRow = row;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    internal IReadOnlyList<FavoriteMenuEntry> Entries => _entries;

    /// <summary>在鼠标位置为指定标签弹出收藏夹面板。</summary>
    internal void ShowFor(BrowserTab tab)
    {
        Diag($"ShowFor tab path={tab.CurrentPath} browserNull={tab.Browser is null} closing={_window.IsClosing} enabled={AppSettings.Current.EnableFavoritesMenu}");
        if (_window.IsClosing || tab.Browser is null || !AppSettings.Current.EnableFavoritesMenu) return;
        _triggerTab = tab;
        _hoverRow = null;
        _hoverTimer.Stop();
        CloseSubmenu();
        _window.FavoritesMenuItems.ItemsSource = _entries;
        var popup = _window.FavoritesMenuPopup;
        if (popup.IsOpen) popup.IsOpen = false;
        popup.PlacementTarget = null;
        popup.Placement = PlacementMode.Mouse;
        popup.IsOpen = true;
        Diag($"popup opened IsOpen={popup.IsOpen} child={popup.Child?.GetType().Name}");
        // 面板打开后把键盘焦点放到卡片上，Esc 才能关掉它；焦点离开 shell
        // 不影响 FocusedTab（它只在 WM_SETFOCUS 时更新）。
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            Diag($"focus deferred: popup.IsOpen={popup.IsOpen}");
            if (popup.IsOpen) _window.FavoritesMenuCard.Focus();
        }));
    }

    internal void Close()
    {
        Diag("Close()");
        CloseSubmenu();
        if (_window.FavoritesMenuPopup.IsOpen)
        {
            _suppressRestoreOnClose = true;
            try
            {
                _window.FavoritesMenuPopup.IsOpen = false;
            }
            finally
            {
                _suppressRestoreOnClose = false;
            }
        }
        _triggerTab = null;
    }

    /// <summary>一级面板某一行被点击：无子菜单的直接执行，有子菜单的弹出二级菜单。</summary>
    internal void Item_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FavoriteMenuEntry entry } row || entry.IsSeparator)
        {
            return;
        }
        var tab = _triggerTab;
        if (entry.HasSubmenu)
        {
            OpenSubmenu(entry, row, tab);
            return;
        }
        Close();
        switch (entry.Action)
        {
            case FavoriteMenuAction.PowerShell:
                if (tab is not null)
                {
                    _window.FileCommandCoordinator.OpenPowerShellAt(tab.CurrentPath);
                    tab.FocusShellView();
                }
                break;
            case FavoriteMenuAction.Options:
                _window.OpenSettings();
                break;
        }
    }

    internal void PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        var tab = _triggerTab;
        Close();
        tab?.FocusShellView();
        e.Handled = true;
    }

    // 面板因点击外部自动关闭时，键盘焦点跟着关闭的 Popup 一起丢了；窗口
    // 仍在前台且焦点不在窗口内时，把焦点还给触发窗格的 shell 视图。
    internal void OnPrimaryPopupClosed()
    {
        Diag($"OnPrimaryPopupClosed suppress={_suppressRestoreOnClose} submenu={_submenuAction} active={_window.IsActive} focusWithin={_window.IsKeyboardFocusWithin} trigger={_triggerTab is not null}");
        CloseSubmenu();
        _hoverTimer.Stop();
        if (_suppressRestoreOnClose) return;
        var tab = _triggerTab;
        if (tab is null || !_window.IsActive || _window.IsKeyboardFocusWithin) return;
        tab.FocusShellView();
    }

    /// <summary>二级子菜单某一行被点击：执行动作并收起整个面板。</summary>
    internal void SubmenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SubmenuRow item }) return;
        if (!item.IsEnabled || item.Run is not { } run) return;
        Close();
        run();
    }

    private void CloseSubmenu()
    {
        _submenuRow = null;
        _submenuAction = FavoriteMenuAction.None;
        _window.FavoritesSubmenuCard.Visibility = Visibility.Collapsed;
        _window.FavoritesSubmenuItems.ItemsSource = null;
    }

    private void OpenSubmenu(FavoriteMenuEntry entry, FrameworkElement row, BrowserTab? tab)
    {
        // 同一行的子菜单已经开着：悬浮会在行内反复触发 MouseEnter，不能重建。
        if (ReferenceEquals(_submenuRow, row) && _submenuAction == entry.Action
            && _window.FavoritesSubmenuCard.Visibility == Visibility.Visible)
        {
            return;
        }

        // 两个卡片在同一个 StackPanel 里，行坐标直接换算到一级卡片，
        // 不用经过屏幕坐标（卡片的 Margin 只影响它在 Popup 里的位置）。
        var offset = row.TranslatePoint(new Point(0, 0), _window.FavoritesMenuCard);
        var top = Math.Max(0, offset.Y - 4);
        _submenuRow = row;
        _submenuAction = entry.Action;
        _window.FavoritesSubmenuItems.ItemsSource = BuildSubmenuRows(entry.Action, tab);
        // 历史记录 / 命令最多 20 项，不限高会把面板拉出屏幕；按剩余工作区
        // 计算滚动高度，靠底部时把子菜单整体上移而不是截断。
        var maxHeight = ComputeSubmenuMaxHeight(top);
        if (maxHeight < SubmenuMinHeight)
        {
            top = Math.Max(0, top - (SubmenuMinHeight - maxHeight));
            maxHeight = ComputeSubmenuMaxHeight(top);
        }
        _window.FavoritesSubmenuScroll.MaxHeight = Math.Max(SubmenuMinHeight, maxHeight);
        _window.FavoritesSubmenuScroll.ScrollToTop();
        _window.FavoritesSubmenuCard.Margin = new Thickness(8, top, 0, 0);
        _window.FavoritesSubmenuCard.Visibility = Visibility.Visible;
    }

    private double ComputeSubmenuMaxHeight(double topInCard)
    {
        try
        {
            var source = PresentationSource.FromVisual(_window);
            var scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            if (scaleY <= 0) scaleY = 1.0;
            var cardOrigin = _window.FavoritesMenuCard.PointToScreen(new Point(0, 0));
            var submenuTop = cardOrigin.Y + topInCard * scaleY;
            var screen = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point((int)cardOrigin.X, (int)submenuTop));
            var available = (screen.WorkingArea.Bottom - submenuTop) / scaleY - SubmenuBottomPadding;
            return Math.Min(available, MaxSubmenuHeight);
        }
        catch (InvalidOperationException)
        {
            return MaxSubmenuHeight;
        }
    }

    internal sealed record SubmenuRow(
        string Title,
        string? ToolTip,
        Action? Run,
        bool IsEnabled = true,
        bool IsSeparator = false)
    {
        public static SubmenuRow Separator { get; } = new(string.Empty, null, null, false, IsSeparator: true);
        public static SubmenuRow Disabled(string title) => new(title, null, null, IsEnabled: false);
    }

    private List<SubmenuRow> BuildSubmenuRows(FavoriteMenuAction action, BrowserTab? tab) => action switch
    {
        FavoriteMenuAction.QuickAccess => BuildQuickAccessRows(tab),
        FavoriteMenuAction.ThisPc => BuildThisPcRows(tab),
        FavoriteMenuAction.Documents => BuildDocumentsRows(tab),
        FavoriteMenuAction.History => BuildHistoryRows(tab),
        FavoriteMenuAction.OpenFolders => BuildOpenFolderRows(),
        FavoriteMenuAction.Commands => BuildCommandRows(),
        _ => new List<SubmenuRow>(),
    };

    private List<SubmenuRow> BuildQuickAccessRows(BrowserTab? tab)
    {
        var rows = new List<SubmenuRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bookmark in _window.BookmarkController.Items)
        {
            if (rows.Count >= MaxSubmenuItems) break;
            if (string.IsNullOrWhiteSpace(bookmark.Path) || !seen.Add(bookmark.Path)) continue;
            var title = string.IsNullOrWhiteSpace(bookmark.Name) ? bookmark.Path : bookmark.Name;
            var path = bookmark.Path;
            rows.Add(new SubmenuRow(title, path, () => Navigate(tab, path)));
        }
        foreach (var location in _window.NavigationHistory.RecentLocations)
        {
            if (rows.Count >= MaxSubmenuItems) break;
            if (string.IsNullOrWhiteSpace(location.Path) || !seen.Add(location.Path)) continue;
            var path = location.Path;
            rows.Add(new SubmenuRow(HistoryTitle(path), path, () => Navigate(tab, path)));
        }
        if (rows.Count == 0) rows.Add(SubmenuRow.Disabled("（暂无收藏或最近访问）"));
        return rows;
    }

    private List<SubmenuRow> BuildThisPcRows(BrowserTab? tab)
    {
        var rows = new List<SubmenuRow>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (rows.Count >= MaxSubmenuItems) break;
                string root;
                string label;
                try
                {
                    if (!drive.IsReady) continue;
                    root = drive.RootDirectory.FullName;
                    label = drive.VolumeLabel;
                }
                catch (Exception)
                {
                    // 光驱/网络盘可能随时不可用，跳过这一项。
                    continue;
                }
                var title = FavoriteMenuLogic.FormatDriveTitle(drive.Name, label);
                var target = root;
                rows.Add(new SubmenuRow(title, target, () => Navigate(tab, target)));
            }
        }
        catch (Exception)
        {
            // 枚举驱动器失败时退化为空菜单提示。
        }
        if (rows.Count == 0) rows.Add(SubmenuRow.Disabled("（没有可用的驱动器）"));
        return rows;
    }

    private List<SubmenuRow> BuildDocumentsRows(BrowserTab? tab)
    {
        var rows = new List<SubmenuRow>();
        var targets = FavoriteMenuLogic.BuildKnownFolderEntries(
            Environment.GetFolderPath,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Directory.Exists);
        foreach (var target in targets)
        {
            var path = target.Path;
            rows.Add(new SubmenuRow(target.Title, path, () => Navigate(tab, path)));
        }
        if (rows.Count == 0) rows.Add(SubmenuRow.Disabled("（没有可用的文件夹）"));
        return rows;
    }

    private List<SubmenuRow> BuildHistoryRows(BrowserTab? tab)
    {
        var rows = new List<SubmenuRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in _window.NavigationHistory.RecentLocations)
        {
            if (rows.Count >= MaxSubmenuItems) break;
            if (string.IsNullOrWhiteSpace(location.Path) || !seen.Add(location.Path)) continue;
            var path = location.Path;
            rows.Add(new SubmenuRow(HistoryTitle(path), path, () => Navigate(tab, path)));
        }
        if (rows.Count == 0)
        {
            rows.Add(SubmenuRow.Disabled("（暂无历史记录）"));
        }
        rows.Add(SubmenuRow.Separator);
        rows.Add(new SubmenuRow("查看全部历史记录…", null, () => _window.NavigationHistory.ShowHistoryPage()));
        return rows;
    }

    private List<SubmenuRow> BuildOpenFolderRows()
    {
        var rows = new List<SubmenuRow>();
        foreach (var openTab in _window.TabStripController.Tabs)
        {
            if (rows.Count >= MaxSubmenuItems) break;
            var target = openTab;
            var path = openTab.CurrentPath;
            rows.Add(new SubmenuRow(openTab.Title, path, () =>
            {
                if (!_window.TabStripController.Tabs.Contains(target)) return;
                _window.TabStripController.ActivateTab(target);
                target.FocusShellView();
            }));
        }
        if (_window.DualPaneController.Secondary is { } secondary)
        {
            var path = secondary.CurrentPath;
            rows.Add(new SubmenuRow($"副窗格 · {secondary.Title}", path, () =>
            {
                if (ReferenceEquals(_window.DualPaneController.Secondary, secondary))
                {
                    secondary.FocusShellView();
                }
            }));
        }
        if (rows.Count == 0) rows.Add(SubmenuRow.Disabled("（没有打开的文件夹）"));
        return rows;
    }

    private List<SubmenuRow> BuildCommandRows()
    {
        var rows = new List<SubmenuRow>
        {
            new("打开命令面板…", null, () => _window.ShortcutRouter.OpenCommandPalette()),
            SubmenuRow.Separator,
        };
        // 命令面板里的标签/最近访问在「当前打开的文件夹」「历史记录」里已有，
        // 这里只列窗口命令、扩展功能和工作区，避免三个子菜单重复。
        var paletteItems = _window.ShortcutRouter.BuildCommandPaletteItems()
            .Where(item => item.Kind is CommandPaletteKind.WindowCommand
                or CommandPaletteKind.Extension
                or CommandPaletteKind.Workspace)
            .ToList();
        foreach (var item in paletteItems.Take(MaxSubmenuItems))
        {
            var command = item;
            var tooltip = string.IsNullOrWhiteSpace(item.Subtitle) ? null : item.Subtitle;
            rows.Add(new SubmenuRow(item.Title, tooltip, () => _window.ShortcutRouter.RunCommandSuggestion(command)));
        }
        if (paletteItems.Count > MaxSubmenuItems)
        {
            rows.Add(SubmenuRow.Disabled($"… 还有 {paletteItems.Count - MaxSubmenuItems} 项，请用命令面板查看全部"));
        }
        return rows;
    }

    private void Navigate(BrowserTab? tab, string path)
    {
        if (tab is null || string.IsNullOrWhiteSpace(path)) return;
        tab.NavigateTo(path);
        tab.FocusShellView();
    }

    // 历史记录里的本地路径只显示最后一级名称；虚拟路径（此电脑等）走
    // 统一的 shell 显示名映射。
    private static string HistoryTitle(string path)
    {
        if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':')
        {
            var trimmed = path.TrimEnd('\\', '/');
            if (trimmed.Length <= 2) return path;
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? path : name;
        }
        return AddressOmniboxController.ShellDisplayName(path, null);
    }
}
