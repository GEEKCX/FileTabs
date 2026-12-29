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
using static FileTabs.AddressSuggestionBuilder;

namespace FileTabs;

/// <summary>
/// 地址栏 / Omnibox 领域：面包屑展示与折叠、地址编辑态、路径补全，以及导航
/// 按钮（后退/前进/上一级/刷新）。补全的纯计算在
/// <see cref="AddressSuggestionBuilder"/>，导航历史在 NavigationHistory；
/// 这里只管编辑态、弹层与导航落地。
/// </summary>
internal sealed class AddressOmniboxController
{
    private readonly MainWindow _window;

    // 只读别名：激活标签与导航历史由各自领域持有，这里只读。
    private BrowserTab? _active => _window.TabStripController.Active;
    private ObservableCollection<BrowserTab> _tabs => _window.TabStripController.Tabs;
    private bool _isClosing => _window.IsClosing;
    private List<RecentLocation> _recentLocations => _window.NavigationHistory.RecentLocations;

    internal AddressOmniboxController(MainWindow window)
    {
        _window = window;
        _breadcrumbNavTimer.Tick += (_, _) => NavigatePendingBreadcrumb();
    }

    /// <summary>地址栏以外的新按下让等待中的面包屑导航失效（地址栏上保留）。</summary>
    internal void CancelPendingBreadcrumbUnless(bool keepPending)
    {
        if (_pendingBreadcrumbSegment is not null && !keepPending)
        {
            CancelBreadcrumbInteraction();
        }
    }

    private List<AddressSuggestion> _addressSuggestions = new();
    private CancellationTokenSource? _addressSuggestionsCts;
    private bool _addressSuggestionChosen;
    private bool _isAddressEditing;
    private readonly DispatcherTimer _breadcrumbNavTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private BreadcrumbSegment? _pendingBreadcrumbSegment;
    private BrowserTab? _pendingBreadcrumbTab;
    private BreadcrumbSegment? _lastBreadcrumbClickSegment;
    private DateTime _lastBreadcrumbClickAt;
    // 面包屑原始段列表（折叠不破坏它）；折叠计划缓存避免 resize 每 tick 重建。
    private List<BreadcrumbSegment> _breadcrumbSegments = new();
    private BreadcrumbCollapsePlan? _lastBreadcrumbPlan;
    private DateTime _addressEditEnteredAt;
    private bool _addressOpenedByBreadcrumbClick;
    private string _addressDisplayText = string.Empty;

    internal void SyncNavigationBar()
    {
        // A background navigation can finish while the address editor is open;
        // do not let that programmatic Text assignment re-open suggestions.
        CancelBreadcrumbInteraction();
        _isAddressEditing = false;
        var tab = _active;
        var log = tab?.Browser?.NavigationLog;
        var location = tab?.CurrentLocation;
        var parsing = tab?.CurrentPath ?? string.Empty;
        // Virtual shell folders (This PC, Network) have no file path; their
        // parsing name is a GUID. Show the friendly name instead, and keep the
        // GUID in Tag so Copy/Edit can still navigate to the real location.
        _window.AddressBox.Text = ShellDisplayName(parsing, location?.Name ?? tab?.Title);
        _addressDisplayText = _window.AddressBox.Text;
        _window.AddressBox.Tag = parsing;
        UpdateBreadcrumbs(parsing, location?.Name ?? tab?.Title);
        _window.BackButton.IsEnabled =
            tab?.Browser is not null &&
            (log?.CanNavigateBackward ?? false);
        _window.ForwardButton.IsEnabled =
            tab?.Browser is not null &&
            (log?.CanNavigateForward ?? false);
        _window.NewFolderButton.IsEnabled = _window.FileCommandCoordinator.CanModifyFocusedFolder();
        _window.FileCommandCoordinator.UpdatePasteButton();
        _window.FileCommandCoordinator.SyncSelectionButtons();
    }

    private void UpdateBreadcrumbs(string parsingPath, string? shellName = null)
    {
        var displayText = ShellDisplayName(parsingPath, shellName);
        // 路径变化即重置折叠状态：新路径一律按当前可用宽度重算显示项。
        _breadcrumbSegments = BuildBreadcrumbs(parsingPath, displayText, shellName);
        _lastBreadcrumbPlan = null;
        ApplyBreadcrumbDisplay();
        ShowBreadcrumb(shouldEdit: false);
    }

    // Friendly label for a shell location. Drive paths pass through unchanged;
    // virtual folders fall back to the known Chinese names, then to the shell
    // item's own display name.
    internal static string ShellDisplayName(string parsingPath, string? shellName)
    {
        if (string.IsNullOrEmpty(parsingPath)) return string.Empty;
        if (parsingPath.Length >= 2 && char.IsLetter(parsingPath[0]) && parsingPath[1] == ':')
            return parsingPath;
        if (ShellFallbackNames.TryGetValue(parsingPath, out var known)) return known;
        return string.IsNullOrWhiteSpace(shellName) ? parsingPath : shellName!;
    }

    // Shell GUIDs whose display name cannot be resolved through ShellObject.Name
    // reliably; show fixed Chinese labels so the breadcrumb never shows a raw GUID.
    internal static readonly Dictionary<string, string> ShellFallbackNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"] = "此电脑",
            ["::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"] = "网络",
            ["::{031E4825-7B94-4DC3-B131-E946B44C8DD5}"] = "库",
            ["::{645FF040-5081-101B-9F08-00AA002F954E}"] = "回收站",
        };

    private static List<BreadcrumbSegment> BuildBreadcrumbs(
        string parsingPath,
        string displayText,
        string? shellName = null)
    {
        var result = new List<BreadcrumbSegment>();
        if (string.IsNullOrEmpty(parsingPath))
        {
            return result;
        }

        // Shell locations like "::{20D04FE0-...}" (This PC) are not drivable
        // paths; resolve their display name once and show them as a single
        // breadcrumb segment.
        // "::{20D04FE0-...}" also has ':' at index 1, so check for a real
        // drive prefix instead of testing that single character.
        var isDrivePath = parsingPath.Length >= 2
                          && char.IsLetter(parsingPath[0])
                          && parsingPath[1] == ':';
        // UNC shares are filesystem paths too, but resolving their display
        // name through the shell hits the network; build the segments from
        // the path text instead.
        var isUncPath = parsingPath.StartsWith(@"\\", StringComparison.Ordinal);
        if (!isDrivePath && !isUncPath)
        {
            var label = "Shell 位置";
            if (ShellFallbackNames.TryGetValue(parsingPath, out var known))
            {
                label = known;
            }
            else if (!string.IsNullOrWhiteSpace(shellName))
            {
                label = shellName!;
            }
            else if (ResolveCachedShellName(parsingPath) is { Length: > 0 } resolvedName)
            {
                label = resolvedName;
            }
            result.Add(new BreadcrumbSegment(parsingPath, label, 0, displayText.Length));
            return result;
        }

        var segments = parsingPath.Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var accumulated = isUncPath ? @"\\" : string.Empty;
        var searchStart = isUncPath ? 2 : 0;
        foreach (var segment in segments)
        {
            if (isUncPath)
            {
                accumulated = accumulated.EndsWith(@"\", StringComparison.Ordinal)
                    ? accumulated + segment
                    : accumulated + Path.DirectorySeparatorChar + segment;
                var start = Math.Min(searchStart, displayText.Length);
                var length = Math.Min(segment.Length, displayText.Length - start);
                result.Add(new BreadcrumbSegment(accumulated, segment, start, length));
                searchStart = start + length + 1;
                continue;
            }

            accumulated = accumulated.Length == 0
                ? segment
                : accumulated + Path.DirectorySeparatorChar + segment;
            var label = segment;
            int textStart;
            int textLength;
            if (accumulated.Length == 2)
            {
                // Root like "C:" -> show as "C:\"
                label = segment + Path.DirectorySeparatorChar;
                textStart = 0;
                // "C:" (no trailing separator) is shorter than the "C:\" label.
                textLength = Math.Min(label.Length, displayText.Length);
                searchStart = textStart + textLength;
            }
            else
            {
                textStart = Math.Min(searchStart, displayText.Length);
                textLength = Math.Min(segment.Length, displayText.Length - textStart);
                searchStart = textStart + textLength + 1;
            }
            result.Add(new BreadcrumbSegment(accumulated, label, textStart, textLength));
        }
        return result;
    }

    // ---------- 面包屑折叠显示 ----------

    // 按当前可用宽度重建面包屑显示项：宽度充足全显示，不足时从中间折叠成
    // 「…」（盘符与当前文件夹保留）。折叠算法在 BreadcrumbCollapse.Plan，
    // 这里只负责用 FormattedText 实测宽度并喂给纯函数。
    internal void ApplyBreadcrumbDisplay()
    {
        var segments = _breadcrumbSegments;
        if (segments.Count == 0)
        {
            _window.BreadcrumbItems.ItemsSource = null;
            _lastBreadcrumbPlan = null;
            return;
        }
        // BreadcrumbBar 的 Padding 已给 AddressTail 预留 70px（AddressBox 的
        // Padding.Right=72 与其总宽一致），再留 4px 余量。
        var available = _window.BreadcrumbBar.ActualWidth
                        - _window.BreadcrumbBar.Padding.Left - _window.BreadcrumbBar.Padding.Right - 4;
        if (available <= 0 || segments.Count < 3)
        {
            _window.BreadcrumbItems.ItemsSource = BreadcrumbCollapse.BuildDisplayItems(
                segments, BreadcrumbCollapsePlan.None);
            _lastBreadcrumbPlan = BreadcrumbCollapsePlan.None;
            return;
        }

        // 每项渲染宽度 = 段间 › + Margin(6,0,6,0) + 标签 + 段 Border 左右 Padding。
        var chevronWidth = MeasureBreadcrumbTextWidth("›", 13) + 12;
        var widths = new double[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            widths[i] = MeasureBreadcrumbTextWidth(segments[i].Label) + chevronWidth + 6;
        }
        var ellipsisWidth = MeasureBreadcrumbTextWidth("…") + chevronWidth + 6;
        var plan = BreadcrumbCollapse.Plan(widths, available, ellipsisWidth);
        if (_lastBreadcrumbPlan is not null && plan == _lastBreadcrumbPlan)
        {
            return; // resize 中跨过阈值才重建，避免每个 tick 都重新生成容器
        }
        _lastBreadcrumbPlan = plan;
        _window.BreadcrumbItems.ItemsSource = BreadcrumbCollapse.BuildDisplayItems(segments, plan);
    }

    private double MeasureBreadcrumbTextWidth(string text, double? fontSize = null)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var typeface = new Typeface(
            _window.BreadcrumbItems.FontFamily,
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fontSize ?? _window.BreadcrumbItems.FontSize,
            System.Windows.Media.Brushes.Black, // 宽度测量与颜色无关，占位画刷即可
            VisualTreeHelper.GetDpi(_window).PixelsPerDip);
        return formatted.Width;
    }

    internal void ShowBreadcrumb(bool shouldEdit)
    {
        if (shouldEdit)
        {
            EnterAddressEdit();
        }
        else
        {
            ExitAddressEdit();
        }
    }

    private void EnterAddressEdit(
        BreadcrumbSegment? segment = null,
        bool showSuggestions = true,
        bool preserveAllOnDoubleClick = false)
    {
        CancelBreadcrumbInteraction();
        // Escaping an edit leaves its text behind in the hidden TextBox; a new
        // edit must start from the location actually displayed in the bar.
        if (!_isAddressEditing && _addressDisplayText.Length > 0)
        {
            _window.AddressBox.Text = _addressDisplayText;
        }
        _isAddressEditing = true;
        _addressEditEnteredAt = DateTime.UtcNow;
        _addressOpenedByBreadcrumbClick = preserveAllOnDoubleClick;
        _window.BreadcrumbBar.Visibility = Visibility.Collapsed;
        _window.AddressBox.Visibility = Visibility.Visible;

        // Focus and selection must wait for layout; doing it while the TextBox
        // is still becoming visible lets the click that opened it reset the
        // selection.
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_isAddressEditing || !_window.IsLoaded) return;
            _window.AddressBox.Focus();
            if (segment is { TextLength: > 0 })
            {
                var start = Math.Clamp(segment.TextStart, 0, _window.AddressBox.Text.Length);
                var length = Math.Clamp(segment.TextLength, 0, _window.AddressBox.Text.Length - start);
                _window.AddressBox.Select(start, length);
            }
            else
            {
                _window.AddressBox.SelectAll();
            }
            if (showSuggestions) QueueAddressSuggestions(immediate: true);
        }));
    }

    private void ExitAddressEdit()
    {
        var hadFocus = _window.AddressBox.IsKeyboardFocusWithin;
        CancelBreadcrumbInteraction();
        _isAddressEditing = false;
        _addressOpenedByBreadcrumbClick = false;
        _window.BreadcrumbBar.Visibility = Visibility.Visible;
        _window.AddressBox.Visibility = Visibility.Collapsed;
        CloseAddressSuggestions();
        // 折叠掉正持有键盘焦点的 TextBox 后，WPF 不会自动把焦点交给文件
        // 视图，方向键与文件快捷键会全部失效直到用户再点一下。
        if (hadFocus) _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void BreadcrumbBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Single-click anywhere in the breadcrumb's empty area switches to the
        // editable text box; segment clicks stop propagation themselves.
        EnterAddressEdit(showSuggestions: true, preserveAllOnDoubleClick: true);
        e.Handled = true;
    }

    internal void BreadcrumbPart_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BreadcrumbSegment segment }) return;

        var now = DateTime.UtcNow;
        var isDoubleClick = ReferenceEquals(segment, _lastBreadcrumbClickSegment)
                            && (now - _lastBreadcrumbClickAt).TotalMilliseconds <= 250;
        CancelBreadcrumbInteraction();

        if (isDoubleClick)
        {
            // The second click cancels the pending navigation and opens the
            // editor with only this path segment selected.
            EnterAddressEdit(segment, showSuggestions: false);
        }
        else
        {
            _lastBreadcrumbClickSegment = segment;
            _lastBreadcrumbClickAt = now;
            _pendingBreadcrumbSegment = segment;
            _pendingBreadcrumbTab = _active;
            _breadcrumbNavTimer.Start();
        }
        e.Handled = true;
    }

    private void NavigatePendingBreadcrumb()
    {
        _breadcrumbNavTimer.Stop();
        var segment = _pendingBreadcrumbSegment;
        var tab = _pendingBreadcrumbTab;
        _pendingBreadcrumbSegment = null;
        _pendingBreadcrumbTab = null;
        _lastBreadcrumbClickSegment = null;
        _lastBreadcrumbClickAt = default;

        if (segment is null || tab is null || !ReferenceEquals(tab, _active)) return;
        NavigateActive(segment.Path);
    }

    internal void CancelBreadcrumbInteraction()
    {
        _breadcrumbNavTimer.Stop();
        _pendingBreadcrumbSegment = null;
        _pendingBreadcrumbTab = null;
        _lastBreadcrumbClickSegment = null;
        _lastBreadcrumbClickAt = default;
    }

    // ---------- 面包屑「…」与段间 › 菜单 ----------

    // 「…」段：左键弹出被隐藏层级的菜单；右键由 ContextMenu 默认行为打开。
    internal void BreadcrumbEllipsis_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BreadcrumbEllipsis ellipsis } target)
        {
            return;
        }
        e.Handled = true;
        CancelBreadcrumbInteraction();
        if (ellipsis.HiddenSegments.Count == 0 || target.ContextMenu is not { } menu) return;
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // 「…」菜单项：跳到被隐藏的那一层。
    internal void HiddenBreadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not MenuItem { DataContext: BreadcrumbSegment segment }) return;
        e.Handled = true;
        CancelBreadcrumbInteraction();
        NavigateActive(segment.Path);
    }

    // 段间 ›：点击才枚举左侧段的同级文件夹（懒加载，绝不在 BuildBreadcrumbs
    // 里枚举）。枚举在 Task.Run 后台线程（架构规则），无权限/慢盘时菜单显示
    // 「无法读取」，异常不落到 UI。
    internal async void BreadcrumbChevron_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            e.Handled = true;
            return;
        }
        // 「…」段前的 › 同样吞掉事件，避免落到空白处的编辑态。
        if (target.DataContext is not BreadcrumbSegment segment)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        CancelBreadcrumbInteraction();
        var parent = BreadcrumbCollapse.SiblingMenuParent(segment.Path);
        if (parent is null) return; // 盘符段（首段）之前没有父层：› 保持装饰性

        SiblingFolderListing listing;
        try
        {
            listing = await Task.Run(() => BreadcrumbCollapse.EnumerateSiblingFolders(parent));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            listing = SiblingFolderListing.FailedListing;
        }
        // await 期间路径可能已变：段实例不再挂在面包屑上就丢弃结果。
        if (!ReferenceEquals(target.DataContext, segment) || !target.IsLoaded || _isClosing) return;
        OpenSiblingMenu(target, segment, listing);
    }

    private void OpenSiblingMenu(
        FrameworkElement target,
        BreadcrumbSegment segment,
        SiblingFolderListing listing)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontSize = 11, // 子项继承，正常项/加粗项/禁用提示项统一 11px
        };
        if (listing.Failed)
        {
            menu.Items.Add(new MenuItem { Header = "无法读取", IsEnabled = false });
        }
        else if (listing.Folders.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "（没有同级文件夹）", IsEnabled = false });
        }
        else
        {
            // 超大目录截断，菜单无界会把 UI 卡在布局上。
            const int MaxSiblingMenuItems = 200;
            var currentPath = segment.Path;
            var shown = 0;
            foreach (var folder in listing.Folders)
            {
                if (shown >= MaxSiblingMenuItems) break;
                shown++;
                var item = new MenuItem { Header = folder.Name, ToolTip = folder.Path, Tag = folder.Path };
                if (BreadcrumbCollapse.IsSameFolder(folder.Path, currentPath))
                {
                    item.FontWeight = FontWeights.Bold; // 当前段加粗标识
                }
                item.Click += SiblingFolderMenu_Click;
                menu.Items.Add(item);
            }
            if (listing.Folders.Count > shown)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = $"… 共 {listing.Folders.Count} 个文件夹",
                    IsEnabled = false,
                });
            }
        }
        menu.IsOpen = true;
    }

    private void SiblingFolderMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path }) return;
        e.Handled = true;
        CancelBreadcrumbInteraction();
        NavigateActive(path);
    }

    internal void AddressBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking the breadcrumb's empty area opens the editor with
        // everything selected; the second click lands in the TextBox and would
        // otherwise replace that selection with a single word.
        if (!_isAddressEditing || !_addressOpenedByBreadcrumbClick) return;
        if ((DateTime.UtcNow - _addressEditEnteredAt).TotalMilliseconds > 300) return;
        _window.AddressBox.SelectAll();
        e.Handled = true;
    }

    internal void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        // Prefer the raw parsing name so pasting still resolves virtual folders.
        var path = _window.AddressBox.Tag as string ?? _active?.CurrentPath;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            Clipboard.SetText(path);
            _window.CopyPathButton.ToolTip = $"已复制：{path}";
            // Same confirmation pattern as the toolbar: restore after a beat so
            // hovering later does not keep claiming a copy just happened.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _window.CopyPathButton.ToolTip = "复制当前路径";
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                _window,
                UserFacingErrors.CopyPathFailedBody() + (string.IsNullOrWhiteSpace(ex.Message) ? "" : "\n\n" + ex.Message),
                UserFacingErrors.CopyPathFailedTitle);
        }
        // 复制路径之后焦点停在地址栏尾部的小按钮上，不归还的话视图里的
        // Ctrl+C/X/V 要再点一次文件列表才恢复。
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void EditAddress_Click(object sender, RoutedEventArgs e) => ShowBreadcrumb(shouldEdit: true);

    internal async void NavigateActive(string path)
    {
        if (_active is not { } tab) return;
        CloseAddressSuggestions();
        _window.FileCommandCoordinator.ClearUnavailablePathHint();
        try
        {
            if (!tab.IsMaterialized)
            {
                tab.NavigateTo(path);
                _window.TabStripController.ShowTabLoadingOverlay(tab);
                _ = _window.Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => _window.TabStripController.EnsureTabMaterialized(tab)));
                return;
            }
            await tab.NavigateToAsync(path);
        }
        catch (Exception ex)
        {
            if (_isClosing) return;
            var action = FailureDialog.ShowNavigate(
                _window, path, ex.Message, offerThisPc: true);
            if (action == NavigateFailureAction.Retry) NavigateActive(path);
            else if (action == NavigateFailureAction.OpenThisPc) NavigateActive(BrowserTab.ThisPc);
        }
    }

    internal void Back_Click(object sender, RoutedEventArgs e)
    {
        _active?.NavigateHistory(NavigationLogDirection.Backward);
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void Forward_Click(object sender, RoutedEventArgs e)
    {
        _active?.NavigateHistory(NavigationLogDirection.Forward);
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.CurrentLocation?.Parent is { } parent)
        {
            CloseAddressSuggestions();
            _active.NavigateToObject(parent);
        }
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_active is { } tab)
        {
            MainWindow.RefreshTab(tab, tab.CurrentLocation);
        }
        // 工具栏刷新按钮点完后焦点在 WPF 按钮上，不归还的话视图里的
        // Ctrl+C/X/V 要再点一次文件列表才恢复。
        _window.FileCommandCoordinator.FocusActiveShellView();
    }

    internal void Go_Click(object sender, RoutedEventArgs e) => _ = NavigateAddressBoxAsync();

    private int _addressSubmitGeneration;

    // The box shows friendly names ("此电脑"), so map them back to the shell
    // GUID before navigating; real paths pass through untouched.
    private async Task NavigateAddressBoxAsync()
    {
        var typed = _window.AddressBox.Text.Trim();
        if (typed.Length == 0) return;

        var generation = ++_addressSubmitGeneration;
        // 已知 Shell 位置先按友好名解析："此电脑"这类文字不是路径，交给
            // 意图分类只会被当成搜索词。
            var shellTarget = ShellFallbackNames.FirstOrDefault(
                pair => string.Equals(pair.Value, typed, StringComparison.OrdinalIgnoreCase)).Key;
            if (shellTarget is not null)
            {
                NavigateActive(shellTarget);
                return;
            }

            var currentDirectory = _window.FileCommandCoordinator.FocusedFolderPath();
            var preview = OmniboxInputClassifier.Classify(typed, currentDirectory, pathExists: null);
            var exists = false;
            if (preview.Intent == OmniboxIntent.Search)
            {
                var expanded = typed.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(currentDirectory))
                {
                    try
                    {
                        var candidate = Path.GetFullPath(Path.Combine(currentDirectory, expanded));
                        exists = await BackgroundPathProbe.PathExistsAsync(candidate);
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException
                        or NotSupportedException or System.Security.SecurityException)
                    {
                        exists = false;
                    }
                }
            }

            if (generation != _addressSubmitGeneration) return;
            if (!string.Equals(_window.AddressBox.Text.Trim(), typed, StringComparison.Ordinal)) return;
            if (_active is null) return;

            var decision = OmniboxInputClassifier.Classify(
                typed,
                currentDirectory,
                path => exists && preview.Intent == OmniboxIntent.Search);
            switch (decision.Intent)
            {
                case OmniboxIntent.None:
                    return;
                case OmniboxIntent.Command:
                    CloseAddressSuggestions();
                    ShowBreadcrumb(shouldEdit: false);
                    _window.ShortcutRouter.OpenCommandPalette(decision.Argument);
                    return;
                case OmniboxIntent.Search:
                    CloseAddressSuggestions();
                    ShowBreadcrumb(shouldEdit: false);
                    _window.OmniboxSearchCoordinator.SearchFromOmnibox(decision.Argument);
                    return;
                default:
                    NavigateActive(decision.Argument);
                    return;
            }
    }

    internal void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (TryAcceptAddressSuggestion())
            {
                e.Handled = true;
                return;
            }
            _ = NavigateAddressBoxAsync();
            ShowBreadcrumb(shouldEdit: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseAddressSuggestions();
            ShowBreadcrumb(shouldEdit: false);
            e.Handled = true;
        }
    }

    internal void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // TextBox handles arrow keys before KeyDown reaches instance handlers.
        if (!_window.AddressSuggestPopup.IsOpen) return;
        if (e.Key == Key.Down)
        {
            MoveAddressSuggestionSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveAddressSuggestionSelection(-1);
            e.Handled = true;
        }
    }

    internal void AddressBox_LostKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        // StaysOpen is true so arrow keys do not dismiss the popup before
        // KeyDown runs. Close it explicitly unless focus moved into the list.
        if (e.NewFocus is DependencyObject focused
            && _window.AddressSuggestPopup.Child is UIElement popupContent
            && (ReferenceEquals(focused, popupContent) || popupContent.IsAncestorOf(focused)))
        {
            return;
        }
        CloseAddressSuggestions();
        // 失焦时退出编辑态，恢复面包屑（否则 › 只有导航/切标签才会回来）。
        ShowBreadcrumb(shouldEdit: false);
    }

    internal void AddressBox_TextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_isAddressEditing) return;
        _addressOpenedByBreadcrumbClick = false;
        // Editing invalidates a keyboard-selected item immediately; the
        // replacement list may not have arrived yet.
        _addressSuggestionChosen = false;
        _window.AddressSuggestList.SelectedIndex = -1;
        QueueAddressSuggestions();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> ShellNameCache =
        new(StringComparer.OrdinalIgnoreCase);

    internal static string? ResolveCachedShellName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (ShellFallbackNames.TryGetValue(path, out var known)) return known;
        return ShellNameCache.GetOrAdd(path, static p =>
        {
            try
            {
                using var shell = ShellObject.FromParsingName(p);
                return string.IsNullOrWhiteSpace(shell.Name) ? null : shell.Name;
            }
            catch (Exception)
            {
                return null;
            }
        });
    }

    private void QueueAddressSuggestions(bool immediate = false)
    {
        _addressSuggestionsCts?.Cancel();

        if (!AppSettings.Current.EnableAddressSuggestions)
        {
            // 关闭地址栏补全：不再扫描同级目录；若弹窗正开着也一并收起。
            CloseAddressSuggestions();
            return;
        }

        var cts = new CancellationTokenSource();
        _addressSuggestionsCts = cts;
        var query = _window.AddressBox.Text;
        var recentPaths = _recentLocations.Select(item => item.Path).ToList();
        var currentPath = _active?.CurrentPath;
        _ = RefreshAddressSuggestionsAsync(query, recentPaths, currentPath, cts, immediate);
    }

    private async Task RefreshAddressSuggestionsAsync(
        string query,
        IReadOnlyList<string> recentPaths,
        string? currentPath,
        CancellationTokenSource cts,
        bool immediate)
    {
        var token = cts.Token;
        try
        {
            // A short debounce keeps typing responsive while still making the
            // list update feel immediate. Directory enumeration runs off the UI
            // thread because network folders can block for seconds.
            if (!immediate) await Task.Delay(120, token);
            var suggestions = await Task.Run(
                () => BuildAddressSuggestions(query, recentPaths, currentPath, token),
                token);
            if (token.IsCancellationRequested
                || !_isAddressEditing
                || !string.Equals(_window.AddressBox.Text, query, StringComparison.Ordinal))
            {
                return;
            }
            ApplyAddressSuggestions(suggestions);
        }
        catch (OperationCanceledException)
        {
            // Superseded by the next keystroke or by closing the editor.
        }
        finally
        {
            if (ReferenceEquals(_addressSuggestionsCts, cts))
            {
                _addressSuggestionsCts = null;
            }
            cts.Dispose();
        }
    }

    private void ApplyAddressSuggestions(List<AddressSuggestion> suggestions)
    {
        _addressSuggestions = suggestions;
        _addressSuggestionChosen = false;
        _window.AddressSuggestList.SelectedIndex = -1;
        if (suggestions.Count == 0)
        {
            _window.AddressSuggestPopup.IsOpen = false;
            _window.AddressSuggestList.ItemsSource = null;
            return;
        }
        _window.AddressSuggestList.ItemsSource = suggestions;
        _window.AddressSuggestPopup.IsOpen = true;
    }

    /// <summary>设置页切换「地址栏自动补全」后立即收敛：关闭时收起已打开的补全弹窗。</summary>
    internal void ApplyAddressSuggestionSetting()
    {
        if (!AppSettings.Current.EnableAddressSuggestions) CloseAddressSuggestions();
    }

    private void CloseAddressSuggestions()
    {
        _addressSuggestionsCts?.Cancel();
        _addressSuggestionsCts = null;
        _window.AddressSuggestPopup.IsOpen = false;
        _window.AddressSuggestList.ItemsSource = null;
        _addressSuggestions = new List<AddressSuggestion>();
        _addressSuggestionChosen = false;
    }

    private void MoveAddressSuggestionSelection(int delta)
    {
        if (_addressSuggestions.Count == 0) return;

        var current = _window.AddressSuggestList.SelectedIndex;
        var next = current < 0
            ? (delta > 0 ? 0 : _addressSuggestions.Count - 1)
            : Math.Clamp(current + delta, 0, _addressSuggestions.Count - 1);
        _window.AddressSuggestList.SelectedIndex = next;
        _addressSuggestionChosen = true;
        _window.AddressSuggestList.ScrollIntoView(_window.AddressSuggestList.SelectedItem);
    }

    /// <summary>
    /// Enter in the address box: keep the typed navigation for as long as it
    /// does not exactly match a suggestion, because pressing Enter anywhere in
    /// the list would otherwise silently override hand-typed paths.
    /// </summary>
    private bool TryAcceptAddressSuggestion()
    {
        if (!_window.AddressSuggestPopup.IsOpen || !_addressSuggestionChosen) return false;
        return TryOpenAddressSuggestion(_window.AddressSuggestList.SelectedItem as AddressSuggestion);
    }

    internal void AddressSuggestList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (TryOpenAddressSuggestion(_window.AddressSuggestList.SelectedItem as AddressSuggestion)) e.Handled = true;
    }

    private bool TryOpenAddressSuggestion(AddressSuggestion? suggestion)
    {
        if (suggestion is null) return false;
        CloseAddressSuggestions();
        ShowBreadcrumb(shouldEdit: false);
        if (suggestion.IsFolder)
        {
            NavigateActive(suggestion.Path);
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo(suggestion.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(_window, ex.Message, "打开失败");
            }
        }
        return true;
    }
}

