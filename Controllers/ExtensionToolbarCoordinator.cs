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
/// 扩展开关中心与动态工具栏：按启用的扩展重建工具栏按钮、窄窗口的溢出
/// 菜单、开关弹层，以及 Window 形态扩展的独立小窗（按 Id 复用一个实例）。
/// 不加载任何第三方 DLL：条目全部来自 ExtensionsRegistry 的内置注册。
/// </summary>
internal sealed class ExtensionToolbarCoordinator
{
    private readonly MainWindow _window;

    // 只读别名：扩展作用于焦点窗格的目录与选中项。
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;
    private string? FocusedFolderPath() => _window.FileCommandCoordinator.FocusedFolderPath();

    internal ExtensionToolbarCoordinator(MainWindow window) => _window = window;

    // ---------- 扩展开关中心 / 动态工具栏 ----------

    private readonly Dictionary<string, ExtensionHostWindow> _extensionWindows =
        new(StringComparer.Ordinal);
    private readonly List<Button> _extensionToolbarButtons = new();
    // 按实际所在的放置区排列；放不下的收进溢出菜单。
    private readonly List<(Button Button, string Zone)> _placedButtons = new();
    private readonly List<ExtensionFeature> _overflowFeatures = new();
    private bool _isSyncingExtensionRows;

    internal void InitializeExtensionUi()
    {
        // 开关列表等首次打开弹窗时再建，各个打开入口都会先调用 RefreshExtensionSwitchRows。
        RebuildExtensionToolbar();
        _window.SyncToolbarMenuState();
        // 开关中心用 StaysOpen=False，点击外部（含 Win32 文件列表）由 WPF 自动收起。
        _window.Loaded += (_, _) =>
        {
            RebuildExtensionToolbar();
            _window.SyncToolbarMenuState();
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
        _isSyncingExtensionRows = true;
        try
        {
            var features = ExtensionsRegistry.Snapshot();
            _window.ExtensionSwitchList.ItemsSource = features
                .Select(feature => new ExtensionSwitchRow(
                    feature, AppSettings.Current.IsExtensionEnabled(feature.Id)))
                .ToList();
            _window.ExtensionEnabledCountText.Text =
                $"已启用 {ExtensionSettingsLogic.EnabledCount(AppSettings.Current.Extensions)} / {features.Count}";
        }
        finally
        {
            _isSyncingExtensionRows = false;
        }
    }

    internal void ExtensionToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingExtensionRows) return;
        if (sender is not Wpf.Ui.Controls.ToggleSwitch toggle
            || toggle.DataContext is not ExtensionSwitchRow row)
        {
            return;
        }
        SetExtensionEnabled(row.Feature, toggle.IsChecked == true);
    }

    internal void ExtensionOpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ExtensionSwitchRow row }) return;
        _window.ExtensionSwitchPopup.IsOpen = false;
        LaunchExtension(row.Feature);
    }

    /// <summary>拨动开关：先落盘，再跑生命周期，最后刷新工具栏与计数。</summary>
    private void SetExtensionEnabled(ExtensionFeature feature, bool enabled)
    {
        ExtensionSettingsLogic.SetEnabled(
            AppSettings.Current.Extensions, feature.Id, enabled);
        AppStorage.SaveSettings(AppSettings.Current);
        ApplyExtensionLifecycle(feature, enabled);
        RebuildExtensionToolbar();
        RefreshExtensionSwitchRows();
        _window.SyncToolbarMenuState();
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

        if (feature.Id == "quick-look" && !enabled)
        {
            _window.FileCommandCoordinator.CloseQuickLook();
        }

        if (!enabled && _extensionWindows.Remove(feature.Id, out var host))
        {
            host.Close();
        }
        SyncExtensionButtonActiveStates();
    }

    /// <summary>
    /// 设置窗口点击「确定」后同步扩展开关：对状态有变化的扩展跑生命周期，
    /// 再重建工具栏并刷新开关中心，避免设置页与工具栏两处状态不同步。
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
        if (!changed) return;
        RebuildExtensionToolbar();
        if (_window.ExtensionSwitchList.ItemsSource is not null) RefreshExtensionSwitchRows();
        _window.SyncToolbarMenuState();
    }

    /// <summary>仅开关/排序变化时重建按钮；SizeChanged 只切 Visibility。</summary>
    private void RebuildExtensionToolbar()
    {
        var features = ExtensionSettingsLogic.VisibleFeatures(
            ExtensionsRegistry.Snapshot(), AppSettings.Current.Extensions);
        foreach (var button in _extensionToolbarButtons)
        {
            (button.Parent as System.Windows.Controls.Panel)?.Children.Remove(button);
        }
        _extensionToolbarButtons.Clear();

        var style = (Style)_window.FindResource("FileTabs.ExtensionCommandButton");
        foreach (var feature in features)
        {
            var button = new Button
            {
                Style = style,
                ToolTip = feature.Title,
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

    private ContextMenu BuildExtensionButtonContextMenu(ExtensionFeature feature)
    {
        var menu = new ContextMenu();

        var openItem = new MenuItem
        {
            Header = $"打开 {feature.Title}",
            Icon = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 },
        };
        openItem.Click += (_, _) => LaunchExtension(feature);
        menu.Items.Add(openItem);

        menu.Items.Add(new System.Windows.Controls.Separator());

        var layoutItem = new MenuItem { Header = "自由布局" };
        layoutItem.Click += (_, _) => _window.ChromeLayout.EnterEditMode();
        menu.Items.Add(layoutItem);

        var removeItem = new MenuItem { Header = "关闭并从工具栏移除" };
        removeItem.Click += (_, _) => SetExtensionEnabled(feature, enabled: false);
        menu.Items.Add(removeItem);

        var manageItem = new MenuItem { Header = "扩展管理…" };
        manageItem.Click += (_, _) =>
        {
            RefreshExtensionSwitchRows();
            _window.ExtensionSwitchPopup.IsOpen = true;
        };
        menu.Items.Add(manageItem);

        return menu;
    }

    /// <summary>同步工具栏扩展图标的打开态高亮（独立小窗 / QuickLook 预览窗）。</summary>
    internal void SyncExtensionButtonActiveStates()
    {
        var quickLookOpen = _window.FileCommandCoordinator.QuickLookWindow is { IsVisible: true };
        foreach (var button in _extensionToolbarButtons)
        {
            if (button.Tag is not ExtensionFeature feature) continue;
            var active = _extensionWindows.ContainsKey(feature.Id)
                         || (feature.Id == "quick-look" && quickLookOpen);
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
            var item = new MenuItem
            {
                Header = feature.Title,
                Tag = feature,
                Icon = new LucideIcon { Kind = feature.Icon, Width = 16, Height = 16 },
            };
            item.Click += (_, _) =>
            {
                if (item.Tag is ExtensionFeature target) LaunchExtension(target);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new System.Windows.Controls.Separator());
        var manage = new MenuItem { Header = "管理扩展…" };
        manage.Click += (_, _) =>
        {
            RefreshExtensionSwitchRows();
            _window.ExtensionSwitchPopup.IsOpen = true;
        };
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    /// <summary>统一调度：Window 走单实例宿主，DropPoint / QuickLook / NekoDrop 走专属入口。</summary>
    internal void LaunchExtension(ExtensionFeature feature)
    {
        if (!AppSettings.Current.IsExtensionEnabled(feature.Id)) return;

        switch (feature.Presentation)
        {
            case ExtensionPresentation.Window:
                OpenExtensionWindow(feature);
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

        var answer = MessageBox.Show(
            _window,
            "未找到 NekoDrop，请先安装后再使用。\n是否打开 NekoDrop 下载页面？",
            "NekoDrop 互传",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes) return;
        if (!NekoDropSender.OpenReleasesPage(out var error))
        {
            _window.ShowStatusHint($"无法打开下载页面：{error}");
        }
    }

    private void OpenExtensionWindow(ExtensionFeature feature)
    {
        if (_extensionWindows.TryGetValue(feature.Id, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            return;
        }

        var host = new ExtensionHostWindow(feature, BuildExtensionsContext())
        {
            Owner = _window,
        };
        host.OpenPathRequested += (_, path) => _window.TabStripController.OpenPathInNewTab(path);
        host.RefreshRequested += (_, _) =>
        {
            if (FocusedTab is { } tab) MainWindow.RefreshTab(tab, tab.CurrentLocation);
        };
        host.Closed += (_, _) =>
        {
            if (_extensionWindows.TryGetValue(feature.Id, out var tracked)
                && ReferenceEquals(tracked, host))
            {
                _extensionWindows.Remove(feature.Id);
            }
            SyncExtensionButtonActiveStates();
        };
        _extensionWindows[feature.Id] = host;
        host.Show();
        SyncExtensionButtonActiveStates();
    }

    /// <summary>
    /// 扩展中心打开时的一次性快照。Selection COM 读取可能因视图销毁
    /// 抛异常；此时把选中项当作空，目录仍可用。
    /// </summary>
    private ExtensionsContext BuildExtensionsContext()
    {
        var selectedPaths = new List<string>();
        // 双栏时扩展必须作用于获得焦点的窗格，而不是“当前激活标签”。
        if (FocusedTab?.Browser is { } browser)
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

