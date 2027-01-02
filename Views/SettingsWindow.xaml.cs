using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define MessageBox/Application; WPF wins here.
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using Screen = System.Windows.Forms.Screen;
using Clipboard = System.Windows.Clipboard;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace FileTabs;

/// <summary>
/// Minimal settings dialog. Mutates AppSettings.Current in place and persists;
/// Cancel simply closes without touching anything.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>
    /// 打开设置时的自启状态。只有用户真的改动了这个复选框才写注册表；
    /// 否则“旧值（无参数）显示为已勾选 → 直接保存”会把它悄悄改写成
    /// --silent，等于用户没要求就改了自启行为。
    /// </summary>
    private readonly bool _startWithWindowsOnOpen;
    private readonly bool _redirectFoldersOnOpen;
    private readonly Dictionary<ShortcutAction, ShortcutBinding> _shortcuts;
    private readonly Dictionary<ShortcutAction, ShortcutBinding> _shortcutsOnOpen;
    private readonly List<ShortcutRow> _shortcutRows = new();
    private readonly List<SettingsExtensionRow> _extensionRows = new();
    private readonly Dictionary<string, bool> _extensionsOnOpen = new(StringComparer.Ordinal);
    private ShortcutRow? _capturingRow;
    private bool _saved;
    private bool _suppressPerformanceSettings;

    public SettingsWindow()
    {
        InitializeComponent();
        InitializeExtensionRows();
        _shortcuts = AppSettings.Current.GetShortcutBindings();
        _shortcutsOnOpen = _shortcuts.ToDictionary(
            pair => pair.Key, pair => pair.Value.Clone());
        RefreshShortcutRows();
        Loaded += async (_, _) =>
        {
            FitToWorkArea();
            ApplySettingsPopupEffects();
            await RefreshExternalToolsAsync();
        };
        Closing += SettingsWindow_Closing;
        ThemeCombo.SelectedIndex = AppSettings.Current.Theme switch
        {
            nameof(AppTheme.Light) => 0,
            nameof(AppTheme.Dark) => 1,
            _ => 2,
        };
        NewTabPathBox.Text = AppSettings.Current.NewTabPath;
        _startWithWindowsOnOpen = StartupRegistration.IsEnabled();
        StartWithWindowsCheckBox.IsChecked = _startWithWindowsOnOpen;
        RestoreLastSessionCheckBox.IsChecked = AppSettings.Current.RestoreLastSession;
        CloseToTrayCheckBox.IsChecked = AppSettings.Current.CloseToTray;
        ShowPreviewPaneCheckBox.IsChecked = AppSettings.Current.ShowPreviewPane;
        ShowDetailsPaneCheckBox.IsChecked = AppSettings.Current.ShowDetailsPane;
        ShowBookmarkBarCheckBox.IsChecked = AppSettings.Current.ShowBookmarkBar;
        ShowNativeSidebarCheckBox.IsChecked = AppSettings.Current.ShowNativeSidebar;
        HideBookmarkBarInDualPaneCheckBox.IsChecked = AppSettings.Current.HideBookmarkBarInDualPane;
        FavoritesMenuCombo.SelectedIndex = (int)SavedDoubleClickAction();
        ShowNativeCommandBarCheckBox.IsChecked = AppSettings.Current.ShowNativeCommandBar;
        SearchSortByNameCheckBox.IsChecked = AppSettings.Current.SearchSortByName;
        FastRecycleEnabledCheckBox.IsChecked = AppSettings.Current.FastRecycleEnabled;
        LoadPerformanceSettings();
        CaptureExplorerCheckBox.IsChecked = AppSettings.Current.CaptureExplorer;
        _redirectFoldersOnOpen = NativeRedirect.IsInstalled();
        RedirectFoldersCheckBox.IsChecked = _redirectFoldersOnOpen;
        EnableMcpServerCheckBox.IsChecked = AppSettings.Current.EnableMcpServer;
        TerminalCombo.SelectedItem = TerminalCombo.Items
            .OfType<System.Windows.Controls.ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(
                item.Tag as string,
                AppSettings.Current.Terminal,
                StringComparison.OrdinalIgnoreCase));
        if (TerminalCombo.SelectedIndex < 0)
        {
            TerminalCombo.SelectedIndex = 0;
        }
        AboutVersionText.Text = "v" + (Assembly.GetExecutingAssembly()
            .GetName().Version is { } version
            ? version.ToString(3)
            : "?");
        DataDirectoryText.Text = AppStorage.DataDirectory;
        LoadUpdateSection();
    }

    /// <summary>
    /// 左导航切换分类：各面板的显示由 XAML 绑定 RadioButton.IsChecked 控制，
    /// 这里只负责把共享的 ScrollViewer 滚回顶部（分类内容各自一屏）。
    /// </summary>
    private void Nav_Checked(object sender, RoutedEventArgs e)
        => ContentScroll?.ScrollToTop();

    // ---------- 扩展开关 ----------

    private void InitializeExtensionRows()
    {
        foreach (var feature in ExtensionsRegistry.Snapshot())
        {
            var enabled = AppSettings.Current.IsExtensionEnabled(feature.Id);
            _extensionsOnOpen[feature.Id] = enabled;
            _extensionRows.Add(new SettingsExtensionRow(feature, enabled)
            {
                IsPinned = ExtensionSettingsLogic.IsPinned(AppSettings.Current.Extensions, feature.Id),
            });
        }
        ExtensionList.ItemsSource = _extensionRows;
    }

    // ---------- 外部工具状态 ----------

    /// <summary>
    /// Everything 的 IPC 查询和注册表探测都可能轻微阻塞，放到后台线程做；
    /// 结果回来前两行显示「正在检测…」，不拦设置窗口打开。
    /// </summary>
    private async Task RefreshExternalToolsAsync()
    {
        var (everything, nekoDrop) = await Task.Run(() =>
        (
            ExternalTools.DetectEverything(),
            NekoDropSender.FindExecutable()
        ));
        ApplyExternalToolStatus(EverythingToolStatusText, EverythingDownloadButton,
            ExternalTools.GetEverythingStatus(everything));
        ApplyExternalToolStatus(NekoDropToolStatusText, NekoDropDownloadButton,
            ExternalTools.GetNekoDropStatus(nekoDrop));
    }

    private static void ApplyExternalToolStatus(
        System.Windows.Controls.TextBlock statusText,
        System.Windows.Controls.Button downloadButton,
        ExternalTools.ToolStatus status)
    {
        statusText.Text = status.Hint;
        downloadButton.Visibility = status.ShowDownload ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenEverythingDownload_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(ExternalTools.EverythingDownloadUrl);

    private void OpenNekoDropDownload_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(NekoDropSender.ReleasesUrl);

    // ---------- AI 与 MCP 集成 ----------

    private void CopyMcpConfig_Click(object sender, RoutedEventArgs e)
    {
        var exePath = Environment.ProcessPath ?? "FileTabs.exe";
        try
        {
            Clipboard.SetText(McpStdioServer.BuildClientConfigJson(exePath));
            McpConfigStatusText.Text = "已复制 MCP 配置到剪贴板，粘贴到客户端配置的 mcpServers 中即可。";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
            or InvalidOperationException)
        {
            AppStorage.Log($"Copy MCP config failed: {ex.Message}");
            McpConfigStatusText.Text = "复制失败，请重试或手动写入配置。";
        }
    }

    // ---------- 未保存更改 ----------

    private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // IsCancel 的「取消」会先把 DialogResult 置 false 再关窗；用户已经明确
        // 表达放弃，这里不能再弹一次确认（默认按钮还是「否」，等于拦下取消）。
        if (_saved || DialogResult == false || !HasUnsavedChanges()) return;
        // 主窗口正在退出（应用关闭/重启）时不再拦一道确认框。
        if (Owner is MainWindow { IsClosing: true }) return;
        if (Application.Current?.Dispatcher.HasShutdownStarted == true) return;
        var answer = MessageBox.Show(this,
            "有尚未保存的更改，确定放弃这些更改吗？",
            "FileTabs 设置", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    private bool HasUnsavedChanges()
    {
        if (!string.Equals(NewTabPathBox.Text.Trim(), AppSettings.Current.NewTabPath.Trim(),
                StringComparison.Ordinal))
        {
            return true;
        }
        if (SelectedTheme().ToString() != AppSettings.Current.Theme) return true;
        if ((ShowPreviewPaneCheckBox.IsChecked == true) != AppSettings.Current.ShowPreviewPane) return true;
        if ((ShowDetailsPaneCheckBox.IsChecked == true) != AppSettings.Current.ShowDetailsPane) return true;
        if ((ShowBookmarkBarCheckBox.IsChecked == true) != AppSettings.Current.ShowBookmarkBar) return true;
        if ((ShowNativeSidebarCheckBox.IsChecked == true) != AppSettings.Current.ShowNativeSidebar) return true;
        if ((ShowNativeCommandBarCheckBox.IsChecked == true) != AppSettings.Current.ShowNativeCommandBar) return true;
        if ((HideBookmarkBarInDualPaneCheckBox.IsChecked == true) != AppSettings.Current.HideBookmarkBarInDualPane) return true;
        if (SelectedDoubleClickAction() != SavedDoubleClickAction()) return true;
        if ((StartWithWindowsCheckBox.IsChecked == true) != _startWithWindowsOnOpen) return true;
        if ((RestoreLastSessionCheckBox.IsChecked == true) != AppSettings.Current.RestoreLastSession) return true;
        if ((CloseToTrayCheckBox.IsChecked == true) != AppSettings.Current.CloseToTray) return true;
        if ((CaptureExplorerCheckBox.IsChecked == true) != AppSettings.Current.CaptureExplorer) return true;
        if ((RedirectFoldersCheckBox.IsChecked == true) != _redirectFoldersOnOpen) return true;
        if ((EnableMcpServerCheckBox.IsChecked == true) != AppSettings.Current.EnableMcpServer) return true;
        if (!string.Equals(SelectedTerminal(), AppSettings.Current.Terminal,
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if ((SearchSortByNameCheckBox.IsChecked == true) != AppSettings.Current.SearchSortByName) return true;
        if ((FastRecycleEnabledCheckBox.IsChecked == true) != AppSettings.Current.FastRecycleEnabled) return true;
        if ((AutoCheckUpdatesCheckBox.IsChecked == true) != AppSettings.Current.AutoCheckUpdates) return true;
        if (HasPerformanceUnsavedChanges()) return true;
        foreach (var row in _extensionRows)
        {
            if (row.IsEnabled != _extensionsOnOpen[row.Feature.Id]) return true;
        }
        foreach (var (action, initial) in _shortcutsOnOpen)
        {
            var current = _shortcuts[action];
            if (current.Modifiers != initial.Modifiers
                || !string.Equals(current.Key, initial.Key, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private AppTheme SelectedTheme() => ThemeCombo.SelectedIndex switch
    {
        0 => AppTheme.Light,
        1 => AppTheme.Dark,
        _ => AppTheme.FollowSystem,
    };

    private static BlankDoubleClickAction SavedDoubleClickAction()
        => FavoriteMenuLogic.ResolveDoubleClick(
            AppSettings.Current.EnableFavoritesMenu, AppSettings.Current.BlankDoubleClickGoesUp);

    private BlankDoubleClickAction SelectedDoubleClickAction()
        => Enum.TryParse<BlankDoubleClickAction>(
            (FavoritesMenuCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string, out var action)
            ? action
            : BlankDoubleClickAction.ShowPanel;

    private string SelectedTerminal()
        => (TerminalCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string
           ?? nameof(TerminalKind.WindowsTerminal);

    // ---------- 低端电脑 / 性能 ----------

    private void LoadPerformanceSettings() => BindPerformanceControls(AppSettings.Current);

    /// <summary>
    /// 把一份设置值回填到性能分组（以及「外观」页里被预设联动的三个开关）。
    /// 总开关切换时也用同一方法把新 AppSettings 的预设/默认值套到控件上，
    /// 保证界面上的预设值与 PerformanceSettingsLogic 永远同源。
    /// </summary>
    private void BindPerformanceControls(AppSettings values)
    {
        _suppressPerformanceSettings = true;
        try
        {
            LowEndModeCheckBox.IsChecked = PerformanceSettingsLogic.IsLowEndProfile(values);
            ShowDetailsPaneCheckBox.IsChecked = values.ShowDetailsPane;
            ShowNativeSidebarCheckBox.IsChecked = values.ShowNativeSidebar;
            ShowBookmarkBarCheckBox.IsChecked = values.ShowBookmarkBar;
            AutoFolderSizeCheckBox.IsChecked = values.AutoFolderSize;
            SelectIntOption(MaxLiveViewsCombo,
                PerformanceSettingsLogic.ResolveMaxLiveViews(values.MaxLiveViews),
                PerformanceSettingsLogic.MaxLiveViewsOptions);
            SelectIntOption(IdleThresholdCombo,
                PerformanceSettingsLogic.ResolveIdleThresholdSeconds(values.IdleThresholdSeconds),
                PerformanceSettingsLogic.IdleThresholdOptionsSeconds);
            DisableThumbnailViewsCheckBox.IsChecked = values.DisableThumbnailViews;
            EnableHoverPrefetchCheckBox.IsChecked = values.EnableHoverPrefetch;
            EnableAddressSuggestionsCheckBox.IsChecked = values.EnableAddressSuggestions;
            EnableWheelViewSwitchCheckBox.IsChecked = values.EnableWheelViewSwitch;
            DisableEffectsCheckBox.IsChecked = values.DisableEffects;
            DisableLayeredPopupsCheckBox.IsChecked = values.DisableLayeredPopups;
            DeferEverythingProbeCheckBox.IsChecked = values.DeferEverythingProbe;
            SelectIntOption(LocalSearchMaxResultsCombo,
                PerformanceSettingsLogic.ResolveLocalSearchMaxResults(values.LocalSearchMaxResults),
                PerformanceSettingsLogic.LocalSearchMaxResultsOptions);
            SelectIntOption(LocalSearchTimeBudgetCombo,
                PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(values.LocalSearchTimeBudgetMs),
                PerformanceSettingsLogic.LocalSearchTimeBudgetOptionsMs);
            SelectIntOption(LocalSearchProgressIntervalCombo,
                PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs(values.LocalSearchProgressIntervalMs),
                PerformanceSettingsLogic.LocalSearchProgressIntervalOptionsMs);
            ShellThemeOnNavigateCheckBox.IsChecked = values.ShellThemeOnNavigate;
            ShellRedrawWaitCheckBox.IsChecked =
                PerformanceSettingsLogic.ShouldUseImmediateRedraw(values.ShellRedrawMode);
        }
        finally
        {
            _suppressPerformanceSettings = false;
        }
    }

    private static void SelectIntOption(
        System.Windows.Controls.ComboBox combo, int value, IReadOnlyList<int> options)
        => combo.SelectedIndex = PerformanceSettingsLogic.ClosestOptionIndex(options, value);

    private void LowEndMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressPerformanceSettings) return;
        // 只改界面上的值；取消对话框不会落盘，确定时统一写回 AppSettings。
        var preview = new AppSettings();
        if (LowEndModeCheckBox.IsChecked == true)
        {
            PerformanceSettingsLogic.ApplyLowEndPreset(preview);
        }
        else
        {
            PerformanceSettingsLogic.ApplyDefaults(preview);
        }
        BindPerformanceControls(preview);
    }

    private void PerformanceReset_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        PerformanceSettingsLogic.ApplyDefaults(defaults);
        BindPerformanceControls(defaults);
    }

    private bool HasPerformanceUnsavedChanges()
    {
        var settings = AppSettings.Current;
        if ((LowEndModeCheckBox.IsChecked == true) != PerformanceSettingsLogic.IsLowEndProfile(settings))
            return true;
        if ((AutoFolderSizeCheckBox.IsChecked == true) != settings.AutoFolderSize) return true;
        if (MaxLiveViewsCombo.SelectedIndex != PerformanceSettingsLogic.ClosestOptionIndex(
                PerformanceSettingsLogic.MaxLiveViewsOptions,
                PerformanceSettingsLogic.ResolveMaxLiveViews(settings.MaxLiveViews))) return true;
        if (IdleThresholdCombo.SelectedIndex != PerformanceSettingsLogic.ClosestOptionIndex(
                PerformanceSettingsLogic.IdleThresholdOptionsSeconds,
                PerformanceSettingsLogic.ResolveIdleThresholdSeconds(settings.IdleThresholdSeconds)))
            return true;
        if ((DisableThumbnailViewsCheckBox.IsChecked == true) != settings.DisableThumbnailViews) return true;
        if ((EnableHoverPrefetchCheckBox.IsChecked == true) != settings.EnableHoverPrefetch) return true;
        if ((EnableAddressSuggestionsCheckBox.IsChecked == true) != settings.EnableAddressSuggestions) return true;
        if ((EnableWheelViewSwitchCheckBox.IsChecked == true) != settings.EnableWheelViewSwitch) return true;
        if ((DisableEffectsCheckBox.IsChecked == true) != settings.DisableEffects) return true;
        if ((DisableLayeredPopupsCheckBox.IsChecked == true) != settings.DisableLayeredPopups) return true;
        if ((DeferEverythingProbeCheckBox.IsChecked == true) != settings.DeferEverythingProbe) return true;
        if (LocalSearchMaxResultsCombo.SelectedIndex != PerformanceSettingsLogic.ClosestOptionIndex(
                PerformanceSettingsLogic.LocalSearchMaxResultsOptions,
                PerformanceSettingsLogic.ResolveLocalSearchMaxResults(settings.LocalSearchMaxResults)))
            return true;
        if (LocalSearchTimeBudgetCombo.SelectedIndex != PerformanceSettingsLogic.ClosestOptionIndex(
                PerformanceSettingsLogic.LocalSearchTimeBudgetOptionsMs,
                PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(settings.LocalSearchTimeBudgetMs)))
            return true;
        if (LocalSearchProgressIntervalCombo.SelectedIndex != PerformanceSettingsLogic.ClosestOptionIndex(
                PerformanceSettingsLogic.LocalSearchProgressIntervalOptionsMs,
                PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs(
                    settings.LocalSearchProgressIntervalMs))) return true;
        if ((ShellThemeOnNavigateCheckBox.IsChecked == true) != settings.ShellThemeOnNavigate) return true;
        if ((ShellRedrawWaitCheckBox.IsChecked == true)
            != PerformanceSettingsLogic.ShouldUseImmediateRedraw(settings.ShellRedrawMode)) return true;
        return false;
    }

    private void WritePerformanceSettings(AppSettings settings)
    {
        settings.PerformanceProfile = LowEndModeCheckBox.IsChecked == true
            ? PerformanceSettingsLogic.ProfileLowEnd
            : PerformanceSettingsLogic.ProfileDefault;
        settings.AutoFolderSize = AutoFolderSizeCheckBox.IsChecked == true;
        settings.MaxLiveViews = PerformanceSettingsLogic.ResolveSelectedOption(
            settings.MaxLiveViews, MaxLiveViewsCombo.SelectedIndex,
            PerformanceSettingsLogic.MaxLiveViewsOptions, PerformanceSettingsLogic.ResolveMaxLiveViews);
        settings.IdleThresholdSeconds = PerformanceSettingsLogic.ResolveSelectedOption(
            settings.IdleThresholdSeconds, IdleThresholdCombo.SelectedIndex,
            PerformanceSettingsLogic.IdleThresholdOptionsSeconds,
            PerformanceSettingsLogic.ResolveIdleThresholdSeconds);
        settings.DisableThumbnailViews = DisableThumbnailViewsCheckBox.IsChecked == true;
        settings.EnableHoverPrefetch = EnableHoverPrefetchCheckBox.IsChecked == true;
        settings.EnableAddressSuggestions = EnableAddressSuggestionsCheckBox.IsChecked == true;
        settings.EnableWheelViewSwitch = EnableWheelViewSwitchCheckBox.IsChecked == true;
        settings.DisableEffects = DisableEffectsCheckBox.IsChecked == true;
        settings.DisableLayeredPopups = DisableLayeredPopupsCheckBox.IsChecked == true;
        settings.DeferEverythingProbe = DeferEverythingProbeCheckBox.IsChecked == true;
        settings.LocalSearchMaxResults = PerformanceSettingsLogic.ResolveSelectedOption(
            settings.LocalSearchMaxResults, LocalSearchMaxResultsCombo.SelectedIndex,
            PerformanceSettingsLogic.LocalSearchMaxResultsOptions,
            PerformanceSettingsLogic.ResolveLocalSearchMaxResults);
        settings.LocalSearchTimeBudgetMs = PerformanceSettingsLogic.ResolveSelectedOption(
            settings.LocalSearchTimeBudgetMs, LocalSearchTimeBudgetCombo.SelectedIndex,
            PerformanceSettingsLogic.LocalSearchTimeBudgetOptionsMs,
            PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs);
        settings.LocalSearchProgressIntervalMs = PerformanceSettingsLogic.ResolveSelectedOption(
            settings.LocalSearchProgressIntervalMs, LocalSearchProgressIntervalCombo.SelectedIndex,
            PerformanceSettingsLogic.LocalSearchProgressIntervalOptionsMs,
            PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs);
        settings.ShellThemeOnNavigate = ShellThemeOnNavigateCheckBox.IsChecked == true;
        settings.ShellRedrawMode = ShellRedrawWaitCheckBox.IsChecked == true
            ? PerformanceSettingsLogic.ShellRedrawUpdateNow
            : PerformanceSettingsLogic.ShellRedrawInvalidate;
    }

    /// <summary>设置页自己的下拉框模板里有一个 Fade 弹窗；DisableEffects 时关掉动画。</summary>
    private void ApplySettingsPopupEffects()
    {
        if (!AppSettings.Current.DisableEffects) return;
        foreach (var combo in new System.Windows.Controls.ComboBox[]
                 {
                     ThemeCombo, TerminalCombo, FavoritesMenuCombo,
                     MaxLiveViewsCombo, IdleThresholdCombo,
                     LocalSearchMaxResultsCombo, LocalSearchTimeBudgetCombo,
                     LocalSearchProgressIntervalCombo,
                 })
        {
            combo.ApplyTemplate();
            if (combo.Template?.FindName("PART_Popup", combo)
                is System.Windows.Controls.Primitives.Popup popup)
            {
                popup.PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.None;
            }
        }
    }

    private void NewTabPathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (NewTabPathErrorText.Visibility == Visibility.Visible)
        {
            NewTabPathErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowNewTabPathError(string message)
    {
        NewTabPathErrorText.Text = message;
        NewTabPathErrorText.Visibility = Visibility.Visible;
        NavTabs.IsChecked = true;
        NewTabPathBox.Focus();
        NewTabPathBox.SelectAll();
    }

    private void FitToWorkArea()
    {
        var screen = Screen.FromHandle(new WindowInteropHelper(this).Handle);
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null) return;

        // WorkingArea is in physical pixels; WPF sizes are device-independent.
        var transform = source.CompositionTarget.TransformFromDevice;
        var topLeft = transform.Transform(
            new System.Windows.Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        var bottomRight = transform.Transform(
            new System.Windows.Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        var availableHeight = bottomRight.Y - topLeft.Y;
        var availableWidth = bottomRight.X - topLeft.X;

        MaxHeight = Math.Max(240, availableHeight - 24);
        MaxWidth = Math.Max(320, availableWidth - 24);
        if (ActualHeight > MaxHeight)
        {
            Height = MaxHeight;
        }
        if (ActualWidth > MaxWidth)
        {
            Width = MaxWidth;
        }

        // CenterOwner can land off-screen when the owner is partly off-screen.
        var minLeft = topLeft.X + 12;
        var minTop = topLeft.Y + 12;
        var maxLeft = Math.Max(minLeft, bottomRight.X - ActualWidth - 12);
        var maxTop = Math.Max(minTop, bottomRight.Y - ActualHeight - 12);
        Left = Math.Clamp(Left, minLeft, maxLeft);
        Top = Math.Clamp(Top, minTop, maxTop);
    }

    // ---------- 快捷键设置 ----------

    internal void ShowShortcutsPage() => NavShortcuts.IsChecked = true;

    internal void ShowExtensionsPage() => NavExtensions.IsChecked = true;

    private void ExtensionShortcuts_Click(object sender, RoutedEventArgs e)
    {
        ShowShortcutsPage();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            var index = _shortcutRows.FindIndex(row => ShortcutDescriber.ExtensionForAction(row.Action) is not null);
            if (index >= 0 && ShortcutList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement row)
            {
                row.BringIntoView(new Rect(0, 0, row.ActualWidth, 360));
            }
        });
    }

    private void RefreshShortcutRows()
    {
        _shortcutRows.Clear();
        var previousGroup = string.Empty;
        foreach (var action in ShortcutDescriber.DisplayOrder)
        {
            var group = ShortcutDescriber.GroupName(action);
            var aliases = ShortcutDescriber.ActiveAliases(_shortcuts, action);
            _shortcutRows.Add(new ShortcutRow
            {
                Action = action,
                DisplayName = ShortcutDescriber.DisplayName(action),
                Binding = _shortcuts[action].Clone(),
                GroupHeader = group == previousGroup ? string.Empty : group,
                AliasHint = aliases.Count > 0 ? "也可用 " + string.Join("、", aliases)
                    : action == ShortcutAction.OpenDropPoint ? "也可用全局快捷键 Shift+CapsLock"
                    : string.Empty,
            });
            previousGroup = group;
        }
        ShortcutList.ItemsSource = null;
        ShortcutList.ItemsSource = _shortcutRows;
        FixedShortcutList.ItemsSource ??= ShortcutDescriber.FixedShortcuts;
    }

    private System.Windows.Controls.Button? _capturingButton;

    private System.Windows.Controls.TextBlock? FindRowHint(ShortcutRow? row)
        => row is not null
            && ShortcutList.ItemContainerGenerator.ContainerFromItem(row)
                is System.Windows.Controls.ContentPresenter presenter
            ? ShortcutList.ItemTemplate.FindName("RowHint", presenter) as System.Windows.Controls.TextBlock
            : null;

    /// <summary>在某一行下面显示操作结果；列表很长，顶部提示常常看不到。</summary>
    private void ShowRowHint(ShortcutAction action, string message, bool warning = false)
    {
        ShortcutHintText.Visibility = Visibility.Collapsed;
        ShortcutList.UpdateLayout();
        ShowShortcutHint(message, warning, _shortcutRows.FirstOrDefault(row => row.Action == action));
    }

    private void ShowShortcutHint(string message, bool warning = false, ShortcutRow? row = null)
    {
        // 列表很长，提示显示在正在设置的那一行下面。
        var target = FindRowHint(row ?? _capturingRow) ?? ShortcutHintText;
        // SetCurrentValue 保留绑定，取消时还能原地恢复。
        target.SetCurrentValue(System.Windows.Controls.TextBlock.TextProperty, message);
        // 颜色改走主题资源：硬编码的 Brushes.Gray 在浅色卡片(#F7F9FB)上对比度约
        // 3.7:1、深色卡片(#2D3843)上只有约 3:1，12px 小字达不到 4.5:1；OrangeRed
        // 在深色卡片上同样偏暗。这两个 WPF UI 资源键随深浅主题各自取值。
        target.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            warning ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        target.SetCurrentValue(VisibilityProperty, Visibility.Visible);
    }

    // 获得焦点和点击都会进入捕获；按 Esc 取消后焦点还在按钮上，再点一次要能重新开始。
    private void ShortcutCapture_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        if (_capturingRow is not null && ReferenceEquals(_capturingButton, button)) return;
        _capturingRow = _shortcutRows.FirstOrDefault(
            row => row.Action.Equals(button.Tag));
        if (_capturingRow is null) return;
        _capturingButton = button;
        ShortcutHintText.Visibility = Visibility.Collapsed;
        button.SetCurrentValue(ContentProperty, "请按键…");
        ShowShortcutHint("请按下新组合。Esc 取消，Delete 删除。");
    }

    private void ShortcutCapture_LostFocus(object sender, RoutedEventArgs e)
        => CancelShortcutCapture();

    /// <summary>
    /// 原地退出捕获。这里重建列表会销毁用户正按下的清除 X 或「重置」按钮，
    /// 那次点击就丢了。
    /// </summary>
    private void CancelShortcutCapture()
    {
        if (_capturingRow is not { } row) return;
        _capturingRow = null;
        _capturingButton?.SetCurrentValue(ContentProperty, row.Display);
        _capturingButton = null;
        if (FindRowHint(row) is { } hint)
        {
            hint.SetCurrentValue(System.Windows.Controls.TextBlock.TextProperty, row.AliasHint);
            hint.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty);
            hint.SetCurrentValue(VisibilityProperty, row.HasAliasHint ? Visibility.Visible : Visibility.Collapsed);
        }
    }

    private void ShortcutCapture_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingRow is null) return;

        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };

        // 单独的 Tab / Shift+Tab 照常移动焦点，键盘用户不会被困在这一行。
        if (key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
        e.Handled = true;

        // 只按下修饰键时继续等主键。
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        if (key == Key.Escape)
        {
            CancelShortcutCapture();
            return;
        }

        if (key is Key.Back or Key.Delete && modifiers == ModifierKeys.None)
        {
            ClearShortcut(_capturingRow.Action);
            return;
        }

        // 只接受真正会被两条按键路径分发的组合。
        if (!ShellShortcutRouting.IsSupportedShortcutBinding(modifiers, key))
        {
            ShowShortcutHint(ShellShortcutRouting.IsReservedForFiles(modifiers, key)
                ? "Ctrl+C/V/X/A/Z/Y 保留给文件操作，请换一个。"
                : modifiers is ModifierKeys.None or ModifierKeys.Shift
                    ? "请搭配 Ctrl 或 Alt 使用，或单按功能键。"
                    : "此组合不可用，请换一个。",
                warning: true);
            return;
        }

        var conflict = ShortcutDescriber.FindConflict(
            _shortcuts, _capturingRow.Action, modifiers, key);
        if (conflict is not null)
        {
            ShowShortcutHint(
                $"该组合已被“{ShortcutDescriber.DisplayName(conflict.Value)}”占用，请换一个。",
                warning: true);
            return;
        }

        _shortcuts[_capturingRow.Action] = new ShortcutBinding(modifiers, key);
        EndShortcutCapture();
    }

    private void EndShortcutCapture()
    {
        _capturingRow = null;
        _capturingButton = null;
        RefreshShortcutRows();
        ShortcutHintText.Visibility = Visibility.Collapsed;
    }

    private void ShortcutClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ShortcutAction action }) ClearShortcut(action);
    }

    /// <summary>删除单个动作的快捷键。存成 Key="None"，重启后不会恢复成默认键。</summary>
    private void ClearShortcut(ShortcutAction action)
    {
        _shortcuts[action] = new ShortcutBinding(ModifierKeys.None, Key.None);
        EndShortcutCapture();
        ShowRowHint(action, "已删除，点「确定」后生效。");
    }

    private void ShortcutReset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button
            || button.Tag is not ShortcutAction action) return;
        CancelShortcutCapture();
        var fallback = ShortcutDescriber.Defaults[action];
        if (ShortcutDescriber.FindConflict(_shortcuts, action, fallback.Modifiers, fallback.WpfKey)
            is { } conflict)
        {
            ShowRowHint(action,
                $"默认键 {ShortcutDescriber.Format(fallback)} 已被“{ShortcutDescriber.DisplayName(conflict)}”占用，请先修改那一项。",
                warning: true);
            return;
        }
        _shortcuts[action] = fallback.Clone();
        RefreshShortcutRows();
        ShowRowHint(action, "已恢复默认，点「确定」后生效。");
    }

    private void ShortcutResetAll_Click(object sender, RoutedEventArgs e)
    {
        _capturingRow = null;
        _capturingButton = null;
        foreach (var (action, binding) in ShortcutDescriber.Normalize(null)) _shortcuts[action] = binding;
        RefreshShortcutRows();
        ShowShortcutHint("已全部恢复默认，点「确定」后生效。");
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            ShowNewFolderButton = true,
            UseDescriptionForTitle = true,
            Description = "选择新标签页默认打开的文件夹",
        };
        if (Directory.Exists(NewTabPathBox.Text))
        {
            dialog.SelectedPath = NewTabPathBox.Text;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            NewTabPathBox.Text = dialog.SelectedPath;
        }
    }

    private void OpenDataDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (AppStorage.TryOpenDataDirectory()) return;
        MessageBox.Show(this,
            $"无法打开数据目录：{Environment.NewLine}{AppStorage.DataDirectory}",
            "FileTabs 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ---------- 更新 ----------

    private UpdateManifest? _pendingUpdate;
    private string? _pendingAssetKey;
    private bool _checkingUpdate;
    private bool _downloadingUpdate;
    private bool _suppressUpdateSettings;

    private void LoadUpdateSection()
    {
        _suppressUpdateSettings = true;
        try
        {
            AutoCheckUpdatesCheckBox.IsChecked = AppSettings.Current.AutoCheckUpdates;
        }
        finally
        {
            _suppressUpdateSettings = false;
        }
        UpdateStatusText.Text = AppSettings.Current.LastUpdateCheckUtc is { } last
            ? $"上次检查：{last.ToLocalTime():yyyy-MM-dd HH:mm}"
            : "尚未检查更新。";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate || _downloadingUpdate) return;
        _checkingUpdate = true;
        SetUpdateButtonsEnabled(false);
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            var result = await UpdateService.CheckAsync(
                UpdateService.DefaultFeedUrl,
                UpdateService.CurrentVersion,
                AppSettings.Current.SkippedUpdateVersion,
                CancellationToken.None);
            switch (result.Outcome)
            {
                case UpdateCheckOutcome.Available:
                    _pendingUpdate = result.Manifest;
                    _pendingAssetKey = UpdateService.PickAssetKey(
                        result.Manifest!, preferInstaller: true);
                    UpdateStatusText.Text =
                        $"发现新版本 v{result.Manifest!.Version}（当前 v{UpdateService.CurrentVersion}）。" +
                        (string.IsNullOrWhiteSpace(result.Manifest.Notes)
                            ? string.Empty
                            : Environment.NewLine + result.Manifest.Notes);
                    InstallUpdateButton.Visibility = Visibility.Visible;
                    SkipUpdateButton.Visibility = Visibility.Visible;
                    break;
                case UpdateCheckOutcome.UpToDate:
                    RememberCheckTime();
                    ClearPendingUpdate();
                    UpdateStatusText.Text = $"已是最新版本（v{UpdateService.CurrentVersion}）。";
                    break;
                case UpdateCheckOutcome.Skipped:
                    RememberCheckTime();
                    ClearPendingUpdate();
                    UpdateStatusText.Text =
                        $"v{result.Manifest?.Version} 已被跳过；可在 GitHub Releases 手动下载。";
                    break;
                default:
                    UpdateStatusText.Text =
                        $"无法连接更新源（{result.Error}）。请检查网络，或手动访问 GitHub Releases。";
                    break;
            }
        }
        finally
        {
            _checkingUpdate = false;
            SetUpdateButtonsEnabled(true);
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadingUpdate || _pendingUpdate is null || _pendingAssetKey is null) return;
        if (!_pendingUpdate.Assets.TryGetValue(_pendingAssetKey, out var asset)) return;

        var isInstaller = _pendingAssetKey == "installer";
        // 远端 Version 不可信：只取数字+点的部分，防止把分隔符塞进下载文件名。
        var match = Regex.Match(_pendingUpdate.Version, @"^\d+(\.\d+)*$");
        var safeVersion = match.Success ? match.Value : "unknown";
        var fileName = $"FileTabs-{safeVersion}" +
                       (isInstaller ? "-setup.exe" : "-win-x64.exe");
        var size = asset.Size > 0
            ? $"{(double)asset.Size / (1024 * 1024):F1} MB"
            : "未知大小";
        var confirm = MessageBox.Show(this,
            $"下载 v{_pendingUpdate.Version}（{size}）并校验 SHA-256。" + Environment.NewLine +
            (isInstaller
                ? "校验通过后会启动安装程序，FileTabs 将退出。"
                : "校验通过后会打开下载目录；替换正在运行的 exe 前请先退出 FileTabs。"),
            "下载并安装更新", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK) return;

        _downloadingUpdate = true;
        SetUpdateButtonsEnabled(false);
        var progress = new Progress<double>(value =>
            UpdateStatusText.Text = $"正在下载… {value:P0}");
        try
        {
            // PRD 3.3 失败路径：哈希不一致时服务已经删除临时文件，这里只报错。
            var download = await UpdateService.DownloadAsync(
                asset, UpdateService.DownloadDirectory, fileName, progress, CancellationToken.None);
            if (!download.Success || download.Path is null)
            {
                UpdateStatusText.Text =
                    $"下载或校验失败：{download.Error}。已阻止安装，请从官方 Releases 重新下载。";
                return;
            }

            // TOCTOU：下载时的哈希在下载与启动之间可能失效（共享临时目录），
            // 启动前必须用清单里的哈希再校验一次，不一致就删除并绝不执行。
            if (!UpdateService.Sha256Matches(download.Path, asset.Sha256))
            {
                try { File.Delete(download.Path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                UpdateStatusText.Text =
                    "启动前复检 SHA-256 失败：文件可能已被替换，已删除并阻止安装。请从官方 Releases 重新下载。";
                return;
            }

            if (isInstaller && ShellFileOperations.Tracker.IsBusy)
            {
                UpdateStatusText.Text = "还有文件操作正在进行，请等操作完成后再安装更新。";
                return;
            }

            if (!UpdateService.TryLaunch(download.Path))
            {
                UpdateStatusText.Text = $"校验通过，但无法启动 {download.Path}，请手动运行。";
                return;
            }

            if (isInstaller)
            {
                UpdateStatusText.Text = "校验通过，正在启动安装程序…";
                // Shutdown() 不触发 Window.Closing；先显式落盘会话与窗口位置。
                if (Application.Current is App app)
                {
                    (app.MainWindow as MainWindow)?.FlushForShutdown();
                    app.Shutdown();
                }
                else
                {
                    Application.Current?.Shutdown();
                }
            }
            else
            {
                UpdateStatusText.Text = "校验通过，已打开下载目录。";
            }
        }
        finally
        {
            _downloadingUpdate = false;
            SetUpdateButtonsEnabled(true);
        }
    }

    private void SetUpdateButtonsEnabled(bool enabled)
    {
        CheckUpdateButton.IsEnabled = enabled;
        InstallUpdateButton.IsEnabled = enabled;
        SkipUpdateButton.IsEnabled = enabled;
    }

    private void SkipUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        // ClearPendingUpdate 会把 _pendingUpdate 置空，先取出提示要用的版本号。
        var version = _pendingUpdate.Version;
        AppSettings.Current.SkippedUpdateVersion = version;
        AppStorage.SaveSettings(AppSettings.Current);
        ClearPendingUpdate();
        UpdateStatusText.Text = $"已跳过 v{version}；下一个版本仍会照常提醒。";
    }

    private void AutoCheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        // 只改界面勾选状态；取消对话框时不能偷偷持久化，统一在 Ok_Click 保存。
        if (_suppressUpdateSettings) return;
    }

    private void ClearPendingUpdate()
    {
        _pendingUpdate = null;
        _pendingAssetKey = null;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        SkipUpdateButton.Visibility = Visibility.Collapsed;
    }

    private static void RememberCheckTime()
    {
        AppSettings.Current.LastUpdateCheckUtc = DateTime.UtcNow;
        AppStorage.SaveSettings(AppSettings.Current);
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!AppStorage.HasLatestBackups())
        {
            MessageBox.Show(this, "没有找到可用的备份。", "恢复最近备份",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Stop the background session/history timers before the confirmation
        // message box: its nested message loop could otherwise save the
        // current session and rotate the .bak we are about to restore.
        var main = Owner as MainWindow;
        main?.PrepareForDataRestore();

        var confirm = MessageBox.Show(this,
            "将用每个数据文件的上一版（.bak）覆盖当前内容。\n" +
            "包括会话、书签、工作区、目录模板、重命名历史、设置和最近位置。\n\n" +
            "当前内容会被替换，恢复后 FileTabs 会自动重启。继续吗？",
            "恢复最近备份", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            main?.ResumeDataSavingAfterRestoreCancel();
            return;
        }

        var restored = AppStorage.RestoreLatestBackups();
        if (restored == 0)
        {
            main?.ResumeDataSavingAfterRestoreCancel();
            MessageBox.Show(this, "恢复失败，详情见数据目录中的 app.log。", "恢复最近备份",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        MessageBox.Show(this,
            $"已恢复 {restored} 个数据文件。FileTabs 将重启以加载恢复的数据。",
            "恢复最近备份", MessageBoxButton.OK, MessageBoxImage.Information);

        if (Application.Current is App app)
        {
            // PrepareForDataRestore already suppressed the normal close-time
            // save; this restarts so the restored files are actually loaded.
            app.RestartForDataRestore();
        }
        else
        {
            Application.Current?.Shutdown();
        }
    }

    // ---------- 关于 / 外部链接 ----------

    private const string RepositoryUrl = "https://github.com/GEEKCX/FileTabs";
    private const string IssuesUrl = "https://github.com/GEEKCX/FileTabs/issues/new";

    private void OpenRepository_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(RepositoryUrl);

    private void OpenIssues_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(IssuesUrl);

    private void OpenExternalUrl(string url)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            AppStorage.Log($"Failed to open link {url}: {ex.Message}");
            MessageBox.Show(this,
                $"无法打开链接：{Environment.NewLine}{url}",
                "FileTabs 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var input = NewTabPathBox.Text.Trim();
        if (string.IsNullOrEmpty(input))
        {
            ShowNewTabPathError("路径不能为空。");
            return;
        }

        try
        {
            _ = ShellObject.FromParsingName(input);
        }
        catch (Exception)
        {
            ShowNewTabPathError("无法识别该路径，请输入合法的文件夹路径或 shell 位置。");
            return;
        }

        // 先做可能失败的系统集成操作（注册表/自启），失败就中止且不改内存
        // 设置，避免"内存已改、磁盘没存、下次打开又变回去"的半提交状态。
        var startWithWindows = StartWithWindowsCheckBox.IsChecked == true;
        var wantRedirect = RedirectFoldersCheckBox.IsChecked == true;
        try
        {
            if (startWithWindows != _startWithWindowsOnOpen)
            {
                if (startWithWindows)
                {
                    StartupRegistration.Enable();
                }
                else
                {
                    StartupRegistration.Disable();
                }
            }
            if (wantRedirect && !NativeRedirect.IsInstalled())
            {
                NativeRedirect.Install();
            }
            else if (!wantRedirect && NativeRedirect.IsInstalled())
            {
                NativeRedirect.Uninstall();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法更新系统集成设置：{ex.Message}", "FileTabs 设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppSettings.Current.NewTabPath = input;
        AppSettings.Current.ShowPreviewPane = ShowPreviewPaneCheckBox.IsChecked == true;
        AppSettings.Current.ShowDetailsPane = ShowDetailsPaneCheckBox.IsChecked == true;
        AppSettings.Current.ShowBookmarkBar = ShowBookmarkBarCheckBox.IsChecked == true;
        AppSettings.Current.ShowNativeSidebar = ShowNativeSidebarCheckBox.IsChecked == true;
        AppSettings.Current.HideBookmarkBarInDualPane =
            HideBookmarkBarInDualPaneCheckBox.IsChecked == true;
        (AppSettings.Current.EnableFavoritesMenu, AppSettings.Current.BlankDoubleClickGoesUp)
            = FavoriteMenuLogic.StoreDoubleClick(SelectedDoubleClickAction());
        AppSettings.Current.ShowNativeCommandBar = ShowNativeCommandBarCheckBox.IsChecked == true;
        AppSettings.Current.SearchSortByName = SearchSortByNameCheckBox.IsChecked == true;
        AppSettings.Current.CaptureExplorer = CaptureExplorerCheckBox.IsChecked == true;
        AppSettings.Current.FastRecycleEnabled = FastRecycleEnabledCheckBox.IsChecked == true;
        AppSettings.Current.RestoreLastSession = RestoreLastSessionCheckBox.IsChecked == true;
        AppSettings.Current.CloseToTray = CloseToTrayCheckBox.IsChecked == true;
        AppSettings.Current.AutoCheckUpdates = AutoCheckUpdatesCheckBox.IsChecked == true;
        WritePerformanceSettings(AppSettings.Current);
        AppSettings.Current.Terminal = SelectedTerminal();
        AppSettings.Current.RedirectFolders = wantRedirect;
        AppSettings.Current.EnableMcpServer = EnableMcpServerCheckBox.IsChecked == true;
        foreach (var row in _extensionRows)
        {
            ExtensionSettingsLogic.SetEnabled(
                AppSettings.Current.Extensions, row.Feature.Id, row.IsEnabled);
            ExtensionSettingsLogic.SetPinned(
                AppSettings.Current.Extensions, row.Feature.Id, row.IsPinned);
        }
        AppSettings.Current.SetShortcutBindings(_shortcuts);
        var theme = SelectedTheme();
        AppSettings.Current.Theme = theme.ToString();
        ThemeManager.Apply(theme);
        AppStorage.SaveSettings(AppSettings.Current);
        (Owner as MainWindow)?.RefreshShortcuts();
        (System.Windows.Application.Current as App)?.DropPoints.ApplySettings();
        _saved = true;
        DialogResult = true;
        Close();
    }
}

/// <summary>设置页「扩展」列表的一行：开关双向绑定，确定时统一写回 AppSettings。</summary>
internal sealed class SettingsExtensionRow : INotifyPropertyChanged
{
    private bool _isEnabled;

    public SettingsExtensionRow(ExtensionFeature feature, bool isEnabled)
    {
        Feature = feature;
        _isEnabled = isEnabled;
    }

    public ExtensionFeature Feature { get; }

    public string Title => Feature.Title;

    public string Description => Feature.Description;

    public LucideIconKind Icon => Feature.Icon;

    public string ToggleAutomationId => "ExtensionToggle_" + Feature.Id;

    public string PinAutomationId => "ExtensionPinSetting_" + Feature.Id;

    public bool IsPinned { get; set; } = true;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
