using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.WindowsAPICodePack.Controls;
using Button = System.Windows.Controls.Button;

namespace FileTabs;

/// <summary>主窗口外框的纯外观逻辑：命令栏收纳、快捷键提示、视图图标和加载占位。</summary>
public partial class MainWindow
{
    public static readonly DependencyProperty IsTabCompactProperty = DependencyProperty.Register(
        nameof(IsTabCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    /// <summary>标签被压得很窄时，模板收紧间距。</summary>
    public bool IsTabCompact
    {
        get => (bool)GetValue(IsTabCompactProperty);
        set => SetValue(IsTabCompactProperty, value);
    }

    private CommandBarPlan? _commandBarPlan;
    private bool _viewIconSyncQueued;

    internal ChromeLayoutController ChromeLayout { get; private set; } = null!;

    private void EditLayout_Click(object sender, RoutedEventArgs e)
    {
        MenuButton.IsChecked = false;
        ExtensionSwitchPopup.IsOpen = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, ChromeLayout.EnterEditMode);
    }

    private void InitializeChrome()
    {
        ChromeLayout = new ChromeLayoutController(this);
        // 用命令栏自己的 SizeChanged，拿到的是这一轮布局后的宽度。
        CommandBarGrid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) ExtensionToolbarCoordinator.UpdateExtensionToolbarLayout();
        };
        SyncShortcutHints();
    }

    internal CommandBarPlan ApplyCommandBarLayout(int extensionCount, bool forceOverflow = false)
    {
        var plan = CommandBarLayout.Compute(
            CommandBarGrid.ActualWidth, SyncPaneButton.Visibility == Visibility.Visible,
            extensionCount, forceOverflow);
        if (_commandBarPlan == plan) return plan;
        _commandBarPlan = plan;

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        NewFolderLabel.Visibility = Show(plan.ShowLabels);
        ViewModeChevron.Visibility = Show(plan.ShowLabels);
        ToolsSeparator.Visibility = TerminalButton.Visibility = PropertiesButton.Visibility = Show(plan.ShowTools);
        UtilitySeparator.Visibility = RecentLocationsButton.Visibility = ExtensionsButton.Visibility =
            Show(plan.ShowUtilities);

        OverflowPropertiesMenuItem.Visibility = Show(!plan.ShowTools);
        OverflowRecentMenuItem.Visibility = OverflowExtensionsMenuItem.Visibility = Show(!plan.ShowUtilities);
        OverflowMenuSeparator.Visibility = Show(!plan.ShowTools || !plan.ShowUtilities);

        // 按钮被收起后，弹窗改挂在「更多」下面。
        RecentLocationsPopup.PlacementTarget = plan.ShowUtilities ? RecentLocationsButton : ToolbarMenuButton;
        ExtensionSwitchPopup.PlacementTarget = plan.ShowUtilities ? ExtensionsButton : ToolbarMenuButton;
        ExtensionSwitchPopup.HorizontalOffset = plan.ShowUtilities ? -258 : -290;
        return plan;
    }

    private void SyncOverflowMenuState()
        => OverflowPropertiesMenuItem.IsEnabled = PropertiesButton.IsEnabled;

    /// <summary>从「更多」菜单打开弹窗时等菜单收起，否则弹窗会被一起关掉。</summary>
    private void OpenFromMenuOrButton(object sender, Action open)
    {
        if (sender is System.Windows.Controls.MenuItem)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, open);
        else
            open();
    }

    private void RecentLocationsButton_Click(object sender, RoutedEventArgs e)
        => OpenFromMenuOrButton(sender, () => NavigationHistory.RecentLocationsButton_Click(sender, e));

    private void ExtensionsButton_Click(object sender, RoutedEventArgs e)
        => OpenFromMenuOrButton(sender, () => ExtensionToolbarCoordinator.ExtensionsButton_Click(sender, e));

    private void BreadcrumbRoot_Click(object sender, RoutedEventArgs e)
        => AddressOmniboxController.BreadcrumbRoot_Click(sender, e);

    private void SearchClear_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.ClearSearchBox();

    internal void SyncShortcutHints()
    {
        var search = ShortcutRouter.DescribeShortcut(ShortcutAction.Search);
        SearchShortcutText.Text = search;
        ApplySearchBoxWidth();

        var palette = ShortcutRouter.DescribeShortcut(ShortcutAction.CommandPalette);
        StatusPaletteShortcut.Text = palette;
        StatusPaletteHint.Visibility = palette.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        SetShortcutToolTip(NewTabButton, "新建标签页", ShortcutAction.NewTab);
        SetShortcutToolTip(SearchToggleButton, "搜索", ShortcutAction.Search);
        SetShortcutToolTip(RecentLocationsButton, "最近访问", ShortcutAction.History);
        SetShortcutToolTip(BackButton, "后退", ShortcutAction.Back);
        SetShortcutToolTip(ForwardButton, "前进", ShortcutAction.Forward);
    }

    private void SetShortcutToolTip(Button button, string title, ShortcutAction action)
    {
        var shortcut = ShortcutRouter.DescribeShortcut(action);
        button.ToolTip = shortcut.Length > 0 ? $"{title} ({shortcut})" : title;
    }

    internal void ApplySearchBoxWidth()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var compact = width < 760;
        SearchPanel.Width = compact ? 168 : 240;
        SearchShortcutHint.Visibility = !compact && SearchShortcutText.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>视图按钮的图标跟随焦点窗格。合并到空闲时读一次，不拖慢切换标签。</summary>
    internal void SyncViewModeIcon()
    {
        if (_viewIconSyncQueued) return;
        _viewIconSyncQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _viewIconSyncQueued = false;
            if (IsClosing) return;
            try
            {
                if (DualPaneController.FocusedTab?.Browser is { IsHandleCreated: true } browser)
                    SetViewModeIcon(browser.ContentOptions.ViewMode);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // 视图正在切换，保留上一次的图标。
            }
        });
    }

    private void SetViewModeIcon(ExplorerBrowserViewMode mode)
        => ViewModeIcon.Kind = mode is ExplorerBrowserViewMode.Icon
            or ExplorerBrowserViewMode.SmallIcon
            or ExplorerBrowserViewMode.Thumbnail
            or ExplorerBrowserViewMode.ThumbStrip
            or ExplorerBrowserViewMode.Tile
            ? LucideIconKind.LayoutGrid
            : LucideIconKind.List;

    internal void ShowTabLoading(string status)
    {
        TabLoadingStatus.Text = status;
        TabLoadingSkeleton.Visibility = Visibility.Visible;
        TabErrorPanel.Visibility = Visibility.Collapsed;
    }

    internal void ShowTabError(string title, string hint)
    {
        TabLoadingTitle.Text = title;
        TabLoadingHint.Text = hint;
        TabLoadingSkeleton.Visibility = Visibility.Collapsed;
        TabErrorPanel.Visibility = Visibility.Visible;
    }
}
