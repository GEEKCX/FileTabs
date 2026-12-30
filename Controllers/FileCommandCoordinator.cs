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
/// 文件命令领域：作用于焦点窗格选中项/当前目录的工具栏动作（剪切、复制、
/// 粘贴、删除、重命名、新建文件夹、属性、终端、快速预览、双栏互拷），以及
/// 由选中项派生的按钮可用态与状态栏摘要。焦点窗格的仲裁在
/// DualPaneController；真正的文件系统写操作都在 ShellFileOperations。
/// </summary>
internal sealed class FileCommandCoordinator
{
    private readonly MainWindow _window;

    // 只读别名：激活标签与副窗格由各自领域持有，这里只读它们的路径。
    private BrowserTab? _active => _window.TabStripController.Active;
    private BrowserTab? _secondary => _window.DualPaneController.Secondary;
    private bool _isClosing => _window.IsClosing;

    /// <summary>焦点窗格：副窗格的 shell 视图持焦点时是副窗格，否则是激活标签。</summary>
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;

    internal FileCommandCoordinator(MainWindow window)
    {
        _window = window;
        window.Closed += (_, _) => CloseExternalQuickLook();
    }

    /// <summary>当前打开的快速预览窗；关闭 QuickLook 扩展时要顺手关掉它。</summary>
    internal QuickLookWindow? QuickLookWindow => _quickLookWindow;

    private bool _statusBarUpdateQueued;
    // Reading the OLE clipboard can stall while another process owns it;
    // only open it again after the clipboard sequence number changes.
    private static uint _lastClipboardSequence;
    private static bool _lastClipboardHasFiles;

    private ShellSelectionSnapshot CaptureFocusedSelectionSnapshot()
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser)
        {
            return ShellSelectionSnapshot.Empty;
        }
        try
        {
            return ShellViewQuery.GetSelectionSnapshot(browser);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return ShellSelectionSnapshot.Empty;
        }
    }

    internal void SyncSelectionButtons()
    {
        var snapshot = CaptureFocusedSelectionSnapshot();
        ApplySelectionButtons(snapshot);
    }

    internal void SyncSelectionButtonsAndStatusBar()
    {
        var snapshot = CaptureFocusedSelectionSnapshot();
        ApplySelectionButtons(snapshot);
        ApplyStatusBarSnapshot(snapshot);
        FollowSelectionInExternalQuickLook(snapshot);
    }

    private void ApplySelectionButtons(ShellSelectionSnapshot snapshot)
    {
        ApplyRenameButton(snapshot);
        _window.ExtensionToolbarCoordinator.NoteContextChanged();
        var hasSelection = snapshot.HasAnyFileSystemItem;
        _window.CutButton.IsEnabled = hasSelection;
        _window.CopyButton.IsEnabled = hasSelection;
        _window.DeleteButton.IsEnabled = hasSelection;
        var focusedFolder = FocusedFolderPath();
        // 属性按钮在没有选中项时要保留可用：PropertiesButton_Click 里有一条
        // "无选中项则显示当前文件夹属性" 的兜底分支，只按选中项禁用会把它
        // 从工具栏彻底切断。
        _window.PropertiesButton.IsEnabled = hasSelection || focusedFolder is not null;
        // 终端按钮只取决于当前目录能否解析，与选中项无关。
        _window.TerminalButton.IsEnabled = focusedFolder is not null;
    }

    /// <summary>
    /// Rename needs exactly one real file-system item selected; synced on
    /// navigation and selection changes.
    /// </summary>
    private void UpdateRenameButton() => ApplyRenameButton(CaptureFocusedSelectionSnapshot());

    private int _batchRenameCount;

    /// <summary>启用批量重命名后，多选时这个按钮改为打开它。</summary>
    private void ApplyRenameButton(ShellSelectionSnapshot snapshot)
    {
        var ready = FocusedTab is { HasCompletedNavigation: true };
        var batch = ready && snapshot.SelectedCount > 1 && snapshot.HasAnyFileSystemItem
            && AppSettings.Current.IsExtensionEnabled("batch-rename");
        _window.RenameButton.IsEnabled = batch || (ready && snapshot.CanRenameSingleItem);
        var count = batch ? snapshot.SelectedCount : 0;
        if (count == _batchRenameCount) return;
        _batchRenameCount = count;
        SyncRenameToolTip();
    }

    internal void SyncRenameToolTip()
        => _window.RenameButton.ToolTip = _batchRenameCount > 0
            ? $"批量重命名 {_batchRenameCount} 项"
            : "重命名 (F2)";

    // ---------- file commands ----------

    internal string? CurrentFolderPath() => FolderPathOf(_active);

    /// <summary>
    /// 焦点窗格版的当前目录：粘贴/属性/终端等按焦点分发的入口用它；
    /// 新建文件夹、搜索范围等未列入焦点分发的入口继续走 CurrentFolderPath。
    /// </summary>
    internal string? FocusedFolderPath() => FolderPathOf(FocusedTab);

    internal static string? FolderPathOf(BrowserTab? tab)
    {
        // Directory.Exists on an offline UNC share or a disconnected mapped
        // drive blocks for the network timeout. Trust the loaded shell view
        // instead; if the folder vanished, the file command reports the error.
        if (tab is not { HasCompletedNavigation: true }) return null;
        var path = tab.CurrentPath;
        if (string.IsNullOrWhiteSpace(path) ||
            path.StartsWith("::", StringComparison.Ordinal))
        {
            return null;
        }
        return path;
    }

    /// <summary>右键菜单用：后台标签可能还没建视图，按记下的路径判断。</summary>
    internal static string? FolderPathForMenu(BrowserTab tab)
    {
        if (tab.HasCompletedNavigation) return FolderPathOf(tab);
        var path = tab.CurrentPath;
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) ? path : null;
    }

    internal bool CanModifyFocusedFolder() => FocusedFolderPath() is not null;

    // 重名探测是同步 IO：网络盘或离线 UNC 上每次 Exists 都可能等网络超时，
    // 所以放进后台线程。守卫保证连点时只有一个探测在跑，不会并发建重名目录。
    private bool _newFolderInProgress;

    internal async void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var targetTab = FocusedTab;
        var folder = FolderPathOf(targetTab);
        if (targetTab is null || folder is null || _newFolderInProgress) return;
        _newFolderInProgress = true;
        _window.NewFolderButton.IsEnabled = false;
        try
        {
            await Task.Run(() => NewFolderProbe.CreateNewFolder(folder));
            FastTransferService.Current?.NotePossibleMutation();
            // The folder now exists; autocomplete must not keep serving the
            // listing it cached a moment before the creation.
            DirectoryListingCache.Invalidate(folder);
            if (!_isClosing)
            {
                MainWindow.RefreshTab(targetTab, targetTab.CurrentLocation);
            }
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(_window, ex.Message, "无法新建文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(_window, ex.Message, "无法新建文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _newFolderInProgress = false;
            _window.NewFolderButton.IsEnabled = CanModifyFocusedFolder();
            FocusFocusedShellView();
        }
    }

    /// <summary>
    /// 把键盘焦点还给当前标签的原生 shell 视图。工具栏按钮被点过之后焦点
    /// 落在 WPF 按钮上，Ctrl+C/X/V 等按键既进不了 shell 视图也没有 WPF
    /// 控件去处理，表现为"快捷键哑掉"；只做文件操作的按钮处理完必须归还。
    /// </summary>
    internal void FocusActiveShellView() => _active?.FocusShellView();

    /// <summary>
    /// 焦点归还给操作目标窗格的 shell 视图。单栏时与 FocusActiveShellView
    /// 等价；双栏下文件操作按钮作用于 FocusedTab，焦点也必须还给它，
    /// 否则副窗格里点完工具栏，Ctrl+C/X/V 会落到主窗格上。
    /// </summary>
    internal void FocusFocusedShellView() => FocusedTab?.FocusShellView();

    internal void CutButton_Click(object sender, RoutedEventArgs e)
    {
        SetFileClipboard(cut: true);
        FocusFocusedShellView();
    }

    internal void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        SetFileClipboard(cut: false);
        FocusFocusedShellView();
    }

    private void SetFileClipboard(bool cut)
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser) return;
        var paths = new System.Collections.Specialized.StringCollection();
        try
        {
            foreach (var path in ShellViewQuery.GetSelectedFileSystemPaths(browser))
            {
                paths.Add(path);
            }
        }
        catch (COMException)
        {
            return;
        }
        if (paths.Count == 0) return;

        var data = new System.Windows.DataObject();
        data.SetFileDropList(paths);
        data.SetData("Preferred DropEffect", new MemoryStream(
            BitConverter.GetBytes(cut ? 2 : 5)));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            UpdatePasteButton();
        }
        catch (ExternalException)
        {
            // Another process owns the clipboard; no partial file operation happened.
        }
    }

    internal void UpdatePasteButton()
    {
        // 粘贴目标是焦点窗格的目录；单栏时 FocusedTab 即 _active。
        _window.PasteButton.IsEnabled = FocusedFolderPath() is not null && ClipboardHasFiles();
    }

    internal static bool ClipboardHasFiles()
    {
        // GetClipboardSequenceNumber is a cheap query; it returns 0 when the
        // clipboard is unavailable, in which case the result must not be cached.
        var sequence = GetClipboardSequenceNumber();
        if (sequence != 0 && sequence == _lastClipboardSequence)
        {
            return _lastClipboardHasFiles;
        }
        try
        {
            var hasFiles = Clipboard.ContainsFileDropList();
            if (sequence != 0)
            {
                _lastClipboardSequence = sequence;
                _lastClipboardHasFiles = hasFiles;
            }
            return hasFiles;
        }
        catch (ExternalException)
        {
            // Clipboard is momentarily locked by another process; leave the
            // cache untouched so the next check retries.
            return false;
        }
    }

    private bool _pasteInProgress;

    internal bool IsPasteInProgress => _pasteInProgress;

    internal async void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pasteInProgress) return;
        var folder = FocusedFolderPath();
        if (folder is null || !ClipboardHasFiles()) return;
        var sources = ClipboardFilePaths();
        if (sources.Count == 0) return;
        var isCut = ClipboardIsCut();
        // 剪切状态下把文件"移动回它原本所在的目录"是无意义操作，资源管理器
        // 对此同样不做任何事。只剔除这一个，不能让它在多选粘贴里连带跳过
        // 其它文件——那种"粘贴后什么都没发生"正是本次要修的手感问题。
        if (isCut)
        {
            sources.RemoveAll(source =>
                ShellFileOperations.IsSamePath(Path.GetDirectoryName(source), folder));
            if (sources.Count == 0) return;
        }
        var sequenceBefore = GetClipboardSequenceNumber();
        _pasteInProgress = true;
        bool succeeded;
        try
        {
            succeeded = await RunShellOperationAsync(
                () => isCut
                    ? ShellFileOperations.MoveAsync(sources, folder)
                    : ShellFileOperations.CopyAsync(sources, folder),
                "粘贴失败",
                folder);
        }
        finally
        {
            _pasteInProgress = false;
        }
        if (_isClosing) return;
        if (isCut && succeeded
            && sequenceBefore != 0 && GetClipboardSequenceNumber() == sequenceBefore)
        {
            // 与资源管理器一致：剪切粘贴成功后清掉剪贴板，避免再次粘贴时
            // 把原路径后来新建的同名文件又移走/误删。若期间剪贴板已被别的
            // 程序改写（序号变化）则不动它。
            ClearCutClipboard();
            UpdatePasteButton();
        }
        RefreshFocused();
        // 长时间传输期间用户可能去了地址栏或别的程序，这时不抢焦点。
        if (FastTransferService.Current is not null && FastTransferController.UserMovedOn(_window)) return;
        FocusFocusedShellView();
    }

    private static void ClearCutClipboard()
    {
        try
        {
            Clipboard.Clear();
            _lastClipboardSequence = 0;
            _lastClipboardHasFiles = false;
        }
        catch (ExternalException)
        {
            // Another process owns the clipboard; the cached state refreshes next check.
        }
    }

    /// <summary>
    /// 剪贴板里是否带着"剪切"标记。SetFileClipboard 写入 Preferred
    /// DropEffect 时区分了复制/剪切，粘贴端必须读回同一个值，否则剪切永远
    /// 退化成复制、源文件不会被删除。读不到或出错时按复制处理——这是保守
    /// 方向：宁可不删源文件，也不能误删。
    /// </summary>
    internal static bool ClipboardIsCut()
    {
        try
        {
            var data = Clipboard.GetDataObject()?.GetData("Preferred DropEffect");
            if (data is MemoryStream stream)
            {
                stream.Seek(0, SeekOrigin.Begin);
                Span<byte> buffer = stackalloc byte[4];
                if (stream.Read(buffer) < buffer.Length) return false;
                return ShellFileOperations.IsCutDropEffect(BitConverter.ToInt32(buffer));
            }
            if (data is byte[] bytes && bytes.Length >= 4)
            {
                // OLE 反序列化可能把流还原成字节数组，语义相同。
                return ShellFileOperations.IsCutDropEffect(BitConverter.ToInt32(bytes, 0));
            }
            return false;
        }
        catch (Exception ex) when (ex is ExternalException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    internal static List<string> ClipboardFilePaths()
    {
        var result = new List<string>();
        try
        {
            foreach (var entry in Clipboard.GetFileDropList())
            {
                if (entry is { Length: > 0 } path) result.Add(path);
            }
        }
        catch (ExternalException)
        {
            // Clipboard was taken by another process between the two reads.
        }
        return result;
    }

    private bool _deleteInProgress;

    internal async void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_deleteInProgress) return;
        var sources = SelectedShellPaths();
        if (sources.Count == 0) return;
        _deleteInProgress = true;
        try
        {
            // 快速回收的目录/配额扫描是异步的，期间 UI 仍可交互；
            // 用 _deleteInProgress 防止重复触发同一批删除。
            await RunShellOperationAsync(
                () => ShellFileOperations.DeleteToRecycleBinAsync(sources),
                "删除失败");
        }
        finally
        {
            _deleteInProgress = false;
        }
        RefreshFocused();
        FocusFocusedShellView();
    }

    internal void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        // 多选交给批量重命名扩展；扩展没启用时只处理单项。
        var sources = SelectedShellPaths();
        if (sources.Count > 1)
        {
            _window.ExtensionToolbarCoordinator.OpenBatchRenameForSelection();
            return;
        }
        if (sources.Count != 1) return;
        var target = sources[0];
        var originalName = Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar));
        ShellRenameTarget = target;
        _window.RenameBox.Text = originalName;
        _window.RenamePopup.PlacementTarget = _window.RenameButton;
        _window.RenamePopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        _window.RenamePopup.IsOpen = true;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            _window.RenameBox.Focus();
            // Select the stem without the extension, like Explorer does on F2.
            var withoutExtension = Path.GetFileNameWithoutExtension(originalName);
            _window.RenameBox.Select(0, withoutExtension.Length);
        }), DispatcherPriority.Input);
    }

    /// <summary>
    /// Target path while the toolbar rename popup is open. Non-null also
    /// routes CommitRename to the shell item rename instead of the bookmark
    /// rename that shares the same popup.
    /// </summary>
    internal string? ShellRenameTarget;

    /// <summary>
    /// 只判断"有没有至少一个可根路径的选中项"，命中即返回。比
    /// SelectedShellPaths 少一次完整遍历和 List 分配：这个判断挂在选择变化
    /// 的合并回调上，Ctrl+A 上万项时不能每次都构建完整 List（思路同
    /// NOTES.md 2026-10-31 的 Selection 性能修复）。
    /// </summary>
    private bool HasAnySelectedShellPath()
        => CaptureFocusedSelectionSnapshot().HasAnyFileSystemItem;

    /// <summary>
    /// 剪切/复制/删除/属性按钮的统一禁用态：没有选中项时点了也只会静默
    /// 无反应，不如直接禁用给用户可见反馈。刷新走导航同步和选择变化的
    /// 合并回调；导航中途 COM 查询可能抛 COMException，内部已处理。
    /// 选中项按焦点窗格判定（FocusedTab），双栏下文件操作跟着焦点走。
    /// </summary>
    private void UpdateFileCommandButtons() => SyncSelectionButtons();

    private List<string> SelectedShellPaths()
    {
        if (FocusedTab is not { } tab || tab.Browser is not { } browser) return new List<string>();
        try
        {
            return ShellViewQuery.GetSelectedFileSystemPaths(browser);
        }
        catch (COMException)
        {
            // The shell view is between item collections during navigation.
            return new List<string>();
        }
    }

    private void RefreshActive()
    {
        if (_active is { } tab)
        {
            MainWindow.RefreshTab(tab, tab.CurrentLocation);
        }
    }

    /// <summary>焦点窗格版的刷新：粘贴/删除等按焦点分发的操作完成后刷它。</summary>
    internal void RefreshFocused()
    {
        if (FocusedTab is { } tab)
        {
            MainWindow.RefreshTab(tab, tab.CurrentLocation);
        }
    }

    internal async Task<bool> RunShellOperationAsync(
        Func<Task> operation, string failureTitle, string? destination = null)
    {
        var succeeded = false;
        try
        {
            await operation();
            succeeded = true;
            // 缓存失效已下沉到 ShellFileOperations 本体（写操作成功后统一做），
            // 这里不再重复调用——扩展中心那些直接调本类的路径也能覆盖到。
        }
        catch (OperationCanceledException)
        {
            // The user dismissed an overwrite prompt; nothing to report.
        }
        catch (Exception ex) when (ex is COMException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (!_isClosing)
            {
                MessageBox.Show(
                    _window,
                    UserFacingErrors.FileOperationFailedBody(failureTitle, destination, ex.Message),
                    failureTitle,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        // 操作完成后选中项可能已不存在（删除/移动走完），按钮可用性统一
        // 刷一次，保证不残留"可点但无反应"的状态。
        UpdateFileCommandButtons();
        return succeeded;
    }

    /// <summary>
    /// 双栏互拷：把焦点窗格选中的文件系统项复制/移动到另一窗格的当前目录。
    /// 只处理真实文件系统路径；虚拟位置（此电脑、控制面板）没有可写目标。
    /// </summary>
    private bool _paneTransferInProgress;

    internal async void TransferFocusedSelectionToOtherPane(bool move)
    {
        if (_paneTransferInProgress) return;
        if (_secondary is not { } secondary || FocusedTab is not { } source) return;
        var target = ReferenceEquals(source, secondary) ? _active : secondary;
        if (target is null) return;
        var destination = FolderPathOf(target);
        if (destination is null) return;

        // 已经在目标目录里的项不参与：复制会多出"副本"，移动是空操作。
        var sources = PaneTransferLogic.SourcesOutside(destination, SelectedShellPaths());
        if (sources.Count == 0) return;

        _paneTransferInProgress = true;
        try
        {
            await RunShellOperationAsync(
                () => move
                    ? ShellFileOperations.MoveAsync(sources, destination)
                    : ShellFileOperations.CopyAsync(sources, destination),
                move ? "移动到另一窗格失败" : "复制到另一窗格失败",
                destination);
        }
        finally
        {
            _paneTransferInProgress = false;
        }
        if (_isClosing) return;
        MainWindow.RefreshTab(target, target.CurrentLocation);
        if (move) RefreshFocused();
        FocusFocusedShellView();
    }

    private const int MaxTabsPerOpen = 20;

    /// <summary>选中项全是文件夹时返回它们的路径，否则返回空。</summary>
    internal IReadOnlyList<string> SelectedFoldersForNewTabs(BrowserTab tab)
    {
        if (tab.Browser is not { IsHandleCreated: true } browser) return [];
        try
        {
            var count = ShellViewQuery.GetSelectedCount(browser);
            if (count is 0 or > MaxTabsPerOpen) return [];
            var snapshot = ShellViewQuery.GetSelectionSnapshot(browser);
            return snapshot.AllFolders && snapshot.SelectedFolderPaths is { Count: > 0 } folders
                ? folders
                : [];
        }
        catch (COMException)
        {
            return [];
        }
    }

    internal void QuickLookMenuItem_Click(object sender, RoutedEventArgs e)
        => ShowQuickLookForFocusedSelection();

    internal void CopyToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e)
        => TransferFocusedSelectionToOtherPane(move: false);

    internal void MoveToOtherPaneMenuItem_Click(object sender, RoutedEventArgs e)
        => TransferFocusedSelectionToOtherPane(move: true);

    private QuickLookWindow? _quickLookWindow;
    // 最近一次交给本机 QuickLook 的路径与所在目录。管道是单向的，
    // 用户在 QuickLook 里自行关闭后这里仍有值，此时 Switch/Close 都是空操作。
    private string? _externalQuickLookPath;
    private string? _externalQuickLookFolder;
    private bool _quickLookHandoffPending;

    /// <summary>
    /// 快速预览只处理单选的真实文件系统项；多选或虚拟项直接不响应，
    /// 避免预览了一个用户没预期的对象。本机 QuickLook 在运行时交给它，
    /// 否则回退到内置预览。
    /// </summary>
    internal void ShowQuickLookForFocusedSelection(bool showHint = false)
    {
        if (!AppSettings.Current.IsExtensionEnabled("quick-look")) return;

        var paths = SelectedShellPaths();
        if (paths.Count != 1)
        {
            if (showHint) _window.ShowStatusHint("请先在文件列表中选中单个文件再预览。");
            return;
        }

        if (_quickLookWindow is { IsVisible: true })
        {
            _quickLookWindow.Close();
            return;
        }

        _ = ShowQuickLookAsync(paths[0]);
    }

    private async Task ShowQuickLookAsync(string path)
    {
        if (_quickLookHandoffPending) return;
        _quickLookHandoffPending = true;
        var folder = FocusedTab?.CurrentPath;
        QuickLookHandoff handoff;
        try
        {
            handoff = await QuickLookClient.ToggleAsync(path);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"QuickLook handoff failed, falling back to built-in: {ex.GetType().Name}: {ex.Message}");
            handoff = QuickLookHandoff.Unavailable;
        }
        finally
        {
            _quickLookHandoffPending = false;
        }

        if (_isClosing || !AppSettings.Current.IsExtensionEnabled("quick-look"))
        {
            if (handoff == QuickLookHandoff.Sent) QuickLookClient.ClosePreview();
            return;
        }

        if (handoff == QuickLookHandoff.Sent)
        {
            _externalQuickLookPath = path;
            _externalQuickLookFolder = folder;
            return;
        }

        CloseExternalQuickLook();
        ShowBuiltInQuickLook(path, externalMissing: handoff == QuickLookHandoff.Unavailable);
    }

    // 从扩展窗口（目录清理）发起的预览，不要求启用快速预览扩展。
    private Window? _extensionPreviewOwner;
    private string? _extensionPreviewPath;
    private bool _extensionPreviewExternal;

    internal async void PreviewForExtension(string path, Window owner)
    {
        if (_quickLookHandoffPending) return;
        if (_quickLookWindow is { IsVisible: true } open)
        {
            var same = ReferenceEquals(_extensionPreviewOwner, owner) && _extensionPreviewPath == path;
            open.Close();
            if (same) return;
        }

        CloseExternalQuickLook();
        _extensionPreviewOwner = owner;
        _extensionPreviewPath = path;
        _quickLookHandoffPending = true;
        QuickLookHandoff handoff;
        try
        {
            handoff = await QuickLookClient.ToggleAsync(path);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"QuickLook handoff failed, falling back to built-in: {ex.GetType().Name}: {ex.Message}");
            handoff = QuickLookHandoff.Unavailable;
        }
        finally
        {
            _quickLookHandoffPending = false;
        }

        _extensionPreviewExternal = handoff == QuickLookHandoff.Sent;
        if (_isClosing || !ReferenceEquals(_extensionPreviewOwner, owner))
        {
            if (_extensionPreviewExternal) QuickLookClient.ClosePreview();
            _extensionPreviewExternal = false;
            return;
        }
        if (_extensionPreviewExternal) return;

        var window = new QuickLookWindow(path, handoff == QuickLookHandoff.Unavailable)
        {
            Owner = owner,
            CloseOnSpace = true,
        };
        _quickLookWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quickLookWindow, window)) _quickLookWindow = null;
            if (!_isClosing) _window.ExtensionToolbarCoordinator.SyncExtensionButtonActiveStates();
        };
        window.Show();
        window.Activate();
    }

    internal void CloseExtensionPreview(Window owner)
    {
        if (!ReferenceEquals(_extensionPreviewOwner, owner)) return;
        _extensionPreviewOwner = null;
        _extensionPreviewPath = null;
        if (_quickLookWindow is { } window && ReferenceEquals(window.Owner, owner)) window.Close();
        if (_extensionPreviewExternal) QuickLookClient.ClosePreview();
        _extensionPreviewExternal = false;
    }

    internal void CloseQuickLook()
    {
        _quickLookWindow?.Close();
        CloseExternalQuickLook();
    }

    private void CloseExternalQuickLook()
    {
        if (_externalQuickLookPath is null) return;
        _externalQuickLookPath = null;
        _externalQuickLookFolder = null;
        QuickLookClient.ClosePreview();
    }

    /// <summary>QuickLook 不认识 FileTabs 窗口，选中跟随要由这里转发。</summary>
    private void FollowSelectionInExternalQuickLook(ShellSelectionSnapshot snapshot)
    {
        if (_externalQuickLookPath is null || FocusedTab is not { } tab) return;
        if (!string.Equals(tab.CurrentPath, _externalQuickLookFolder, StringComparison.OrdinalIgnoreCase))
        {
            CloseExternalQuickLook();
            return;
        }
        if (snapshot.SelectedCount != 1 || !snapshot.HasAnyFileSystemItem) return;
        var paths = SelectedShellPaths();
        if (paths.Count != 1 || paths[0] == _externalQuickLookPath) return;
        _externalQuickLookPath = paths[0];
        QuickLookClient.SwitchTo(paths[0]);
    }

    internal void AttachQuickLookKeys(BrowserTab tab)
    {
        tab.FileListKeyHandler = vk => HandleQuickLookKey(tab, vk);
    }

    /// <summary>
    /// 在 shell 子类过程里同步调用，返回 true 表示吞掉这个键。
    /// 只有本机 QuickLook 在运行时才接管空格；Esc 与回车只顺带关闭预览。
    /// </summary>
    private bool HandleQuickLookKey(BrowserTab tab, int vk)
    {
        if (vk != QuickLookClient.VkSpace)
        {
            if (_externalQuickLookPath is not null) CloseExternalQuickLook();
            return false;
        }

        if (!ReferenceEquals(tab, FocusedTab)
            || !AppSettings.Current.IsExtensionEnabled("quick-look")
            || !QuickLookClient.IsAvailable())
        {
            return false;
        }
        var snapshot = CaptureFocusedSelectionSnapshot();
        if (snapshot.SelectedCount != 1 || !snapshot.HasAnyFileSystemItem) return false;
        _window.Dispatcher.BeginInvoke(new Action(() => ShowQuickLookForFocusedSelection()));
        return true;
    }

    private void ShowBuiltInQuickLook(string path, bool externalMissing)
    {
        var window = new QuickLookWindow(path, externalMissing) { Owner = _window };
        _quickLookWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quickLookWindow, window)) _quickLookWindow = null;
            _window.ExtensionToolbarCoordinator.SyncExtensionButtonActiveStates();
            // 主窗口正在关闭时，shell 视图可能已经 Dispose；此时不要再归还焦点。
            if (!_isClosing) FocusFocusedShellView();
        };
        window.Show();
        window.Activate();
        _window.ExtensionToolbarCoordinator.SyncExtensionButtonActiveStates();
    }

    internal void PropertiesButton_Click(object sender, RoutedEventArgs e)
    {
        if (FocusedTab is not { } tab) return;
        try
        {
            if (tab.Browser is { } browser
                && ShellViewQuery.TryGetSingleSelectedParsingName(browser, out var singleParsing)
                && !string.IsNullOrWhiteSpace(singleParsing))
            {
                ShowShellProperties(singleParsing);
            }
            else if (FocusedFolderPath() is { } folder)
            {
                ShowShellProperties(folder);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(_window, ex.Message, "无法打开属性",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        FocusFocusedShellView();
    }

    /// <summary>查看指定文件夹的属性，不受当前选中项影响。</summary>
    internal void ShowFolderProperties(string path)
    {
        try
        {
            ShowShellProperties(path);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(_window, ex.Message, "无法打开属性",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ShowShellProperties(string path)
    {
        // SEE_MASK_INVOKEIDLIST is required for shell verbs that need a PIDL,
        // and "properties" is one of them; without it ShellExecuteEx returns
        // success but no dialog appears.
        const int SEE_MASK_INVOKEIDLIST = 0x0000000C;
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf<ShellExecuteInfo>(),
            Mask = SEE_MASK_INVOKEIDLIST,
            Verb = "properties",
            File = path,
            Show = 5,
        };
        if (!ShellExecuteEx(ref info))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public int Mask;
        public IntPtr Hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Verb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Parameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Directory;
        public int Show;
        public IntPtr HInstApp;
        public IntPtr IdList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public IntPtr HkeyClass;
        public int HotKey;
        public IntPtr Icon;
        public IntPtr Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    // ---------- status bar ----------

    /// <summary>
    /// Show the shell-selection summary bar. Returns the folder's total item
    /// count when the all-folder branch displayed the bar (Items.Count was
    /// enumerated anyway), otherwise null — the caller can reuse the count
    /// for the inline item counter without a second enumeration.
    /// </summary>
    internal int? UpdateStatusBar()
        => ApplyStatusBarSnapshot(CaptureFocusedSelectionSnapshot());

    private int? ApplyStatusBarSnapshot(ShellSelectionSnapshot snapshot)
    {
        // 状态栏跟随焦点窗格：双栏下选中摘要显示的是焦点所在那一栏的选中项。
        if (snapshot.SelectedCount == 0 || !snapshot.AllFolders)
        {
            HideStatusBar();
            return null;
        }
        _window.StatusBarContent.Opacity = 1;
        _window.StatusBarContent.IsHitTestVisible = true;
        _window.StatusText.Text = $"已选择 {snapshot.SelectedCount} 个项目";
        _window.StatusHintText.Text = $"{snapshot.TotalItemCount} 个项目 · 含 {snapshot.SelectedCount} 个文件夹";
        if (!AppSettings.Current.AutoFolderSize)
        {
            // 低端电脑模式关闭自动统计：只显示选中数量，取消尚未完成的递归扫描。
            CancelFolderSizeSummary();
        }
        else if (snapshot.SelectedFolderPaths is { Count: > 0 } paths)
        {
            BeginFolderSizeSummary(paths);
        }
        return snapshot.TotalItemCount;
    }

    private void HideStatusBar()
    {
        CancelFolderSizeSummary();
        // 状态栏是常驻占位（高度固定），显隐只切内容的 Opacity，
        // 不触发布局重排——否则文件列表会因选中状态跳动 26px。
        // 不可用提示直接取自焦点标签：切标签或导航离开兜底位置后自然消失。
        if (FocusedTab?.UnavailablePath is { } unavailablePath)
        {
            _window.StatusBarContent.Opacity = 1;
            _window.StatusBarContent.IsHitTestVisible = true;
            _window.StatusText.Text = UserFacingErrors.UnavailablePathHint(unavailablePath);
            _window.StatusHintText.Text = string.Empty;
            return;
        }
        _window.StatusBarContent.Opacity = 0;
        _window.StatusBarContent.IsHitTestVisible = false;
        _window.StatusText.Text = string.Empty;
        _window.StatusHintText.Text = string.Empty;
    }

    // Rubber-band selection raises one event per item; coalesce them into a
    // single pass after the shell has settled.
    internal void QueueStatusBarUpdate()
    {
        if (_statusBarUpdateQueued) return;
        _statusBarUpdateQueued = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _statusBarUpdateQueued = false;
            UpdateStatusBar();
        }));
    }

    private static string FormatByteSize(ulong size)
    {
        if (size < 1024) return $"{size} B";
        if (size < 1024 * 1024) return $"{size / 1024.0:F1} KB";
        if (size < 1024UL * 1024 * 1024) return $"{size / 1024.0 / 1024:F1} MB";
        return $"{size / 1024.0 / 1024 / 1024:F2} GB";
    }

    // Guard so a completed computation re-enters UpdateStatusBar exactly once
    // per selection change; the token changes whenever the selection does.
    private string _folderSizeRequestKey = string.Empty;
    private CancellationTokenSource? _folderSizeCts;

    internal void CancelFolderSizeSummary()
    {
        _folderSizeRequestKey = string.Empty;
        if (_folderSizeCts is { } cts)
        {
            _folderSizeCts = null;
            // 只取消不 Dispose：计算任务还在用这个 token（WaitAsync 注册回调
            // 时会对已 Dispose 的 CTS 抛 ObjectDisposedException）；由任务
            // 自己的 finally 负责释放。
            cts.Cancel();
        }
    }

    /// <summary>
    /// Show the recursive size of the selected folders in the status bar.
    /// Cached sizes appear immediately; unknown ones kick off cancellable
    /// background computation and refresh the bar when done.
    /// </summary>
    private void BeginFolderSizeSummary(List<string> folderPaths)
    {
        if (folderPaths.Count == 0) return;
        var key = string.Join("|", folderPaths);
        if (_folderSizeRequestKey == key && _folderSizeCts is not null) return;

        CancelFolderSizeSummary();
        _folderSizeRequestKey = key;

        long total = 0;
        var anyAccessible = false;
        List<string>? missing = null;
        foreach (var folder in folderPaths)
        {
            var size = FolderSizeCache.TryGet(folder);
            if (size is null)
            {
                missing ??= new List<string>();
                missing.Add(folder);
            }
            else if (size >= 0)
            {
                total += size.Value;
                anyAccessible = true;
            }
        }

        if (missing is null)
        {
            if (anyAccessible)
            {
                _window.StatusText.Text = $"已选择 {folderPaths.Count} 个文件夹 · {FormatByteSize((ulong)total)}";
            }
            return;
        }

        _window.StatusText.Text = $"已选择 {folderPaths.Count} 个文件夹 · 计算大小中…";
        var cts = new CancellationTokenSource();
        _folderSizeCts = cts;
        var token = cts.Token;

        _ = ComputeFolderSizesAndRefreshAsync(folderPaths, missing, key, cts, token);
    }

    private async Task ComputeFolderSizesAndRefreshAsync(
        List<string> allFolders,
        List<string> missingFolders,
        string key,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            var tasks = new Task<long>[missingFolders.Count];
            for (var i = 0; i < missingFolders.Count; i++)
            {
                tasks[i] = FolderSizeCache.GetOrComputeAsync(missingFolders[i], token);
            }
            await Task.WhenAll(tasks);

            if (token.IsCancellationRequested || _isClosing || _folderSizeRequestKey != key) return;

            long total = 0;
            var anyAccessible = false;
            foreach (var folder in allFolders)
            {
                if (FolderSizeCache.TryGet(folder) is { } size && size >= 0)
                {
                    total += size;
                    anyAccessible = true;
                }
            }
            _window.StatusText.Text = anyAccessible
                ? $"已选择 {allFolders.Count} 个文件夹 · {FormatByteSize((ulong)total)}"
                : $"已选择 {allFolders.Count} 个文件夹";
        }
        catch (OperationCanceledException)
        {
            // 选中项已切换或窗口关闭。
        }
        finally
        {
            if (ReferenceEquals(_folderSizeCts, cts))
            {
                _folderSizeCts = null;
            }
            cts.Dispose();
        }
    }

    internal void OpenTerminal_Click(object sender, RoutedEventArgs e) => OpenTerminalAt(FocusedTab?.CurrentPath);

    /// <summary>用设置里选的终端打开指定目录。</summary>
    internal void OpenTerminalAt(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var directory = ResolveTerminalDirectory(path);
        if (string.IsNullOrWhiteSpace(directory)) return;

        var terminal = Enum.TryParse<TerminalKind>(AppSettings.Current.Terminal, out var parsed)
            ? parsed
            : TerminalKind.WindowsTerminal;
        switch (terminal)
        {
            case TerminalKind.PowerShell:
                StartProcess("powershell.exe", "-NoExit", directory);
                break;
            case TerminalKind.CommandPrompt:
                StartProcess("cmd.exe", "/K cd /d \"" + directory + "\"", directory);
                break;
            case TerminalKind.Warp:
                if (!TryStartWarp(directory))
                {
                    StartWindowsTerminalOrCommandPrompt(directory);
                }
                break;
            case TerminalKind.Herdr:
                if (!TryStartHerdr(directory))
                {
                    StartWindowsTerminalOrCommandPrompt(directory);
                }
                break;
            default:
                StartWindowsTerminalOrCommandPrompt(directory);
                break;
        }
        FocusFocusedShellView();
    }

    // UNC/网络路径上 Directory.Exists 会阻塞 UI 线程直到 SMB 超时；
    // 标签的 CurrentPath 本身就是目录位置，直接信任它，本地路径才做探测。
    private static string? ResolveTerminalDirectory(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return path;
        return Directory.Exists(path) ? path : Path.GetDirectoryName(path);
    }

    private static bool TryStartWarp(string directory)
    {
        try
        {
            var warp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Warp", "warp.exe");
            var target = "Warp://action/new_tab?path=" + Uri.EscapeDataString(directory);
            if (File.Exists(warp))
            {
                Process.Start(new ProcessStartInfo(warp, $"\"{target}\"")
                {
                    UseShellExecute = true,
                    WorkingDirectory = directory,
                });
                return true;
            }
            StartProcess("warp.exe", $"\"{target}\"", directory);
            return true;
        }
        catch (Exception)
        {
            // Warp is optional; let the caller fall back like Windows Terminal.
            return false;
        }
    }

    private static bool TryStartHerdr(string directory)
    {
        try
        {
            var herdr = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "herdr-app", "herdr-app.exe");
            if (File.Exists(herdr))
            {
                StartProcess(herdr, string.Empty, directory);
                return true;
            }
            StartProcess("herdr-app.exe", string.Empty, directory);
            return true;
        }
        catch (Exception)
        {
            // Herdr is optional; let the caller fall back like Windows Terminal.
            return false;
        }
    }

    private static void StartWindowsTerminalOrCommandPrompt(string directory)
    {
        try
        {
            StartProcess("wt.exe", $"-d \"{directory}\"", directory);
        }
        catch (Exception)
        {
            // Windows Terminal is optional; fall back to the system console.
            StartProcess("cmd.exe", "/K cd /d \"" + directory + "\"", directory);
        }
    }

    private static void StartProcess(string fileName, string arguments, string workingDirectory)
    {
        Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = workingDirectory,
        });
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}

