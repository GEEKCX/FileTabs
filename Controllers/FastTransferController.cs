using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;

namespace FileTabs;

/// <summary>
/// 快速传输在主窗口里的部分：接管 Ctrl+V / Ctrl+Z / Ctrl+Y，
/// 在状态栏左侧显示进度，并提供扩展菜单。
/// </summary>
internal sealed class FastTransferController
{
    private const double BarWidth = 120;
    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(500);

    private readonly MainWindow _window;
    private FastTransferService? _service;
    private DispatcherTimer? _timer;
    private readonly Stopwatch _since = new();
    private bool _undoing;
    private bool _redoPending;

    private Grid? _panel;
    private Border? _track;
    private Border? _fill;
    private TextBlock? _text;
    private Button? _pause;
    private Button? _cancel;

    private FastTransferJob? _sampled;
    private long _sampledBytes;
    private long _sampledAt;
    private double _speed;

    internal FastTransferController(MainWindow window) => _window = window;

    private IntPtr Owner => new WindowInteropHelper(_window).Handle;

    internal bool IsBusy => _service is { JobCount: > 0 };

    internal void SetEnabled(bool enabled)
    {
        if (enabled == (_service is not null)) return;
        if (!enabled)
        {
            // 进行中的传输照常做完，新的操作回到系统引擎。
            var old = _service!;
            _service = null;
            if (ReferenceEquals(FastTransferService.Current, old)) FastTransferService.Current = null;
            old.ResumeAll();
            _retiring = old;
            Refresh();
            return;
        }

        var service = _retiring ?? new FastTransferService(
            FastTransferOptions.Default, ShellFileOperations.Tracker,
            ShellFileOperations.TransferWithShellAsync, ShellFileOperations.RecycleForUndoAsync,
            ShellFileOperations.InvalidateReadCaches);
        if (_retiring is null)
        {
            service.Started += _ => OnUi(OnStarted);
            service.Finished += (_, outcome) => OnUi(() => OnFinished(outcome));
            _window.Closed += (_, _) =>
            {
                _timer?.Stop();
                if (ReferenceEquals(FastTransferService.Current, service)) FastTransferService.Current = null;
                service.CancelAllAndWait(TimeSpan.FromSeconds(2));
            };
        }
        else
        {
            service.NoteOtherMutation();
        }
        _retiring = null;
        _service = service;
        FastTransferService.Current = service;
    }

    private FastTransferService? _retiring;
    private FastTransferService? Running => _service ?? _retiring;

    internal void ResumeForExit() => Running?.ResumeAll();

    private void OnUi(Action action)
        => _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_window.IsClosing) action();
        }));

    internal static bool UserMovedOn(Window window)
        => !window.IsActive
            || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox;

    // ---------- 按键 ----------

    /// <summary>返回要执行的动作；null 表示这个键照旧交给原生视图。</summary>
    internal Action? ResolveKey(
        ModifierKeys modifiers, Key key, BrowserTab? tab, bool fromShell, IntPtr hwnd, bool isRepeat = false)
    {
        if (_service is not { } service) return null;
        if (modifiers != ModifierKeys.Control || key is not (Key.V or Key.Z or Key.Y)) return null;
        // 按住不放时，后续重复按键跟着第一次走，不能漏给系统再撤销一步。
        if (isRepeat) return _heldKey == key ? static () => { } : null;
        var action = Resolve(service, key, tab, fromShell, hwnd);
        _heldKey = action is null ? Key.None : key;
        return action;
    }

    private Key _heldKey;

    private Action? Resolve(FastTransferService service, Key key, BrowserTab? tab, bool fromShell, IntPtr hwnd)
    {
        if (tab is null) return null;
        if (fromShell && !BrowserTab.IsFileListWindowHandle(hwnd)) return null;

        if (key == Key.V)
        {
            var files = _window.FileCommandCoordinator;
            var folder = FileCommandCoordinator.FolderPathOf(tab);
            if (!FastTransferLogic.IsPlainPath(folder) || !FileCommandCoordinator.ClipboardHasFiles()) return null;
            var sources = FileCommandCoordinator.ClipboardFilePaths();
            var kind = FileCommandCoordinator.ClipboardIsCut() ? FastTransferKind.Move : FastTransferKind.Copy;
            if (!FastTransferLogic.MayHandlePaste(kind, sources, folder,
                    FastTransferNative.IsFixedDrive, FastTransferNative.IsDirectory,
                    path => FastTransferNative.TryStat(path, out var info) && !info.IsDirectory
                        ? info.Size
                        : 0)) return null;
            return () =>
            {
                if (files.IsPasteInProgress)
                {
                    _window.ShowStatusHint("上一次粘贴还没完成");
                    return;
                }
                files.PasteButton_Click(_window, new RoutedEventArgs());
            };
        }

        if (_undoing || _redoPending) return static () => { };
        BrowserTab.SettlePendingDrag(service);
        var claim = service.Claim;
        if (claim == FastUndoClaim.None) return null;
        if (key == Key.Z)
        {
            if (service.LastUndo is not { } undo) return null;
            return () => Undo(undo, confirm: claim == FastUndoClaim.Uncertain);
        }
        return service.LastRedo is null ? null : Redo;
    }

    /// <summary>放行给原生视图的粘贴、撤销等按键会改动系统撤销栈。</summary>
    internal void NotePassedKey(ModifierKeys modifiers, Key key)
    {
        if (_service is { } service && ShellShortcutRouting.IsNativeMutationKey(modifiers, key))
            service.NoteOtherMutation();
    }

    // ---------- 撤销 ----------

    private static string Describe(FastTransferUndo undo)
    {
        static string Short(string name) => name.Length > 24 ? name[..23] + "…" : name;
        var what = undo.Entries.Count == 1
            ? $"「{Short(Path.GetFileName(undo.Entries[0].Target))}」"
            : $" {undo.Entries.Count:N0} 项";
        return $"{FastTransferLogic.Verb(undo.Kind)}{what}到「{Short(FastTransferLogic.FolderName(undo.Destination))}」";
    }

    private bool Confirm(string message, string title)
        => MessageBox.Show(_window, message, title, MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private async void Undo(FastTransferUndo undo, bool confirm)
    {
        if (_service is not { } service || _undoing) return;
        _undoing = true;
        try
        {
            if (confirm && !Confirm(
                    $"快速传输之后，你可能还做过其他文件操作。\n\n要撤销{Describe(undo)}吗？\n\n选择「取消」后，再按 Ctrl+Z 将使用系统撤销。",
                    "撤销快速传输"))
            {
                service.NoteOtherMutation();
                return;
            }

            var check = await service.CheckUndoAsync(undo);
            if (_window.IsClosing) return;
            if (check.Changed > 0 && !Confirm(
                    $"复制出的内容里有 {check.Changed:N0} 项在复制后被修改过。\n\n仍要撤销，并把这些副本移到回收站吗？",
                    "撤销复制"))
            {
                return;
            }

            FastTransferUndoOutcome? outcome = null;
            await _window.FileCommandCoordinator.RunShellOperationAsync(
                async () => outcome = await service.UndoAsync(undo, check, Owner), "撤销失败");
            if (_window.IsClosing) return;
            if (outcome is null)
            {
                _window.ExtensionToolbarCoordinator.RefreshFolders(
                    undo.Entries.Select(entry => Path.GetDirectoryName(entry.Source)!).Append(undo.Destination));
                return;
            }
            _window.ExtensionToolbarCoordinator.RefreshFolders(outcome.AffectedFolders);
            var verb = FastTransferLogic.Verb(undo.Kind);
            if (outcome.Undone == 0)
            {
                _window.ShowStatusHint($"没有可撤销的内容，{verb}的项目已被移走或替换");
                return;
            }
            var text = outcome.Skipped > 0
                ? $"已撤销{verb} {outcome.Undone:N0} 项，{outcome.Skipped:N0} 项已变动，未处理"
                : $"已撤销{verb}";
            _window.ShowStatusHint(text, "重做", Redo);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Fast transfer undo failed: {ex}");
            if (!_window.IsClosing) _window.ShowStatusHint($"撤销失败：{ex.Message}");
        }
        finally
        {
            _undoing = false;
            if (!_window.IsClosing && !UserMovedOn(_window)) _window.FileCommandCoordinator.FocusFocusedShellView();
        }
    }

    private async void Redo()
    {
        if (_service is not { LastRedo: { } redo } service || _redoPending) return;
        _redoPending = true;
        try
        {
            var owner = Owner;
            await _window.FileCommandCoordinator.RunShellOperationAsync(
                () => service.RedoAsync(owner), "重做失败", redo.Destination);
            if (_window.IsClosing) return;
            _window.ExtensionToolbarCoordinator.RefreshFolders(
                redo.Entries.Select(entry => Path.GetDirectoryName(entry.Source)!).Append(redo.Destination));
        }
        finally
        {
            _redoPending = false;
        }
    }

    // ---------- 菜单 ----------

    internal void ShowMenu(FrameworkElement? anchor)
    {
        if (_service is not { } service) return;
        var job = service.ActiveJob;
        var undo = service.LastUndo;
        var redo = service.LastRedo;
        if (job is null && undo is null && redo is null)
        {
            _window.ShowStatusHint($"快速传输已开启，粘贴 {FastTransferLogic.MinItems} 项以上、含文件夹或超过 64 MB 时自动加速");
            return;
        }

        var menu = new ContextMenu();
        MenuItem Add(string header, Action action, LucideIconKind icon = LucideIconKind.None, string gesture = "")
        {
            // 下划线在菜单里是助记符，要成对转义。
            var item = new MenuItem { Header = header.Replace("_", "__"), InputGestureText = gesture };
            if (icon != LucideIconKind.None) item.Icon = new LucideIcon { Kind = icon, Width = 16, Height = 16 };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        if (job is not null)
        {
            menu.Items.Add(new MenuItem { Header = TextFor(job), IsEnabled = false });
            if (job.Phase is FastTransferPhase.Running or FastTransferPhase.Scanning && !job.IsCancelled)
            {
                Add(job.IsPaused ? "继续" : "暂停", () => TogglePause(job));
                Add($"取消{FastTransferLogic.Verb(job.Kind)}", () => Cancel(job), LucideIconKind.X);
            }
        }
        var claimed = service.Claim != FastUndoClaim.None;
        if (undo is not null)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Add("撤销" + Describe(undo), () => Undo(undo, confirm: false), LucideIconKind.Undo2, claimed ? "Ctrl+Z" : "");
            Add("定位到目标位置", () => _window.ExtensionToolbarCoordinator.Reveal(undo.Entries[0].Target),
                LucideIconKind.FolderOpen);
        }
        if (redo is not null) Add("重做" + Describe(redo), Redo, gesture: claimed ? "Ctrl+Y" : "");

        if (anchor is { IsVisible: true })
        {
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
        }
        else
        {
            menu.PlacementTarget = _window.StatusBar;
            menu.Placement = PlacementMode.Top;
        }
        menu.Closed += (_, _) => OnUi(() =>
        {
            if (!_undoing && !UserMovedOn(_window)) _window.FileCommandCoordinator.FocusFocusedShellView();
        });
        // 命令面板或扩展菜单刚收起时，等焦点落定再打开。
        _window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (!_window.IsClosing) menu.IsOpen = true;
        }));
    }

    // ---------- 状态栏 ----------

    private void OnStarted()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            _timer.Tick += (_, _) => Refresh();
        }
        if (!_timer.IsEnabled)
        {
            _since.Restart();
            _timer.Start();
        }
        _window.ExtensionToolbarCoordinator.SyncExtensionButtonActiveStates();
    }

    private void OnFinished(FastTransferOutcome? outcome)
    {
        Refresh();
        _window.ExtensionToolbarCoordinator.SyncExtensionButtonActiveStates();
        if (outcome is null) return;
        var text = FastTransferLogic.DoneText(outcome.Kind, outcome.Completed, outcome.Cancelled, outcome.Elapsed);
        if (outcome.Undo is { } undo && _service is not null) _window.ShowStatusHint(text, "撤销", () => Undo(undo, confirm: false));
        else _window.ShowStatusHint(text);
    }

    private string TextFor(FastTransferJob job)
    {
        var phase = job.IsCancelled && job.Phase != FastTransferPhase.Fallback ? FastTransferPhase.Cancelling : job.Phase;
        return FastTransferLogic.ProgressText(job.Kind, phase, job.IsPaused,
            job.DoneItems, job.TotalItems, job.DoneWork, job.TotalWork, _speed);
    }

    private void Refresh()
    {
        var job = Running?.ActiveJob;
        if (job is null)
        {
            _timer?.Stop();
            _sampled = null;
            _speed = 0;
            if (_panel is { Visibility: Visibility.Visible })
            {
                _panel.Visibility = Visibility.Collapsed;
                _window.StatusBarContent.Visibility = Visibility.Visible;
            }
            return;
        }
        if (_since.Elapsed < ShowDelay) return;

        Sample(job);
        EnsurePanel();
        var running = job.Phase == FastTransferPhase.Running;
        var controllable = !job.IsCancelled && job.Phase is FastTransferPhase.Running or FastTransferPhase.Scanning;
        _track!.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _fill!.Width = BarWidth * FastTransferLogic.Percent(job.DoneWork, job.TotalWork) / 100.0;
        var queued = (Running?.JobCount ?? 1) - 1;
        _text!.Text = TextFor(job) + (queued > 0 ? $" · 还有 {queued} 个在排队" : "");
        _text.ToolTip = job.Destination;
        _pause!.Content = job.IsPaused ? "继续" : "暂停";
        _pause.Visibility = _cancel!.Visibility = controllable ? Visibility.Visible : Visibility.Collapsed;
        _panel!.Visibility = Visibility.Visible;
        _window.StatusBarContent.Visibility = Visibility.Hidden;
    }

    private void Sample(FastTransferJob job)
    {
        var now = Environment.TickCount64;
        var bytes = job.DoneBytes;
        if (!ReferenceEquals(job, _sampled) || job.IsPaused)
        {
            _sampled = job;
            _sampledBytes = bytes;
            _sampledAt = now;
            _speed = 0;
            return;
        }
        var elapsed = now - _sampledAt;
        if (elapsed < 500) return;
        var current = Math.Max(0, bytes - _sampledBytes) * 1000.0 / elapsed;
        _speed = _speed <= 0 ? current : _speed * 0.6 + current * 0.4;
        _sampledBytes = bytes;
        _sampledAt = now;
    }

    private void TogglePause(FastTransferJob? job)
    {
        job?.SetPaused(!job.IsPaused);
        Refresh();
    }

    private void Cancel(FastTransferJob? job)
    {
        job?.Cancel();
        Refresh();
    }

    /// <summary>第一次需要显示进度时才创建，放在选中摘要的位置。</summary>
    private void EnsurePanel()
    {
        if (_panel is not null) return;
        var host = (Grid)_window.StatusBarContent.Parent;

        _fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Width = 0 };
        _fill.SetResourceReference(Border.BackgroundProperty, "FileTabs.AccentBrush");
        _track = new Border
        {
            Width = BarWidth, Height = 4, CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Child = _fill,
        };
        _track.SetResourceReference(Border.BackgroundProperty, "FileTabs.ChromePressedBrush");

        _text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _text.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.ChromeTextBrush");
        AutomationProperties.SetAutomationId(_text, "FastTransferStatus");

        _pause = MakeButton("暂停", "FastTransferPause", "FileTabs.AccentCommandButton", () => TogglePause(Running?.ActiveJob));
        _cancel = MakeButton("取消", "FastTransferCancel", "FileTabs.InsetButton", () => Cancel(Running?.ActiveJob));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(_pause);
        buttons.Children.Add(_cancel);

        // 按钮紧跟文字；空间不够时先压缩文字。
        _panel = new Grid { Margin = new Thickness(0, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var element in new FrameworkElement[] { _track, _text, buttons })
        {
            Grid.SetColumn(element, _panel.ColumnDefinitions.Count);
            _panel.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = ReferenceEquals(element, _text) ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            _panel.Children.Add(element);
        }
        host.Children.Add(_panel);
    }

    private Button MakeButton(string label, string id, string style, Action click)
    {
        var button = new Button
        {
            Content = label, Width = double.NaN, Height = 22, Padding = new Thickness(8, 0, 8, 0),
            Focusable = false, Style = (Style)_window.FindResource(style),
        };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }
}
