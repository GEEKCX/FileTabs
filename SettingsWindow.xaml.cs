using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define MessageBox/Application; WPF wins here.
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using Screen = System.Windows.Forms.Screen;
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
    private readonly Dictionary<ShortcutAction, ShortcutBinding> _shortcuts;
    private readonly List<ShortcutRow> _shortcutRows = new();
    private ShortcutRow? _capturingRow;

    public SettingsWindow()
    {
        InitializeComponent();
        _shortcuts = AppSettings.Current.GetShortcutBindings();
        RefreshShortcutRows();
        Loaded += (_, _) => FitToWorkArea();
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
        ShowPreviewPaneCheckBox.IsChecked = AppSettings.Current.ShowPreviewPane;
        ShowNativeCommandBarCheckBox.IsChecked = AppSettings.Current.ShowNativeCommandBar;
        SearchSortByNameCheckBox.IsChecked = AppSettings.Current.SearchSortByName;
        DropPointEnabledCheckBox.IsChecked = AppSettings.Current.DropPointEnabled;
        FastRecycleEnabledCheckBox.IsChecked = AppSettings.Current.FastRecycleEnabled;
        CaptureExplorerCheckBox.IsChecked = AppSettings.Current.CaptureExplorer;
        RedirectFoldersCheckBox.IsChecked = NativeRedirect.IsInstalled();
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

    private void RefreshShortcutRows()
    {
        _shortcutRows.Clear();
        foreach (var action in ShortcutDescriber.DisplayOrder)
        {
            _shortcutRows.Add(new ShortcutRow
            {
                Action = action,
                DisplayName = ShortcutDescriber.DisplayName(action),
                Binding = _shortcuts[action].Clone(),
            });
        }
        ShortcutList.ItemsSource = null;
        ShortcutList.ItemsSource = _shortcutRows;
    }

    private void RefreshShortcutRow(ShortcutRow row)
    {
        var index = _shortcutRows.IndexOf(row);
        if (index < 0) return;
        var binding = _shortcuts[row.Action].Clone();
        _shortcutRows[index] = new ShortcutRow
        {
            Action = row.Action,
            DisplayName = row.DisplayName,
            Binding = binding,
        };
        ShortcutList.ItemsSource = null;
        ShortcutList.ItemsSource = _shortcutRows;
    }

    private void ShowShortcutHint(string message, bool warning = false)
    {
        ShortcutHintText.Text = message;
        ShortcutHintText.Foreground = warning
            ? System.Windows.Media.Brushes.OrangeRed
            : System.Windows.Media.Brushes.Gray;
        ShortcutHintText.Visibility = Visibility.Visible;
    }

    private void ShortcutCapture_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        _capturingRow = _shortcutRows.FirstOrDefault(
            row => row.Action.Equals(button.Tag));
        if (_capturingRow is null) return;
        button.Content = "请按键…";
        ShowShortcutHint($"正在为“{_capturingRow.DisplayName}”设置快捷键。Esc 取消，Backspace 清除。");
    }

    private void ShortcutCapture_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_capturingRow is null) return;
        _capturingRow = null;
        RefreshShortcutRows();
        ShortcutHintText.Visibility = Visibility.Collapsed;
    }

    private void ShortcutCapture_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingRow is null) return;

        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _capturingRow = null;
            RefreshShortcutRows();
            ShortcutHintText.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (key == Key.Back)
        {
            _shortcuts[_capturingRow.Action] = new ShortcutBinding(ModifierKeys.None, Key.None);
            var row = _capturingRow;
            _capturingRow = null;
            RefreshShortcutRow(row);
            ShortcutHintText.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        // 单独的方向键需要留给文件列表；只按修饰键不算一次绑定。
        if (modifiers == ModifierKeys.None || key == Key.None)
        {
            ShowShortcutHint("请搭配 Ctrl / Alt / Shift 使用，不能只按一个普通键。", warning: true);
            e.Handled = true;
            return;
        }

        // 只接受能穿透两条按键路径的键：字母 A-Z、F5、左右方向键。
        // 其他键在原生 shell 视图里会被自己消费，绑定了也不会触发。
        var supported = key is >= Key.A and <= Key.Z
            || key is Key.F5 or Key.Left or Key.Right;
        if (!supported)
        {
            ShowShortcutHint("此键在文件列表里不可用，请选择字母 A-Z、F5 或左右方向键。",
                warning: true);
            e.Handled = true;
            return;
        }

        var conflict = ShortcutDescriber.FindConflict(
            _shortcuts, _capturingRow.Action, modifiers, key);
        if (conflict is not null)
        {
            ShowShortcutHint(
                $"该组合已被“{ShortcutDescriber.DisplayName(conflict.Value)}”占用，请换一个。",
                warning: true);
            e.Handled = true;
            return;
        }

        _shortcuts[_capturingRow.Action] = new ShortcutBinding(modifiers, key);
        var target = _capturingRow;
        _capturingRow = null;
        RefreshShortcutRow(target);
        ShortcutHintText.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private void ShortcutReset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button
            || button.Tag is not ShortcutAction action) return;
        RevertFocusedShortcutCapture();
        _shortcuts[action] = ShortcutDescriber.Defaults[action].Clone();
        RefreshShortcutRows();
        ShowShortcutHint(
            $"“{ShortcutDescriber.DisplayName(action)}”已恢复默认：{ShortcutDescriber.Format(_shortcuts[action])}。");
    }

    private void RevertFocusedShortcutCapture()
    {
        if (_capturingRow is null) return;
        _capturingRow = null;
        RefreshShortcutRows();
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

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var input = NewTabPathBox.Text.Trim();
        if (string.IsNullOrEmpty(input))
        {
            MessageBox.Show(this, "路径不能为空。", "FileTabs 设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _ = ShellObject.FromParsingName(input);
        }
        catch (Exception)
        {
            MessageBox.Show(this, "无法识别该路径，请输入合法的文件夹路径或 shell 位置。", "FileTabs 设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppSettings.Current.NewTabPath = input;
        AppSettings.Current.ShowPreviewPane = ShowPreviewPaneCheckBox.IsChecked == true;
        AppSettings.Current.ShowNativeCommandBar = ShowNativeCommandBarCheckBox.IsChecked == true;
        AppSettings.Current.SearchSortByName = SearchSortByNameCheckBox.IsChecked == true;
        AppSettings.Current.CaptureExplorer = CaptureExplorerCheckBox.IsChecked == true;
        AppSettings.Current.DropPointEnabled = DropPointEnabledCheckBox.IsChecked == true;
        AppSettings.Current.FastRecycleEnabled = FastRecycleEnabledCheckBox.IsChecked == true;
        AppSettings.Current.RestoreLastSession = RestoreLastSessionCheckBox.IsChecked == true;
        AppSettings.Current.Terminal =
            (TerminalCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string
            ?? nameof(TerminalKind.WindowsTerminal);
        var startWithWindows = StartWithWindowsCheckBox.IsChecked == true;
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
        var wantRedirect = RedirectFoldersCheckBox.IsChecked == true;
        if (wantRedirect && !NativeRedirect.IsInstalled())
        {
            NativeRedirect.Install();
        }
        else if (!wantRedirect && NativeRedirect.IsInstalled())
        {
            NativeRedirect.Uninstall();
        }
        AppSettings.Current.RedirectFolders = wantRedirect;
        AppSettings.Current.SetShortcutBindings(_shortcuts);
        var theme = ThemeCombo.SelectedIndex switch
        {
            0 => AppTheme.Light,
            1 => AppTheme.Dark,
            _ => AppTheme.FollowSystem,
        };
        AppSettings.Current.Theme = theme.ToString();
        ThemeManager.Apply(theme);
        AppStorage.SaveSettings(AppSettings.Current);
        (Owner as MainWindow)?.RefreshShortcuts();
        (System.Windows.Application.Current as App)?.DropPoints.ApplySettings();
        DialogResult = true;
        Close();
    }
}
