using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Clipboard = System.Windows.Clipboard;
using Size = System.Windows.Size;

namespace FileTabs;

/// <summary>书签面板的内容与各项操作。</summary>
internal sealed partial class FavoritesMenuController
{
    private const int InlineKnownFolders = 3;
    private const int MaxWorkspaces = 6;

    private enum TargetKind { Bookmark, Recent, Place }

    private sealed record Target(string Path, string Name, string Detail, string FullText, TargetKind Kind, Bookmark? Bookmark = null)
    {
        public bool IsFolder => Bookmark?.IsFolder ?? true;
    }

    private IReadOnlyList<FavoriteMenuTarget> _knownFolders = [];
    private IReadOnlyList<DriveSnapshot> _drives = [];
    private HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshing;
    private bool _placesLoaded;

    private string _path = string.Empty;
    private string _name = string.Empty;
    private Action<bool>? _setStar;
    private Action? _undoStar;
    private TextBlock? _emptyHint;
    private FavoriteItem? _currentRow;

    private IHistoryHost History => _window.NavigationHistory;

    // ---------- 后台准备 ----------

    /// <summary>常用位置和盘符提前在后台读好，打开面板时直接用。</summary>
    private async void RefreshPlaces()
    {
        if (_refreshing || _window.IsClosing) return;
        _refreshing = true;
        try
        {
            var history = _window.NavigationHistory.RecentLocations;
            var probe = history.Take(40).Concat(HistoryLogic.RankByUsage(history, DateTime.Now).Take(40))
                .Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var unnamed = history.Take(40).Select(item => item.Path)
                .Where(path => !BreadcrumbCollapse.IsFileSystemPath(path) && AddressOmniboxController.KnownShellName(path) is null)
                .ToList();

            var drives = BackgroundPathProbe.GetReadyDrivesAsync();
            _knownFolders = await BackgroundPathProbe.GetKnownFoldersAsync();
            _missing = await Task.Run(() =>
            {
                foreach (var path in unnamed) AddressOmniboxController.ResolveCachedShellName(path);
                return HistoryLogic.FindMissing(probe, CancellationToken.None);
            });
            // 断开的网络盘可能很久才返回，已知文件夹不必等它。
            _drives = await drives;
            _placesLoaded = true;
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Bookmark panel refresh failed: {ex.Message}");
        }
        finally
        {
            _refreshing = false;
        }
    }

    // ---------- 主面板 ----------

    private void ReleasePanel()
    {
        _setStar = null;
        _undoStar = null;
        _emptyHint = null;
        _currentRow = null;
    }

    private FrameworkElement BuildPanel(BrowserTab tab, double maxHeight)
    {
        _path = tab.CurrentPath;
        var (_, parent, full) = Describe(_path);
        _name = AddressOmniboxController.ShellFallbackNames.TryGetValue(_path, out var known) ? known
            : string.IsNullOrWhiteSpace(tab.Title) ? _path : tab.Title;

        var content = FavoriteMenuLogic.BuildContent(
            _window.BookmarkController.Items, _window.NavigationHistory.RecentLocations, _path, DateTime.Now,
            path => _missing.Contains(HistoryLogic.Key(path)) || History.IsMissing(path));

        var header = BuildHeader(parent, full);
        var list = new StackPanel();

        list.Children.Add(FavoriteUi.Section("书签"));
        if (content.Bookmarks.Count == 0)
        {
            var note = FavoriteUi.Note("点右上角的星标，把当前文件夹加进来");
            _emptyHint = (TextBlock)note.Child;
            list.Children.Add(note);
        }
        foreach (var bookmark in content.Bookmarks)
        {
            var row = TargetRow(Describe(bookmark), (_numbered.Count + 1).ToString());
            _numbered.Add(row);
            AddRow(list, row);
        }
        if (content.MoreBookmarks.Count > 0)
        {
            var more = FavoriteUi.SubmenuRow(LucideIconKind.Ellipsis, "更多书签", content.MoreBookmarks.Count.ToString());
            more.OpenSubmenu = keyboard => OpenSubmenu(more, menu =>
            {
                foreach (var bookmark in content.MoreBookmarks) menu.Children.Add(TargetRow(Describe(bookmark), null));
            }, keyboard, width: CardWidth);
            AddRow(list, more);
        }

        var all = FavoriteUi.Link("全部", Tip("查看全部历史记录", ShortcutAction.History));
        all.Run = _ => FinishLater(() => _window.NavigationHistory.ShowHistoryPage(tab));
        list.Children.Add(FavoriteUi.Section("最近访问", all));
        _rows.Add([all]);
        if (content.Recent.Count == 0) list.Children.Add(FavoriteUi.Note("去过的文件夹会出现在这里"));
        foreach (var location in content.Recent)
        {
            AddRow(list, TargetRow(Describe(location.Path, TargetKind.Recent), null));
        }

        var footer = new StackPanel();
        footer.Children.Add(FavoriteUi.Separator());
        footer.Children.Add(BuildPlaces());
        footer.Children.Add(FavoriteUi.Separator());
        footer.Children.Add(BuildToolbar(tab));

        var root = new DockPanel();
        root.Children.Add(FavoriteUi.Dock(header, Dock.Top));
        root.Children.Add(FavoriteUi.Dock(footer, Dock.Bottom));
        // 屏幕太矮时只让中间的列表滚动。
        var free = new Size(CardWidth - CardChrome, double.PositiveInfinity);
        header.Measure(free);
        footer.Measure(free);
        list.Measure(free);
        var room = Math.Max(96, maxHeight - header.DesiredSize.Height - footer.DesiredSize.Height);
        root.Children.Add(list.DesiredSize.Height <= room ? list : new ScrollViewer
        {
            Content = list,
            Focusable = false,
            MaxHeight = room,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        return root;
    }

    private void AddRow(StackPanel list, FavoriteItem row)
    {
        list.Children.Add(row);
        _rows.Add([row]);
        // 键盘打开时跳过当前所在的文件夹，直接回车就能去别处。
        if (!ReferenceEquals(row, _currentRow)) _first ??= row;
    }

    private FrameworkElement BuildHeader(string parent, string full)
    {
        var (star, setFilled) = FavoriteUi.StarButton();
        _setStar = setFilled;
        setFilled(FindBookmark(_path) is not null);
        star.Run = _ => ToggleCurrent();
        _rows.Add([star]);

        var dock = new DockPanel { Height = 36, Margin = new Thickness(10, 0, 2, 0) };
        dock.Children.Add(FavoriteUi.Dock(star, Dock.Right));
        var icon = FavoriteUi.Icon(FavoriteUi.IconFor(_path));
        icon.Margin = new Thickness(0, 0, 10, 0);
        dock.Children.Add(FavoriteUi.Dock(icon, Dock.Left));
        var title = FavoriteUi.Title(_name, FavoriteMenuLogic.ShortParent(parent));
        var name = title as TextBlock ?? (TextBlock)((FavoriteTitlePanel)title).Children[0];
        name.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 0, 8, 0);
        title.ToolTip = full;
        dock.Children.Add(title);

        var wrapper = new StackPanel();
        wrapper.Children.Add(dock);
        wrapper.Children.Add(FavoriteUi.Separator());
        return wrapper;
    }

    private FrameworkElement BuildPlaces()
    {
        const double gap = 4, moreWidth = 30;
        var strip = FavoriteUi.Strip();
        var candidates = _knownFolders.Take(InlineKnownFolders)
            .Select(folder => (Label: folder.Title, Target: Describe(folder)))
            .Concat(_drives.Select(drive => (Label: drive.RootPath.TrimEnd('\\'), Target: Describe(drive))))
            .ToList();
        var chips = candidates.Select(c =>
        {
            var chip = FavoriteUi.Chip(c.Label, c.Target.FullText);
            Bind(chip, c.Target);
            chip.Measure(new Size(double.PositiveInfinity, 28));
            return chip;
        }).ToList();

        var available = CardWidth - CardChrome - strip.Margin.Left - strip.Margin.Right;
        // 「…」常驻，其余已知文件夹和「此电脑」都在里面。
        var fit = FavoriteMenuLogic.FitCount(
            chips.Select(chip => Math.Ceiling(chip.DesiredSize.Width)).ToList(), available, gap, moreWidth);
        var row = chips.Take(fit).ToList();

        var more = FavoriteUi.IconButton(LucideIconKind.Ellipsis, "更多位置", "更多位置", 14);
        more.Width = moreWidth;
        more.Height = 28;
        more.RestBrush = FavoriteUi.Fill;
        more.ActiveBrush = "FileTabs.AccentSoftHoverBrush";
        more.Paint();
        more.OpenSubmenu = keyboard => OpenSubmenu(more, menu => FillPlaces(menu, candidates.Take(fit).Select(c => c.Target.Path)), keyboard);
        row.Add(more);

        foreach (var item in row)
        {
            if (strip.Children.Count > 0) item.Margin = new Thickness(gap, 0, 0, 0);
            strip.Children.Add(item);
        }
        _rows.Add(row);
        _first ??= row[0];
        return strip;
    }

    private void FillPlaces(StackPanel menu, IEnumerable<string> shown)
    {
        var skip = new HashSet<string>(shown.Select(HistoryLogic.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in _knownFolders)
        {
            if (!skip.Contains(HistoryLogic.Key(folder.Path))) menu.Children.Add(TargetRow(Describe(folder), null));
        }
        if (menu.Children.Count > 0) menu.Children.Add(FavoriteUi.Separator());
        menu.Children.Add(TargetRow(Describe(BrowserTab.ThisPc, TargetKind.Place), null));
        foreach (var drive in _drives)
        {
            if (!skip.Contains(HistoryLogic.Key(drive.RootPath))) menu.Children.Add(TargetRow(Describe(drive), null));
        }
        if (!_placesLoaded) menu.Children.Add(FavoriteUi.Note("正在读取驱动器，稍后再打开"));
    }

    private FrameworkElement BuildToolbar(BrowserTab tab)
    {
        var bar = new UniformGrid { Rows = 1 };
        var row = new List<FavoriteItem>();
        var canModify = FileCommandCoordinator.FolderPathOf(tab) is not null;
        var files = _window.FileCommandCoordinator;
        var path = _path;

        FavoriteItem Add(LucideIconKind icon, string name, string tip, bool enabled = true)
        {
            var item = FavoriteUi.IconButton(icon, name, enabled ? tip : $"{name}（当前位置不可用）");
            bar.Children.Add(item);
            if (enabled) row.Add(item);
            else
            {
                item.Disable();
                ((LucideIcon)item.Child).SetResourceReference(LucideIcon.ForegroundProperty, FavoriteUi.Disabled);
            }
            return item;
        }

        Add(LucideIconKind.FolderPlus, "新建文件夹", "新建文件夹 (Ctrl+Shift+N)", canModify).Run =
            _ => Finish(() => files.NewFolderButton_Click(_window, new RoutedEventArgs()));
        Add(LucideIconKind.Link, "复制当前路径", Tip("复制当前路径", ShortcutAction.CopyPath)).Run =
            _ => Finish(() => CopyPath(path));
        Add(LucideIconKind.Terminal, "在终端打开", Tip("在终端打开", ShortcutAction.OpenTerminal),
            BreadcrumbCollapse.IsFileSystemPath(path)).Run = _ => Finish(() => files.OpenTerminalAt(path));
        var commands = Add(LucideIconKind.Ellipsis, "更多命令", "更多命令");
        commands.OpenSubmenu = keyboard => OpenSubmenu(commands, menu => FillCommands(menu, tab), keyboard);
        Add(LucideIconKind.Settings, "设置", Tip("设置", ShortcutAction.OpenSettings)).Run =
            _ => FinishLater(() => _window.OpenSettings());
        _rows.Add(row);
        return bar;
    }

    private string Tip(string title, ShortcutAction action)
    {
        var shortcut = _window.ShortcutRouter.DescribeShortcut(action);
        return shortcut.Length > 0 ? $"{title} ({shortcut})" : title;
    }

    // ---------- 更多命令 ----------

    private void FillCommands(StackPanel menu, BrowserTab tab)
    {
        var router = _window.ShortcutRouter;
        var panes = _window.DualPaneController;
        var path = _path;
        var folder = FileCommandCoordinator.FolderPathOf(tab);

        foreach (var (action, title, icon) in FavoriteMenuLogic.BuildCommands(panes.IsSecondPaneVisible, AppSettings.Current.SyncSecondPane))
        {
            // 副窗格没有自己的标签页，Ctrl+Shift+K 复制的是主窗格。
            var hint = _secondary && action == ShortcutAction.DuplicateTab ? null : router.DescribeShortcut(action);
            menu.Children.Add(action == ShortcutAction.DuplicateTab
                ? Command(icon, title, hint, () => Finish(() => OpenNewTab(path), restoreFocus: false))
                : Command(icon, title, hint, () => Finish(() => router.Run(action))));
        }
        if (folder is not null)
        {
            menu.Children.Add(Command(LucideIconKind.Info, "属性", "Alt+Enter",
                () => Finish(() => _window.FileCommandCoordinator.ShowFolderProperties(folder))));
        }

        var extensions = _window.ExtensionToolbarCoordinator;
        var features = ExtensionSettingsLogic.VisibleFeatures(ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions)
            .Where(feature => FavoriteMenuLogic.ShowExtension(feature.Id)).ToList();
        if (features.Count > 0) menu.Children.Add(FavoriteUi.Separator());
        foreach (var feature in features)
        {
            menu.Children.Add(Command(feature.Icon, feature.Title, extensions.ShortcutFor(feature),
                () => FinishLater(() => extensions.LaunchExtension(feature))));
        }

        var workspaces = AppStorage.LoadWorkspaces()
            .Where(w => !string.IsNullOrWhiteSpace(w.Name))
            .OrderByDescending(w => w.LastUsedAt)
            .ToList();
        menu.Children.Add(FavoriteUi.Separator());
        foreach (var workspace in workspaces.Take(MaxWorkspaces))
        {
            var name = workspace.Name;
            var item = Command(LucideIconKind.LayoutGrid, name, $"{workspace.Tabs.Count} 个标签",
                () => Finish(() => _window.SessionCoordinator.OpenNamedWorkspace(name), restoreFocus: false));
            item.ToolTip = $"切换到工作区“{name}”";
            menu.Children.Add(item);
        }
        if (workspaces.Count > MaxWorkspaces)
        {
            menu.Children.Add(Command(LucideIconKind.Ellipsis, "全部工作区…", router.DescribeShortcut(ShortcutAction.OpenWorkspace),
                () => FinishLater(() => router.Run(ShortcutAction.OpenWorkspace))));
        }
        menu.Children.Add(Command(LucideIconKind.Plus, "保存为工作区…", router.DescribeShortcut(ShortcutAction.SaveWorkspace),
            () => FinishLater(() => router.Run(ShortcutAction.SaveWorkspace))));

        menu.Children.Add(FavoriteUi.Separator());
        menu.Children.Add(Command(LucideIconKind.Search, "命令面板…", router.DescribeShortcut(ShortcutAction.CommandPalette),
            () => FinishLater(() => router.OpenCommandPalette())));
    }

    private static FavoriteItem Command(LucideIconKind icon, string title, string? hint, Action run)
    {
        var item = FavoriteUi.Row(icon, title, null, hint);
        item.Run = _ => run();
        return item;
    }

    // ---------- 目标 ----------

    private static (string Name, string Parent, string Full) Describe(string path)
    {
        if (BreadcrumbCollapse.IsFileSystemPath(path))
        {
            var (name, parent) = BreadcrumbCollapse.SplitForHeader(path, path);
            return (name, parent, path);
        }
        var shell = AddressOmniboxController.KnownShellName(path) ?? path;
        return (shell, string.Empty, shell);
    }

    private static Target Describe(string path, TargetKind kind)
    {
        var (name, parent, full) = Describe(path);
        return new Target(path, name, FavoriteMenuLogic.ShortParent(parent), full, kind);
    }

    private static Target Describe(Bookmark bookmark)
    {
        var target = Describe(bookmark.Path, TargetKind.Bookmark);
        return target with
        {
            Name = string.IsNullOrWhiteSpace(bookmark.Name) ? target.Name : bookmark.Name,
            Bookmark = bookmark,
        };
    }

    private static Target Describe(FavoriteMenuTarget folder)
        => new(folder.Path, folder.Title, string.Empty, folder.Path, TargetKind.Place);

    private static Target Describe(DriveSnapshot drive)
    {
        var title = FavoriteMenuLogic.FormatDriveTitle(drive.Name, drive.VolumeLabel);
        return new Target(drive.RootPath, title, string.Empty, title, TargetKind.Place);
    }

    private FavoriteItem TargetRow(Target target, string? number)
    {
        var here = HistoryLogic.SamePath(target.Path, _path);
        var row = FavoriteUi.Row(FavoriteUi.IconFor(target.Path, target.IsFolder), target.Name, target.Detail,
            here ? "当前" : number);
        row.ToolTip = target.FullText;
        Bind(row, target);
        if (here && target.Kind == TargetKind.Bookmark) _currentRow = row;
        if (target.IsFolder && _window.DualPaneController.IsSecondPaneDisplayed)
        {
            var side = FavoriteUi.IconButton(LucideIconKind.Columns2, "在另一窗格打开", "在另一窗格打开 (Shift+Enter)", 14);
            side.Run = _ => Open(target, FavoriteOpenMode.OtherPane);
            FavoriteUi.AddHoverAction(row, side);
        }
        return row;
    }

    private void Bind(FavoriteItem item, Target target)
    {
        item.CanOpenElsewhere = target.IsFolder;
        item.Run = mode => Open(target, mode);
        item.OpenContext = () => OpenSubmenu(item, menu => FillContext(menu, target), keyboard: false, context: true);
    }

    private void FillContext(StackPanel menu, Target target)
    {
        menu.Children.Add(Command(LucideIconKind.FolderOpen, "打开", "Enter", () => Open(target, FavoriteOpenMode.Here)));
        if (target.IsFolder)
        {
            menu.Children.Add(Command(LucideIconKind.ExternalLink, "在新标签页打开", "Ctrl+Enter", () => Open(target, FavoriteOpenMode.NewTab)));
            menu.Children.Add(Command(LucideIconKind.Columns2, "在另一窗格打开", "Shift+Enter", () => Open(target, FavoriteOpenMode.OtherPane)));
        }
        else if (Path.GetDirectoryName(target.Path) is { Length: > 0 } folder && _tab is { } tab)
        {
            menu.Children.Add(Command(LucideIconKind.Folder, "打开所在位置", null, () => Finish(async () =>
            {
                if (!HistoryLogic.SamePath(tab.CurrentPath, folder)
                    && !await NavigateAsync(tab, new Target(folder, folder, string.Empty, folder, TargetKind.Place))) return;
                tab.QueueReveal(folder, target.Path);
            })));
        }
        menu.Children.Add(Command(LucideIconKind.Link, "复制路径", null, () => Finish(() => CopyPath(target.Path))));
        menu.Children.Add(FavoriteUi.Separator());

        if (FindBookmark(target.Path) is { } bookmark)
        {
            menu.Children.Add(Command(LucideIconKind.Pencil, "重命名", null,
                () => FinishLater(() => _window.BookmarkController.BeginRename(bookmark))));
            menu.Children.Add(Command(LucideIconKind.X, "移除书签", null, () => Finish(() => RemoveBookmark(bookmark))));
        }
        else
        {
            menu.Children.Add(Command(LucideIconKind.Star, "加入书签", null, () => Finish(() =>
            {
                if (_window.BookmarkController.ToggleBookmark(target.Path, target.Name))
                    _window.ShowStatusHint($"已加入书签：{target.Name}");
            })));
        }
        if (target.Kind == TargetKind.Recent)
        {
            menu.Children.Add(Command(LucideIconKind.Trash2, "从历史记录中移除", null, () => Finish(() => RemoveRecent(target))));
        }
    }

    // ---------- 操作 ----------

    private Bookmark? FindBookmark(string path)
        => _window.BookmarkController.Items.FirstOrDefault(b => HistoryLogic.SamePath(b.Path, path));

    /// <summary>只切换星标，列表等下次打开再更新，面板尺寸保持不变。</summary>
    private void ToggleCurrent()
    {
        if (_tab is null || _setStar is null) return;
        CloseSubmenu();
        bool added;
        if (FindBookmark(_path) is { } existing)
        {
            _undoStar = _window.BookmarkController.RemoveBookmark(existing);
            added = false;
        }
        else if (_undoStar is { } undo)
        {
            // 误点移除后再点一次，名称和位置都恢复原样。
            undo();
            _undoStar = null;
            added = true;
        }
        else added = _window.BookmarkController.ToggleBookmark(_path, _name);

        _setStar(added);
        if (_emptyHint is not null) _emptyHint.Text = added ? "已加入书签，下次打开时显示在这里" : "点右上角的星标，把当前文件夹加进来";
        if (_currentRow is not null) _currentRow.Opacity = added ? 1 : 0.45;
    }

    private void RemoveBookmark(Bookmark bookmark)
    {
        var undo = _window.BookmarkController.RemoveBookmark(bookmark);
        _window.ShowStatusHint($"已移除书签：{bookmark.Name}", "撤销", undo);
    }

    private void RemoveRecent(Target target)
    {
        var history = History;
        var removed = history.Remove(item => HistoryLogic.SamePath(item.Path, target.Path));
        if (removed.Count > 0)
            _window.ShowStatusHint($"已移除“{target.Name}”", "撤销", () => history.Restore(removed));
    }

    private void CopyPath(string path)
    {
        try
        {
            Clipboard.SetText(path);
            _window.ShowStatusHint($"已复制：{path}");
        }
        catch (ExternalException)
        {
            _window.ShowStatusHint(UserFacingErrors.CopyPathFailedBody());
        }
    }

    private void Open(Target target, FavoriteOpenMode mode)
    {
        if (_tab is not { } tab) return;
        var secondary = _secondary;
        var panes = _window.DualPaneController;
        switch (mode)
        {
            case FavoriteOpenMode.NewTab:
                Finish(() => OpenNewTab(target.Path), restoreFocus: false);
                return;
            case FavoriteOpenMode.OtherPane when secondary:
                Finish(() =>
                {
                    if (_window.TabStripController.Active is not { } primary)
                    {
                        OpenNewTab(target.Path);
                        return;
                    }
                    if (!HistoryLogic.SamePath(primary.CurrentPath, target.Path)) panes.HoldSecondaryOnce();
                    panes.FocusPane(false);
                    _ = NavigateAsync(primary, target);
                    _window.TabStripController.FocusActiveWhenReady();
                }, restoreFocus: false);
                return;
            case FavoriteOpenMode.OtherPane:
                Finish(() => panes.OpenInSecondary(target.Path), restoreFocus: false);
                return;
            default:
                Finish(() => _ = NavigateAsync(tab, target));
                return;
        }
    }

    private void OpenNewTab(string path)
    {
        _window.DualPaneController.OnPrimaryShellFocusEntered();
        _window.TabStripController.OpenTabsBesideActive([path]);
    }

    /// <summary>在指定窗格打开；失败时给出与地址栏相同的提示，书签和历史可以直接移除。</summary>
    private async Task<bool> NavigateAsync(BrowserTab tab, Target target)
    {
        while (true)
        {
            if (_window.IsClosing || !IsAlive(tab)) return false;
            if (!tab.IsMaterialized)
            {
                _window.AddressOmniboxController.NavigateActive(target.Path);
                return true;
            }
            try
            {
                await tab.NavigateToAsync(target.Path);
                return true;
            }
            catch (Exception ex)
            {
                if (_window.IsClosing) return false;
                var bookmark = target.Kind == TargetKind.Bookmark ? FindBookmark(target.Path) : null;
                var action = bookmark is not null
                    ? FailureDialog.ShowNavigateRemovable(_window, target.Path, ex.Message, "移除书签")
                    : target.Kind == TargetKind.Recent
                        ? FailureDialog.ShowNavigateRemovable(_window, target.Path, ex.Message, "移除记录")
                        : FailureDialog.ShowNavigate(_window, target.Path, ex.Message, offerThisPc: true);
                tab.FocusShellView();
                switch (action)
                {
                    case NavigateFailureAction.Retry:
                        continue;
                    case NavigateFailureAction.OpenThisPc:
                        target = Describe(BrowserTab.ThisPc, TargetKind.Place);
                        continue;
                    case NavigateFailureAction.Remove:
                        if (bookmark is not null) RemoveBookmark(bookmark);
                        else RemoveRecent(target);
                        return false;
                    default:
                        return false;
                }
            }
        }
    }
}
