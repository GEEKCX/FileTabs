using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Panel = System.Windows.Controls.Panel;

namespace FileTabs;

/// <summary>
/// 扩展菜单与动态工具栏：按已启用且固定的扩展重建工具栏按钮、窄窗口的溢出
/// 菜单，以及 Window 形态扩展的独立窗口（按 Id 复用一个实例）。
/// 不加载任何第三方 DLL：条目全部来自 ExtensionsRegistry 的内置注册。
/// </summary>
internal sealed class ExtensionToolbarCoordinator
{
    private const string TabMenuTag = "extension-tab-menu";
    private static readonly string[] TabMenuExtensions = ["folder-inventory", "folder-cleanup"];

    private readonly MainWindow _window;

    // 只读别名：扩展作用于焦点窗格的目录与选中项。
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;
    private string? FocusedFolderPath() => _window.FileCommandCoordinator.FocusedFolderPath();
    private static ExtensionSettings Settings => AppSettings.Current.Extensions;

    internal ExtensionToolbarCoordinator(MainWindow window)
    {
        _window = window;
        FastTransfer = new FastTransferController(window);
    }

    internal FastTransferController FastTransfer { get; }

    private readonly Dictionary<string, ExtensionHostWindow> _extensionWindows =
        new(StringComparer.Ordinal);
    private readonly List<Button> _extensionToolbarButtons = new();
    // 按实际所在的放置区排列；放不下的收进溢出菜单。
    private readonly List<(Button Button, string Zone)> _placedButtons = new();
    private readonly List<ExtensionFeature> _overflowFeatures = new();
    private ExtensionMenuBuilder? _menuBuilder;
    private DispatcherTimer? _contextTimer;

    internal void InitializeExtensionUi()
    {
        // 菜单内容等首次打开弹窗时再建，各个打开入口都会先调用 RefreshExtensionSwitchRows。
        FastTransfer.SetEnabled(AppSettings.Current.IsExtensionEnabled(FastTransferLogic.ExtensionId));
        RebuildExtensionToolbar();
        _window.SyncToolbarMenuState();
        // 菜单用 StaysOpen=False，点击外部（含 Win32 文件列表）由 WPF 自动收起。
        _window.Loaded += (_, _) =>
        {
            RebuildExtensionToolbar();
            _window.SyncToolbarMenuState();
        };
        var popup = _window.ExtensionSwitchPopup;
        popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            popup.IsOpen = false;
            _window.FileCommandCoordinator.FocusFocusedShellView();
        };
    }

    internal void ExtensionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window.ExtensionSwitchPopup.IsOpen)
        {
            _window.ExtensionSwitchPopup.IsOpen = false;
            return;
        }
        RefreshExtensionSwitchRows();
        _window.ExtensionSwitchPopup.IsOpen = true;
    }

    internal void RefreshExtensionSwitchRows()
    {
        _menuBuilder ??= new ExtensionMenuBuilder(
            open: feature => FromMenu(() => LaunchExtension(feature)),
            enable: feature =>
            {
                SetExtensionEnabled(feature, enabled: true);
                FocusMenuRow("ExtensionOpen_" + feature.Id);
            },
            pin: SetExtensionPinned,
            shortcut: ShortcutFor);
        var all = ExtensionsRegistry.Snapshot();
        _menuBuilder.Build(
            _window.ExtensionSwitchList,
            ExtensionSettingsLogic.VisibleFeatures(all, Settings),
            all.Where(feature => !AppSettings.Current.IsExtensionEnabled(feature.Id)).ToList(),
            Settings,
            editLayout: () => FromMenu(_window.ChromeLayout.EnterEditMode),
            manage: () => FromMenu(OpenExtensionSettings));
    }

    private void FromMenu(Action action)
    {
        _window.ExtensionSwitchPopup.IsOpen = false;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
    }

    private void FocusMenuRow(string automationId)
    {
        foreach (var grid in _window.ExtensionSwitchList.Children.OfType<Grid>())
        {
            if (grid.Children[0] is Button row
                && System.Windows.Automation.AutomationProperties.GetAutomationId(row) == automationId)
            {
                row.Focus();
                return;
            }
        }
    }

    private void OpenExtensionSettings() => _window.OpenSettings(showExtensions: true);

    /// <summary>扩展当前实际可用的按键提示；没有时为空串。</summary>
    internal string ShortcutFor(ExtensionFeature feature)
    {
        var bound = ShortcutDescriber.ActionForExtension(feature.Id) is { } action
            ? _window.ShortcutRouter.DescribeShortcut(action)
            : "";
        return bound.Length == 0 && feature.Id == "droppoint" ? "Shift+CapsLock" : bound;
    }

    private string TitleWithShortcut(ExtensionFeature feature)
        => ShortcutFor(feature) is { Length: > 0 } shortcut ? $"{feature.Title} ({shortcut})" : feature.Title;

    internal void SyncShortcutHints()
    {
        foreach (var button in _extensionToolbarButtons)
        {
            button.ToolTip = TitleWithShortcut((ExtensionFeature)button.Tag);
        }
        _window.FileCommandCoordinator.SyncRenameToolTip();
    }

    /// <summary>拨动开关：先落盘，再跑生命周期，最后刷新工具栏与菜单。</summary>
    private void SetExtensionEnabled(ExtensionFeature feature, bool enabled)
    {
        ExtensionSettingsLogic.SetEnabled(Settings, feature.Id, enabled);
        AppStorage.SaveSettings(AppSettings.Current);
        ApplyExtensionLifecycle(feature, enabled);
        AfterExtensionsChanged();
    }

    private void SetExtensionPinned(ExtensionFeature feature, bool pinned)
    {
        ExtensionSettingsLogic.SetPinned(Settings, feature.Id, pinned);
        AppStorage.SaveSettings(AppSettings.Current);
        RebuildExtensionToolbar();
    }

    private void AfterExtensionsChanged()
    {
        RebuildExtensionToolbar();
        if (_menuBuilder is not null) RefreshExtensionSwitchRows();
        _window.SyncToolbarMenuState();
        _window.FileCommandCoordinator.SyncSelectionButtons();
    }

    private void ApplyExtensionLifecycle(ExtensionFeature feature, bool enabled)
    {
        if (feature.Id == "droppoint")
        {
            var dropPoints = (System.Windows.Application.Current as App)?.DropPoints;
            if (enabled) dropPoints?.Start(_window);
            else dropPoints?.ApplySettings();
            return;
        }

        if (feature.Id == FastTransferLogic.ExtensionId) FastTransfer.SetEnabled(enabled);

        if (feature.Id == "quick-look" && !enabled)
        {
            _window.FileCommandCoordinator.CloseQuickLook();
        }

        if (!enabled && _extensionWindows.Remove(feature.Id, out var host))
        {
            host.CloseHost();
        }
        SyncExtensionButtonActiveStates();
    }

    /// <summary>
    /// 设置窗口点击「确定」后同步扩展开关：对状态有变化的扩展跑生命周期，
    /// 再重建工具栏并刷新菜单，避免设置页与工具栏两处状态不同步。
    /// </summary>
    internal void ApplyExtensionsFromSettings(IReadOnlyDictionary<string, bool> previousStates)
    {
        var changed = false;
        foreach (var feature in ExtensionsRegistry.Snapshot())
        {
            var enabled = AppSettings.Current.IsExtensionEnabled(feature.Id);
            var before = previousStates.TryGetValue(feature.Id, out var value) && value;
            if (enabled == before) continue;
            changed = true;
            ApplyExtensionLifecycle(feature, enabled);
        }
        if (!changed)
        {
            changed = !ExtensionSettingsLogic.PinnedFeatures(ExtensionsRegistry.Snapshot(), Settings)
                .Select(feature => feature.Id).SequenceEqual(EnabledExtensionIds);
        }
        if (changed) AfterExtensionsChanged();
    }

    /// <summary>仅开关/固定/排序变化时重建按钮；SizeChanged 只切 Visibility。</summary>
    private void RebuildExtensionToolbar()
    {
        var features = ExtensionSettingsLogic.PinnedFeatures(ExtensionsRegistry.Snapshot(), Settings);
        foreach (var button in _extensionToolbarButtons)
        {
            (button.Parent as Panel)?.Children.Remove(button);
        }
        _extensionToolbarButtons.Clear();

        var style = (Style)_window.FindResource("FileTabs.ExtensionCommandButton");
        foreach (var feature in features)
        {
            var button = new Button
            {
                Style = style,
                ToolTip = TitleWithShortcut(feature),
                Tag = feature,
                Content = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 },
                ContextMenu = BuildExtensionButtonContextMenu(feature),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, feature.Title);
            // 稳定的 AutomationId，便于 UI 自动化与辅助技术定位动态按钮。
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                button, "Extension_" + feature.Id);
            button.Click += ExtensionToolbarButton_Click;
            _extensionToolbarButtons.Add(button);
        }

        SyncExtensionButtonActiveStates();
        PlaceExtensionButtons();
    }

    internal IReadOnlyList<string> EnabledExtensionIds
        => _extensionToolbarButtons.Select(button => ((ExtensionFeature)button.Tag).Id).ToList();

    internal IReadOnlyList<(Button Button, string Zone)> PlacedButtons => _placedButtons;

    /// <summary>按自由布局把扩展图标放进各放置区。书签栏隐藏时，那里的图标临时回到默认区。</summary>
    internal void PlaceExtensionButtons()
    {
        var zones = ChromeLayoutLogic.Resolve(AppSettings.Current.Layout, EnabledExtensionIds);
        if (_window.BookmarkBar.Visibility != Visibility.Visible)
        {
            zones[ChromeLayoutLogic.DefaultZone].AddRange(zones[ChromeLayoutLogic.Bookmarks]);
            zones[ChromeLayoutLogic.Bookmarks].Clear();
        }

        var byId = _extensionToolbarButtons.ToDictionary(
            button => ((ExtensionFeature)button.Tag).Id, StringComparer.Ordinal);
        _placedButtons.Clear();
        foreach (var zone in ChromeLayoutLogic.AllZones)
        {
            foreach (var id in zones[zone])
            {
                var button = byId[id];
                _window.ChromeLayout.Place(button, zone);
                _placedButtons.Add((button, zone));
            }
        }
        UpdateExtensionToolbarLayout();
        _window.ChromeLayout.RefreshEditor();
    }

    /// <summary>同步工具栏扩展图标的打开态高亮（独立小窗 / QuickLook 预览窗）。</summary>
    internal void SyncExtensionButtonActiveStates()
    {
        var quickLookOpen = _window.FileCommandCoordinator.QuickLookWindow is { IsVisible: true };
        foreach (var button in _extensionToolbarButtons)
        {
            if (button.Tag is not ExtensionFeature feature) continue;
            var active = _extensionWindows.ContainsKey(feature.Id)
                         || (feature.Id == "quick-look" && quickLookOpen)
                         || (feature.Id == FastTransferLogic.ExtensionId && FastTransfer.IsBusy);
            ExtensionButtonProperties.SetIsActive(button, active);
        }
    }

    internal void UpdateExtensionToolbarLayout()
    {
        _overflowFeatures.Clear();
        if (_placedButtons.Count == 0)
        {
            _window.ApplyCommandBarLayout(0);
            _window.ExtensionToolbarSeparator.Visibility = Visibility.Collapsed;
            _window.ExtensionOverflowButton.Visibility = Visibility.Collapsed;
            _window.AddressRightExtensions.Margin = default;
            return;
        }

        var width = _window.CommandBarGrid.ActualWidth;
        var addressRoom = ChromeLayoutLogic.AddressCapacity(width);
        var bookmarkRoom = ChromeLayoutLogic.BookmarkCapacity(width);
        var toolbarCount = 0;
        var addressShown = 0;
        var bookmarkShown = 0;
        foreach (var (_, zone) in _placedButtons)
        {
            switch (ChromeLayoutLogic.BarOf(zone))
            {
                case ChromeLayoutLogic.AddressBar: addressShown++; break;
                case ChromeLayoutLogic.BookmarkBar: bookmarkShown++; break;
                default: toolbarCount++; break;
            }
        }
        var outsideOverflow = Math.Max(0, addressShown - addressRoom)
            + Math.Max(0, bookmarkShown - bookmarkRoom);

        // 其他栏放不下的图标也进工具栏的溢出菜单。
        var toolbarRoom = _window.ApplyCommandBarLayout(toolbarCount, outsideOverflow > 0).VisibleExtensions;

        var rightAddressShown = false;
        foreach (var (button, zone) in _placedButtons)
        {
            var show = ChromeLayoutLogic.BarOf(zone) switch
            {
                ChromeLayoutLogic.AddressBar => addressRoom-- > 0,
                ChromeLayoutLogic.BookmarkBar => bookmarkRoom-- > 0,
                _ => toolbarRoom-- > 0,
            };
            button.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) _overflowFeatures.Add((ExtensionFeature)button.Tag);
            else if (zone == ChromeLayoutLogic.AddressRight) rightAddressShown = true;
        }
        _window.AddressRightExtensions.Margin = new Thickness(0, 0, rightAddressShown ? 6 : 0, 0);

        var overflow = _overflowFeatures.Count > 0;
        _window.ExtensionOverflowButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        var defaultZoneUsed = overflow
            || _window.ExtensionToolbarPanel.Children.Cast<UIElement>()
                .Any(child => child.Visibility == Visibility.Visible);
        _window.ExtensionToolbarSeparator.Visibility =
            defaultZoneUsed ? Visibility.Visible : Visibility.Collapsed;
    }

    private ContextMenu BuildExtensionButtonContextMenu(ExtensionFeature feature)
    {
        var menu = new ContextMenu();
        var openItem = AddItem(menu, $"打开 {feature.Title}", () => LaunchExtension(feature));
        openItem.Icon = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 };
        menu.Opened += (_, _) => openItem.InputGestureText = ShortcutFor(feature);

        menu.Items.Add(new Separator());
        AddItem(menu, "自由布局", _window.ChromeLayout.EnterEditMode);
        AddItem(menu, "从工具栏取消固定", () =>
        {
            SetExtensionPinned(feature, pinned: false);
            _window.ShowStatusHint($"「{feature.Title}」仍可从扩展菜单打开", "撤销",
                () => SetExtensionPinned(feature, pinned: true));
        });
        AddItem(menu, "停用此扩展", () =>
        {
            SetExtensionEnabled(feature, enabled: false);
            _window.ShowStatusHint($"已停用「{feature.Title}」", "撤销",
                () => SetExtensionEnabled(feature, enabled: true));
        });
        menu.Items.Add(new Separator());
        AddItem(menu, "管理扩展…", OpenExtensionSettings);
        return menu;
    }

    private static MenuItem AddItem(ItemsControl menu, string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
        return item;
    }

    /// <summary>标签右键菜单里追加已启用的目录类扩展，作用于被右键的那个标签。</summary>
    internal void SyncTabMenu(ContextMenu menu, BrowserTab tab)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(item => Equals(item.Tag, TabMenuTag)).ToList())
        {
            menu.Items.Remove(old);
        }
        var folder = FileCommandCoordinator.FolderPathForMenu(tab);
        if (folder is null) return;
        var added = false;
        foreach (var id in TabMenuExtensions)
        {
            if (!AppSettings.Current.IsExtensionEnabled(id) || ExtensionsRegistry.Find(id) is not { } feature) continue;
            if (!added) menu.Items.Add(new Separator { Tag = TabMenuTag });
            added = true;
            var item = AddItem(menu, feature.Title,
                () => OpenExtensionWindow(feature, new ExtensionsContext { CurrentFolder = folder }));
            item.Tag = TabMenuTag;
            item.Icon = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 };
        }
    }

    private void ExtensionToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ExtensionFeature feature })
        {
            LaunchExtension(feature);
        }
    }

    internal void ExtensionOverflowButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = _window.ExtensionOverflowButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        foreach (var feature in _overflowFeatures)
        {
            // 溢出菜单项带上与工具栏一致的矢量图标，窄窗口下也能一眼认出功能。
            var item = AddItem(menu, feature.Title, () => LaunchExtension(feature));
            item.Icon = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 };
            item.InputGestureText = ShortcutFor(feature);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        AddItem(menu, "管理扩展…", OpenExtensionSettings);
        menu.IsOpen = true;
    }

    /// <summary>快捷键入口。扩展停用时说明原因，并给出启用操作。</summary>
    internal void LaunchFromShortcut(string id)
    {
        if (ExtensionsRegistry.Find(id) is not { } feature) return;
        if (AppSettings.Current.IsExtensionEnabled(id))
        {
            LaunchExtension(feature);
            return;
        }
        _window.ShowStatusHint($"「{feature.Title}」尚未启用", "启用并打开", () =>
        {
            SetExtensionEnabled(feature, enabled: true);
            LaunchExtension(feature);
        });
    }

    /// <summary>多选后点工具栏「重命名」：带着当前选中项打开批量重命名。</summary>
    internal void OpenBatchRenameForSelection()
    {
        if (ExtensionsRegistry.Find("batch-rename") is { } feature
            && AppSettings.Current.IsExtensionEnabled(feature.Id))
        {
            OpenExtensionWindow(feature, BuildExtensionsContext());
        }
    }

    /// <summary>统一调度：Window 走单实例宿主，DropPoint / QuickLook / NekoDrop 走专属入口。</summary>
    internal void LaunchExtension(ExtensionFeature feature)
    {
        if (!AppSettings.Current.IsExtensionEnabled(feature.Id)) return;

        switch (feature.Presentation)
        {
            case ExtensionPresentation.Window:
                OpenExtensionWindow(feature, null);
                break;
            case ExtensionPresentation.Custom when feature.Id == "droppoint":
                (System.Windows.Application.Current as App)?.DropPoints.ShowPadForMainWindow();
                break;
            case ExtensionPresentation.Custom when feature.Id == "quick-look":
                _window.FileCommandCoordinator.ShowQuickLookForFocusedSelection(showHint: true);
                break;
            case ExtensionPresentation.Custom when feature.Id == "nekodrop-send":
                LaunchNekoDrop();
                break;
            case ExtensionPresentation.Custom when feature.Id == FastTransferLogic.ExtensionId:
                FastTransfer.ShowMenu(
                    _extensionToolbarButtons.FirstOrDefault(button => ReferenceEquals(button.Tag, feature) && button.IsVisible)
                    ?? (FrameworkElement)_window.ExtensionsButton);
                break;
        }
    }

    /// <summary>
    /// 点击扩展直接启动原生 NekoDrop：有选中项时用 <c>--send</c> 交给它发送，
    /// 没有选中项时打开主界面；未安装时提供下载页入口。
    /// </summary>
    private void LaunchNekoDrop()
    {
        var result = NekoDropSender.Launch(BuildExtensionsContext().SelectedPaths);
        if (result.Success || result.ExecutablePath is not null)
        {
            _window.ShowStatusHint(result.Message);
            return;
        }

        _window.ShowStatusHint("未找到 NekoDrop，需要先安装", "打开下载页", () =>
        {
            if (!NekoDropSender.OpenReleasesPage(out var error))
            {
                _window.ShowStatusHint($"无法打开下载页面：{error}");
            }
        });
    }

    /// <param name="explicitContext">调用方明确指定的目标；已开着的窗口也会切过去。</param>
    private void OpenExtensionWindow(ExtensionFeature feature, ExtensionsContext? explicitContext)
    {
        if (_extensionWindows.TryGetValue(feature.Id, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            if (explicitContext is not null) existing.ApplyContext(explicitContext);
            existing.Activate();
            return;
        }

        var host = new ExtensionHostWindow(feature, explicitContext ?? BuildExtensionsContext())
        {
            Owner = _window,
        };
        host.Services = new ExtensionHostServices
        {
            Refresh = RefreshFolders,
            Reveal = Reveal,
            Preview = (path, owner) => _window.FileCommandCoordinator.PreviewForExtension(path, owner),
            ClosePreview = _window.FileCommandCoordinator.CloseExtensionPreview,
            Status = (message, label, action) =>
            {
                if (!_window.IsClosing) _window.ShowStatusHint(message, label, action);
            },
            LiveContext = () => BuildExtensionsContext(includeSelection: host.FollowsSelection),
            Persist = () =>
            {
                if (!_window.SkipDataSaveOnExit) AppStorage.SaveSettings(AppSettings.Current);
            },
        };
        host.PlaceBeside(_window);
        host.OpenPathRequested += (_, path) => _window.TabStripController.OpenPathInNewTab(path);
        host.Closed += (_, _) =>
        {
            _window.FileCommandCoordinator.CloseExtensionPreview(host);
            if (_extensionWindows.TryGetValue(feature.Id, out var tracked)
                && ReferenceEquals(tracked, host))
            {
                _extensionWindows.Remove(feature.Id);
            }
            if (_extensionWindows.Count == 0) _contextTimer?.Stop();
            SyncExtensionButtonActiveStates();
        };
        _extensionWindows[feature.Id] = host;
        host.Show();
        SyncExtensionButtonActiveStates();
    }

    /// <summary>主窗口导航或选中变化。没有打开的扩展窗口时立即返回。</summary>
    internal void NoteContextChanged()
    {
        if (_extensionWindows.Count == 0) return;
        if (_contextTimer is null)
        {
            _contextTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200),
            };
            _contextTimer.Tick += (_, _) =>
            {
                _contextTimer.Stop();
                if (_window.IsClosing || _extensionWindows.Count == 0) return;
                // 导航途中目录暂时为空，等完成后再比较。
                if (FocusedTab is { HasCompletedNavigation: false }) return;
                var live = BuildExtensionsContext(_extensionWindows.Values.Any(host => host.FollowsSelection));
                foreach (var host in _extensionWindows.Values) host.OfferContext(live);
            };
        }
        _contextTimer.Stop();
        _contextTimer.Start();
    }

    internal void RefreshFolders(IEnumerable<string> folders)
    {
        if (_window.IsClosing) return;
        var affected = ExtensionContextLogic.AffectedFolders(folders);
        if (affected.Count == 0) return;
        IEnumerable<BrowserTab> tabs = _window.TabStripController.Tabs;
        if (_window.DualPaneController.Secondary is { } secondary) tabs = tabs.Append(secondary);
        foreach (var tab in tabs.ToList())
        {
            if (tab.IsMaterialized && ExtensionContextLogic.IsAffected(affected, tab.CurrentPath))
            {
                MainWindow.RefreshTab(tab, tab.CurrentLocation);
            }
        }
    }

    /// <summary>在焦点窗格里定位项目，保留后退历史。</summary>
    internal async void Reveal(string path)
    {
        var item = path.TrimEnd('\\', '/');
        var folder = Path.GetDirectoryName(item);
        if (string.IsNullOrEmpty(folder) || _window.IsClosing) return;
        if (FocusedTab is not { IsMaterialized: true } tab)
        {
            _window.OpenPathInNewTab(folder, item);
            return;
        }
        try
        {
            if (!ExtensionContextLogic.SamePath(tab.CurrentPath, folder)) await tab.NavigateToAsync(folder);
            if (!_window.IsClosing) tab.QueueReveal(folder, item);
        }
        catch (Exception ex) when (ex is IOException or COMException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException)
        {
            if (!_window.IsClosing) _window.ShowStatusHint($"无法定位：{ex.Message}");
        }
    }

    /// <summary>
    /// 扩展的目标快照。Selection COM 读取可能因视图销毁
    /// 抛异常；此时把选中项当作空，目录仍可用。
    /// </summary>
    private ExtensionsContext BuildExtensionsContext(bool includeSelection = true)
    {
        var selectedPaths = new List<string>();
        // 双栏时扩展必须作用于获得焦点的窗格，而不是“当前激活标签”。
        if (includeSelection && FocusedTab?.Browser is { } browser)
        {
            try
            {
                selectedPaths.AddRange(ShellViewQuery.GetSelectedFileSystemPaths(browser));
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                AppStorage.Log($"Extensions selection snapshot failed: {ex.Message}");
            }
        }

        return new ExtensionsContext
        {
            CurrentFolder = FocusedFolderPath(),
            SelectedPaths = selectedPaths,
        };
    }
}
