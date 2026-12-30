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
/// 一级卡片和二级子菜单各用一个 Popup，两个都设 StaysOpen=True：StaysOpen=False
/// 会抢占鼠标捕获，悬浮切换子菜单就收不到 MouseEnter；点击外部改由本类监听
/// 主窗口与原生 shell 的鼠标按下后收起。子菜单是独立 Popup，以悬停行 Button
/// 为 PlacementTarget 贴行展开：悬浮切换子菜单时一级 Popup 的内容尺寸不变，
/// 不会再触发 WPF Popup 的重新定位（翻到鼠标上方或贴屏幕边缘）而抖动。
/// 子菜单数据在悬浮到对应行时才构建，避免每次双击都枚举驱动器/读历史。
/// </summary>
internal sealed class FavoritesMenuController
{
    private const int MaxSubmenuItems = 20;

    private readonly MainWindow _window;
    private readonly IReadOnlyList<FavoriteMenuEntry> _entries = FavoriteMenuLogic.BuildPrimaryEntries();
    private BrowserTab? _triggerTab;
    private FrameworkElement? _submenuRow;
    private FavoriteMenuAction _submenuAction = FavoriteMenuAction.None;
    private readonly DispatcherTimer _hoverTimer;
    private FrameworkElement? _hoverRow;
    private bool _suppressRestoreOnClose;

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
        // 两个 Popup 都设 StaysOpen=True，点击外部/切走窗口不会再自动收起，
        // 这里手动补齐：WPF 客户区点击、原生 shell 点击、窗口失活、拖动/最大化。
        _window.PreviewMouseDown += (_, _) => CloseIfOpen();
        _window.Deactivated += (_, _) => CloseIfOpen();
        _window.LocationChanged += (_, _) => CloseIfOpen();
        _window.StateChanged += (_, _) => CloseIfOpen();
    }

    internal void CloseIfOpen()
    {
        if (_window.FavoritesMenuPopup.IsOpen || _window.FavoritesSubmenuPopup.IsOpen) Close();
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

    /// <summary>鼠标离开某一行：取消尚未触发的延迟展开，避免离开菜单后子菜单才弹出。</summary>
    internal void RowMouseLeave(object sender, MouseEventArgs e)
    {
        if (!ReferenceEquals(_hoverRow, sender)) return;
        _hoverRow = null;
        _hoverTimer.Stop();
    }

    internal IReadOnlyList<FavoriteMenuEntry> Entries => _entries;

    /// <summary>在鼠标位置为指定标签弹出收藏夹面板。</summary>
    internal void ShowFor(BrowserTab tab)
    {
        if (_window.IsClosing || tab.Browser is null || !AppSettings.Current.EnableFavoritesMenu) return;
        _triggerTab = tab;
        _hoverRow = null;
        _hoverTimer.Stop();
        CloseSubmenu();
        _window.FavoritesMenuItems.ItemsSource = _entries;
        var popup = _window.FavoritesMenuPopup;
        // 每次都在当前鼠标位置重新展开：先关再开让 Popup 重新读取鼠标锚点。
        if (popup.IsOpen) popup.IsOpen = false;
        popup.PlacementTarget = null;
        popup.Placement = PlacementMode.Mouse;
        popup.IsOpen = true;
        // 面板打开后把键盘焦点放到卡片上，Esc 才能关掉它；焦点离开 shell
        // 不影响 FocusedTab（它只在 WM_SETFOCUS 时更新）。PopupRoot 带
        // WS_EX_NOACTIVATE，WPF 不会因此调用 Win32 SetFocus，主窗口不失活。
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (popup.IsOpen) _window.FavoritesMenuCard.Focus();
        }));
    }

    internal void Close()
    {
        CloseSubmenu();
        _hoverRow = null;
        _hoverTimer.Stop();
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

    // 面板关闭后，窗口仍在前台且焦点不在窗口内时，把焦点还给触发窗格的
    // shell 视图。手动关闭时 _triggerTab 已被 Close() 清空，这里只兜底
    // Popup 被外部关闭的情况。
    internal void OnPrimaryPopupClosed()
    {
        CloseSubmenu();
        _hoverRow = null;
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
        var popup = _window.FavoritesSubmenuPopup;
        if (popup.IsOpen) popup.IsOpen = false;
        popup.PlacementTarget = null;
        if (_window.FavoritesSubmenuItems.ItemsSource is not null)
        {
            _window.FavoritesSubmenuItems.ItemsSource = null;
        }
    }

    private void OpenSubmenu(FavoriteMenuEntry entry, FrameworkElement row, BrowserTab? tab)
    {
        var popup = _window.FavoritesSubmenuPopup;
        // 同一行的子菜单已经开着：悬浮会在行内反复触发 MouseEnter，不能重建。
        if (ReferenceEquals(_submenuRow, row) && _submenuAction == entry.Action && popup.IsOpen)
        {
            return;
        }

        // 子菜单 Popup 以悬停行 Button 为 PlacementTarget、Placement=Right：
        // 右侧放不下时 WPF 会自动翻到左侧或改为底部对齐，一级 Popup 不受影响。
        var card = _window.FavoritesMenuCard;
        var rowRightInCard = row.TranslatePoint(new Point(row.ActualWidth, 0), card).X;
        var (horizontalOffset, verticalOffset) = FavoriteMenuLogic.ComputeSubmenuOffsets(
            card.ActualWidth, rowRightInCard);
        _submenuRow = row;
        _submenuAction = entry.Action;
        _window.FavoritesSubmenuItems.ItemsSource = BuildSubmenuRows(entry.Action, tab);
        var submenuGeneration = ++_submenuGeneration;
        if (entry.Action == FavoriteMenuAction.ThisPc)
        {
            _ = FillThisPcRowsAsync(tab, submenuGeneration);
        }
        _window.FavoritesSubmenuScroll.ScrollToTop();
        // 换行时 WPF 不会因为 PlacementTarget 变化就重新定位已打开的 Popup，
        // 新旧子菜单尺寸恰好相同时也不会触发尺寸重算；先关再开强制按新行重算。
        if (popup.IsOpen) popup.IsOpen = false;
        popup.PlacementTarget = row;
        popup.HorizontalOffset = horizontalOffset;
        popup.VerticalOffset = verticalOffset;
        popup.IsOpen = true;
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

    // 只缓存驱动器数据；菜单行每次按当前触发的标签重建，避免导航到旧标签。
    private IReadOnlyList<DriveSnapshot>? _cachedDrives;
    private int _submenuGeneration;

    private List<SubmenuRow> BuildThisPcRows(BrowserTab? tab)
    {
        if (_cachedDrives is not { } drives) return [SubmenuRow.Disabled("正在读取驱动器…")];
        var rows = new List<SubmenuRow>();
        foreach (var drive in drives)
        {
            if (rows.Count >= MaxSubmenuItems) break;
            var title = FavoriteMenuLogic.FormatDriveTitle(drive.Name, drive.VolumeLabel);
            var target = drive.RootPath;
            rows.Add(new SubmenuRow(title, target, () => Navigate(tab, target)));
        }
        if (rows.Count == 0) rows.Add(SubmenuRow.Disabled("（没有可用的驱动器）"));
        return rows;
    }

    private async Task FillThisPcRowsAsync(BrowserTab? tab, int generation)
    {
        _cachedDrives = await BackgroundPathProbe.GetReadyDrivesAsync();
        if (generation == _submenuGeneration
            && _submenuAction == FavoriteMenuAction.ThisPc
            && _window.FavoritesSubmenuPopup.IsOpen)
        {
            _window.FavoritesSubmenuItems.ItemsSource = BuildThisPcRows(tab);
        }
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
